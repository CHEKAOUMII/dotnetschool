using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Absences;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Encryption;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Repositories;

/// <summary>
/// H1 weekly legacy marks: the SQL-filtered projection must reproduce the old
/// composition of GetBySectionAsync (id-first owner resolution with code
/// fallback, scoped to the data school year and education cycle) with the
/// weekly endpoint's roster filter (stored code of a non-archived student in
/// the section), restricted to Monday..Saturday of the requested week.
/// </summary>
public sealed class WeeklyLegacyAbsenceRepositoryTests
{
    private const string Year = "2026/2027";
    private const string Cycle = "C";
    private const string ForeignCycle = "Q";

    private static readonly DateOnly Monday = new(2026, 12, 7);
    private static readonly DateOnly Saturday = Monday.AddDays(5);

    [Fact]
    public async Task WeeklyLegacyMarksFilterInSqlAndPreserveOwnerAndRosterSemantics()
    {
        string dbPath = Path.Combine(
            Path.GetTempPath(), $"pencil2-weekly-absence-{Guid.NewGuid():N}.db");
        try
        {
            await SeedAsync(dbPath);
            var repository = new EfAbsenceRepository(new TestFactory(Options(dbPath)));

            IReadOnlyList<WeeklyLegacyAbsenceMarkDto> marks =
                await repository.GetWeeklyLegacyMarksAsync("S1", Year, Cycle, Monday, Saturday);

            Assert.Equal(
                [
                    // Code fallback (null id), Monday boundary.
                    new WeeklyLegacyAbsenceMarkDto("ST-A", Monday, AbsenceType.Unjustified),
                    // Id-first owner resolves in the section.
                    new WeeklyLegacyAbsenceMarkDto("ST-A", Monday.AddDays(1), AbsenceType.Justified),
                    // Unknown id falls back to the stored code.
                    new WeeklyLegacyAbsenceMarkDto("ST-A", Monday.AddDays(2), AbsenceType.Justified),
                    // Out-of-int-range id falls back to the stored code.
                    new WeeklyLegacyAbsenceMarkDto("ST-A", Monday.AddDays(3), AbsenceType.Unjustified),
                    // Id resolves only in another cycle, so the code fallback applies.
                    new WeeklyLegacyAbsenceMarkDto("ST-B", Monday.AddDays(4), AbsenceType.Justified),
                    // Code fallback (null id), Saturday boundary.
                    new WeeklyLegacyAbsenceMarkDto("ST-B", Saturday, AbsenceType.Unjustified),
                ],
                marks);

            // The other section sees only its own roster member's mark: the
            // stale-id row stored under ST-A is excluded there too (its stored
            // code is not on the S2 roster), and the row stored under ST-OTHER
            // but owned by the S1 student via id-first is excluded as well.
            Assert.Equal(
                [new WeeklyLegacyAbsenceMarkDto("ST-OTHER", Monday.AddDays(1), AbsenceType.Justified)],
                await repository.GetWeeklyLegacyMarksAsync("S2", Year, Cycle, Monday, Saturday));

            Assert.Empty(
                await repository.GetWeeklyLegacyMarksAsync("S9", Year, Cycle, Monday, Saturday));
            Assert.Empty(
                await repository.GetWeeklyLegacyMarksAsync("S1", Year, Cycle, Saturday, Monday));
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task WeeklyLegacyMarksDefaultImplementationFiltersSectionRowsToTheWeek()
    {
        // A test double that only knows GetBySectionAsync still serves the
        // weekly read through the interface default: undated totals and
        // out-of-week dates are dropped, Monday..Saturday are kept.
        var rows = new[]
        {
            Dto("ST-A", Monday.AddDays(-1)),
            Dto("ST-A", Monday),
            Dto("ST-A", Saturday),
            Dto("ST-A", Saturday.AddDays(1)),
            Dto("ST-A", null),
        };
        IAbsenceRepository repository = new SectionOnlyAbsenceRepository(rows);

        IReadOnlyList<WeeklyLegacyAbsenceMarkDto> marks =
            await repository.GetWeeklyLegacyMarksAsync("S1", Year, Cycle, Monday, Saturday);

        Assert.Equal(
            [
                new WeeklyLegacyAbsenceMarkDto("ST-A", Monday, AbsenceType.Justified),
                new WeeklyLegacyAbsenceMarkDto("ST-A", Saturday, AbsenceType.Justified),
            ],
            marks);
    }

    private static AbsenceDto Dto(string code, DateOnly? date) => new(
        0, null, code, "Student " + code, "S1", date, "2026-12",
        AbsenceType.Justified, 0, 0, null, Year, Cycle);

    private static async Task SeedAsync(string dbPath)
    {
        await using var context = new Pencil2DbContext(Options(dbPath));
        await context.Database.EnsureCreatedAsync();
        context.Cycles.AddRange(
            new Cycle { Code = Cycle, LabelAr = Cycle },
            new Cycle { Code = ForeignCycle, LabelAr = ForeignCycle });
        context.EducationLevels.AddRange(
            new EducationLevel { LevelCode = "L1", CycleCode = Cycle, LabelAr = "L1" },
            new EducationLevel { LevelCode = "L1", CycleCode = ForeignCycle, LabelAr = "L1" });
        context.Sections.AddRange(
            Section("S1", Cycle), Section("S2", Cycle), Section("S1", ForeignCycle));

        var studentA = Student("ST-A", "S1", Cycle);
        var studentB = Student("ST-B", "S1", Cycle);
        var studentOther = Student("ST-OTHER", "S2", Cycle);
        var studentArchived = Student("ST-ARCH", "S1", Cycle, archivedAt: new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var studentForeign = Student("ST-FOREIGN", "S1", ForeignCycle);
        var studentDeleted = Student("ST-SDEL", "S1", Cycle, deletedAt: new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        context.Students.AddRange(
            studentA, studentB, studentOther, studentArchived, studentForeign, studentDeleted);
        await context.SaveChangesAsync();

        context.Absences.AddRange(
            // Included for S1.
            Absence("ST-A", studentA.Id, Monday, AbsenceType.Unjustified),
            Absence("ST-A", studentA.Id, Monday.AddDays(1), AbsenceType.Justified),
            Absence("ST-A", 999_999, Monday.AddDays(2), AbsenceType.Justified),
            Absence("ST-A", (long)int.MaxValue + 1, Monday.AddDays(3), AbsenceType.Unjustified),
            Absence("ST-B", studentForeign.Id, Monday.AddDays(4), AbsenceType.Justified),
            Absence("ST-B", null, Saturday, AbsenceType.Unjustified),
            // Excluded: outside Monday..Saturday, and undated monthly totals.
            Absence("ST-A", studentA.Id, Monday.AddDays(-1), AbsenceType.Justified),
            Absence("ST-A", studentA.Id, Saturday.AddDays(1), AbsenceType.Justified),
            Absence("ST-A", studentA.Id, null, AbsenceType.Unjustified),
            // Excluded: another section's roster member.
            Absence("ST-OTHER", studentOther.Id, Monday.AddDays(1), AbsenceType.Justified),
            // Excluded: id-first owner is in S2 although the stored code is on the S1 roster.
            // (Distinct month string: absences are unique by code/month/year/type.)
            Absence("ST-A", studentOther.Id, Monday.AddDays(2), AbsenceType.Justified, month: "2026-12-09-other-owner"),
            // Excluded: id-first owner is the S1 student although the stored code is not on the S1 roster.
            Absence("ST-OTHER", studentA.Id, Monday.AddDays(3), AbsenceType.Unjustified),
            // Excluded: archived roster member.
            Absence("ST-ARCH", studentArchived.Id, Monday.AddDays(1), AbsenceType.Unjustified),
            // Excluded: no owner and no roster member for the stored code.
            Absence("ST-GHOST", null, Monday.AddDays(1), AbsenceType.Justified),
            // Excluded: soft-deleted student and soft-deleted absence row.
            Absence("ST-SDEL", studentDeleted.Id, Monday.AddDays(1), AbsenceType.Justified),
            Absence("ST-A", studentA.Id, Monday.AddDays(4), AbsenceType.Justified, deletedAt: DateTime.UtcNow),
            // Excluded: other data school year / other education cycle.
            Absence("ST-A", studentA.Id, Monday.AddDays(1), AbsenceType.Justified, schoolYear: "2024/2025"),
            Absence("ST-FOREIGN", studentForeign.Id, Monday.AddDays(1), AbsenceType.Justified, cycle: ForeignCycle));
        await context.SaveChangesAsync();
    }

    private static Section Section(string code, string cycle) =>
        new()
        {
            SectionCode = code,
            RawName = code,
            NormalizedName = code.ToLowerInvariant(),
            CycleCode = cycle,
            LevelCode = "L1",
            SchoolYear = Year,
        };

    private static Student Student(
        string code, string section, string cycle,
        DateTime? archivedAt = null, DateTime? deletedAt = null) =>
        new()
        {
            Code = code,
            FullName = "Student " + code,
            FamilyName = code + " Family",
            Section = section,
            Level = "1",
            SchoolName = "Weekly School",
            SchoolYear = Year,
            CycleCode = cycle,
            ArchivedAt = archivedAt,
            DeletedAt = deletedAt,
        };

    private static Absence Absence(
        string code, long? studentId, DateOnly? date, AbsenceType type,
        string schoolYear = Year, string cycle = Cycle, DateTime? deletedAt = null,
        string? month = null) =>
        new()
        {
            StudentId = studentId,
            StudentCode = code,
            AbsenceDate = date,
            // Per-day month strings keep (code, month, year, type) unique for
            // the synthetic rows while preserving date order within a code.
            Month = month ?? (date is { } d
                ? $"{d.Year:D4}-{d.Month:D2}-{d.Day:D2}-{code}"
                : $"undated-{code}-{type}-{studentId}"),
            AbsenceType = type,
            Hours = 1,
            Days = 1,
            SchoolYear = schoolYear,
            CycleCode = cycle,
            DeletedAt = deletedAt,
        };

    private static DbContextOptions<Pencil2DbContext> Options(string dbPath) =>
        new DbContextOptionsBuilder<Pencil2DbContext>()
            .UseSqlite(SqliteConnectionFactory.BuildConnectionString(dbPath))
            .Options;

    private static void DeleteDatabase(string dbPath)
    {
        TestDb.ClearPool(dbPath);
        foreach (string suffix in new[] { string.Empty, "-wal", "-shm", "-journal" })
        {
            string path = dbPath + suffix;
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    private sealed class TestFactory(DbContextOptions<Pencil2DbContext> options)
        : IDbContextFactory<Pencil2DbContext>
    {
        public Pencil2DbContext CreateDbContext() => new(options);
    }

    /// <summary>
    /// Minimal double proving the interface default keeps pre-existing doubles
    /// working: only the section query is implemented, everything else is the
    /// unreachable stub surface of the port.
    /// </summary>
    private sealed class SectionOnlyAbsenceRepository(IReadOnlyList<AbsenceDto> rows)
        : IAbsenceRepository
    {
        public Task<IReadOnlyList<AbsenceDto>> GetBySectionAsync(
            string section, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(rows);

        public Task<IReadOnlyList<AbsenceDto>> ListByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<AbsenceDto>> GetByStudentIdAsync(
            long studentId, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<AbsenceDto>> GetByStudentCodeAsync(
            string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<int> UpsertAsync(Absence row, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<int> DeleteByIdAsync(long id, string cycleCode, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<int> DeleteByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<AbsenceStatsDto> GetStatsAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<StudentAbsenceSummaryDto>> GetSummaryByStudentAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<(string StudentCode, string Month, string AbsenceType)>> DistinctKeysByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }
}
