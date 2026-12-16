using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Pencil2.Server.DirectorLicensing;

/// <summary>Backup-target classification for the (separately owned) backup discovery step.</summary>
internal enum DirectorArchiveBackupClassification
{
    /// <summary>The target exists (or is a live valid archive generation) and must be backed up.</summary>
    Included = 0,

    /// <summary>The generation is proven operationally deleted / backup-expired, so excluding it is legitimate.</summary>
    ExcludedProvenDeleted = 1,

    /// <summary>The target is missing but no proven deletion exists. This is an explicit error, never a silent skip.</summary>
    MissingLiveTarget = 2,
}

/// <summary>
/// Pure archive-lifecycle rules (contracts sections 5-9): the 90 x 24h deadline, strict-before
/// claim proofs, effective (computed) overdue display, hold resume destinations, generic
/// eligibility evaluation, backup-target classification and the deterministic generation-scoped
/// purge plan. No database access lives here, so every boundary can be tested without PostgreSQL.
/// </summary>
internal static class DirectorArchiveRules
{
    /// <summary>Approved archive retention: exactly 90 x 24 hours from the fixed cutoff (not calendar months).</summary>
    internal static readonly TimeSpan RetentionPeriod = TimeSpan.FromHours(90 * 24);

    /// <summary>Purge item kinds of one archive generation manifest (logical scopes, resolved by the external executor).</summary>
    internal static readonly string[] PurgeItemKinds = ["school-database", "documents", "temp-files", "search-index"];

    internal static DateTimeOffset ComputePurgeAt(DateTimeOffset cutoffUtc) =>
        cutoffUtc.ToUniversalTime().Add(RetentionPeriod);

    /// <summary>A claim proof is in time only strictly before the deadline; the deadline instant itself is already too late.</summary>
    internal static bool IsProofInTime(DateTimeOffset provenAtUtc, DateTimeOffset purgeAtUtc) =>
        provenAtUtc.ToUniversalTime() < purgeAtUtc.ToUniversalTime();

    /// <summary>
    /// Display status derived from the stored status (contracts section 8: an overdue state must
    /// be shown from its due time even before the worker runs). Storage is only changed by the
    /// sweep; this never claims a deletion happened.
    /// </summary>
    internal static string EffectiveStatus(string storedStatus, DateTimeOffset purgeAtUtc, DateTimeOffset nowUtc, bool purgeExecutionEnabled)
    {
        DateTimeOffset now = nowUtc.ToUniversalTime();
        DateTimeOffset purgeAt = purgeAtUtc.ToUniversalTime();
        if (now < purgeAt)
        {
            return storedStatus;
        }

        return storedStatus switch
        {
            // Sealed past its deadline with no reservation is due for purge; with execution
            // disabled it is already display-overdue. The stored row still says Sealed until
            // the sweep persists the transition.
            DirectorArchiveStatuses.Sealed => purgeExecutionEnabled
                ? DirectorArchiveStatuses.PurgePending
                : DirectorArchiveStatuses.PurgeOverdue,
            DirectorArchiveStatuses.PurgePending => purgeExecutionEnabled
                ? DirectorArchiveStatuses.PurgePending
                : DirectorArchiveStatuses.PurgeOverdue,
            _ => storedStatus,
        };
    }

    /// <summary>True when the archive purge deadline has been reached (the instant itself is due, not before).</summary>
    internal static bool IsPurgeDue(DateTimeOffset purgeAtUtc, DateTimeOffset nowUtc) =>
        nowUtc.ToUniversalTime() >= purgeAtUtc.ToUniversalTime();

    /// <summary>An overdue hold review stays a hold: this only reports lateness, it never releases or extends anything.</summary>
    internal static bool IsReviewOverdue(DateTimeOffset reviewDueAtUtc, DateTimeOffset nowUtc) =>
        nowUtc.ToUniversalTime() > reviewDueAtUtc.ToUniversalTime();

    /// <summary>
    /// Destination after an owner releases a hold (contracts section 7, Hold row): a proven prior
    /// claim resumes as Reserved, an incomplete copy resumes as Archiving, otherwise Sealed before
    /// the deadline and purge-due after it. Evidence created after the deadline never becomes a
    /// new right here because a reservation can only exist through a claim row.
    /// </summary>
    internal static string ResumeStatusAfterHold(Guid? claimId, string? manifestRef, DateTimeOffset nowUtc, DateTimeOffset purgeAtUtc)
    {
        if (claimId is not null)
        {
            return DirectorArchiveStatuses.Reserved;
        }

        if (string.IsNullOrWhiteSpace(manifestRef))
        {
            return DirectorArchiveStatuses.Archiving;
        }

        return IsPurgeDue(purgeAtUtc, nowUtc)
            ? DirectorArchiveStatuses.PurgePending
            : DirectorArchiveStatuses.Sealed;
    }

    /// <summary>
    /// Claim eligibility (contracts sections 5-7 and spec section 6): a Verified assignment covering
    /// the assignment proof instant, a Paid licence covering the licence proof instant at the exact
    /// payload revision, and both proofs strictly before the purge deadline. Trial and Grant balance
    /// kinds never qualify. Returns a stable reason code.
    /// </summary>
    internal static (bool Eligible, string ReasonCode) EvaluateEligibility(
        DirectorArchiveEligibilitySnapshot snapshot,
        Guid expectedDirectorId,
        Guid expectedTenantId,
        long expectedLicenseRevision,
        DateTimeOffset assignmentProvenAtUtc,
        DateTimeOffset licenseProvenAtUtc,
        DateTimeOffset purgeAtUtc)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        if (!IsProofInTime(assignmentProvenAtUtc, purgeAtUtc) || !IsProofInTime(licenseProvenAtUtc, purgeAtUtc))
        {
            return (false, DirectorArchiveReasonCodes.ProofAtOrAfterDeadline);
        }

        if (snapshot.DirectorId != expectedDirectorId
            || snapshot.TenantId != expectedTenantId
            || !string.Equals(snapshot.AssignmentStatus, "Verified", StringComparison.Ordinal)
            || !Covers(snapshot.AssignmentStartsAtUtc, snapshot.AssignmentEndsAtUtc, assignmentProvenAtUtc))
        {
            return (false, DirectorArchiveReasonCodes.AssignmentNotVerifiedAtProof);
        }

        if (!string.Equals(snapshot.LicenseKind, "Paid", StringComparison.Ordinal)
            || !Covers(snapshot.LicenseStartsAtUtc, snapshot.LicenseEndsAtUtc, licenseProvenAtUtc))
        {
            return (false, DirectorArchiveReasonCodes.LicenseNotPaidActiveAtProof);
        }

        if (snapshot.LicenseRevision != expectedLicenseRevision)
        {
            return (false, DirectorArchiveReasonCodes.LicenseRevisionMismatch);
        }

        return (true, DirectorArchiveReasonCodes.Applied);
    }

    /// <summary>
    /// Restore-time recheck of a reservation (contracts section 7, Reserved -> Restoring): the
    /// assignment must still be Verified and the licence still Paid and covering <paramref name="nowUtc"/>.
    /// </summary>
    internal static (bool Eligible, string ReasonCode) EvaluateRestoreEligibility(
        DirectorArchiveEligibilitySnapshot snapshot,
        Guid expectedDirectorId,
        Guid expectedTenantId,
        DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        if (snapshot.DirectorId != expectedDirectorId
            || snapshot.TenantId != expectedTenantId
            || !string.Equals(snapshot.AssignmentStatus, "Verified", StringComparison.Ordinal)
            || !Covers(snapshot.AssignmentStartsAtUtc, snapshot.AssignmentEndsAtUtc, nowUtc)
            || !string.Equals(snapshot.LicenseKind, "Paid", StringComparison.Ordinal)
            || !Covers(snapshot.LicenseStartsAtUtc, snapshot.LicenseEndsAtUtc, nowUtc))
        {
            return (false, DirectorArchiveReasonCodes.EntitlementConflictAtRestore);
        }

        return (true, DirectorArchiveReasonCodes.Applied);
    }

    private static bool Covers(DateTimeOffset? startsAtUtc, DateTimeOffset? endsAtUtc, DateTimeOffset instantUtc)
    {
        DateTimeOffset instant = instantUtc.ToUniversalTime();
        if (startsAtUtc is null)
        {
            return false;
        }

        if (startsAtUtc.Value.ToUniversalTime() > instant)
        {
            return false;
        }

        return endsAtUtc is null || instant < endsAtUtc.Value.ToUniversalTime();
    }

    /// <summary>
    /// Backup discovery classification (contracts section 9, V31): a generation may be excluded
    /// only when its deletion is proven in the registry; a missing live target is always an
    /// explicit error and is never silently skipped.
    /// </summary>
    internal static DirectorArchiveBackupClassification ClassifyBackupTarget(string storedStatus, bool targetExists)
    {
        if (string.Equals(storedStatus, DirectorArchiveStatuses.OperationallyDeleted, StringComparison.Ordinal)
            || string.Equals(storedStatus, DirectorArchiveStatuses.BackupExpiryVerified, StringComparison.Ordinal))
        {
            return DirectorArchiveBackupClassification.ExcludedProvenDeleted;
        }

        return targetExists
            ? DirectorArchiveBackupClassification.Included
            : DirectorArchiveBackupClassification.MissingLiveTarget;
    }

    /// <summary>Deterministic plan identity for one archive generation + manifest; replaying a dry run yields the same plan id.</summary>
    internal static string ComputePlanId(Guid archiveId, Guid tenantId, long generation, string manifestRef)
    {
        string material = string.Create(
            CultureInfo.InvariantCulture,
            $"{archiveId:N}|{tenantId:N}|{generation}|{manifestRef}");
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(material));
        return Convert.ToHexStringLower(hash);
    }

    /// <summary>Logical scope key of one purge item. Physical resolution (database name, storage path) is the executor's job.</summary>
    internal static string BuildItemRef(Guid tenantId, long generation, string manifestRef, string kind) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"{kind}:{tenantId:N}:g{generation}:{manifestRef}");

    /// <summary>All logical items of one generation's dry-run plan, in stable kind order.</summary>
    internal static IReadOnlyList<DirectorArchivePurgeItem> BuildPurgeItems(
        Guid tenantId, long generation, string manifestRef)
    {
        var items = new List<DirectorArchivePurgeItem>(PurgeItemKinds.Length);
        foreach (string kind in PurgeItemKinds)
        {
            items.Add(new DirectorArchivePurgeItem(
                kind,
                BuildItemRef(tenantId, generation, manifestRef, kind),
                "Pending"));
        }

        return items;
    }

    /// <summary>One candidate successor assignment + license evaluated during sweep or pre-purge recheck.</summary>
    internal sealed record DeadlineSuccessorCandidate(
        DirectorArchiveEligibilitySnapshot Eligibility,
        DateTimeOffset AssignmentProvenAtUtc,
        DateTimeOffset LicenseProvenAtUtc,
        bool AlreadyClaimedElsewhere);

    internal enum DeadlineDispositionKind
    {
        NoChange = 0,
        Reserve = 1,
        Hold = 2,
        PurgeDue = 3,
    }

    internal sealed record DeadlineDisposition(
        DeadlineDispositionKind Kind,
        string ReasonCode,
        DeadlineSuccessorCandidate? MatchedSuccessor = null);

    /// <summary>
    /// Evaluates a <c>Sealed</c> archive under lock against proven pre-deadline successor rights,
    /// unsettled payments, pending pre-deadline requests, and the fixed <c>cutoff + 90 * 24h</c>
    /// deadline. A proven pre-deadline right auto-reserves even when the worker runs late;
    /// unsettled payments or pending pre-deadline requests hold for owner review.
    /// </summary>
    internal static DeadlineDisposition EvaluateDeadlineDisposition(
        DirectorArchiveSnapshot archive,
        DateTimeOffset nowUtc,
        IReadOnlyList<DeadlineSuccessorCandidate> candidates,
        bool hasPendingPreDeadlinePayment,
        bool hasPendingPreDeadlineRequest)
    {
        ArgumentNullException.ThrowIfNull(archive);
        ArgumentNullException.ThrowIfNull(candidates);

        if (archive.PurgeAtUtc.ToUniversalTime() != ComputePurgeAt(archive.CutoffUtc))
        {
            return new DeadlineDisposition(
                DeadlineDispositionKind.Hold,
                DirectorArchiveReasonCodes.ManifestOrGenerationMismatch);
        }

        var eligible = new List<DeadlineSuccessorCandidate>();
        foreach (DeadlineSuccessorCandidate candidate in candidates)
        {
            if (candidate.AlreadyClaimedElsewhere)
            {
                continue;
            }

            (bool ok, _) = EvaluateEligibility(
                candidate.Eligibility,
                candidate.Eligibility.DirectorId,
                archive.TenantId,
                candidate.Eligibility.LicenseRevision ?? 0,
                candidate.AssignmentProvenAtUtc,
                candidate.LicenseProvenAtUtc,
                archive.PurgeAtUtc);
            if (ok)
            {
                eligible.Add(candidate);
            }
        }

        if (eligible.Count > 1)
        {
            return new DeadlineDisposition(
                DeadlineDispositionKind.Hold,
                DirectorArchiveReasonCodes.PreDeadlineRightRequiresReview);
        }

        if (eligible.Count == 1)
        {
            return new DeadlineDisposition(
                DeadlineDispositionKind.Reserve,
                DirectorArchiveReasonCodes.Applied,
                eligible[0]);
        }

        if (!IsPurgeDue(archive.PurgeAtUtc, nowUtc))
        {
            return new DeadlineDisposition(
                DeadlineDispositionKind.NoChange,
                DirectorArchiveReasonCodes.Applied);
        }

        if (hasPendingPreDeadlinePayment)
        {
            return new DeadlineDisposition(
                DeadlineDispositionKind.Hold,
                DirectorArchiveReasonCodes.UnsettledPayment);
        }

        if (hasPendingPreDeadlineRequest)
        {
            return new DeadlineDisposition(
                DeadlineDispositionKind.Hold,
                DirectorArchiveReasonCodes.PendingPreDeadlineRequest);
        }

        return new DeadlineDisposition(
            DeadlineDispositionKind.PurgeDue,
            DirectorArchiveReasonCodes.Applied);
    }

    /// <summary>
    /// Re-evaluates a <c>PurgePending</c> or <c>PurgeOverdue</c> archive inside the purge transaction
    /// before any deletion begins. Any pre-deadline proven right, unsettled payment, pending request,
    /// or deadline mismatch blocks deletion and moves the archive to <c>Hold</c>.
    /// </summary>
    internal static (bool CanPurge, string ReasonCode, bool ShouldHold) EvaluatePrePurgeRecheck(
        DirectorArchiveSnapshot archive,
        DateTimeOffset nowUtc,
        bool hasOpenHold,
        bool hasActiveClaim,
        IReadOnlyList<DeadlineSuccessorCandidate> candidates,
        bool hasPendingPreDeadlinePayment,
        bool hasPendingPreDeadlineRequest)
    {
        ArgumentNullException.ThrowIfNull(archive);
        ArgumentNullException.ThrowIfNull(candidates);

        if (hasOpenHold || hasActiveClaim || archive.ClaimId is not null)
        {
            return (false, DirectorArchiveReasonCodes.InvalidStatusTransition, ShouldHold: false);
        }

        if (archive.PurgeAtUtc.ToUniversalTime() != ComputePurgeAt(archive.CutoffUtc))
        {
            return (false, DirectorArchiveReasonCodes.ManifestOrGenerationMismatch, ShouldHold: true);
        }

        if (!IsPurgeDue(archive.PurgeAtUtc, nowUtc))
        {
            return (false, DirectorArchiveReasonCodes.PurgeDeadlineNotReached, ShouldHold: false);
        }

        DeadlineDisposition disposition = EvaluateDeadlineDisposition(
            archive,
            nowUtc,
            candidates,
            hasPendingPreDeadlinePayment,
            hasPendingPreDeadlineRequest);
        return disposition.Kind switch
        {
            DeadlineDispositionKind.PurgeDue => (true, DirectorArchiveReasonCodes.Applied, ShouldHold: false),
            DeadlineDispositionKind.Reserve => (false, DirectorArchiveReasonCodes.PreDeadlineRightRequiresReview, ShouldHold: true),
            DeadlineDispositionKind.Hold => (false, disposition.ReasonCode, ShouldHold: true),
            _ => (false, DirectorArchiveReasonCodes.InvalidStatusTransition, ShouldHold: false),
        };
    }
}
