using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.ImportCenter.Absences;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Identity;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Repositories;
using Pencil2.TestSupport;
using Xunit;

namespace Pencil2.Infrastructure.Tests.PostgreSql;

/// <summary>
/// Finding 1 regression (clean-code remediation plan, phase 1): a monthly absence
/// import with a blank hours cell racing a concurrent daily save (+2h) on the same
/// student/month must preserve both writes — final total 6h with the imported day
/// count — in either writer order. The committer resolves blank cells from stored
/// totals read only after acquiring the ordered per-(student, year, month)
/// transaction locks shared with daily saves. A gated repository decorator pauses
/// each writer right after it takes its locks, making the interleaving
/// deterministic without timing sleeps on the critical path. Also covers
/// reverse-order overlapping imports (no deadlock) and rollback.
/// Runs only against the synthetic PostgreSQL fixture; returns cleanly when no
/// database is configured, exactly like <see cref="GradeRecordConcurrencyDb03PostgresTests"/>.
/// </summary>
public sealed class AbsenceMonthlyImportConcurrencyPostgresTests
{
    private const string Year = "2025/2026";
    private const string Cycle = "C";
    private const string Section = "S1";
    private const string Code1 = "ST-LOCK-1";
    private const string Code2 = "ST-LOCK-2";

    private static readonly DateOnly DailyDate = new(2025, 10, 7);
    private static readonly TimeSpan SyncTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeProvider Clock =
        new FixedTimeProvider(new DateTimeOffset(2025, 12, 1, 12, 0, 0, TimeSpan.Zero));
    private static readonly ActorContext AdminActor = new(
        1, Cycle, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Roles.Directeur });
    private static readonly ImportContext Context = new(Year, "SCHOOL", Cycle, 1);

    [Theory]
    [InlineData(2)]
    [InlineData(10)]
    public async Task ParallelDailySavesPreserveImportedTotalsAndDoNotBlockAnotherStudent(int offices)
    {
        await using PostgresTestEnvironment? env = await PostgresTestEnvironment.TryCreateMigratedAsync(Clock);
        if (env is null)
        {
            return;
        }

        await SeedAsync(env);
        DateOnly[] dates = Enumerable.Range(0, 14).Select(DailyDate.AddDays)
            .Where(date => date.DayOfWeek != DayOfWeek.Sunday).Take(offices).ToArray();
        await using Pencil2DbContext blocker = env.Factory.CreateDbContext();
        await using var transaction = await blocker.Database.BeginTransactionAsync();
        await PostgresAdvisoryLocks.AcquireAbsenceMonthLockAsync(blocker, Code1, Year, "10");
        Task<int>[] saves = dates.Select(date => AddDailyHoursAsync(CreateSession(env), Code1, date)).ToArray();
        await ConcurrentOfficeWrites.ReleaseTogetherAsync(blocker, saves, async () =>
        {
            await AddDailyHoursAsync(CreateSession(env), Code2);
            Assert.Equal(new StoredRow(1, 3), await ReadRowAsync(env, Code2, "10", AbsenceType.Unjustified));
        });

        await using Pencil2DbContext verify = env.Factory.CreateDbContext();
        var days = await verify.AbsenceDays.AsNoTracking()
            .Where(day => day.StudentCode == Code1 && day.SchoolYear == Year && day.CycleCode == Cycle)
            .OrderBy(day => day.AbsenceDate).ToListAsync();
        Assert.Equal(dates, days.Select(day => day.AbsenceDate));
        Assert.All(days, day => Assert.Equal(2, day.Hours));
        Assert.Equal(new StoredRow(1, 4 + 2 * offices), await ReadRowAsync(env, Code1, "10", AbsenceType.Unjustified));
        Assert.Equal(new StoredRow(1, 3), await ReadRowAsync(env, Code1, "9", AbsenceType.Justified));
    }

    [Fact]
    public async Task ImportFirstThenDailySaveKeepsImportedDaysAndBothHours()
    {
        await using PostgresTestEnvironment? env = await PostgresTestEnvironment.TryCreateAsync(Clock);
        if (env is null)
        {
            return;
        }

        await SeedAsync(env);
        Session importSession = CreateSession(env, gated: true);
        importSession.Gate!.GateImportLocks = true;
        Session dailySession = CreateSession(env);

        // Import holds the month locks, paused before reading stored totals.
        Task<ImportCommitResult> importTask = Task.Run(() => importSession.Committer.CommitAsync(
            [UnjustifiedRow(1, Code1, "10", days: "2", hours: null)], Review(1), Context));
        try
        {
            await importSession.Gate.LockEntered.WaitAsync(SyncTimeout);
            Task<int> dailyTask = Task.Run(() => AddDailyHoursAsync(dailySession, Code1));
            await AssertBlockedAsync(dailyTask);
            importSession.Gate.ReleaseGate();
            await importTask.WaitAsync(SyncTimeout);
            await dailyTask.WaitAsync(SyncTimeout);
        }
        finally
        {
            importSession.Gate.ReleaseGate();
        }

        // Import wrote days=2 with blank hours resolved to the locked stored 4;
        // the daily +2h then applied its delta on top: hours 6, days survive.
        StoredRow october = await ReadRowAsync(env, Code1, "10", AbsenceType.Unjustified);
        Assert.Equal(2.0, october.Days);
        Assert.Equal(6.0, october.Hours);
        StoredRow september = await ReadRowAsync(env, Code1, "9", AbsenceType.Justified);
        Assert.Equal(1.0, september.Days);
        Assert.Equal(3.0, september.Hours);
    }

    [Fact]
    public async Task DailySaveFirstThenImportResolvesBlankHoursFromLockedTotals()
    {
        await using PostgresTestEnvironment? env = await PostgresTestEnvironment.TryCreateAsync(Clock);
        if (env is null)
        {
            return;
        }

        await SeedAsync(env);
        Session dailySession = CreateSession(env, gated: true);
        dailySession.Gate!.GateDailyLocks = true;
        Session importSession = CreateSession(env);

        // Daily save holds the month locks, paused before reading baselines.
        Task<int> dailyTask = Task.Run(() => AddDailyHoursAsync(dailySession, Code1));
        try
        {
            await dailySession.Gate.LockEntered.WaitAsync(SyncTimeout);
            Task<ImportCommitResult> importTask = Task.Run(() => importSession.Committer.CommitAsync(
                [UnjustifiedRow(1, Code1, "10", days: "2", hours: null)], Review(1), Context));
            await AssertBlockedAsync(importTask);
            dailySession.Gate.ReleaseGate();
            await dailyTask.WaitAsync(SyncTimeout);
            ImportCommitResult result = await importTask.WaitAsync(SyncTimeout);
            Assert.Equal(1, result.CommittedRows);
        }
        finally
        {
            dailySession.Gate.ReleaseGate();
        }

        // Daily committed hours 4+2=6 first; the import's locked read then resolves
        // its blank hours to 6 (never the stale pre-lock 4) and writes days=2.
        StoredRow october = await ReadRowAsync(env, Code1, "10", AbsenceType.Unjustified);
        Assert.Equal(2.0, october.Days);
        Assert.Equal(6.0, october.Hours);
        StoredRow september = await ReadRowAsync(env, Code1, "9", AbsenceType.Justified);
        Assert.Equal(1.0, september.Days);
        Assert.Equal(3.0, september.Hours);
    }

    [Fact]
    public async Task ReverseOrderOverlappingImportsSerializeWithoutDeadlock()
    {
        await using PostgresTestEnvironment? env = await PostgresTestEnvironment.TryCreateAsync(Clock);
        if (env is null)
        {
            return;
        }

        await SeedAsync(env);
        Session first = CreateSession(env, gated: true);
        first.Gate!.GateImportLocks = true;
        Session second = CreateSession(env);

        Task<ImportCommitResult> firstTask = Task.Run(() => first.Committer.CommitAsync(
            [
                UnjustifiedRow(1, Code2, "10", days: "3", hours: "5"),
                UnjustifiedRow(2, Code1, "10", days: "2", hours: null),
            ],
            Review(2), Context));
        try
        {
            await first.Gate.LockEntered.WaitAsync(SyncTimeout);
            Task<ImportCommitResult> secondTask = Task.Run(() => second.Committer.CommitAsync(
                [
                    UnjustifiedRow(1, Code1, "10", days: "4", hours: "9"),
                    UnjustifiedRow(2, Code2, "10", days: "5", hours: null),
                ],
                Review(2), Context));
            await AssertBlockedAsync(secondTask);
            first.Gate.ReleaseGate();
            await firstTask.WaitAsync(SyncTimeout);
            await secondTask.WaitAsync(SyncTimeout);
        }
        finally
        {
            first.Gate.ReleaseGate();
        }

        // Sorted lock acquisition serializes the reversed batches instead of
        // deadlocking; the second import wins both buckets, resolving its blank
        // Code2 hours from the first import's committed 5.
        StoredRow code1 = await ReadRowAsync(env, Code1, "10", AbsenceType.Unjustified);
        Assert.Equal(4.0, code1.Days);
        Assert.Equal(9.0, code1.Hours);
        StoredRow code2 = await ReadRowAsync(env, Code2, "10", AbsenceType.Unjustified);
        Assert.Equal(5.0, code2.Days);
        Assert.Equal(5.0, code2.Hours);
    }

    [Fact]
    public async Task FailedImportRollsBackAndLeavesStoredTotalsUnchanged()
    {
        await using PostgresTestEnvironment? env = await PostgresTestEnvironment.TryCreateAsync(Clock);
        if (env is null)
        {
            return;
        }

        await SeedAsync(env);
        Session failing = CreateSession(env, gated: true);
        failing.Gate!.FailApply = true;

        await Assert.ThrowsAsync<InvalidOperationException>(() => failing.Committer.CommitAsync(
            [UnjustifiedRow(1, Code1, "10", days: "2", hours: null)], Review(1), Context));

        StoredRow october = await ReadRowAsync(env, Code1, "10", AbsenceType.Unjustified);
        Assert.Equal(1.0, october.Days);
        Assert.Equal(4.0, october.Hours);
        StoredRow september = await ReadRowAsync(env, Code1, "9", AbsenceType.Justified);
        Assert.Equal(1.0, september.Days);
        Assert.Equal(3.0, september.Hours);
    }

    private sealed record StoredRow(double Days, double Hours);

    private sealed record Session(
        AbsenceService Service,
        AbsencesCommitter Committer,
        GatedAbsenceRepository? Gate);

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    private sealed class StubActorProvider(ActorContext actor) : IActorProvider
    {
        public ActorContext Current { get; } = actor;
    }

    private static Session CreateSession(PostgresTestEnvironment env, bool gated = false)
    {
        Pencil2DbContextFactory factory = env.CreateFactory(clock: Clock);
        var scope = new AmbientDbScope(factory);
        var unit = new EfUnitOfWork(scope);
        IAbsenceRepository repo = new EfAbsenceRepository(factory, scope);
        GatedAbsenceRepository? gate = null;
        if (gated)
        {
            gate = new GatedAbsenceRepository(repo);
            repo = gate;
        }

        var actor = new StubActorProvider(AdminActor);
        var service = new AbsenceService(
            repo, new EfAbsenceStudentResolver(factory, scope), unit, actor, Clock);
        return new Session(service, new AbsencesCommitter(service, unit, actor), gate);
    }

    private static Task<int> AddDailyHoursAsync(Session session, string code) =>
        AddDailyHoursAsync(session, code, DailyDate);

    private static Task<int> AddDailyHoursAsync(Session session, string code, DateOnly date) =>
        session.Service.RecordDailySaveAsync(Year, Section, date, [new AbsenceDay
        {
            StudentCode = code,
            AbsenceDate = date,
            SchoolYear = Year,
            CycleCode = Cycle,
            AbsenceType = AbsenceType.Unjustified,
            Hours = 2,
            IsFullDay = false,
            Slots = "1",
        }], []);

    private static ImportRow UnjustifiedRow(int number, string code, string month, string? days, string? hours) =>
        new(number, new Dictionary<string, string?>
        {
            ["code"] = code,
            ["month"] = month,
            ["justified_days"] = null,
            ["justified_hours"] = null,
            ["unjustified_days"] = days,
            ["unjustified_hours"] = hours,
        });

    private static ImportReviewReport Review(int totalRows) => new(
        ImportKind.Absences,
        "synthetic.xlsx",
        TotalRows: totalRows,
        ValidRows: totalRows,
        Rejects: Array.Empty<RowReject>(),
        UnmappableCodes: Array.Empty<string>(),
        CanCommit: true);

    /// <summary>
    /// The blocked writer cannot complete until the gate holder releases its locks,
    /// so a bounded wait proves serialization; an early fault surfaces immediately.
    /// </summary>
    private static async Task AssertBlockedAsync(Task task)
    {
        await Assert.ThrowsAsync<TimeoutException>(() => task.WaitAsync(TimeSpan.FromSeconds(1)));
        Assert.False(task.IsCompleted);
    }

    private static async Task SeedAsync(PostgresTestEnvironment env)
    {
        await using Pencil2DbContext db = env.Factory.CreateDbContext();
        db.Cycles.Add(new Cycle { Code = Cycle, LabelAr = Cycle });
        db.EducationLevels.Add(new EducationLevel { LevelCode = "L1", CycleCode = Cycle, LabelAr = "L1" });
        db.Sections.Add(new Section
        {
            SectionCode = Section,
            RawName = Section,
            NormalizedName = "s1",
            CycleCode = Cycle,
            LevelCode = "L1",
            SchoolYear = Year,
        });
        var student1 = NewStudent(Code1);
        var student2 = NewStudent(Code2);
        db.Students.AddRange(student1, student2);
        await db.SaveChangesAsync();

        db.Absences.AddRange(
            Stored(student1, "10", AbsenceType.Unjustified, days: 1, hours: 4),
            Stored(student1, "9", AbsenceType.Justified, days: 1, hours: 3),
            Stored(student2, "10", AbsenceType.Unjustified, days: 1, hours: 1));
        await db.SaveChangesAsync();
    }

    private static Student NewStudent(string code) => new()
    {
        Code = code,
        FullName = "Lock Student " + code,
        Section = Section,
        Level = "1",
        SchoolName = "Lock School",
        SchoolYear = Year,
        CycleCode = Cycle,
        Status = StudentStatus.Active,
    };

    private static Absence Stored(Student student, string month, AbsenceType type, double days, double hours) => new()
    {
        StudentId = student.Id,
        StudentCode = student.Code,
        Month = month,
        AbsenceType = type,
        Days = days,
        Hours = hours,
        SchoolYear = Year,
        CycleCode = Cycle,
    };

    private static async Task<StoredRow> ReadRowAsync(
        PostgresTestEnvironment env, string code, string month, AbsenceType type)
    {
        await using Pencil2DbContext db = env.Factory.CreateDbContext();
        List<Absence> rows = await db.Absences.AsNoTracking()
            .Where(a => a.StudentCode == code && a.SchoolYear == Year && a.AbsenceType == type)
            .ToListAsync();
        Absence row = Assert.Single(rows,
            a => string.Equals(AbsenceMonth.Canonicalize(a.Month), month, StringComparison.Ordinal));
        return new StoredRow(row.Days, row.Hours);
    }

    /// <summary>
    /// Forwards to the real repository, optionally pausing after lock acquisition
    /// (import keys or daily year/month/codes) until released, or failing the apply.
    /// The pause point is after the inner locks are held, mirroring a writer that
    /// was descheduled between locking and reading totals.
    /// </summary>
    private sealed class GatedAbsenceRepository(IAbsenceRepository inner) : IAbsenceRepository
    {
        private readonly TaskCompletionSource _lockEntered =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _releaseLock =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task LockEntered => _lockEntered.Task;
        public bool GateImportLocks { get; set; }
        public bool GateDailyLocks { get; set; }
        public bool FailApply { get; set; }

        public void ReleaseGate() => _releaseLock.TrySetResult();

        public async Task AcquireMonthLocksAsync(
            IEnumerable<(string StudentCode, string SchoolYear, string Month)> lockKeys,
            CancellationToken ct = default)
        {
            await inner.AcquireMonthLocksAsync(lockKeys, ct);
            await GateAsync(GateImportLocks, ct);
        }

        public async Task AcquireMonthLocksAsync(
            string schoolYear, string month, IEnumerable<string> studentCodes, CancellationToken ct = default)
        {
            await inner.AcquireMonthLocksAsync(schoolYear, month, studentCodes, ct);
            await GateAsync(GateDailyLocks, ct);
        }

        private async Task GateAsync(bool enabled, CancellationToken ct)
        {
            if (!enabled)
            {
                return;
            }

            _lockEntered.TrySetResult();
            await _releaseLock.Task.WaitAsync(ct);
        }

        public Task<MonthlyAbsenceImportResult> ApplyMonthlyBatchAsync(
            string schoolYear, string cycleCode, IReadOnlyList<MonthlyAbsenceWrite> writes, CancellationToken ct = default) =>
            FailApply
                ? throw new InvalidOperationException("forced apply failure")
                : inner.ApplyMonthlyBatchAsync(schoolYear, cycleCode, writes, ct);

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

        public Task<int> UpsertAsync(Absence row, CancellationToken ct = default) =>
            inner.UpsertAsync(row, ct);

        public Task<IReadOnlyList<bool>> UpsertBatchAsync(
            IReadOnlyList<Absence> rows, CancellationToken ct = default) =>
            inner.UpsertBatchAsync(rows, ct);

        public Task<AbsenceDto?> FindByIdAsync(long id, CancellationToken ct = default) =>
            inner.FindByIdAsync(id, ct);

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

        public Task<AbsenceAnalyticsDto> GetAnalyticsAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            inner.GetAnalyticsAsync(schoolYear, cycleCode, ct);

        public Task<IReadOnlyList<(string StudentCode, string Month, string AbsenceType)>>
            DistinctKeysByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            inner.DistinctKeysByYearAsync(schoolYear, cycleCode, ct);

        public Task<int> CountAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            inner.CountAsync(schoolYear, cycleCode, ct);

        public Task<IReadOnlyList<AbsenceDay>> ListDaysAsync(
            string schoolYear, string cycleCode, string? section, DateOnly? targetDate, CancellationToken ct = default) =>
            inner.ListDaysAsync(schoolYear, cycleCode, section, targetDate, ct);

        public Task<IReadOnlyList<AbsenceDay>> ListDaysInRangeAsync(
            string schoolYear,
            string cycleCode,
            string? sectionCode,
            DateOnly startDate,
            DateOnly endDate,
            CancellationToken ct = default) =>
            inner.ListDaysInRangeAsync(schoolYear, cycleCode, sectionCode, startDate, endDate, ct);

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
}
