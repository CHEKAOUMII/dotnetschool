using System.IO;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.Students;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Importer.LookupResolve;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Data;

/// <summary>
/// Task 13: movement side-effects and the year clear are orchestrated by
/// <see cref="StudentCommandService"/> inside one unit on a real SQLCipher database.
/// </summary>
public sealed class StudentCommandAtomicityTests
{
    private const string Year = "2025/2026";
    private const string CycleCode = "C";

    private sealed class TestClock : TimeProvider
    {
        public static readonly TestClock Instance = new();
        public override DateTimeOffset GetUtcNow() => new(2025, 10, 15, 12, 0, 0, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    [Fact]
    public async Task DepartureCommitsTheMovementAndTheStatusTogether()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        var repo = new EfStudentRepository(db.Factory, ambient: db.Scope);
        await repo.InsertAsync(NewStudent("ST-1"));
        StudentCommandService service = CreateService(db, repo);

        await service.AddMovementAsync(Departure("ST-1"));

        StudentMovementRow movement = Assert.Single(await repo.ListMovementsAsync(Year, CycleCode));
        Assert.Equal("departure", movement.MovementType);
        Assert.Equal(StudentStatus.Inactive, (await repo.GetByCodeAsync("ST-1", Year, CycleCode))!.Status);
    }

    [Fact]
    public async Task OlderDepartureAfterNewerArrivalStaysInHistoryAndKeepsTheStudentActive()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        var repo = new EfStudentRepository(db.Factory, ambient: db.Scope);
        await repo.InsertAsync(NewStudent("ST-1"));
        StudentCommandService service = CreateService(db, repo);

        await service.AddMovementAsync(new AddMovementRequest("ST-1", "arrival", null, null, "2025-11-10", null, Year));
        await service.AddMovementAsync(Departure("ST-1")); // 2025-10-05, entered out of order

        Assert.Equal(2, (await repo.ListMovementsAsync(Year, CycleCode)).Count);
        Assert.Equal(StudentStatus.Active, (await repo.GetByCodeAsync("ST-1", Year, CycleCode))!.Status);
    }

    [Fact]
    public async Task OlderInternalMoveAfterNewerInternalMoveKeepsTheLaterSection()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        var repo = new EfStudentRepository(db.Factory, ambient: db.Scope);
        await repo.InsertAsync(NewStudent("ST-1"));
        StudentCommandService service = CreateService(db, repo);

        await service.AddMovementAsync(new AddMovementRequest("ST-1", "internal", "S1", "S2", "2025-11-10", null, Year));
        await service.AddMovementAsync(new AddMovementRequest("ST-1", "internal", "S2", "S1", "2025-10-05", null, Year));

        Assert.Equal(2, (await repo.ListMovementsAsync(Year, CycleCode)).Count);
        Assert.Equal("S2", (await repo.GetByCodeAsync("ST-1", Year, CycleCode))!.Section);
    }

    [Fact]
    public async Task SameDayDepartureRecordedAfterArrivalDeactivatesTheStudent()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        var repo = new EfStudentRepository(db.Factory, ambient: db.Scope);
        await repo.InsertAsync(NewStudent("ST-1"));
        StudentCommandService service = CreateService(db, repo);

        await service.AddMovementAsync(new AddMovementRequest("ST-1", "arrival", null, null, "2025-10-10", null, Year));
        await service.AddMovementAsync(new AddMovementRequest("ST-1", "departure", null, null, "2025-10-10", null, Year));

        Assert.Equal(2, (await repo.ListMovementsAsync(Year, CycleCode)).Count);
        Assert.Equal(StudentStatus.Inactive, (await repo.GetByCodeAsync("ST-1", Year, CycleCode))!.Status);
    }

    [Fact]
    public async Task FailedStatusSideEffectLeavesNeitherMovementNorStatusChange()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        var repo = new EfStudentRepository(db.Factory, ambient: db.Scope);
        await repo.InsertAsync(NewStudent("ST-1"));
        var failing = new FailingStudentRepository(repo, failStatus: true, failYearDelete: false);
        StudentCommandService service = CreateService(db, failing);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.AddMovementAsync(Departure("ST-1")));

        Assert.Empty(await repo.ListMovementsAsync(Year, CycleCode));
        Assert.Equal(StudentStatus.Active, (await repo.GetByCodeAsync("ST-1", Year, CycleCode))!.Status);
    }

    [Fact]
    public async Task FailedFollowUpCascadeRollsBackTheYearClear()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        var repo = new EfStudentRepository(db.Factory, ambient: db.Scope);
        await repo.InsertAsync(NewStudent("ST-1"));
        var failing = new FailingStudentRepository(repo, failStatus: false, failYearDelete: true);
        StudentCommandService service = CreateService(db, failing);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.DeleteByYearAsync(Year));

        Assert.Single(await repo.ListByYearAsync(Year, CycleCode));
    }

    [Fact]
    public async Task YearClearWithPendingWorklistCompletesWithoutDatabaseLock()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        var store = new EfUnresolvedReferenceStore(db.Counting, db.Scope);
        var repo = new EfStudentRepository(db.Counting, store, db.Scope);
        await repo.InsertAsync(NewStudent("ST-1"));
        Student student = (await repo.GetByCodeAsync("ST-1", Year, CycleCode))!;
        await store.UpsertAsync(new UnresolvedReferenceRow(
            "students", student.Id, "level", "unresolved", "L1", 1, UnresolvedStatus.Pending, null, null));
        StudentCommandService service = CreateService(db, repo);

        // Deterministic replacement for the old "completed in under 2 s" proxy: the
        // year clear must run on the unit's single context. A second context opened
        // while the worklist transaction is live is what used to block on the SQLite
        // write lock, and it shows up as an extra CreateDbContext call.
        db.Counting.Reset();
        int deleted = await service.DeleteByYearAsync(Year);
        int contexts = db.Counting.Created;

        Assert.Equal(1, deleted);
        Assert.Equal(1, contexts);
        Assert.Equal(0, await store.CountAsync(UnresolvedStatus.Pending));
        Assert.Equal(1, await store.CountAsync(UnresolvedStatus.Withdrawn));
    }

    [Fact]
    public async Task ClearedYearReimportsWithoutCycleMismatchAndCreatesLiveRows()
    {
        const string rosterCycle = CycleCodes.Collegial;
        await using TestDatabase db = await TestDatabase.CreateAsync(rosterCycle);
        var store = new EfUnresolvedReferenceStore(db.Factory, db.Scope);
        var repo = new EfStudentRepository(db.Factory, store, db.Scope);
        Student original = NewStudent("ST-REIMPORT");
        original.CycleCode = rosterCycle;
        long originalId = await repo.InsertAsync(original);
        StudentCommandService service = CreateService(db, repo, rosterCycle);
        Assert.Equal(1, await service.DeleteByYearAsync(Year));

        var validator = new StudentsValidator(repo);
        var rows = new List<ImportRow>
        {
            new(1, new Dictionary<string, string?>
            {
                ["code"] = "ST-REIMPORT",
                ["full_name"] = "Reimported Student",
                ["level"] = "الأولى إعدادي",
            }),
        };
        ImportReviewReport report = await validator.ValidateAsync(
            rows,
            "roster.csv",
            new ImportContext(SchoolYear: Year, InstitutionCode: "INST", CycleCode: rosterCycle, ActorUserId: 1));
        Assert.DoesNotContain(report.Rejects, reject => reject.Code == "CYCLE_MISMATCH");
        Assert.Equal(1, report.ValidRows);

        BulkUpsertResult imported = await service.BulkUpsertAsync(
        [
            new CreateStudentRequest(
                "ST-REIMPORT", "Reimported Student", null, null, null, null, "S1", "1", "Atomic School",
                Year, null, null),
        ]);

        Assert.Equal(1, imported.Applied);
        Student live = Assert.Single(await repo.ListByYearAsync(Year, rosterCycle));
        Assert.NotEqual(originalId, live.Id);
        Assert.Equal("ST-REIMPORT", live.Code);
        await using Pencil2DbContext check = db.Factory.CreateDbContext();
        Assert.Equal(2, await check.Students.IgnoreQueryFilters()
            .CountAsync(row => row.Code == "ST-REIMPORT" && row.SchoolYear == Year));
    }

    [Fact]
    public async Task YearClearCommitsWhenEveryCascadeSucceeds()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        var repo = new EfStudentRepository(db.Factory, ambient: db.Scope);
        await repo.InsertAsync(NewStudent("ST-1"));
        StudentCommandService service = CreateService(db, repo);

        int deleted = await service.DeleteByYearAsync(Year);

        Assert.Equal(1, deleted);
        Assert.Empty(await repo.ListByYearAsync(Year, CycleCode));
    }

    private static StudentCommandService CreateService(
        TestDatabase db, IStudentRepository repo, string cycleCode = CycleCode) =>
        new(
            repo,
            new StubActorProvider(new ActorContext(
                1, cycleCode, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Roles.Directeur })),
            db.Unit,
            clock: TestClock.Instance);

    private static AddMovementRequest Departure(string code) =>
        new(code, "departure", null, null, "2025-10-05", null, Year);

    private static Student NewStudent(string code) => new()
    {
        Code = code,
        FullName = "Movement Student " + code,
        SchoolYear = Year,
        CycleCode = CycleCode,
        Section = "S1",
        Level = "1",
        SchoolName = "Atomic School",
        Status = StudentStatus.Active,
    };

    private sealed class StubActorProvider(ActorContext actor) : IActorProvider
    {
        public ActorContext Current { get; } = actor;
    }

    /// <summary>Forwards to the real repository but fails after the configured primitive.</summary>
    private sealed class FailingStudentRepository(
        IStudentRepository inner, bool failStatus, bool failYearDelete) : IStudentRepository
    {
        public Task<bool> ExistsInAnyCycleAsync(
            string studentCode, string schoolYear, CancellationToken ct = default) =>
            inner.ExistsInAnyCycleAsync(studentCode, schoolYear, ct);

        public Task InsertMovementAsync(StudentMovement movement, CancellationToken ct = default) =>
            inner.InsertMovementAsync(movement, ct);

        public Task<int> UpdateSectionAsync(
            long id, string cycleCode, string section, CancellationToken ct = default) =>
            inner.UpdateSectionAsync(id, cycleCode, section, ct);

        public Task<int> UpdateStatusAsync(
            long id, string cycleCode, StudentStatus status, CancellationToken ct = default) =>
            failStatus
                ? throw new InvalidOperationException("forced status side-effect failure")
                : inner.UpdateStatusAsync(id, cycleCode, status, ct);

        public async Task<int> SoftDeleteByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            int deleted = await inner.SoftDeleteByYearAsync(schoolYear, cycleCode, ct);
            return failYearDelete
                ? throw new InvalidOperationException("forced cascade failure")
                : deleted;
        }

        public Task<(IReadOnlyList<Student> Rows, int Total)> ListPagedAsync(
            string schoolYear, string cycleCode, int pageSize, int offset, CancellationToken ct = default) =>
            inner.ListPagedAsync(schoolYear, cycleCode, pageSize, offset, ct);
        public Task<IReadOnlyList<Student>> ListByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            inner.ListByYearAsync(schoolYear, cycleCode, ct);
        public Task<IReadOnlyList<Student>> GetActiveCodesAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            inner.GetActiveCodesAsync(schoolYear, cycleCode, ct);
        public Task<Student?> GetByCodeAsync(
            string code, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            inner.GetByCodeAsync(code, schoolYear, cycleCode, ct);
        public Task<Student?> GetByIdAsync(long id, string cycleCode, CancellationToken ct = default) =>
            inner.GetByIdAsync(id, cycleCode, ct);

        public Task<IReadOnlyList<StudentRecordYear>> ListRecordYearsByIdsAsync(
            IReadOnlyCollection<long> studentIds, string cycleCode, CancellationToken ct = default) =>
            inner.ListRecordYearsByIdsAsync(studentIds, cycleCode, ct);
        public Task<IReadOnlyList<Student>> SearchAsync(
            string schoolYear, string cycleCode, string name, string className, string code,
            CancellationToken ct = default) =>
            inner.SearchAsync(schoolYear, cycleCode, name, className, code, ct);
        public Task<long> InsertAsync(Student student, CancellationToken ct = default) =>
            inner.InsertAsync(student, ct);
        public Task<BulkUpsertResult> UpsertBulkAsync(
            IReadOnlyList<StudentBulkUpsert> items, string cycleCode, CancellationToken ct = default) =>
            inner.UpsertBulkAsync(items, cycleCode, ct);
        public Task<int> UpdateFieldsAsync(
            long id, string cycleCode, IReadOnlyDictionary<string, object?> fields,
            CancellationToken ct = default) =>
            inner.UpdateFieldsAsync(id, cycleCode, fields, ct);
        public Task<int> SoftDeleteByIdAsync(long id, string cycleCode, CancellationToken ct = default) =>
            inner.SoftDeleteByIdAsync(id, cycleCode, ct);
        public Task<StudentsByStatusResult> GetByStatusAsync(
            string schoolYear, string cycleCode, string status, string section, string searchTerm,
            CancellationToken ct = default) =>
            inner.GetByStatusAsync(schoolYear, cycleCode, status, section, searchTerm, ct);
        public Task<int> UpdateStatusBulkAsync(
            IReadOnlyList<(long StudentId, string Status)> items, string cycleCode,
            CancellationToken ct = default) =>
            inner.UpdateStatusBulkAsync(items, cycleCode, ct);
        public Task<IReadOnlyList<CodeIndexEntry>> ListCodeIndexAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            inner.ListCodeIndexAsync(schoolYear, cycleCode, ct);
        public Task<IReadOnlyDictionary<string, string>> ListCodeCyclesAsync(
            string schoolYear, CancellationToken ct = default) =>
            inner.ListCodeCyclesAsync(schoolYear, ct);
        public Task<IReadOnlyList<StudentMovementRow>> ListMovementsAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            inner.ListMovementsAsync(schoolYear, cycleCode, ct);
        public Task<MovementStats> GetMovementStatsAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            inner.GetMovementStatsAsync(schoolYear, cycleCode, ct);
        public Task<IReadOnlyList<StudentFileRow>> ListFilesByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            inner.ListFilesByYearAsync(schoolYear, cycleCode, ct);
        public Task SetDocumentStatusAsync(
            string studentCode, string schoolYear, string cycleCode, string docKey, bool isPresent,
            CancellationToken ct = default) =>
            inner.SetDocumentStatusAsync(studentCode, schoolYear, cycleCode, docKey, isPresent, ct);
        public Task<FilesBulkResult> UpsertFilesBulkAsync(
            IReadOnlyList<FileUpsertItem> items, string cycleCode, CancellationToken ct = default) =>
            inner.UpsertFilesBulkAsync(items, cycleCode, ct);
        public Task<int> CountTotalAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            inner.CountTotalAsync(schoolYear, cycleCode, ct);
        public Task<IReadOnlyList<(string? Gender, int Count)>> CountByGenderAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            inner.CountByGenderAsync(schoolYear, cycleCode, ct);
        public Task<IReadOnlyList<(string? Section, int Count)>> CountBySectionAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            inner.CountBySectionAsync(schoolYear, cycleCode, ct);
        public Task<IReadOnlyList<(string Section, string? Level)>> ListSectionLevelsAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            inner.ListSectionLevelsAsync(schoolYear, cycleCode, ct);
        public Task<IReadOnlyList<string>> ListSchoolYearsAsync(CancellationToken ct = default) =>
            inner.ListSchoolYearsAsync(ct);
    }

    private sealed class TestDatabase : IAsyncDisposable
    {
        private TestDatabase(
            Pencil2DbContextFactory factory, CountingDbContextFactory counting,
            AmbientDbScope scope, EfUnitOfWork unit, string dbPath)
        {
            Factory = factory;
            Counting = counting;
            Scope = scope;
            Unit = unit;
            DbPath = dbPath;
        }

        public Pencil2DbContextFactory Factory { get; }

        public CountingDbContextFactory Counting { get; }

        public AmbientDbScope Scope { get; }

        public EfUnitOfWork Unit { get; }

        public string DbPath { get; }

        /// <summary>Counts every context creation so a test can prove one connection was used.</summary>
        public sealed class CountingDbContextFactory(IDbContextFactory<Pencil2DbContext> inner)
            : IDbContextFactory<Pencil2DbContext>
        {
            private int _created;

            public int Created => Volatile.Read(ref _created);

            public void Reset() => Interlocked.Exchange(ref _created, 0);

            public Pencil2DbContext CreateDbContext()
            {
                Interlocked.Increment(ref _created);
                return inner.CreateDbContext();
            }

            public Task<Pencil2DbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
            {
                Interlocked.Increment(ref _created);
                return inner.CreateDbContextAsync(cancellationToken);
            }
        }

        public static async Task<TestDatabase> CreateAsync(string cycleCode = CycleCode)
        {
            byte[] key = RandomNumberGenerator.GetBytes(32);
            string dbPath = Path.Combine(
                Path.GetTempPath(), "pencil2-student-command-" + Guid.NewGuid().ToString("N") + ".db");
            var factory = new Pencil2DbContextFactory(dbPath, () => (byte[])key.Clone(), true);
            await using (Pencil2DbContext context = factory.CreateDbContext())
            {
                await context.Database.MigrateAsync();
                if (!await context.Cycles.AnyAsync(cycle => cycle.Code == cycleCode))
                {
                    context.Cycles.Add(new Cycle { Code = cycleCode, LabelAr = cycleCode });
                }
                context.EducationLevels.Add(
                    new EducationLevel { LevelCode = "L1", CycleCode = cycleCode, LabelAr = "L1" });
                context.Sections.Add(new Section
                {
                    SectionCode = "S1",
                    RawName = "S1",
                    NormalizedName = "s1",
                    CycleCode = cycleCode,
                    LevelCode = "L1",
                    SchoolYear = Year,
                });
                await context.SaveChangesAsync();
            }

            var counting = new CountingDbContextFactory(factory);
            var scope = new AmbientDbScope(counting);
            return new TestDatabase(factory, counting, scope, new EfUnitOfWork(scope), dbPath);
        }

        public ValueTask DisposeAsync()
        {
            TestDb.ClearPool(DbPath);
            foreach (string suffix in new[] { string.Empty, "-wal", "-shm", "-journal" })
            {
                string path = DbPath + suffix;
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }

            return ValueTask.CompletedTask;
        }
    }
}
