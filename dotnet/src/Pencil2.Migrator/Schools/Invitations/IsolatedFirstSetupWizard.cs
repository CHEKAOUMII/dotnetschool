namespace Pencil2.Migrator.Schools.Invitations;

/// <summary>
/// Isolated, not activated: the five screens after identity verification in the
/// first-setup wizard (spec §5.2). The identity check itself is the invitation
/// preview, before any of these steps may run.
/// </summary>
public enum IsolatedSetupWizardStep
{
    DocumentIdentity = 0,
    CalendarAndCycles = 1,
    Team = 2,
    Import = 3,
    FinalVerification = 4,
}

public static class IsolatedSetupWizardSteps
{
    public static IReadOnlyList<IsolatedSetupWizardStep> All { get; } =
        Enum.GetValues<IsolatedSetupWizardStep>();

    public static int Count => All.Count;

    public static IsolatedSetupWizardStep? NextAfter(IsolatedSetupWizardStep step) =>
        step == IsolatedSetupWizardStep.FinalVerification ? null : step + 1;
}

/// <summary>
/// Isolated, not activated: immutable wizard progress pinned to exactly one
/// school (tenant id + official school code). Progress of one school must never
/// be applied to another (parallel-acceptance P14-W02).
/// </summary>
public sealed record IsolatedSetupWizardProgress
{
    public IsolatedSetupWizardProgress(
        Guid tenantId,
        string schoolCode,
        IsolatedSetupWizardStep currentStep,
        IEnumerable<IsolatedSetupWizardStep>? completedSteps,
        DateTimeOffset updatedAtUtc,
        bool importDeferred,
        IEnumerable<string>? approvedImportOperationIds)
    {
        if (tenantId == Guid.Empty)
        {
            throw new ArgumentException("A tenant id is required.", nameof(tenantId));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(schoolCode);

        TenantId = tenantId;
        SchoolCode = NormalizeSchoolCode(schoolCode);
        CurrentStep = currentStep;
        CompletedSteps = (completedSteps ?? []).Distinct().Order().ToArray();
        UpdatedAtUtc = updatedAtUtc;
        ImportDeferred = importDeferred;
        ApprovedImportOperationIds = (approvedImportOperationIds ?? [])
            .Select(id => id.Trim())
            .Where(id => id.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
    }

    public Guid TenantId { get; init; }

    /// <summary>Pinned official school code; fixed for the whole wizard run.</summary>
    public string SchoolCode { get; init; }

    public IsolatedSetupWizardStep CurrentStep { get; init; }

    public IReadOnlyList<IsolatedSetupWizardStep> CompletedSteps { get; init; }

    public DateTimeOffset UpdatedAtUtc { get; init; }

    /// <summary>The import step may be deferred; the last approved result stays approved.</summary>
    public bool ImportDeferred { get; init; }

    /// <summary>Approved import operation ids, each recorded at most once.</summary>
    public IReadOnlyList<string> ApprovedImportOperationIds { get; init; }

    public bool IsStepCompleted(IsolatedSetupWizardStep step) =>
        CompletedSteps.Contains(step);

    public static string NormalizeSchoolCode(string schoolCode) =>
        schoolCode.Trim().ToUpperInvariant();

    public bool BelongsTo(Guid tenantId, string schoolCode) =>
        TenantId == tenantId
        && string.Equals(
            SchoolCode,
            NormalizeSchoolCode(schoolCode),
            StringComparison.Ordinal);
}

public enum IsolatedSetupWizardApplyOutcome
{
    Applied = 0,
    AlreadyRecordedBySameOperation = 1,

    /// <summary>Tenant or pinned school code does not match the stored progress.</summary>
    RejectedSchoolMismatch = 2,

    /// <summary>The requested step is ahead of the current step (no skipping).</summary>
    RejectedOutOfOrder = 3,
}

public sealed record IsolatedSetupWizardResult(
    IsolatedSetupWizardApplyOutcome Outcome,
    IsolatedSetupWizardProgress? Progress);

/// <summary>
/// Isolated, not activated: in-memory wizard-progress store keyed strictly by
/// school. It models "progress is saved inside the target school only, resume
/// reloads what exists, the school code stays pinned" (spec §5.2,
/// P14-W01/W02) without touching identity settings, users or imports.
/// </summary>
public sealed class IsolatedSetupWizardStateService
{
    private readonly object _gate = new();
    private readonly Dictionary<Guid, IsolatedSetupWizardProgress> _byTenant = [];

    public IsolatedSetupWizardResult TryStartOrResume(
        Guid tenantId,
        string schoolCode,
        DateTimeOffset nowUtc)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolCode);
        lock (_gate)
        {
            if (_byTenant.TryGetValue(tenantId, out IsolatedSetupWizardProgress? existing))
            {
                return existing.BelongsTo(tenantId, schoolCode)
                    ? new IsolatedSetupWizardResult(IsolatedSetupWizardApplyOutcome.Applied, existing)
                    : new IsolatedSetupWizardResult(
                        IsolatedSetupWizardApplyOutcome.RejectedSchoolMismatch, existing);
            }

            var created = new IsolatedSetupWizardProgress(
                tenantId,
                schoolCode,
                IsolatedSetupWizardStep.DocumentIdentity,
                completedSteps: null,
                nowUtc,
                importDeferred: false,
                approvedImportOperationIds: null);
            _byTenant[tenantId] = created;
            return new IsolatedSetupWizardResult(IsolatedSetupWizardApplyOutcome.Applied, created);
        }
    }

    /// <summary>
    /// Applies candidate progress only when both the session tenant and the
    /// pinned school code match the stored progress (or no progress exists yet).
    /// A foreign school's progress is rejected and the stored progress stands.
    /// </summary>
    public IsolatedSetupWizardResult TrySaveProgress(
        Guid sessionTenantId,
        string sessionSchoolCode,
        IsolatedSetupWizardProgress candidate,
        DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionSchoolCode);

        lock (_gate)
        {
            if (candidate.TenantId != sessionTenantId || !candidate.BelongsTo(sessionTenantId, sessionSchoolCode))
            {
                return RejectedLocked(sessionTenantId);
            }

            if (_byTenant.TryGetValue(sessionTenantId, out IsolatedSetupWizardProgress? existing)
                && !existing.BelongsTo(sessionTenantId, candidate.SchoolCode))
            {
                return new IsolatedSetupWizardResult(
                    IsolatedSetupWizardApplyOutcome.RejectedSchoolMismatch, existing);
            }

            IsolatedSetupWizardProgress saved = candidate with { UpdatedAtUtc = nowUtc };
            _byTenant[sessionTenantId] = saved;
            return new IsolatedSetupWizardResult(IsolatedSetupWizardApplyOutcome.Applied, saved);
        }
    }

    public IsolatedSetupWizardProgress? Load(Guid tenantId, string schoolCode)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolCode);
        lock (_gate)
        {
            return _byTenant.TryGetValue(tenantId, out IsolatedSetupWizardProgress? stored)
                && stored.BelongsTo(tenantId, schoolCode)
                    ? stored
                    : null;
        }
    }

    /// <summary>
    /// Completes the current step (or re-completes an earlier one) and resumes at
    /// the next unfinished screen. Steps cannot be skipped.
    /// </summary>
    public IsolatedSetupWizardResult TryCompleteStep(
        Guid tenantId,
        string schoolCode,
        IsolatedSetupWizardStep step,
        DateTimeOffset nowUtc)
    {
        lock (_gate)
        {
            if (!_byTenant.TryGetValue(tenantId, out IsolatedSetupWizardProgress? stored)
                || !stored.BelongsTo(tenantId, schoolCode))
            {
                return RejectedLocked(tenantId);
            }

            if (!stored.IsStepCompleted(step) && step != stored.CurrentStep)
            {
                return new IsolatedSetupWizardResult(
                    IsolatedSetupWizardApplyOutcome.RejectedOutOfOrder, stored);
            }

            List<IsolatedSetupWizardStep> completed = stored.CompletedSteps.ToList();
            if (!completed.Contains(step))
            {
                completed.Add(step);
            }

            IsolatedSetupWizardStep current = stored.CurrentStep;
            while (current is not IsolatedSetupWizardStep.FinalVerification
                && completed.Contains(current))
            {
                current = IsolatedSetupWizardSteps.NextAfter(current)!.Value;
            }

            IsolatedSetupWizardProgress updated = stored with
            {
                CompletedSteps = completed.Order().ToArray(),
                CurrentStep = current,
                UpdatedAtUtc = nowUtc,
            };
            _byTenant[tenantId] = updated;
            return new IsolatedSetupWizardResult(IsolatedSetupWizardApplyOutcome.Applied, updated);
        }
    }

    /// <summary>Defers the import step; completion of that screen does not approve any import.</summary>
    public IsolatedSetupWizardResult TryDeferImport(
        Guid tenantId,
        string schoolCode,
        DateTimeOffset nowUtc)
    {
        lock (_gate)
        {
            if (!_byTenant.TryGetValue(tenantId, out IsolatedSetupWizardProgress? stored)
                || !stored.BelongsTo(tenantId, schoolCode))
            {
                return RejectedLocked(tenantId);
            }

            List<IsolatedSetupWizardStep> completed = stored.CompletedSteps.ToList();
            if (!completed.Contains(IsolatedSetupWizardStep.Import))
            {
                completed.Add(IsolatedSetupWizardStep.Import);
            }

            IsolatedSetupWizardStep current = stored.CurrentStep == IsolatedSetupWizardStep.Import
                ? IsolatedSetupWizardStep.FinalVerification
                : stored.CurrentStep;
            IsolatedSetupWizardProgress updated = stored with
            {
                CompletedSteps = completed.Order().ToArray(),
                CurrentStep = current,
                ImportDeferred = true,
                UpdatedAtUtc = nowUtc,
            };
            _byTenant[tenantId] = updated;
            return new IsolatedSetupWizardResult(IsolatedSetupWizardApplyOutcome.Applied, updated);
        }
    }

    /// <summary>
    /// Records an approved import operation exactly once: repeating the same
    /// operation id is an idempotent no-op, never a duplicate approval.
    /// </summary>
    public IsolatedSetupWizardResult TryRecordApprovedImportOperation(
        Guid tenantId,
        string schoolCode,
        string importOperationId,
        DateTimeOffset nowUtc)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(importOperationId);
        string operationId = importOperationId.Trim();

        lock (_gate)
        {
            if (!_byTenant.TryGetValue(tenantId, out IsolatedSetupWizardProgress? stored)
                || !stored.BelongsTo(tenantId, schoolCode))
            {
                return RejectedLocked(tenantId);
            }

            if (stored.ApprovedImportOperationIds.Contains(operationId, StringComparer.Ordinal))
            {
                return new IsolatedSetupWizardResult(
                    IsolatedSetupWizardApplyOutcome.AlreadyRecordedBySameOperation, stored);
            }

            IsolatedSetupWizardProgress updated = stored with
            {
                ApprovedImportOperationIds = stored.ApprovedImportOperationIds
                    .Append(operationId)
                    .ToArray(),
                UpdatedAtUtc = nowUtc,
            };
            _byTenant[tenantId] = updated;
            return new IsolatedSetupWizardResult(IsolatedSetupWizardApplyOutcome.Applied, updated);
        }
    }

    private IsolatedSetupWizardResult RejectedLocked(Guid tenantId) =>
        new(
            IsolatedSetupWizardApplyOutcome.RejectedSchoolMismatch,
            _byTenant.TryGetValue(tenantId, out IsolatedSetupWizardProgress? stored) ? stored : null);
}
