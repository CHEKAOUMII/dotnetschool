using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Data;
using Pencil2.Application.Tests.Auth;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Common;
using Xunit;

namespace Pencil2.Application.Tests.Absences;

/// <summary>
/// Phase A (PostgreSQL remediation plan): the per-(student, data school year, month)
/// lock helper stays internal to the guarded absence workflow, canonicalizes /
/// deduplicates / sorts its keys, re-checks capability, cycle and data school year
/// through the academic write guard, and <see cref="AbsenceService.ImportMonthlyAsync"/>
/// acquires those locks inside its unit before the repository applies the batch.
/// </summary>
public sealed class AbsenceServiceMonthLockTests
{
    private const string Year = "2025/2026";
    private const string HistoricalYear = "2024/2025";
    private const string Cycle = "C";

    private static readonly TimeProvider Clock = new FixedClock();

    private static readonly ActorContext Admin =
        new(1, Cycle, new HashSet<string>(StringComparer.Ordinal) { Roles.Directeur });
    // Every stored role holds AbsencesWrite now; the refused actor is the retired viewer slug.
    private static readonly ActorContext Viewer =
        new(2, Cycle, new HashSet<string>(StringComparer.Ordinal) { "viewer" });
    private static readonly ActorContext NoCycle =
        new(3, "", new HashSet<string>(StringComparer.Ordinal) { Roles.Directeur });

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2025, 10, 7, 12, 0, 0, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class ClosedCalendarSnapshot : ISchoolYearCalendarSnapshot
    {
        public bool IsClosed(string schoolYear) =>
            string.Equals(schoolYear, Year, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class StubUnitOfWork : IUnitOfWork
    {
        public Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default) =>
            work(ct);

        public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct = default) =>
            work(ct);
    }

    private sealed class StubResolver : IAbsenceStudentResolver
    {
        public Task<AbsenceStudentOwner?> ResolveAsync(
            string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<AbsenceStudentOwner?>(new(studentCode.GetHashCode(), studentCode, cycleCode, false));

        public Task<IReadOnlyList<AbsenceStudentOwner?>> ResolveManyAsync(
            IReadOnlyList<(string StudentCode, string SchoolYear)> keys, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AbsenceStudentOwner?>>(
                keys.Select(k => new AbsenceStudentOwner(1, k.StudentCode, cycleCode, false)).ToList());

        public Task<AbsenceStudentOwner?> FindByIdAsync(
            long id, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<AbsenceStudentOwner?>(new(id, "ST-1", cycleCode, false));
    }

    private sealed class RecordingAbsenceRepository : IAbsenceRepository
    {
        public List<IReadOnlyList<(string StudentCode, string SchoolYear, string Month)>> LockCalls { get; } = [];
        public List<string> CallOrder { get; } = [];
        public List<MonthlyAbsenceWrite> AppliedWrites { get; } = [];
        public bool FailNextApply { get; set; }

        public Task AcquireMonthLocksAsync(
            IEnumerable<(string StudentCode, string SchoolYear, string Month)> lockKeys,
            CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            CallOrder.Add("locks");
            LockCalls.Add(lockKeys.ToList());
            return Task.CompletedTask;
        }

        public Task<MonthlyAbsenceImportResult> ApplyMonthlyBatchAsync(
            string schoolYear, string cycleCode, IReadOnlyList<MonthlyAbsenceWrite> writes, CancellationToken ct = default)
        {
            CallOrder.Add("apply");
            if (FailNextApply)
            {
                FailNextApply = false;
                throw new InvalidOperationException("forced apply failure");
            }

            AppliedWrites.AddRange(writes);
            int applied = writes.Count(w => !w.IsCleared);
            int cleared = writes.Count(w => w.IsCleared);
            return Task.FromResult(new MonthlyAbsenceImportResult(applied, cleared, 0));
        }

        public Task<IReadOnlyList<AbsenceDto>> ListByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AbsenceDto>>([]);
        public Task<IReadOnlyList<AbsenceDto>> GetByStudentIdAsync(long studentId, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AbsenceDto>>([]);
        public Task<IReadOnlyList<AbsenceDto>> GetByStudentCodeAsync(string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AbsenceDto>>([]);
        public Task<IReadOnlyList<AbsenceDto>> GetBySectionAsync(string section, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AbsenceDto>>([]);
        public Task<int> UpsertAsync(Absence row, CancellationToken ct = default) => Task.FromResult(1);
        public Task<int> DeleteByIdAsync(long id, string cycleCode, CancellationToken ct = default) => Task.FromResult(0);
        public Task<int> DeleteByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => Task.FromResult(0);
        public Task<AbsenceStatsDto> GetStatsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<IReadOnlyList<StudentAbsenceSummaryDto>> GetSummaryByStudentAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<IReadOnlyList<(string StudentCode, string Month, string AbsenceType)>> DistinctKeysByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<(string StudentCode, string Month, string AbsenceType)>>([]);
    }

    private static AbsenceService CreateService(
        ActorContext actor, RecordingAbsenceRepository repo, IAcademicWriteGuard? guard = null) =>
        new(repo, new StubResolver(), new StubUnitOfWork(), new StubActorProvider(actor), Clock, guard: guard);

    [Fact]
    public async Task AcquireMonthLocksCanonicalizesDeduplicatesAndSortsKeys()
    {
        var repo = new RecordingAbsenceRepository();
        AbsenceService service = CreateService(Admin, repo);

        await service.AcquireMonthLocksAsync(
        [
            (" ST-2 ", $" {Year} ", "2025-11"),
            ("ST-1", Year, "10"),
            ("ST-2", Year, "11"),
            ("ST-1", Year, "2025-10"),
            ("", Year, "10"),
            ("ST-1", " ", "10"),
            ("ST-1", Year, ""),
        ]);

        Assert.Equal(
            [[("ST-1", Year, "10"), ("ST-2", Year, "11")]],
            repo.LockCalls);
    }

    [Fact]
    public async Task AcquireMonthLocksRefusesViewerEvenWithNoKeys()
    {
        var repo = new RecordingAbsenceRepository();
        AbsenceService service = CreateService(Viewer, repo);

        AuthorizationException error = await Assert.ThrowsAsync<AuthorizationException>(
            () => service.AcquireMonthLocksAsync([("ST-1", Year, "10")]));
        Assert.Equal(AuthorizationErrorCodes.Forbidden, error.Code);

        AuthorizationException emptyError = await Assert.ThrowsAsync<AuthorizationException>(
            () => service.AcquireMonthLocksAsync([]));
        Assert.Equal(AuthorizationErrorCodes.Forbidden, emptyError.Code);

        Assert.Empty(repo.LockCalls);
    }

    [Fact]
    public async Task AcquireMonthLocksRefusesActorWithoutCycle()
    {
        var repo = new RecordingAbsenceRepository();
        AbsenceService service = CreateService(NoCycle, repo);

        AuthorizationException error = await Assert.ThrowsAsync<AuthorizationException>(
            () => service.AcquireMonthLocksAsync([("ST-1", Year, "10")]));

        Assert.Equal(AuthorizationErrorCodes.CycleRequired, error.Code);
        Assert.Empty(repo.LockCalls);
    }

    [Fact]
    public async Task AcquireMonthLocksRefusesClosedDataSchoolYearWithoutLocking()
    {
        var repo = new RecordingAbsenceRepository();
        var actor = new StubActorProvider(Admin);
        var guard = new AcademicWriteGuard(actor, new ClosedCalendarSnapshot());
        AbsenceService service = CreateService(Admin, repo, guard);

        BusinessRuleException error = await Assert.ThrowsAsync<BusinessRuleException>(
            () => service.AcquireMonthLocksAsync([("ST-1", Year, "10")]));

        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, error.Code);
        Assert.Empty(repo.LockCalls);
    }

    [Fact]
    public async Task AcquireMonthLocksRefusesNonCurrentHistoricalYearWithoutLocking()
    {
        // Monthly locks carry no confirmed-correction bypass: a historical data
        // school year is refused exactly as ImportMonthlyAsync refuses it.
        var repo = new RecordingAbsenceRepository();
        AbsenceService service = CreateService(Admin, repo);

        BusinessRuleException error = await Assert.ThrowsAsync<BusinessRuleException>(
            () => service.AcquireMonthLocksAsync([("ST-1", HistoricalYear, "10")]));

        Assert.Equal(AcademicWriteGuardErrorCodes.NonCurrentYear, error.Code);
        Assert.Empty(repo.LockCalls);
    }

    [Fact]
    public async Task ImportMonthlyAcquiresCanonicalSortedLocksBeforeApplyingBatch()
    {
        var repo = new RecordingAbsenceRepository();
        AbsenceService service = CreateService(Admin, repo);
        var writes = new[]
        {
            new MonthlyAbsenceWrite("ST-2", "11", AbsenceType.Justified, Days: 1, Hours: 2),
            new MonthlyAbsenceWrite("ST-1", "2025-10", AbsenceType.Unjustified, Days: 1, Hours: 2),
            new MonthlyAbsenceWrite("ST-1", "10", AbsenceType.Justified, Days: 0, Hours: 0, IsCleared: true),
        };

        MonthlyAbsenceImportResult result = await service.ImportMonthlyAsync(Year, writes);

        Assert.Equal(new MonthlyAbsenceImportResult(Applied: 2, Cleared: 1, Skipped: 0), result);
        Assert.Equal(["locks", "apply"], repo.CallOrder);
        Assert.Equal(
            [[("ST-1", Year, "10"), ("ST-2", Year, "11")]],
            repo.LockCalls);
        Assert.Equal(writes, repo.AppliedWrites);
    }

    [Fact]
    public async Task ImportMonthlyWithInvalidWriteTakesNoLocksAndAppliesNothing()
    {
        var repo = new RecordingAbsenceRepository();
        AbsenceService service = CreateService(Admin, repo);
        var writes = new[]
        {
            new MonthlyAbsenceWrite("ST-1", "10", AbsenceType.Unjustified, Days: 1, Hours: 2),
            new MonthlyAbsenceWrite("ST-1", "13", AbsenceType.Unjustified, Days: 1, Hours: 2),
        };

        await Assert.ThrowsAsync<AbsenceValidationException>(
            () => service.ImportMonthlyAsync(Year, writes));

        Assert.Empty(repo.LockCalls);
        Assert.Empty(repo.AppliedWrites);
    }

    [Fact]
    public async Task ImportMonthlyWithNoWritesTakesNoLocks()
    {
        var repo = new RecordingAbsenceRepository();
        AbsenceService service = CreateService(Admin, repo);

        MonthlyAbsenceImportResult result = await service.ImportMonthlyAsync(Year, []);

        Assert.Equal(new MonthlyAbsenceImportResult(0, 0, 0), result);
        Assert.Empty(repo.LockCalls);
        Assert.Empty(repo.AppliedWrites);
    }

    [Fact]
    public async Task ImportMonthlyHonoursCancellationDuringLockAcquisitionAndAppliesNothing()
    {
        var repo = new RecordingAbsenceRepository();
        AbsenceService service = CreateService(Admin, repo);
        var writes = new[] { new MonthlyAbsenceWrite("ST-1", "10", AbsenceType.Unjustified, Days: 1, Hours: 2) };
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.ImportMonthlyAsync(Year, writes, cts.Token));

        Assert.Empty(repo.AppliedWrites);
    }

    [Fact]
    public async Task ImportMonthlyRetryAfterApplyFailureReacquiresLocks()
    {
        var repo = new RecordingAbsenceRepository { FailNextApply = true };
        AbsenceService service = CreateService(Admin, repo);
        var writes = new[] { new MonthlyAbsenceWrite("ST-1", "10", AbsenceType.Unjustified, Days: 1, Hours: 2) };

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.ImportMonthlyAsync(Year, writes));
        MonthlyAbsenceImportResult result = await service.ImportMonthlyAsync(Year, writes);

        Assert.Equal(new MonthlyAbsenceImportResult(Applied: 1, Cleared: 0, Skipped: 0), result);
        Assert.Equal(2, repo.LockCalls.Count);
        Assert.All(repo.LockCalls, keys => Assert.Equal([("ST-1", Year, "10")], keys));
        Assert.Single(repo.AppliedWrites);
    }
}
