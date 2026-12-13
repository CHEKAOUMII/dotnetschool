using System.Data.Common;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Staff;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Encryption;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Repositories;

/// <summary>
/// Completions for one report day are a single targeted read. An earlier absence
/// finished that day still appears, and the administrative report does not read
/// compensation at all.
/// </summary>
public sealed class CompensationCompletionQueryTests
{
    private const string Year = "2025/2026";
    private static readonly DateOnly Monday = new(2026, 4, 13);

    [Fact]
    public async Task CompletedOnDateKeepsEarlierAbsencesAndNullCompletionDates()
    {
        await using ReportDatabase db = await ReportDatabase.CreateAsync();
        await db.SeedAsync(
            Row("earlier", Monday.AddDays(-7), Monday, compensated: true, "h3", "2AS"),
            Row("same", Monday, Monday, compensated: true, "h1", "1AS"),
            Row("pending", Monday, null, compensated: false, "h2", "1AS"),
            Row("null-date", Monday, null, compensated: true, "h4", "3AS"),
            Row("other-day", Monday.AddDays(-10), Monday.AddDays(-1), compensated: true, "h5", "4AS"),
            Row("other-year", Monday, Monday, compensated: true, "h6", "5AS", schoolYear: "2024/2025"),
            Row("deleted", Monday, Monday, compensated: true, "h7", "6AS", deleted: true));
        db.ResetSql();

        IReadOnlyList<CompensationSession> completed = await db.Compensation.ListCompletedOnDateAsync(Year, Monday);

        Assert.Equal(
            ["earlier", "null-date", "same"],
            completed.Select(row => row.TeacherName).OrderBy(name => name, StringComparer.Ordinal).ToList());
        Assert.Contains(completed, row => row.TeacherName == "earlier" && row.AbsenceDate == Monday.AddDays(-7));
        Assert.Contains(completed, row => row.TeacherName == "null-date" && row.CompensatedDate is null);
        Assert.DoesNotContain(completed, row => row.TeacherName is "pending" or "other-day" or "other-year" or "deleted");
        string sql = Assert.Single(db.CompensationSelects);
        string filter = WhereClause(sql);
        Assert.Contains("compensated_date", filter, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("absence_date", filter, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("school_year", filter, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task DailyReportCountsTheDayReadAndListsEarlierCompletionsWithoutAYearScan()
    {
        await using ReportDatabase db = await ReportDatabase.CreateAsync();
        await db.SeedAsync(
            Row("earlier", Monday.AddDays(-4), Monday, compensated: true, "h3", "2AS"),
            Row("same", Monday, Monday, compensated: true, "h1", "1AS"),
            Row("pending", Monday, null, compensated: false, "h2", "1AS"),
            Row("null-date", Monday, null, compensated: true, "h4", "3AS"));
        db.ResetSql();

        DailyReportDto administrative = await db.Report.BuildAsync(Monday, administrative: true);

        Assert.Empty(db.CompensationSelects);
        Assert.Equal(0, administrative.CompensatedDone);
        Assert.Equal(0, administrative.CompensatedTotal);
        Assert.NotNull(administrative.CompensatedToday);
        Assert.Empty(administrative.CompensatedToday);
        Assert.Equal(DailyReportPersistenceStatus.Skipped, administrative.CompensationPersistence?.Status);

        db.ResetSql();
        DailyReportDto report = await db.Report.BuildAsync(Monday);

        Assert.Equal(2, db.CompensationSelects.Count);
        Assert.All(db.CompensationSelects.Select(WhereClause), filter =>
            Assert.Contains("absence_date", filter, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(DailyReportPersistenceStatus.Seeded, report.CompensationPersistence?.Status);
        Assert.Equal(0, report.CompensationPersistence?.Inserted);
        Assert.Equal(1, report.CompensatedDone);
        Assert.Equal(2, report.CompensatedTotal);
        Assert.NotNull(report.CompensatedToday);
        Assert.Equal(["h1", "h3", "h4"], report.CompensatedToday.Select(row => row.PeriodSlot).ToList());
        Assert.Equal(Monday.AddDays(-4), report.CompensatedToday.Single(row => row.PeriodSlot == "h3").AbsenceDate);
        Assert.Contains(report.CompensatedToday, row => row.PeriodSlot == "h4" && row.AbsenceDate == Monday);
    }

    private static string WhereClause(string sql)
    {
        int where = sql.IndexOf("WHERE", StringComparison.OrdinalIgnoreCase);
        Assert.True(where >= 0, "Expected a filtered compensation query.");
        int orderBy = sql.IndexOf("ORDER BY", where, StringComparison.OrdinalIgnoreCase);
        return orderBy >= 0 ? sql[where..orderBy] : sql[where..];
    }

    private static CompensationSession Row(
        string teacher,
        DateOnly absenceDate,
        DateOnly? compensatedDate,
        bool compensated,
        string slot,
        string section,
        string? schoolYear = null,
        bool deleted = false) => new()
    {
        TeacherName = teacher,
        AbsenceDate = absenceDate,
        CompensatedDate = compensatedDate,
        Compensated = compensated,
        PeriodSlot = slot,
        PeriodTime = "08:30-09:30",
        Section = section,
        Subject = "رياضيات",
        SchoolYear = schoolYear ?? Year,
        DeletedAt = deleted ? new DateTime(2026, 4, 1, 0, 0, 0, DateTimeKind.Utc) : null,
    };

    private sealed class SqlCounter : DbCommandInterceptor
    {
        public List<string> CompensationSelects { get; } = [];

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            string sql = command.CommandText;
            if (sql.Contains("compensation_tracking", StringComparison.OrdinalIgnoreCase)
                && sql.Contains("SELECT", StringComparison.OrdinalIgnoreCase))
            {
                CompensationSelects.Add(sql);
            }

            return ValueTask.FromResult(result);
        }
    }

    private sealed class ReportDatabase : IAsyncDisposable
    {
        private readonly string _path;
        private readonly GuardedFactory _factory;
        private readonly SqlCounter _sql;

        private ReportDatabase(string path, GuardedFactory factory, SqlCounter sql, DailyReportService report, EfCompensationRepository compensation)
        {
            _path = path;
            _factory = factory;
            _sql = sql;
            Report = report;
            Compensation = compensation;
        }

        public DailyReportService Report { get; }

        public EfCompensationRepository Compensation { get; }

        public List<string> CompensationSelects => _sql.CompensationSelects;

        public static async Task<ReportDatabase> CreateAsync()
        {
            byte[] key = RandomNumberGenerator.GetBytes(32);
            string path = Path.Combine(Path.GetTempPath(), "pencil2-compensation-day-" + Guid.NewGuid().ToString("N") + ".db");
            Func<byte[]?> keyProvider = () => (byte[])key.Clone();
            FixedClock clock = new();
            var migrator = new Pencil2DbContextFactory(path, keyProvider, true, clock);
            await using (Pencil2DbContext db = migrator.CreateDbContext())
            {
                await db.Database.MigrateAsync();
            }

            SqlCounter sql = new();
            GuardedFactory factory = new(path, keyProvider, clock, sql);
            AmbientDbScope scope = new(factory);
            EfCompensationRepository compensation = new(factory, scope, clock);
            EfStaffAttendanceRepository attendance = new(factory, scope, clock);
            ActorStub actor = new(new ActorContext(
                1, CycleCodes.Collegial, new HashSet<string>(StringComparer.Ordinal) { Roles.Directeur }));
            AcademicWriteGuard guard = new(actor, PermissiveSchoolYearCalendarSnapshot.Instance, clock);
            DailyReportService report = new(
                attendance,
                new EmptyTimetable(),
                compensation,
                new IdleCompensationService(),
                new EmptyTags(),
                actor,
                new SchoolYear(),
                clock: clock,
                guard: guard);
            return new ReportDatabase(path, factory, sql, report, compensation);
        }

        public async Task SeedAsync(params CompensationSession[] rows)
        {
            await using Pencil2DbContext db = _factory.CreateDbContext();
            db.CompensationSessions.AddRange(rows);
            await db.SaveChangesAsync();
        }

        public void ResetSql() => _sql.CompensationSelects.Clear();

        public ValueTask DisposeAsync()
        {
            TestDb.ClearPool(_path);
            foreach (string suffix in new[] { string.Empty, "-wal", "-shm", "-journal" })
            {
                string path = _path + suffix;
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }

            return ValueTask.CompletedTask;
        }
    }

    private sealed class GuardedFactory(
        string path,
        Func<byte[]?> keyProvider,
        TimeProvider clock,
        SqlCounter sql) : IDbContextFactory<Pencil2DbContext>
    {
        private readonly AuditSaveChangesInterceptor _audit = new(clock, SystemCurrentUser.Instance);

        public Pencil2DbContext CreateDbContext()
        {
            DbContextOptions<Pencil2DbContext> options = new DbContextOptionsBuilder<Pencil2DbContext>()
                .UseSqlite(SqliteConnectionFactory.BuildConnectionString(path))
                .AddInterceptors(new SqlitePragmaInterceptor(keyProvider, true), _audit, sql)
                .Options;
            return new Pencil2DbContext(options, clock, SystemCurrentUser.Instance);
        }

        public Task<Pencil2DbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(CreateDbContext());
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 4, 15, 12, 0, 0, TimeSpan.Zero);

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class ActorStub(ActorContext actor) : IActorProvider
    {
        public ActorContext Current { get; } = actor;
    }

    private sealed class SchoolYear : ISchoolYearProvider
    {
        public Task<string?> GetActiveAsync(CancellationToken ct = default) => Task.FromResult<string?>(Year);
    }

    private sealed class EmptyTimetable : IStaffTimetableReader
    {
        public Task<bool> HasTimetableDataAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(false);

        public Task<IReadOnlyList<StaffLesson>> GetTeacherLessonsAsync(
            int? teacherId, string teacherName, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<StaffLesson>>([]);
    }

    private sealed class EmptyTags : ITagNoteService
    {
        public Task SaveAsync(TagNoteSaveRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task UpdateAsync(string noteGroup, TagNoteSaveRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task DeleteAsync(string noteGroup, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<TagNoteGroup>> ListByDateAsync(DateOnly day, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<TagNoteGroup>>([]);
    }

    private sealed class IdleCompensationService : ICompensationService
    {
        public Task<CompensationSeedOutcome> SeedFromAttendanceAsync(DateOnly from, DateOnly through, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<CompensationSeedOutcome> SeedCalculatedSessionsAsync(
            string schoolYear, IReadOnlyList<CompensationSession> rows, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<CompensationPage> QueryAsync(CompensationFilter filter, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task SetDoneAsync(IReadOnlyList<int> ids, bool done, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<CompensationStats> GetStatsAsync(DateOnly from, DateOnly through, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<CompensationTopItem>> TopPendingTeachersAsync(
            DateOnly from, DateOnly through, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<CompensationTopItem>> TopPendingSectionsAsync(
            DateOnly from, DateOnly through, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<CompensationFilterOptions> GetFilterOptionsAsync(
            DateOnly from, DateOnly through, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }
}
