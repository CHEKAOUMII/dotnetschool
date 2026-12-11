using System.Data.Common;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Students;
using Pencil2.Domain.Common;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Encryption;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Data;

/// <summary>
/// Bulk student-status writes share the unit's ambient context. The year guard is
/// one cycle-scoped lookup, and a refusal or the closed-year backstop rolls the
/// batch back.
/// </summary>
public sealed class StudentStatusBulkUnitTests
{
    private const string Cycle = "C";
    private const string OtherCycle = "Q";
    private const string OpenYear = "2025/2026";
    private const string ClosedYear = "2024/2025";

    [Fact]
    public async Task BulkStatusUsesOneYearLookupAndKeepsTheExistingWriteCount()
    {
        await using BulkDatabase db = await BulkDatabase.CreateAsync(closeHistorical: true);
        long openId = await db.InsertAsync(Student("ST-OPEN", OpenYear, Cycle));
        long skippedId = await db.InsertAsync(Student("ST-SKIP", OpenYear, Cycle));
        long otherId = await db.InsertAsync(Student("ST-OTHER", OpenYear, OtherCycle));
        long deletedId = await db.InsertAsync(Student("ST-GONE", OpenYear, Cycle));
        await db.StampAsync(deletedId, deleted: true, archived: false);
        db.ResetObservations();

        int updated = await db.Service(permissiveGuard: false).UpdateStatusBulkAsync(
        [
            (openId, StudentStatusCodes.Expelled),
            (openId, StudentStatusCodes.Dropout),
            (skippedId, "bogus"),
            (0, StudentStatusCodes.Dropout),
            (long.MaxValue, StudentStatusCodes.Dropout),
            (999_999, StudentStatusCodes.Dropout),
            (otherId, StudentStatusCodes.Expelled),
            (deletedId, StudentStatusCodes.Dropout),
        ]);

        Assert.Equal(2, updated);
        Assert.Equal(1, db.ContextsCreated);
        Assert.Equal(2, db.StudentSelects.Count);
        Assert.False(db.Unit.LastDataTransactionRolledBack);
        Assert.Equal(StudentStatus.Dropout, (await db.LoadAsync(openId)).Status);
        Assert.Equal(StudentStatus.Active, (await db.LoadAsync(skippedId)).Status);
        Assert.Equal(StudentStatus.Active, (await db.LoadAsync(otherId)).Status);
        Assert.Equal(StudentStatus.Active, (await db.LoadAsync(deletedId)).Status);
        Assert.NotNull((await db.LoadAsync(deletedId)).DeletedAt);
    }

    [Fact]
    public async Task ClosedDataSchoolYearRollsBackTheWholeBatch()
    {
        await using BulkDatabase db = await BulkDatabase.CreateAsync(closeHistorical: true);
        long openId = await db.InsertAsync(Student("ST-OPEN", OpenYear, Cycle));
        long closedId = await db.InsertAsync(Student("ST-CLOSED", ClosedYear, Cycle));
        db.ResetObservations();

        BusinessRuleException invalidStatus = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            db.Service(permissiveGuard: false).UpdateStatusBulkAsync([(closedId, "bogus")]));
        BusinessRuleException mixed = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            db.Service(permissiveGuard: false).UpdateStatusBulkAsync(
            [
                (openId, StudentStatusCodes.Dropout),
                (closedId, StudentStatusCodes.Expelled),
            ]));

        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, invalidStatus.Code);
        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, mixed.Code);
        Assert.True(db.Unit.LastDataTransactionRolledBack);
        Assert.Equal(StudentStatus.Active, (await db.LoadAsync(openId)).Status);
        Assert.Equal(StudentStatus.Active, (await db.LoadAsync(closedId)).Status);
    }

    [Fact]
    public async Task ArchivedRecordRefusesTheBatchAndRollsItBack()
    {
        await using BulkDatabase db = await BulkDatabase.CreateAsync(closeHistorical: true);
        long openId = await db.InsertAsync(Student("ST-OPEN", OpenYear, Cycle));
        long archivedId = await db.InsertAsync(Student("ST-ARCH", OpenYear, Cycle));
        await db.StampAsync(archivedId, deleted: false, archived: true);
        db.ResetObservations();

        await Assert.ThrowsAsync<RosterArchiveException>(() =>
            db.Service(permissiveGuard: false).UpdateStatusBulkAsync(
            [
                (openId, StudentStatusCodes.Dropout),
                (archivedId, StudentStatusCodes.Expelled),
            ]));

        Assert.True(db.Unit.LastDataTransactionRolledBack);
        Assert.Equal(StudentStatus.Active, (await db.LoadAsync(openId)).Status);
        Student archived = await db.LoadAsync(archivedId);
        Assert.Equal(StudentStatus.Active, archived.Status);
        Assert.NotNull(archived.ArchivedAt);
    }

    [Fact]
    public async Task ClosedYearBackstopRollsBackWhenTheApplicationGuardAllowsTheYear()
    {
        await using BulkDatabase db = await BulkDatabase.CreateAsync(closeHistorical: false, closeCurrent: true);
        long openId = await db.InsertAsync(Student("ST-OPEN", OpenYear, Cycle));
        db.ResetObservations();

        BusinessRuleException ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            db.Service(permissiveGuard: true).UpdateStatusBulkAsync([(openId, StudentStatusCodes.Dropout)]));

        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, ex.Code);
        Assert.True(db.Unit.LastDataTransactionRolledBack);
        Assert.Equal(StudentStatus.Active, (await db.LoadAsync(openId)).Status);
        Assert.Contains(db.StudentSelects, sql => sql.Contains("school_year", StringComparison.OrdinalIgnoreCase));
    }

    private static Student Student(string code, string year, string cycle) => new()
    {
        Code = code,
        FullName = "تلميذ " + code,
        SchoolYear = year,
        CycleCode = cycle,
        Status = StudentStatus.Active,
    };

    private sealed class YearSnapshot(bool closeHistorical, bool closeCurrent) : ISchoolYearCalendarSnapshot
    {
        public bool IsClosed(string schoolYear) =>
            (closeHistorical && string.Equals(schoolYear, ClosedYear, StringComparison.Ordinal))
            || (closeCurrent && string.Equals(schoolYear, OpenYear, StringComparison.Ordinal));
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2025, 10, 15, 12, 0, 0, TimeSpan.Zero);

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class ActorStub(ActorContext actor) : IActorProvider
    {
        public ActorContext Current { get; } = actor;
    }

    private sealed class SqlCounter : DbCommandInterceptor
    {
        public List<string> StudentSelects { get; } = [];

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            string sql = command.CommandText;
            if (sql.Contains("\"students\"", StringComparison.Ordinal)
                && sql.Contains("SELECT", StringComparison.OrdinalIgnoreCase))
            {
                StudentSelects.Add(sql);
            }

            return ValueTask.FromResult(result);
        }
    }

    private sealed class BulkDatabase : IAsyncDisposable
    {
        private readonly string _path;
        private readonly Pencil2DbContextFactory _seed;
        private readonly GuardedFactory _guarded;
        private readonly SqlCounter _sql;
        private readonly FixedClock _clock = new();
        private readonly YearSnapshot _snapshot;

        private BulkDatabase(
            string path,
            Pencil2DbContextFactory seed,
            GuardedFactory guarded,
            SqlCounter sql,
            YearSnapshot snapshot,
            AmbientDbScope scope,
            EfUnitOfWork unit)
        {
            _path = path;
            _seed = seed;
            _guarded = guarded;
            _sql = sql;
            _snapshot = snapshot;
            Scope = scope;
            Unit = unit;
            Repository = new EfStudentRepository(guarded, ambient: scope);
        }

        public AmbientDbScope Scope { get; }

        public EfUnitOfWork Unit { get; }

        public EfStudentRepository Repository { get; }

        public int ContextsCreated => _guarded.Created;

        public List<string> StudentSelects => _sql.StudentSelects;

        public static async Task<BulkDatabase> CreateAsync(bool closeHistorical, bool closeCurrent = false)
        {
            byte[] key = RandomNumberGenerator.GetBytes(32);
            string path = Path.Combine(Path.GetTempPath(), "pencil2-status-bulk-" + Guid.NewGuid().ToString("N") + ".db");
            FixedClock clock = new();
            Func<byte[]?> keyProvider = () => (byte[])key.Clone();
            var seed = new Pencil2DbContextFactory(path, keyProvider, true, clock);
            await using (Pencil2DbContext db = seed.CreateDbContext())
            {
                await db.Database.MigrateAsync();
                db.Cycles.Add(new Cycle { Code = Cycle, LabelAr = Cycle });
                db.Cycles.Add(new Cycle { Code = OtherCycle, LabelAr = OtherCycle });
                await db.SaveChangesAsync();
            }

            SqlCounter sql = new();
            YearSnapshot snapshot = new(closeHistorical, closeCurrent);
            GuardedFactory guarded = new(path, keyProvider, clock, () => snapshot, sql);
            AmbientDbScope scope = new(guarded);
            return new BulkDatabase(path, seed, guarded, sql, snapshot, scope, new EfUnitOfWork(scope));
        }

        public StudentCommandService Service(bool permissiveGuard)
        {
            ActorStub actor = new(new ActorContext(
                1, Cycle, new HashSet<string>(StringComparer.Ordinal) { Roles.Principal }));
            ISchoolYearCalendarSnapshot guardSnapshot = permissiveGuard
                ? PermissiveSchoolYearCalendarSnapshot.Instance
                : _snapshot;
            AcademicWriteGuard guard = new(actor, guardSnapshot, _clock);
            return new StudentCommandService(Repository, actor, Unit, guard, _clock);
        }

        public async Task<long> InsertAsync(Student student)
        {
            EfStudentRepository seed = new(_seed);
            return await seed.InsertAsync(student);
        }

        public async Task StampAsync(long id, bool deleted, bool archived)
        {
            await using Pencil2DbContext db = _seed.CreateDbContext();
            Student row = await db.Students.SingleAsync(student => student.Id == (int)id);
            if (deleted)
            {
                row.DeletedAt = new DateTime(2025, 10, 1, 0, 0, 0, DateTimeKind.Utc);
            }

            if (archived)
            {
                row.ArchivedAt = new DateTime(2025, 10, 1, 0, 0, 0, DateTimeKind.Utc);
            }

            await db.SaveChangesAsync();
        }

        public async Task<Student> LoadAsync(long id)
        {
            await using Pencil2DbContext db = _seed.CreateDbContext();
            return await db.Students.IgnoreQueryFilters().AsNoTracking()
                .SingleAsync(student => student.Id == (int)id);
        }

        public void ResetObservations()
        {
            _sql.StudentSelects.Clear();
            _guarded.ResetCreated();
        }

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
        Func<ISchoolYearCalendarSnapshot?> snapshot,
        SqlCounter sql) : IDbContextFactory<Pencil2DbContext>
    {
        private readonly AuditSaveChangesInterceptor _audit = new(clock, SystemCurrentUser.Instance);
        private int _created;

        public int Created => Volatile.Read(ref _created);

        public void ResetCreated() => Interlocked.Exchange(ref _created, 0);

        public Pencil2DbContext CreateDbContext()
        {
            Interlocked.Increment(ref _created);
            DbContextOptions<Pencil2DbContext> options = new DbContextOptionsBuilder<Pencil2DbContext>()
                .UseSqlite(SqliteConnectionFactory.BuildConnectionString(path))
                .AddInterceptors(new SqlitePragmaInterceptor(keyProvider, true), _audit, sql)
                .Options;
            return new Pencil2DbContext(options, clock, SystemCurrentUser.Instance, snapshot);
        }

        public Task<Pencil2DbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(CreateDbContext());
    }
}
