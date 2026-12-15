using Npgsql;

namespace Pencil2.Migrator.Schools.Fleet;

/// <summary>
/// Runs a fleet migration over many school databases (spec §3.3) with per-school actual progress,
/// drift/unknown-version blocking, a restore-point gate, Expand–Contract probing, and a rollback-window stop.
/// <see cref="RunAsync"/> and <see cref="ResumeAsync"/> are the same idempotent path: both re-inspect the
/// actual database first, skip application for schools already at the expected head, apply only the missing
/// migrations elsewhere, and re-inspect again afterwards, so a resume continues from reality (O03).
/// </summary>
public static class SchoolFleetMigrationRunner
{
    /// <summary>Runs the fleet migration described by <paramref name="options"/>.</summary>
    public static async Task<SchoolFleetRunResult> RunAsync(
        SchoolFleetRunOptions options,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();

        ISchoolFleetMigrator migrator = options.Migrator ?? new PostgresSchoolFleetMigrator();
        TimeProvider clock = options.EffectiveClock;
        Guid runId = options.RunId == Guid.Empty ? Guid.NewGuid() : options.RunId;
        DateTimeOffset startedAt = clock.GetUtcNow();

        RunState state = new()
        {
            Options = options,
            RunId = runId,
            Clock = clock,
            Migrator = migrator,
        };

        IReadOnlyList<SchoolFleetTarget> targets = options.Targets;
        bool stoppedEarly = false;
        for (int index = 0; index < targets.Count; index++)
        {
            if (IsRollbackWindowExhausted(options, clock))
            {
                state.StopCode = SchoolFleetFailureCodes.RollbackWindowExhausted;
                await AddPendingAsync(
                    state,
                    index,
                    "Not started: the rollback window no longer leaves time to migrate and still roll back.",
                    ct).ConfigureAwait(false);
                stoppedEarly = true;
                break;
            }

            SchoolFleetTarget target = targets[index];
            int batchIndex = BatchIndexFor(options, index);
            SchoolFleetSchoolResult result = await ProcessSchoolAsync(state, target, batchIndex, ct).ConfigureAwait(false);
            state.Results.Add(result);

            if ((result.Outcome is SchoolFleetOutcomeKind.Failed or SchoolFleetOutcomeKind.Blocked)
                && !options.ContinueAfterFailure)
            {
                state.StopCode = result.FailureCode;
                await AddPendingAsync(
                    state,
                    index + 1,
                    "Not started: the batch stopped after an earlier school failed or was blocked.",
                    ct).ConfigureAwait(false);
                stoppedEarly = true;
                break;
            }
        }

        bool hasFailure = state.Results.Any(
            static result => result.Outcome is SchoolFleetOutcomeKind.Failed or SchoolFleetOutcomeKind.Blocked);
        bool hasPending = state.Results.Any(
            static result => result.Outcome is SchoolFleetOutcomeKind.Pending);
        SchoolFleetRunStatus status;
        if (stoppedEarly || hasPending)
        {
            status = SchoolFleetRunStatus.StoppedEarly;
        }
        else if (hasFailure)
        {
            status = SchoolFleetRunStatus.CompletedWithFailures;
        }
        else
        {
            status = SchoolFleetRunStatus.Completed;
        }

        return new SchoolFleetRunResult(
            RunId: runId,
            Succeeded: status == SchoolFleetRunStatus.Completed,
            WasDryRun: options.DryRun,
            Status: status,
            Schools: state.Results.ToArray(),
            Progress: state.Progress.ToArray(),
            StartedAtUtc: startedAt,
            CompletedAtUtc: clock.GetUtcNow(),
            StopReasonCode: stoppedEarly ? state.StopCode : null);
    }

    /// <summary>
    /// Resumes a fleet run. Identical to <see cref="RunAsync"/>: actual heads are re-inspected, schools already
    /// at the expected head are verified without re-applying, and only missing migrations are applied (O03).
    /// </summary>
    public static Task<SchoolFleetRunResult> ResumeAsync(
        SchoolFleetRunOptions options,
        CancellationToken ct = default) =>
        RunAsync(options, ct);

    private static async Task<SchoolFleetSchoolResult> ProcessSchoolAsync(
        RunState state,
        SchoolFleetTarget target,
        int batchIndex,
        CancellationToken ct)
    {
        SchoolFleetRunOptions options = state.Options;
        SchoolFleetCompatibilityPolicy compatibility = options.Compatibility;
        string expectedHead = compatibility.ExpectedHeadMigrationId;

        // Session-scoped lock covers inspection, backup, migration and recheck.
        // It is released even on cancellation by disposing the unpooled session.
        await using var gate = !options.DryRun && state.Migrator is PostgresSchoolFleetMigrator
            ? SchoolConnections.Create(target.ConnectionString) : null;
        SchoolFleetSchoolState? before;
        try
        {
            if (gate is not null)
            {
                await gate.OpenAsync(ct).ConfigureAwait(false);
                await using var acquire = gate.CreateCommand();
                acquire.CommandText = "SELECT pg_try_advisory_lock(134546, 51002)";
                if (await acquire.ExecuteScalarAsync(ct).ConfigureAwait(false) is not true)
                {
                    throw new InvalidOperationException("Another migration is in progress.");
                }
            }
            before = await state.Migrator.InspectAsync(target, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            string inspectedDetail = Sanitize(ex);
            await RecordAsync(
                state, target, batchIndex, SchoolFleetStep.Failed, null,
                SchoolFleetFailureCodes.InspectionFailed, inspectedDetail, ct).ConfigureAwait(false);
            return FailedResult(
                target, batchIndex, SchoolFleetFailureCodes.InspectionFailed, null, null,
                [inspectedDetail]);
        }

        if (before is null)
        {
            const string nullDetail = "Schema inspection returned no state.";
            await RecordAsync(
                state, target, batchIndex, SchoolFleetStep.Failed, null,
                SchoolFleetFailureCodes.InspectionFailed, nullDetail, ct).ConfigureAwait(false);
            return FailedResult(
                target, batchIndex, SchoolFleetFailureCodes.InspectionFailed, null, null,
                [nullDetail]);
        }

        string? headBefore = before.ActualHeadMigrationId;
        await RecordAsync(
            state, target, batchIndex, SchoolFleetStep.Inspected, headBefore, null, null, ct)
            .ConfigureAwait(false);

        SchoolFleetCompatibilityDecision decision = compatibility.Evaluate(before);
        if (decision.IsBlocked)
        {
            string blockedDetail = decision.Detail ?? "The inspected schema is blocked.";
            await RecordAsync(
                state, target, batchIndex, SchoolFleetStep.Blocked, headBefore,
                decision.BlockFailureCode, blockedDetail, ct).ConfigureAwait(false);
            return BlockedResult(
                target, batchIndex, decision.BlockFailureCode, headBefore,
                [blockedDetail]);
        }

        await RecordAsync(
            state, target, batchIndex, SchoolFleetStep.Verified, headBefore, null, null, ct)
            .ConfigureAwait(false);

        if (!decision.IsServingCompatible
            && !decision.IsCurrent
            && !options.AllowMigrationFromBelowServingRange)
        {
            const string rangeDetail =
                "The actual schema is outside the tested serving range of this build; the destination is blocked for an operator decision.";
            await RecordAsync(
                state, target, batchIndex, SchoolFleetStep.Blocked, headBefore,
                SchoolFleetFailureCodes.OutsideCompatibilityRange, rangeDetail, ct).ConfigureAwait(false);
            return BlockedResult(
                target, batchIndex, SchoolFleetFailureCodes.OutsideCompatibilityRange, headBefore,
                [rangeDetail]);
        }

        if (options.DryRun)
        {
            await RecordAsync(
                state, target, batchIndex, SchoolFleetStep.Completed, headBefore, null,
                "Dry run: inspected and migratable; nothing was written.", ct).ConfigureAwait(false);
            return new SchoolFleetSchoolResult(
                target.TenantId, target.ClusterId, target.DatabaseName, batchIndex,
                SchoolFleetOutcomeKind.Planned, headBefore, headBefore, [],
                null, []);
        }

        if (decision.IsCurrent)
        {
            await RecordAsync(
                state, target, batchIndex, SchoolFleetStep.SkippedAlreadyCurrent, headBefore, null, null, ct)
                .ConfigureAwait(false);
            await RecordAsync(
                state, target, batchIndex, SchoolFleetStep.Probing, headBefore, null,
                "probe on the current schema", ct).ConfigureAwait(false);
            SchoolFleetProbeResult currentProbe = await ProbeAsync(state, target, ct).ConfigureAwait(false);
            if (!currentProbe.Succeeded)
            {
                return await FailProbeAsync(
                    state, target, batchIndex, headBefore, headBefore, [], currentProbe, ct).ConfigureAwait(false);
            }

            await RecordAsync(
                state, target, batchIndex, SchoolFleetStep.Completed, headBefore, null, null, ct)
                .ConfigureAwait(false);
            return new SchoolFleetSchoolResult(
                target.TenantId, target.ClusterId, target.DatabaseName, batchIndex,
                SchoolFleetOutcomeKind.AlreadyCurrent, headBefore, headBefore, [],
                null, []);
        }

        string? restorePointId = null;
        if (options.RequireRestorePointVerification)
        {
            (bool verified, string? pointId, string? backupCode, string? backupDetail) =
                await VerifyRestorePointAsync(state, target, ct).ConfigureAwait(false);
            if (!verified)
            {
                string code = backupCode ?? SchoolFleetFailureCodes.BackupNotVerified;
                string detail = backupDetail ?? "No verified restore point exists for this school.";
                await RecordAsync(
                    state, target, batchIndex, SchoolFleetStep.Blocked, headBefore, code, detail, ct)
                    .ConfigureAwait(false);
                return BlockedResult(target, batchIndex, code, headBefore, [detail]);
            }

            restorePointId = pointId;
            await RecordAsync(
                state, target, batchIndex, SchoolFleetStep.BackupVerified, headBefore, null,
                restorePointId, ct).ConfigureAwait(false);
        }

        if (decision.IsServingCompatible)
        {
            await RecordAsync(
                state, target, batchIndex, SchoolFleetStep.Probing, headBefore, null,
                "pre-migration probe on the previous schema", ct).ConfigureAwait(false);
            SchoolFleetProbeResult preProbe = await ProbeAsync(state, target, ct).ConfigureAwait(false);
            if (!preProbe.Succeeded)
            {
                return await FailProbeAsync(
                    state, target, batchIndex, headBefore, headBefore, [], preProbe, ct).ConfigureAwait(false);
            }
        }

        // A backup or probe can consume the entire maintenance window.
        if (IsRollbackWindowExhausted(options, state.Clock))
        {
            const string reason = "Rollback reserve reached during preflight.";
            await RecordAsync(state, target, batchIndex, SchoolFleetStep.Blocked, headBefore,
                SchoolFleetFailureCodes.RollbackWindowExhausted, reason, ct).ConfigureAwait(false);
            return BlockedResult(target, batchIndex, SchoolFleetFailureCodes.RollbackWindowExhausted,
                headBefore, [reason]);
        }
        await RecordAsync(
            state, target, batchIndex, SchoolFleetStep.Applying, headBefore, null, null, ct)
            .ConfigureAwait(false);

        SchoolFleetApplyOutcome? applyOutcome;
        try
        {
            applyOutcome = await state.Migrator.ApplyAsync(target, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            string applyDetail = Sanitize(ex);
            SchoolFleetSchoolState? afterFailure = await TryInspectAsync(state, target, ct).ConfigureAwait(false);
            string? headAfterFailure = afterFailure?.ActualHeadMigrationId ?? headBefore;
            IReadOnlyList<string> appliedDespiteFailure = AppliedThisRun(before, afterFailure);
            if (afterFailure is not null)
            {
                await RecordAsync(
                    state, target, batchIndex, SchoolFleetStep.AppliedActual, headAfterFailure, null, null, ct)
                    .ConfigureAwait(false);
            }

            await RecordAsync(
                state, target, batchIndex, SchoolFleetStep.Failed, headAfterFailure,
                SchoolFleetFailureCodes.ApplyFailed, applyDetail, ct).ConfigureAwait(false);
            return FailedResult(
                target, batchIndex, SchoolFleetFailureCodes.ApplyFailed, headBefore, headAfterFailure,
                appliedDespiteFailure, [applyDetail]);
        }

        SchoolFleetSchoolState? after = await TryInspectAsync(state, target, ct).ConfigureAwait(false);
        if (after is null)
        {
            const string reinspectDetail = "Post-apply inspection of the actual schema failed.";
            await RecordAsync(
                state, target, batchIndex, SchoolFleetStep.Failed, headBefore,
                SchoolFleetFailureCodes.InspectionFailed, reinspectDetail, ct).ConfigureAwait(false);
            return FailedResult(
                target, batchIndex, SchoolFleetFailureCodes.InspectionFailed, headBefore, headBefore,
                applyOutcome?.AppliedThisRunMigrationIds ?? [], [reinspectDetail]);
        }

        string? headAfter = after.ActualHeadMigrationId;
        IReadOnlyList<string> appliedThisRun = AppliedThisRun(before, after);
        if (applyOutcome is not null && applyOutcome.AppliedThisRunMigrationIds.Count > appliedThisRun.Count)
        {
            // The applicator may report steps the diff cannot see (for example a migration replaced
            // in place); never report less progress than it actually applied.
            appliedThisRun = applyOutcome.AppliedThisRunMigrationIds;
        }

        await RecordAsync(
            state, target, batchIndex, SchoolFleetStep.AppliedActual, headAfter, null, null, ct)
            .ConfigureAwait(false);

        if (applyOutcome is null || !applyOutcome.Succeeded)
        {
            IReadOnlyList<string> errors = applyOutcome?.Errors is { Count: > 0 } applyErrors
                ? applyErrors
                : ["Applying migrations did not report success."];
            string detail = string.Join("; ", errors);
            await RecordAsync(
                state, target, batchIndex, SchoolFleetStep.Failed, headAfter,
                SchoolFleetFailureCodes.ApplyFailed, detail, ct).ConfigureAwait(false);
            return FailedResult(
                target, batchIndex, SchoolFleetFailureCodes.ApplyFailed, headBefore, headAfter,
                appliedThisRun, errors);
        }

        SchoolFleetCompatibilityDecision afterDecision = compatibility.Evaluate(after);
        if (afterDecision.IsBlocked)
        {
            string driftDetail = afterDecision.Detail ?? "Post-apply drift was detected.";
            await RecordAsync(
                state, target, batchIndex, SchoolFleetStep.Blocked, headAfter,
                afterDecision.BlockFailureCode, driftDetail, ct).ConfigureAwait(false);
            return BlockedResult(
                target, batchIndex, afterDecision.BlockFailureCode, headBefore, headAfter,
                appliedThisRun, [driftDetail]);
        }

        if (!string.Equals(headAfter, expectedHead, StringComparison.Ordinal))
        {
            string headDetail =
                $"Post-apply head '{headAfter ?? "(empty)"}' does not match the expected head '{expectedHead}'.";
            await RecordAsync(
                state, target, batchIndex, SchoolFleetStep.Failed, headAfter,
                SchoolFleetFailureCodes.ApplyFailed, headDetail, ct).ConfigureAwait(false);
            return FailedResult(
                target, batchIndex, SchoolFleetFailureCodes.ApplyFailed, headBefore, headAfter,
                appliedThisRun, [headDetail]);
        }

        await RecordAsync(
            state, target, batchIndex, SchoolFleetStep.Probing, headAfter, null,
            "post-migration probe on the expanded schema", ct).ConfigureAwait(false);
        SchoolFleetProbeResult postProbe = await ProbeAsync(state, target, ct).ConfigureAwait(false);
        if (!postProbe.Succeeded)
        {
            return await FailProbeAsync(
                state, target, batchIndex, headBefore, headAfter, appliedThisRun, postProbe, ct).ConfigureAwait(false);
        }

        await RecordAsync(
            state, target, batchIndex, SchoolFleetStep.Completed, headAfter, null,
            restorePointId, ct).ConfigureAwait(false);
        return new SchoolFleetSchoolResult(
            target.TenantId, target.ClusterId, target.DatabaseName, batchIndex,
            SchoolFleetOutcomeKind.Migrated, headBefore, headAfter, appliedThisRun,
            null, []);
    }

    private static async Task<(bool Verified, string? RestorePointId, string? Code, string? Detail)>
        VerifyRestorePointAsync(RunState state, SchoolFleetTarget target, CancellationToken ct)
    {
        if (state.Options.RestorePointVerifier is null)
        {
            return (false, null, SchoolFleetFailureCodes.BackupNotVerified,
                "No restore-point verifier is configured; the school is blocked before its schema changes.");
        }

        SchoolFleetRestorePointResult? result;
        try
        {
            result = await state.Options.RestorePointVerifier.VerifyAsync(target, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return (false, null, SchoolFleetFailureCodes.BackupNotVerified, Sanitize(ex));
        }

        if (result is null)
        {
            return (false, null, SchoolFleetFailureCodes.BackupNotVerified,
                "Restore-point verification returned no result.");
        }

        if (!result.Verified)
        {
            return (false, null, result.ErrorCode ?? SchoolFleetFailureCodes.BackupNotVerified,
                "No verified restore point exists for this school.");
        }

        return (true, result.RestorePointId, null, null);
    }

    private static async Task<SchoolFleetProbeResult> ProbeAsync(
        RunState state,
        SchoolFleetTarget target,
        CancellationToken ct)
    {
        try
        {
            SchoolFleetProbeResult? result =
                await state.Migrator.ProbeReadWriteAsync(target, ct).ConfigureAwait(false);
            return result ?? new SchoolFleetProbeResult(
                false, ["The read/write probe returned no result."]);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new SchoolFleetProbeResult(false, [Sanitize(ex)]);
        }
    }

    private static async Task<SchoolFleetSchoolResult> FailProbeAsync(
        RunState state,
        SchoolFleetTarget target,
        int batchIndex,
        string? headBefore,
        string? headAfter,
        IReadOnlyList<string> appliedThisRun,
        SchoolFleetProbeResult probe,
        CancellationToken ct)
    {
        IReadOnlyList<string> errors = probe.Errors.Count > 0
            ? probe.Errors
            : ["The read/write probe failed."];
        await RecordAsync(
            state, target, batchIndex, SchoolFleetStep.Failed, headAfter,
            SchoolFleetFailureCodes.ProbeFailed, string.Join("; ", errors), ct).ConfigureAwait(false);
        return FailedResult(
            target, batchIndex, SchoolFleetFailureCodes.ProbeFailed, headBefore, headAfter,
            appliedThisRun, errors);
    }

    private static async Task<SchoolFleetSchoolState?> TryInspectAsync(
        RunState state,
        SchoolFleetTarget target,
        CancellationToken ct)
    {
        try
        {
            return await state.Migrator.InspectAsync(target, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
    }

    private static List<string> AppliedThisRun(
        SchoolFleetSchoolState before,
        SchoolFleetSchoolState? after)
    {
        if (after is null)
        {
            return [];
        }

        HashSet<string> beforeSet = new(before.AppliedMigrationIds, StringComparer.Ordinal);
        List<string> applied = [];
        foreach (string migrationId in after.AppliedMigrationIds)
        {
            if (!beforeSet.Contains(migrationId))
            {
                applied.Add(migrationId);
            }
        }

        return applied;
    }

    private static async Task AddPendingAsync(
        RunState state,
        int startIndex,
        string detail,
        CancellationToken ct)
    {
        IReadOnlyList<SchoolFleetTarget> targets = state.Options.Targets;
        for (int i = startIndex; i < targets.Count; i++)
        {
            SchoolFleetTarget target = targets[i];
            int batchIndex = BatchIndexFor(state.Options, i);
            await RecordAsync(
                state, target, batchIndex, SchoolFleetStep.NotStarted, null, null, detail, ct)
                .ConfigureAwait(false);
            state.Results.Add(new SchoolFleetSchoolResult(
                target.TenantId, target.ClusterId, target.DatabaseName, batchIndex,
                SchoolFleetOutcomeKind.Pending, null, null, [], null, []));
        }
    }

    private static async Task RecordAsync(
        RunState state,
        SchoolFleetTarget target,
        int batchIndex,
        SchoolFleetStep step,
        string? actualHead,
        string? failureCode,
        string? detail,
        CancellationToken ct)
    {
        SchoolFleetProgressEntry entry = new(
            state.RunId,
            target.TenantId,
            batchIndex,
            step,
            actualHead,
            failureCode,
            detail,
            state.Clock.GetUtcNow());
        state.Progress.Add(entry);
        if (state.Options.ProgressStore is not null)
        {
            await state.Options.ProgressStore.RecordAsync(entry, ct).ConfigureAwait(false);
        }
    }

    private static bool IsRollbackWindowExhausted(SchoolFleetRunOptions options, TimeProvider clock)
    {
        if (options.RollbackDeadlineUtc is null)
        {
            return false;
        }

        return clock.GetUtcNow() + options.RollbackReserve >= options.RollbackDeadlineUtc.Value;
    }

    private static int BatchIndexFor(SchoolFleetRunOptions options, int index)
    {
        if (!options.PilotFirst)
        {
            return index / options.BatchSize;
        }

        if (index == 0)
        {
            return 0;
        }

        return 1 + ((index - 1) / options.BatchSize);
    }

    private static SchoolFleetSchoolResult FailedResult(
        SchoolFleetTarget target,
        int batchIndex,
        string failureCode,
        string? headBefore,
        string? headAfter,
        IReadOnlyList<string> errors) =>
        FailedResult(target, batchIndex, failureCode, headBefore, headAfter, [], errors);

    private static SchoolFleetSchoolResult FailedResult(
        SchoolFleetTarget target,
        int batchIndex,
        string failureCode,
        string? headBefore,
        string? headAfter,
        IReadOnlyList<string> appliedThisRun,
        IReadOnlyList<string> errors) =>
        new(
            target.TenantId, target.ClusterId, target.DatabaseName, batchIndex,
            SchoolFleetOutcomeKind.Failed, headBefore, headAfter, appliedThisRun,
            failureCode, errors);

    private static SchoolFleetSchoolResult BlockedResult(
        SchoolFleetTarget target,
        int batchIndex,
        string? failureCode,
        string? headBefore,
        IReadOnlyList<string> errors) =>
        BlockedResult(target, batchIndex, failureCode, headBefore, headBefore, [], errors);

    private static SchoolFleetSchoolResult BlockedResult(
        SchoolFleetTarget target,
        int batchIndex,
        string? failureCode,
        string? headBefore,
        string? headAfter,
        IReadOnlyList<string> appliedThisRun,
        IReadOnlyList<string> errors) =>
        new(
            target.TenantId, target.ClusterId, target.DatabaseName, batchIndex,
            SchoolFleetOutcomeKind.Blocked, headBefore, headAfter, appliedThisRun,
            failureCode, errors);

    /// <summary>
    /// Converts an exception to a safe operational detail: SQLSTATE and type name only, never messages
    /// that could contain hosts, database names, or credentials.
    /// </summary>
    internal static string Sanitize(Exception ex)
    {
        ArgumentNullException.ThrowIfNull(ex);
        for (Exception? current = ex; current is not null; current = current.InnerException)
        {
            if (current is PostgresException pg)
            {
                return $"PostgreSQL error {pg.SqlState} during fleet migration.";
            }

            if (current is NpgsqlException npg)
            {
                return $"PostgreSQL failure ({npg.SqlState ?? "unknown"}) during fleet migration.";
            }
        }

        return $"{ex.GetType().Name} during fleet migration.";
    }

    private sealed class RunState
    {
        public required SchoolFleetRunOptions Options { get; init; }

        public required Guid RunId { get; init; }

        public required TimeProvider Clock { get; init; }

        public required ISchoolFleetMigrator Migrator { get; init; }

        public List<SchoolFleetSchoolResult> Results { get; } = [];

        public List<SchoolFleetProgressEntry> Progress { get; } = [];

        public string? StopCode { get; set; }
    }
}
