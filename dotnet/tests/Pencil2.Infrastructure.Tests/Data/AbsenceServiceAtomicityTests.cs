using System.IO;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Data;

/// <summary>
/// Task 11: absence bulk/replace writes run in one unit, so a mid-batch failure
/// leaves the stored year untouched on a real SQLCipher database.
/// </summary>
public sealed class AbsenceServiceAtomicityTests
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
    public async Task SaveBulkFailureLeavesNoPartialRows()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        var students = new EfStudentRepository(db.Factory, ambient: db.Scope);
        var repo = new EfAbsenceRepository(db.Factory, db.Scope);
        await students.InsertAsync(NewStudent("ST-1"));
        AbsenceService service = CreateService(db, repo);

        Absence valid = NewAbsence("ST-1", hours: 2);
        Absence invalid = NewAbsence("", hours: 3);

        await Assert.ThrowsAsync<AbsenceValidationException>(
            () => service.SaveBulkAsync([valid, invalid]));

        Assert.Empty(await repo.ListByYearAsync(Year, CycleCode));
    }

    [Fact]
    public async Task SaveBulkWritesTheWholeBatchInOneUnit()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        var students = new EfStudentRepository(db.Factory, ambient: db.Scope);
        var repo = new EfAbsenceRepository(db.Factory, db.Scope);
        await students.InsertAsync(NewStudent("ST-1"));
        await students.InsertAsync(NewStudent("ST-2"));
        AbsenceService service = CreateService(db, repo);

        BulkAbsenceResultDto result = await service.SaveBulkAsync(
            [NewAbsence("ST-1", hours: 2), NewAbsence("ST-2", hours: 3)]);

        Assert.True(result.Success);
        Assert.Equal(2, result.Count);
        IReadOnlyList<AbsenceDto> rows = await repo.ListByYearAsync(Year, CycleCode);
        Assert.Equal(2, rows.Count);
    }

    [Fact]
    public async Task ReplaceByYearRollsBackTheDeleteWhenAnUpsertFails()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        var students = new EfStudentRepository(db.Factory, ambient: db.Scope);
        var repo = new EfAbsenceRepository(db.Factory, db.Scope);
        await students.InsertAsync(NewStudent("ST-1"));
        await students.InsertAsync(NewStudent("ST-2"));
        Assert.Equal(1, await repo.UpsertAsync(NewAbsence("ST-1", hours: 1)));
        Assert.Equal(1, await repo.UpsertAsync(NewAbsence("ST-2", hours: 1)));

        var failing = new FailOnSecondUpsertRepository(repo);
        AbsenceService service = CreateService(db, failing);

        Absence first = NewAbsence("ST-1", hours: 9);
        Absence second = NewAbsence("ST-2", hours: 9);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.ReplaceByYearAsync(Year, [first, second], confirm: true));

        IReadOnlyList<AbsenceDto> rows = await repo.ListByYearAsync(Year, CycleCode);
        Assert.Equal(2, rows.Count);
        Assert.All(rows, r => Assert.Equal(1.0, r.Hours));
    }

    [Fact]
    public async Task ReplaceByYearLeavesInputRowsUntouchedWhenItRollsBack()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        var students = new EfStudentRepository(db.Factory, ambient: db.Scope);
        var repo = new EfAbsenceRepository(db.Factory, db.Scope);
        await students.InsertAsync(NewStudent("ST-1"));
        await students.InsertAsync(NewStudent("ST-2"));
        Assert.Equal(1, await repo.UpsertAsync(NewAbsence("ST-1", hours: 1)));

        var failing = new FailOnSecondUpsertRepository(repo);
        AbsenceService service = CreateService(db, failing);

        Absence first = NewAbsence("ST-1", hours: 9);
        Absence second = NewAbsence("ST-2", hours: 9);
        first.CycleCode = null;
        second.CycleCode = null;
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.ReplaceByYearAsync(Year, [first, second], confirm: true));

        Assert.Null(first.StudentId);
        Assert.Null(second.StudentId);
        Assert.Null(first.CycleCode);
        Assert.Null(second.CycleCode);
    }

    [Fact]
    public async Task ReplaceByYearFailsAtomicallyWhenAStudentWasSoftDeleted()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        var students = new EfStudentRepository(db.Factory, ambient: db.Scope);
        var repo = new EfAbsenceRepository(db.Factory, db.Scope);
        await students.InsertAsync(NewStudent("ST-1"));
        await students.InsertAsync(NewStudent("ST-2"));
        Assert.Equal(1, await repo.UpsertAsync(NewAbsence("ST-1", hours: 1)));

        long deletedId;
        await using (Pencil2DbContext context = db.Factory.CreateDbContext())
        {
            deletedId = context.Students.Single(s => s.Code == "ST-2").Id;
        }

        Assert.Equal(1, await students.SoftDeleteByIdAsync(deletedId, CycleCode));

        AbsenceService service = CreateService(db, repo);
        await Assert.ThrowsAsync<AbsenceValidationException>(
            () => service.ReplaceByYearAsync(
                Year, [NewAbsence("ST-2", hours: 9)], confirm: true));

        IReadOnlyList<AbsenceDto> rows = await repo.ListByYearAsync(Year, CycleCode);
        AbsenceDto row = Assert.Single(rows);
        Assert.Equal("ST-1", row.StudentCode);
        Assert.Equal(1.0, row.Hours);
    }

    [Fact]
    public async Task ReplaceByYearCommitsDeleteAndUpsertsTogether()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        var students = new EfStudentRepository(db.Factory, ambient: db.Scope);
        var repo = new EfAbsenceRepository(db.Factory, db.Scope);
        await students.InsertAsync(NewStudent("ST-1"));
        Assert.Equal(1, await repo.UpsertAsync(NewAbsence("ST-1", hours: 1)));
        AbsenceService service = CreateService(db, repo);

        BulkAbsenceResultDto result = await service.ReplaceByYearAsync(
            Year, [NewAbsence("ST-1", hours: 7)], confirm: true);

        Assert.True(result.Success);
        Assert.Equal(1, result.Deleted);
        Assert.Equal(1, result.Count);
        AbsenceDto row = Assert.Single(await repo.ListByYearAsync(Year, CycleCode));
        Assert.Equal(7.0, row.Hours);
    }

    [Fact]
    public async Task SingleSaveRejectsStudentOutsideTheActiveCycleWithoutPersistingAnAbsence()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        var students = new EfStudentRepository(db.Factory, ambient: db.Scope);
        var repo = new EfAbsenceRepository(db.Factory, db.Scope);
        await students.InsertAsync(NewStudent("ST-Q", cycle: "Q"));
        var service = CreateService(db, repo);

        var error = await Assert.ThrowsAsync<AbsenceValidationException>(
            () => service.SaveOneAsync(NewAbsence("ST-Q", hours: 4)));

        Assert.Equal("CYCLE_SCOPE_MISMATCH", error.Code);
        Assert.Empty(await repo.ListByYearAsync(Year, CycleCode));
        Assert.Empty(await repo.ListByYearAsync(Year, "Q"));
    }

    [Fact]
    public async Task WritesUseTheActorCycleEvenWhenThePayloadNamesAnother()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        var students = new EfStudentRepository(db.Factory, ambient: db.Scope);
        var repo = new EfAbsenceRepository(db.Factory, db.Scope);
        await students.InsertAsync(NewStudent("ST-1"));
        await students.InsertAsync(NewStudent("ST-Q", cycle: "Q"));
        AbsenceService service = new(
            repo,
            new EfAbsenceStudentResolver(db.Factory, db.Scope),
            db.Unit,
            new StubActorProvider(new ActorContext(
                1, "Q", new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Roles.Directeur })),
            TestClock.Instance);

        Absence row = NewAbsence("ST-Q", hours: 4);
        row.CycleCode = CycleCode;
        await service.SaveOneAsync(row);

        Assert.Empty(await repo.ListByYearAsync(Year, CycleCode));
        AbsenceDto saved = Assert.Single(await repo.ListByYearAsync(Year, "Q"));
        Assert.Equal("Q", saved.CycleCode);
    }

    [Fact]
    public async Task DailySaveAndMonthlyImportConcurrentOverlapSerializesCleanly()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        EfStudentRepository students = new(db.Factory, ambient: db.Scope);
        EfAbsenceRepository repo = new(db.Factory, db.Scope);
        await students.InsertAsync(NewStudent("ST-1"));

        DateOnly absenceDate = new(2025, 10, 7);
        AbsenceDay dayRow = new()
        {
            StudentCode = "ST-1",
            AbsenceDate = absenceDate,
            SchoolYear = Year,
            CycleCode = CycleCode,
            AbsenceType = AbsenceType.Unjustified,
            Hours = 2,
            IsFullDay = false,
            Slots = "1",
        };

        MonthlyAbsenceWrite monthlyWrite = new(
            "ST-1",
            "10",
            AbsenceType.Unjustified,
            Days: 1,
            Hours: 6,
            IsCleared: false);

        Task<int> dailyTask = Task.Run(async () =>
        {
            EfUnitOfWork localUnit = new(db.Scope);
            EfAbsenceRepository localRepo = new(db.Factory, db.Scope);
            AbsenceService localService = new(
                localRepo,
                new EfAbsenceStudentResolver(db.Factory, db.Scope),
                localUnit,
                new StubActorProvider(new ActorContext(
                    1, CycleCode, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Roles.Directeur })),
                TestClock.Instance);
            return await localService.RecordDailySaveAsync(Year, "S1", absenceDate, [dayRow], []);
        });

        Task<MonthlyAbsenceImportResult> monthlyTask = Task.Run(async () =>
        {
            EfUnitOfWork localUnit = new(db.Scope);
            EfAbsenceRepository localRepo = new(db.Factory, db.Scope);
            AbsenceService localService = new(
                localRepo,
                new EfAbsenceStudentResolver(db.Factory, db.Scope),
                localUnit,
                new StubActorProvider(new ActorContext(
                    1, CycleCode, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Roles.Directeur })),
                TestClock.Instance);
            return await localService.ImportMonthlyAsync(Year, [monthlyWrite]);
        });

        await Task.WhenAll(dailyTask, monthlyTask);

        IReadOnlyList<AbsenceDay> savedDays = await repo.GetDaysByStudentCodesAsync(["ST-1"], Year, CycleCode);
        Assert.Single(savedDays);
        Assert.Equal(2.0, savedDays[0].Hours);

        IReadOnlyList<AbsenceDto> savedTotals = await repo.GetByStudentCodesAsync(["ST-1"], Year, CycleCode);
        AbsenceDto monthlyTotal = Assert.Single(savedTotals);
        Assert.True(monthlyTotal.Hours is 6.0 or 8.0, $"Expected 6.0 or 8.0 but got {monthlyTotal.Hours}");
    }

    private static AbsenceService CreateService(
        TestDatabase db, IAbsenceRepository repo) =>
        new(
            repo,
            new EfAbsenceStudentResolver(db.Factory, db.Scope),
            db.Unit,
            new StubActorProvider(new ActorContext(
                1, CycleCode, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Roles.Directeur })),
            TestClock.Instance);

    private static Absence NewAbsence(string code, double hours) => new()
    {
        StudentCode = code,
        AbsenceDate = new DateOnly(2025, 10, 7),
        Month = "2025-10",
        AbsenceType = AbsenceType.Unjustified,
        Hours = hours,
        SchoolYear = Year,
        CycleCode = CycleCode,
    };

    private static Student NewStudent(string code, string cycle = CycleCode) => new()
    {
        Code = code,
        FullName = "Absence Student " + code,
        SchoolYear = Year,
        CycleCode = cycle,
        Section = "S1",
        Level = "1",
        SchoolName = "Atomic School",
    };

    private sealed class StubActorProvider(ActorContext actor) : IActorProvider
    {
        public ActorContext Current { get; } = actor;
    }

    /// <summary>Forwards to the real repository but fails on the second upsert.</summary>
    private sealed class FailOnSecondUpsertRepository(IAbsenceRepository inner) : IAbsenceRepository
    {
        private int _upserts;

        public Task<int> UpsertAsync(Absence row, CancellationToken ct = default)
        {
            _upserts++;
            return _upserts == 2
                ? throw new InvalidOperationException("forced mid-replace failure")
                : inner.UpsertAsync(row, ct);
        }

        public Task<IReadOnlyList<AbsenceDto>> ListByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            inner.ListByYearAsync(schoolYear, cycleCode, ct);
        public Task<IReadOnlyList<AbsenceDto>> GetByStudentIdAsync(
            long studentId, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            inner.GetByStudentIdAsync(studentId, schoolYear, cycleCode, ct);
        public Task<IReadOnlyList<AbsenceDto>> GetByStudentCodeAsync(
            string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            inner.GetByStudentCodeAsync(studentCode, schoolYear, cycleCode, ct);
        public Task<IReadOnlyList<AbsenceDto>> GetByStudentCodesAsync(
            IReadOnlyList<string> studentCodes, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            inner.GetByStudentCodesAsync(studentCodes, schoolYear, cycleCode, ct);
        public Task<IReadOnlyList<AbsenceDto>> GetBySectionAsync(
            string section, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            inner.GetBySectionAsync(section, schoolYear, cycleCode, ct);
        public Task<int> DeleteByIdAsync(long id, string cycleCode, CancellationToken ct = default) =>
            inner.DeleteByIdAsync(id, cycleCode, ct);
        public Task<int> DeleteByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            inner.DeleteByYearAsync(schoolYear, cycleCode, ct);
        public Task<AbsenceStatsDto> GetStatsAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            inner.GetStatsAsync(schoolYear, cycleCode, ct);
        public Task<IReadOnlyList<StudentAbsenceSummaryDto>> GetSummaryByStudentAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            inner.GetSummaryByStudentAsync(schoolYear, cycleCode, ct);
        public Task<IReadOnlyList<(string StudentCode, string Month, string AbsenceType)>>
            DistinctKeysByYearAsync(
                string schoolYear, string cycleCode, CancellationToken ct = default) =>
            inner.DistinctKeysByYearAsync(schoolYear, cycleCode, ct);

        public Task<MonthlyAbsenceImportResult> ApplyMonthlyBatchAsync(
            string schoolYear, string cycleCode, IReadOnlyList<MonthlyAbsenceWrite> writes, CancellationToken ct = default) =>
            inner.ApplyMonthlyBatchAsync(schoolYear, cycleCode, writes, ct);

        public Task<int> CountAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            inner.CountAsync(schoolYear, cycleCode, ct);

        public Task<IReadOnlyList<AbsenceDay>> ListDaysAsync(
            string schoolYear, string cycleCode, string? section, DateOnly? targetDate, CancellationToken ct = default) =>
            inner.ListDaysAsync(schoolYear, cycleCode, section, targetDate, ct);

        public Task<IReadOnlyList<AbsenceDay>> GetDaysByStudentCodeAsync(
            string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            inner.GetDaysByStudentCodeAsync(studentCode, schoolYear, cycleCode, ct);
        public Task<IReadOnlyList<AbsenceDay>> GetDaysByStudentCodesAsync(
            IReadOnlyList<string> studentCodes, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            inner.GetDaysByStudentCodesAsync(studentCodes, schoolYear, cycleCode, ct);

        public Task<int> SaveDailyAbsencesAsync(
            string schoolYear, string cycleCode, string section, DateOnly absenceDate,
            IReadOnlyList<AbsenceDay> dayRows, IReadOnlyList<string> deleteStudentCodes, CancellationToken ct = default) =>
            inner.SaveDailyAbsencesAsync(schoolYear, cycleCode, section, absenceDate, dayRows, deleteStudentCodes, ct);

        public Task<IReadOnlyList<ClassSessionStatus>> GetSessionStatusesAsync(
            string schoolYear, string cycleCode, string section, DateOnly sessionDate, CancellationToken ct = default) =>
            inner.GetSessionStatusesAsync(schoolYear, cycleCode, section, sessionDate, ct);

        public Task SaveSessionStatusesAsync(
            string schoolYear, string cycleCode, string section, DateOnly sessionDate,
            IReadOnlyList<ClassSessionStatus> statuses, CancellationToken ct = default) =>
            inner.SaveSessionStatusesAsync(schoolYear, cycleCode, section, sessionDate, statuses, ct);
    }

    private sealed class TestDatabase : IAsyncDisposable
    {
        private TestDatabase(
            Pencil2DbContextFactory factory, AmbientDbScope scope, EfUnitOfWork unit, string dbPath)
        {
            Factory = factory;
            Scope = scope;
            Unit = unit;
            DbPath = dbPath;
        }

        public Pencil2DbContextFactory Factory { get; }

        public AmbientDbScope Scope { get; }

        public EfUnitOfWork Unit { get; }

        public string DbPath { get; }

        public static async Task<TestDatabase> CreateAsync()
        {
            byte[] key = RandomNumberGenerator.GetBytes(32);
            string dbPath = Path.Combine(
                Path.GetTempPath(), "pencil2-absence-" + Guid.NewGuid().ToString("N") + ".db");
            var factory = new Pencil2DbContextFactory(dbPath, () => (byte[])key.Clone(), true);
            await using (Pencil2DbContext context = factory.CreateDbContext())
            {
                await context.Database.MigrateAsync();
                context.Cycles.AddRange(
                    new Cycle { Code = CycleCode, LabelAr = CycleCode },
                    new Cycle { Code = "Q", LabelAr = "Q" });
                context.EducationLevels.AddRange(
                    new EducationLevel { LevelCode = "L1", CycleCode = CycleCode, LabelAr = "L1" },
                    new EducationLevel { LevelCode = "L1", CycleCode = "Q", LabelAr = "L1" });
                context.Sections.AddRange(
                    new Section
                    {
                        SectionCode = "S1",
                        RawName = "S1",
                        NormalizedName = "s1",
                        CycleCode = CycleCode,
                        LevelCode = "L1",
                        SchoolYear = Year,
                    },
                    new Section
                    {
                        SectionCode = "S1",
                        RawName = "S1",
                        NormalizedName = "s1",
                        CycleCode = "Q",
                        LevelCode = "L1",
                        SchoolYear = Year,
                    });
                await context.SaveChangesAsync();
            }

            var scope = new AmbientDbScope(factory);
            return new TestDatabase(factory, scope, new EfUnitOfWork(scope), dbPath);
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
