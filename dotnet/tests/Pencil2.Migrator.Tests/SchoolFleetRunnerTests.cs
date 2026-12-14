using Pencil2.Migrator.Schools.Fleet;
using Xunit;

namespace Pencil2.Migrator.Tests;

/// <summary>
/// Deterministic fleet tests (spec §3.3, O03, O09) over a scripted in-memory migrator.
/// The PostgreSQL-backed twins live in <see cref="SchoolFleetPostgresTests"/>.
/// </summary>
public sealed class SchoolFleetRunnerTests
{
    private static readonly string[] KnownIds =
    [
        "20260101000000_0001_Fake",
        "20260201000000_0002_Fake",
        "20260301000000_0003_Fake",
        "20260401000000_0004_Fake",
    ];

    private static readonly string PreviousHead = KnownIds[1];
    private static readonly string Head = KnownIds[^1];
    private static readonly DateTimeOffset Start = new(2026, 12, 13, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task O03PartialFailureStopsBatchAndRecordsActualProgress()
    {
        SchoolFleetFakeMigrator migrator = CreateScenario(out SchoolFleetTarget[] targets);
        migrator.FailApply.Add(targets[2].TenantId);
        SchoolFleetInMemoryProgressStore store = new();
        SchoolFleetRunOptions options = CreateOptions(
            migrator, targets, store: store, runId: Tenant(100));

        SchoolFleetRunResult run = await SchoolFleetMigrationRunner.RunAsync(options);

        Assert.False(run.Succeeded);
        Assert.Equal(SchoolFleetRunStatus.StoppedEarly, run.Status);
        Assert.Equal(SchoolFleetFailureCodes.ApplyFailed, run.StopReasonCode);
        Assert.Equal(SchoolFleetOutcomeKind.Migrated, run.Schools[0].Outcome);
        Assert.Equal(SchoolFleetOutcomeKind.Migrated, run.Schools[1].Outcome);
        Assert.Equal(SchoolFleetOutcomeKind.Failed, run.Schools[2].Outcome);
        Assert.Equal(SchoolFleetOutcomeKind.Pending, run.Schools[3].Outcome);
        Assert.Equal(SchoolFleetOutcomeKind.Pending, run.Schools[4].Outcome);
        Assert.Equal(0, run.Schools[0].BatchIndex);
        Assert.Equal(1, run.Schools[2].BatchIndex);
        Assert.Equal(2, run.Schools[3].BatchIndex);

        // The failed school committed exactly one of its two pending migrations before failing;
        // the result and progress report that actual head, not the expected one.
        Assert.Equal([KnownIds[2]], run.Schools[2].AppliedThisRunMigrationIds);
        Assert.Equal(KnownIds[2], run.Schools[2].ActualHeadAfter);
        Assert.Equal(Head, run.Schools[0].ActualHeadAfter);
        SchoolFleetProgressEntry appliedActual = Assert.Single(
            store.Entries,
            entry => entry.TenantId == targets[2].TenantId && entry.Step == SchoolFleetStep.AppliedActual);
        Assert.Equal(KnownIds[2], appliedActual.ActualHeadMigrationId);
        SchoolFleetProgressEntry failed = Assert.Single(
            store.Entries,
            entry => entry.TenantId == targets[2].TenantId && entry.Step == SchoolFleetStep.Failed);
        Assert.Equal(SchoolFleetFailureCodes.ApplyFailed, failed.FailureCode);

        // No later school was even inspected, let alone migrated.
        Assert.Equal(
            [targets[0].TenantId, targets[1].TenantId, targets[2].TenantId],
            migrator.ApplyCalls);
        Assert.DoesNotContain(targets[3].TenantId, migrator.InspectCalls);
        Assert.DoesNotContain(targets[4].TenantId, migrator.InspectCalls);
    }

    [Fact]
    public async Task O03ResumeAfterRepairAppliesOnlyMissingSteps()
    {
        SchoolFleetFakeMigrator migrator = CreateScenario(out SchoolFleetTarget[] targets);
        migrator.FailApply.Add(targets[2].TenantId);
        SchoolFleetInMemoryProgressStore store = new();
        Guid runId = Tenant(200);
        SchoolFleetRunOptions firstOptions = CreateOptions(migrator, targets, store: store, runId: runId);

        SchoolFleetRunResult first = await SchoolFleetMigrationRunner.RunAsync(firstOptions);
        Assert.False(first.Succeeded);
        int applyCallsAfterFirstRun = migrator.ApplyCalls.Count;

        migrator.FailApply.Remove(targets[2].TenantId);
        SchoolFleetRunOptions resumeOptions = CreateOptions(migrator, targets, store: store, runId: runId);
        SchoolFleetRunResult resumed = await SchoolFleetMigrationRunner.ResumeAsync(resumeOptions);

        Assert.True(resumed.Succeeded);
        Assert.Equal(SchoolFleetRunStatus.Completed, resumed.Status);
        Assert.Equal(SchoolFleetOutcomeKind.AlreadyCurrent, resumed.Schools[0].Outcome);
        Assert.Equal(SchoolFleetOutcomeKind.AlreadyCurrent, resumed.Schools[1].Outcome);
        Assert.Empty(resumed.Schools[0].AppliedThisRunMigrationIds);
        Assert.Empty(resumed.Schools[1].AppliedThisRunMigrationIds);

        // Only the step the failed school was actually missing is applied; never-migrated schools run normally.
        Assert.Equal(SchoolFleetOutcomeKind.Migrated, resumed.Schools[2].Outcome);
        Assert.Equal([Head], resumed.Schools[2].AppliedThisRunMigrationIds);
        Assert.Equal(SchoolFleetOutcomeKind.Migrated, resumed.Schools[3].Outcome);
        Assert.Equal(SchoolFleetOutcomeKind.Migrated, resumed.Schools[4].Outcome);
        Assert.Equal(
            [targets[2].TenantId, targets[3].TenantId, targets[4].TenantId],
            migrator.ApplyCalls.Skip(applyCallsAfterFirstRun).ToArray());

        // Progress from both runs is retained under the same run identifier.
        Assert.All(store.Entries, entry => Assert.Equal(runId, entry.RunId));
        Assert.Equal(2, store.Entries.Count(
            entry => entry.TenantId == targets[2].TenantId && entry.Step == SchoolFleetStep.AppliedActual));
    }

    [Fact]
    public async Task DriftBlocksSchoolWithoutApplyingAndStopsTheRun()
    {
        SchoolFleetFakeMigrator migrator = CreateScenario(out SchoolFleetTarget[] targets);
        migrator.Drift.Add(targets[1].TenantId);
        SchoolFleetRunOptions options = CreateOptions(migrator, targets);

        SchoolFleetRunResult run = await SchoolFleetMigrationRunner.RunAsync(options);

        Assert.False(run.Succeeded);
        Assert.Equal(SchoolFleetOutcomeKind.Migrated, run.Schools[0].Outcome);
        Assert.Equal(SchoolFleetOutcomeKind.Blocked, run.Schools[1].Outcome);
        Assert.Equal(SchoolFleetFailureCodes.Drift, run.Schools[1].FailureCode);
        Assert.Equal(PreviousHead, run.Schools[1].ActualHeadAfter);
        Assert.Equal(SchoolFleetOutcomeKind.Pending, run.Schools[2].Outcome);
        Assert.Equal([targets[0].TenantId], migrator.ApplyCalls);
    }

    [Fact]
    public async Task UnknownNewerHistoryBlocksWithoutApplying()
    {
        SchoolFleetFakeMigrator migrator = CreateScenario(out SchoolFleetTarget[] targets);
        migrator.UnknownNewer.Add(targets[0].TenantId);
        SchoolFleetRunOptions options = CreateOptions(migrator, targets);

        SchoolFleetRunResult run = await SchoolFleetMigrationRunner.RunAsync(options);

        Assert.Equal(SchoolFleetOutcomeKind.Blocked, run.Schools[0].Outcome);
        Assert.Equal(SchoolFleetFailureCodes.UnknownHistory, run.Schools[0].FailureCode);
        Assert.Empty(migrator.ApplyCalls);
        Assert.Equal(SchoolFleetOutcomeKind.Pending, run.Schools[1].Outcome);
    }

    [Fact]
    public async Task O09BothCompatibleSchemasProbeAndServeDuringExpandContract()
    {
        Guid oldTenant = Tenant(41);
        Guid newTenant = Tenant(42);
        SchoolFleetFakeMigrator migrator = new(
            new Dictionary<Guid, int>
            {
                [oldTenant] = 2,
                [newTenant] = 4,
            });
        SchoolFleetTarget[] targets = [Target(oldTenant, 41), Target(newTenant, 42)];
        SchoolFleetRunOptions options = CreateOptions(
            migrator, targets, pilotFirst: false, batchSize: 10);

        SchoolFleetRunResult run = await SchoolFleetMigrationRunner.RunAsync(options);

        Assert.True(run.Succeeded);
        Assert.Equal(SchoolFleetOutcomeKind.Migrated, run.Schools[0].Outcome);
        Assert.Equal([KnownIds[2], KnownIds[3]], run.Schools[0].AppliedThisRunMigrationIds);
        Assert.Equal(SchoolFleetOutcomeKind.AlreadyCurrent, run.Schools[1].Outcome);

        // Reads/writes were probed on the previous schema before applying and on the expanded schema after.
        Assert.Equal(
            [(oldTenant, PreviousHead), (oldTenant, Head), (newTenant, Head)],
            migrator.ProbeCalls);
        Assert.Equal(2, run.Progress.Count(
            entry => entry.TenantId == oldTenant && entry.Step == SchoolFleetStep.Probing));
        Assert.Equal(1, run.Progress.Count(
            entry => entry.TenantId == newTenant && entry.Step == SchoolFleetStep.Probing));
        Assert.Equal([oldTenant], migrator.ApplyCalls);
        Assert.DoesNotContain(newTenant, migrator.ApplyCalls);
    }

    [Fact]
    public async Task O09RollbackWindowStopsBatchBeforeReserveIsConsumed()
    {
        Guid[] tenants = [Tenant(51), Tenant(52), Tenant(53), Tenant(54)];
        SchoolFleetFakeMigrator migrator = new(tenants.ToDictionary(static tenant => tenant, static _ => 2));
        SchoolFleetFakeClock clock = new(Start);
        migrator.OnApply = _ => clock.Advance(TimeSpan.FromMinutes(15));
        SchoolFleetTarget[] targets = tenants.Select((tenant, index) => Target(tenant, index + 51)).ToArray();
        SchoolFleetRunOptions options = CreateOptions(
            migrator,
            targets,
            pilotFirst: false,
            batchSize: 10,
            rollbackDeadlineUtc: Start.AddMinutes(30),
            rollbackReserve: TimeSpan.FromMinutes(10),
            clock: clock);

        SchoolFleetRunResult run = await SchoolFleetMigrationRunner.RunAsync(options);

        Assert.False(run.Succeeded);
        Assert.Equal(SchoolFleetRunStatus.StoppedEarly, run.Status);
        Assert.Equal(SchoolFleetFailureCodes.RollbackWindowExhausted, run.StopReasonCode);
        Assert.Equal(SchoolFleetOutcomeKind.Migrated, run.Schools[0].Outcome);
        Assert.Equal(SchoolFleetOutcomeKind.Migrated, run.Schools[1].Outcome);
        Assert.Equal(SchoolFleetOutcomeKind.Pending, run.Schools[2].Outcome);
        Assert.Equal(SchoolFleetOutcomeKind.Pending, run.Schools[3].Outcome);
        Assert.Equal(2, migrator.ApplyCalls.Count);
    }

    [Fact]
    public async Task MissingRestorePointBlocksSchoolBeforeApplying()
    {
        SchoolFleetFakeMigrator migrator = CreateScenario(out SchoolFleetTarget[] targets);
        SchoolFleetFakeRestorePointVerifier verifier = new();
        verifier.Unverified.Add(targets[1].TenantId);
        SchoolFleetRunOptions options = CreateOptions(migrator, targets, verifier: verifier);

        SchoolFleetRunResult run = await SchoolFleetMigrationRunner.RunAsync(options);

        Assert.Equal(SchoolFleetOutcomeKind.Migrated, run.Schools[0].Outcome);
        Assert.Equal(SchoolFleetOutcomeKind.Blocked, run.Schools[1].Outcome);
        Assert.Equal(SchoolFleetFailureCodes.BackupNotVerified, run.Schools[1].FailureCode);
        Assert.Equal(SchoolFleetOutcomeKind.Pending, run.Schools[2].Outcome);
        Assert.Equal([targets[0].TenantId], migrator.ApplyCalls);
    }

    [Fact]
    public async Task BelowServingRangeIsBlockedByDefaultAndMigratableWhenExplicitlyAllowed()
    {
        Guid tenant = Tenant(61);
        SchoolFleetFakeMigrator blockedMigrator = new(new Dictionary<Guid, int> { [tenant] = 1 });
        SchoolFleetRunOptions blockedOptions = CreateOptions(
            blockedMigrator, [Target(tenant, 61)]);

        SchoolFleetRunResult blocked = await SchoolFleetMigrationRunner.RunAsync(blockedOptions);

        Assert.Equal(SchoolFleetOutcomeKind.Blocked, blocked.Schools[0].Outcome);
        Assert.Equal(SchoolFleetFailureCodes.OutsideCompatibilityRange, blocked.Schools[0].FailureCode);
        Assert.Empty(blockedMigrator.ApplyCalls);

        SchoolFleetFakeMigrator allowedMigrator = new(new Dictionary<Guid, int> { [tenant] = 1 });
        SchoolFleetRunOptions allowedOptions = CreateOptions(
            allowedMigrator, [Target(tenant, 61)], allowBelowServingRange: true);

        SchoolFleetRunResult allowed = await SchoolFleetMigrationRunner.RunAsync(allowedOptions);

        Assert.True(allowed.Succeeded);
        Assert.Equal(SchoolFleetOutcomeKind.Migrated, allowed.Schools[0].Outcome);
        Assert.Equal([KnownIds[1], KnownIds[2], KnownIds[3]], allowed.Schools[0].AppliedThisRunMigrationIds);
        // No pre-migration probe: the old schema is outside the serving range, so it cannot serve yet.
        Assert.Equal([(tenant, Head)], allowedMigrator.ProbeCalls);
    }

    [Fact]
    public async Task DryRunInspectsAndPlansWithoutApplyingOrProbing()
    {
        SchoolFleetFakeMigrator migrator = CreateScenario(out SchoolFleetTarget[] targets);
        SchoolFleetFakeRestorePointVerifier verifier = new();
        SchoolFleetRunOptions options = CreateOptions(
            migrator, targets, verifier: verifier, dryRun: true);

        SchoolFleetRunResult run = await SchoolFleetMigrationRunner.RunAsync(options);

        Assert.True(run.Succeeded);
        Assert.True(run.WasDryRun);
        Assert.All(run.Schools, school => Assert.Equal(SchoolFleetOutcomeKind.Planned, school.Outcome));
        Assert.Empty(migrator.ApplyCalls);
        Assert.Empty(migrator.ProbeCalls);
        Assert.Empty(verifier.Calls);
    }

    [Fact]
    public async Task InvalidFleetOptionsAreRejectedBeforeAnySchoolRuns()
    {
        SchoolFleetFakeMigrator migrator = new();
        SchoolFleetTarget[] duplicates =
        [
            Target(Tenant(71), 71),
            Target(Tenant(71), 72),
        ];
        SchoolFleetRunOptions duplicateTenant = CreateOptions(migrator, duplicates);
        await Assert.ThrowsAsync<ArgumentException>(
            () => SchoolFleetMigrationRunner.RunAsync(duplicateTenant));

        SchoolFleetTarget[] duplicateDestination =
        [
            Target(Tenant(73), 73, databaseName: "same-db"),
            Target(Tenant(74), 74, databaseName: "same-db"),
        ];
        SchoolFleetRunOptions duplicateOptions = CreateOptions(migrator, duplicateDestination);
        await Assert.ThrowsAsync<ArgumentException>(
            () => SchoolFleetMigrationRunner.RunAsync(duplicateOptions));

        SchoolFleetRunOptions emptyOptions = CreateOptions(migrator, []);
        await Assert.ThrowsAsync<ArgumentException>(
            () => SchoolFleetMigrationRunner.RunAsync(emptyOptions));
        Assert.Empty(migrator.InspectCalls);
    }

    private static SchoolFleetFakeMigrator CreateScenario(out SchoolFleetTarget[] targets)
    {
        // Five schools on the second migration (the serving minimum), each with two migrations pending.
        Guid[] tenants = [Tenant(1), Tenant(2), Tenant(3), Tenant(4), Tenant(5)];
        targets = tenants.Select((tenant, index) => Target(tenant, index + 1)).ToArray();
        return new SchoolFleetFakeMigrator(
            tenants.ToDictionary(static tenant => tenant, static _ => 2));
    }

    private static SchoolFleetRunOptions CreateOptions(
        ISchoolFleetMigrator migrator,
        IReadOnlyList<SchoolFleetTarget> targets,
        ISchoolFleetRestorePointVerifier? verifier = null,
        ISchoolFleetProgressStore? store = null,
        Guid? runId = null,
        bool pilotFirst = true,
        int batchSize = 2,
        bool dryRun = false,
        bool allowBelowServingRange = false,
        DateTimeOffset? rollbackDeadlineUtc = null,
        TimeSpan rollbackReserve = default,
        TimeProvider? clock = null) =>
        new(
            RunId: runId ?? Guid.NewGuid(),
            Targets: targets,
            Compatibility: new SchoolFleetCompatibilityPolicy(KnownIds, PreviousHead),
            BatchSize: batchSize,
            PilotFirst: pilotFirst,
            DryRun: dryRun,
            RollbackDeadlineUtc: rollbackDeadlineUtc,
            RollbackReserve: rollbackReserve,
            RestorePointVerifier: verifier ?? new SchoolFleetFakeRestorePointVerifier(),
            ProgressStore: store,
            AllowMigrationFromBelowServingRange: allowBelowServingRange,
            Migrator: migrator,
            Clock: clock);

    private static SchoolFleetTarget Target(Guid tenant, int index, string databaseName = "")
    {
        string suffix = index.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return new SchoolFleetTarget(
            tenant,
            "synthetic-cluster",
            string.IsNullOrEmpty(databaseName) ? "synthetic-db-" + suffix : databaseName,
            "Host=unused;Database=synthetic-db-" + suffix);
    }

    private static Guid Tenant(int number) =>
        new(number, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);

    private sealed class SchoolFleetFakeMigrator : ISchoolFleetMigrator
    {
        private readonly Dictionary<Guid, int> _appliedCounts;

        public SchoolFleetFakeMigrator(IReadOnlyDictionary<Guid, int>? initialCounts = null)
        {
            _appliedCounts = initialCounts is null
                ? new Dictionary<Guid, int>()
                : new Dictionary<Guid, int>(initialCounts);
        }

        public HashSet<Guid> FailApply { get; } = [];

        public HashSet<Guid> Drift { get; } = [];

        public HashSet<Guid> UnknownNewer { get; } = [];

        public List<Guid> InspectCalls { get; } = [];

        public List<Guid> ApplyCalls { get; } = [];

        public List<(Guid TenantId, string? Head)> ProbeCalls { get; } = [];

        public Action<Guid>? OnApply { get; set; }

        public Task<SchoolFleetSchoolState> InspectAsync(SchoolFleetTarget target, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            InspectCalls.Add(target.TenantId);
            int count = CountFor(target.TenantId);
            List<string> applied = KnownIds.Take(count).ToList();
            List<string> drift = [];
            if (UnknownNewer.Contains(target.TenantId))
            {
                applied.Add("20990101000000_9999_NotInThisBuild");
            }

            if (Drift.Contains(target.TenantId))
            {
                drift.Add("Required Index 'IX_cycles_is_active_sort_order' from an applied migration is missing.");
            }

            string? head = applied.Count == 0 ? null : applied[^1];
            int presentTables = applied.Count == 0 ? 0 : 1;
            string? refusal = UnknownNewer.Contains(target.TenantId)
                ? SchoolFleetFailureCodes.UnknownHistory
                : null;
            return Task.FromResult(new SchoolFleetSchoolState(
                target.TenantId, applied, head, presentTables, drift)
            {
                HistoryRefusalCode = refusal,
            });
        }

        public Task<SchoolFleetApplyOutcome> ApplyAsync(SchoolFleetTarget target, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            ApplyCalls.Add(target.TenantId);
            OnApply?.Invoke(target.TenantId);
            int count = CountFor(target.TenantId);
            int pending = KnownIds.Length - count;
            if (FailApply.Contains(target.TenantId))
            {
                // Simulate a mid-school failure: the first pending migration commits, then the step fails.
                int committed = Math.Min(1, pending);
                _appliedCounts[target.TenantId] = count + committed;
                List<string> committedIds = KnownIds.Skip(count).Take(committed).ToList();
                return Task.FromResult(new SchoolFleetApplyOutcome(
                    false, committedIds, ["simulated apply failure"]));
            }

            _appliedCounts[target.TenantId] = KnownIds.Length;
            List<string> appliedIds = KnownIds.Skip(count).ToList();
            return Task.FromResult(new SchoolFleetApplyOutcome(true, appliedIds, []));
        }

        public Task<SchoolFleetProbeResult> ProbeReadWriteAsync(
            SchoolFleetTarget target,
            CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            int count = CountFor(target.TenantId);
            string? head = count == 0 ? null : KnownIds[count - 1];
            ProbeCalls.Add((target.TenantId, head));
            return Task.FromResult(new SchoolFleetProbeResult(true, []));
        }

        private int CountFor(Guid tenant) =>
            _appliedCounts.TryGetValue(tenant, out int count) ? count : 0;
    }

    private sealed class SchoolFleetFakeRestorePointVerifier : ISchoolFleetRestorePointVerifier
    {
        public HashSet<Guid> Unverified { get; } = [];

        public List<Guid> Calls { get; } = [];

        public Task<SchoolFleetRestorePointResult> VerifyAsync(
            SchoolFleetTarget target,
            CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            Calls.Add(target.TenantId);
            return Task.FromResult(Unverified.Contains(target.TenantId)
                ? new SchoolFleetRestorePointResult(false, null, SchoolFleetFailureCodes.BackupNotVerified)
                : new SchoolFleetRestorePointResult(true, "synthetic-restore-" + target.TenantId.ToString("N"), null));
        }
    }

    private sealed class SchoolFleetFakeClock : TimeProvider
    {
        public SchoolFleetFakeClock(DateTimeOffset start)
        {
            Now = start;
        }

        public DateTimeOffset Now { get; private set; }

        public void Advance(TimeSpan delta)
        {
            Now += delta;
        }

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
