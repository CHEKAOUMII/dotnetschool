// V23 (slices of stages 09/15): scheduled director-licensing reminders and
// durable outbox delivery. Thresholds are exact 24-hour offsets from the
// stored deadline instant (licence: 7d, 3d, last day; archive purge: 30d,
// 7d, last day) -- the test-scenario durations of contracts.md section 8,
// not calendar-day arithmetic. All instants are UTC from the injected
// TimeProvider; the worker never trusts a local clock.
//
// A planned notification carries no school, student, staff or contact
// content: only recipient id, kind, source id/version, threshold and the
// deadline instant. Licence/archive decisions are written by their owning
// units (09/15) in the decision transaction (see
// DirectorNotificationOutboxWriter); this unit only plans the threshold
// series, cancels superseded series on renewal, and delivers due rows.
using System.Globalization;

namespace Pencil2.Server.DirectorLicensing;

/// <summary>Outbox delivery statuses stored in <c>director.outbox.status</c> (case-sensitive).</summary>
internal static class DirectorNotificationStatuses
{
    internal const string Pending = "Pending";
    internal const string Claimed = "Claimed";
    internal const string Delivered = "Delivered";
    internal const string Failed = "Failed";
    internal const string Cancelled = "Cancelled";
}

/// <summary>Source kinds a threshold series can hang off (case-sensitive).</summary>
internal static class DirectorNotificationSourceKinds
{
    internal const string License = "License";
    internal const string Archive = "Archive";

    internal static bool IsKnown(string? sourceKind) =>
        string.Equals(sourceKind, License, StringComparison.Ordinal)
        || string.Equals(sourceKind, Archive, StringComparison.Ordinal);
}

/// <summary>
/// Notification kinds for threshold reminders (case-sensitive). The 1-day
/// threshold is the "last day" alert: due one day before the deadline, and
/// the only alert still useful inside the final day.
/// </summary>
internal static class DirectorNotificationKinds
{
    internal const string License7Days = "license.reminder.7d";
    internal const string License3Days = "license.reminder.3d";
    internal const string LicenseLastDay = "license.reminder.lastday";
    internal const string Archive30Days = "archive.reminder.30d";
    internal const string Archive7Days = "archive.reminder.7d";
    internal const string ArchiveLastDay = "archive.reminder.lastday";

    internal const string SubscriptionRequestApproved = "SubscriptionRequestApproved";
    internal const string SubscriptionRequestRejected = "SubscriptionRequestRejected";
    internal const string SubscriptionRequestNeedsInfo = "SubscriptionRequestNeedsInfo";
    internal const string SubscriptionRequestResubmitted = "SubscriptionRequestResubmitted";
    internal const string TransferConfirmed = "TransferConfirmed";
    internal const string TransferRejected = "TransferRejected";
    internal const string TransferCompleted = "TransferCompleted";
    internal const string SecurityChanged = "SecurityChanged";
    internal const string ManualRecoveryRequested = "ManualRecoveryRequested";
    internal const string ArchiveHoldOverdue = "archive.hold.overdue";
    internal const string ArchiveHoldEscalation = "archive.hold.escalation";

    internal static bool IsHoldEscalationKind(string? kind) =>
        string.Equals(kind, ArchiveHoldOverdue, StringComparison.Ordinal)
        || string.Equals(kind, ArchiveHoldEscalation, StringComparison.Ordinal);

    internal static bool IsOwnerRecipientKind(string? kind) =>
        string.Equals(kind, SubscriptionRequestResubmitted, StringComparison.Ordinal)
        || IsHoldEscalationKind(kind);

    internal static bool IsDeliverableNonThresholdKind(string? kind) =>
        string.Equals(kind, SubscriptionRequestApproved, StringComparison.Ordinal)
        || string.Equals(kind, SubscriptionRequestRejected, StringComparison.Ordinal)
        || string.Equals(kind, SubscriptionRequestNeedsInfo, StringComparison.Ordinal)
        || string.Equals(kind, SubscriptionRequestResubmitted, StringComparison.Ordinal)
        || string.Equals(kind, TransferConfirmed, StringComparison.Ordinal)
        || string.Equals(kind, TransferRejected, StringComparison.Ordinal)
        || string.Equals(kind, TransferCompleted, StringComparison.Ordinal)
        || string.Equals(kind, SecurityChanged, StringComparison.Ordinal)
        || string.Equals(kind, ManualRecoveryRequested, StringComparison.Ordinal)
        || IsHoldEscalationKind(kind);

    internal static string ForThreshold(string sourceKind, int thresholdDays) => sourceKind switch
    {
        DirectorNotificationSourceKinds.License => thresholdDays switch
        {
            7 => License7Days,
            3 => License3Days,
            1 => LicenseLastDay,
            _ => throw new ArgumentOutOfRangeException(nameof(thresholdDays), thresholdDays, "Unknown licence threshold."),
        },
        DirectorNotificationSourceKinds.Archive => thresholdDays switch
        {
            30 => Archive30Days,
            7 => Archive7Days,
            1 => ArchiveLastDay,
            _ => throw new ArgumentOutOfRangeException(nameof(thresholdDays), thresholdDays, "Unknown archive threshold."),
        },
        _ => throw new ArgumentOutOfRangeException(nameof(sourceKind), sourceKind, "Unknown notification source kind."),
    };
}

/// <summary>Threshold days per source kind, most distant first (exact 24-hour offsets).</summary>
internal static class DirectorNotificationThresholds
{
    internal static readonly int[] LicenseDays = [7, 3, 1];
    internal static readonly int[] ArchiveDays = [30, 7, 1];

    internal static int[] ForSource(string sourceKind) => sourceKind switch
    {
        DirectorNotificationSourceKinds.License => LicenseDays,
        DirectorNotificationSourceKinds.Archive => ArchiveDays,
        _ => throw new ArgumentOutOfRangeException(nameof(sourceKind), sourceKind, "Unknown notification source kind."),
    };
}

/// <summary>
/// One planned threshold notification, ready to persist as an outbox row.
/// <see cref="DedupKey"/> is stable for (source, source version, threshold):
/// re-planning the same series is a no-op in the store, and a renewal that
/// bumps the licence revision plans a fresh series while the old pending
/// series is cancelled by version.
/// </summary>
internal sealed record DirectorNotificationPlan(
    string DedupKey,
    string Kind,
    Guid RecipientId,
    DateTimeOffset DueAtUtc,
    DateTimeOffset DeadlineUtc,
    string SourceKind,
    Guid SourceId,
    long SourceVersion,
    int ThresholdDays);

/// <summary>
/// One deadline source the scheduler expands into a threshold series. For a
/// licence the source id is the director id and the version is the licence
/// revision; for an archive the source id is the archive id and the version
/// is the archive generation (stable across hold/release transitions that
/// keep the same purge instant). <see cref="RecipientId"/> is the director
/// for licence reminders; for archives it is the verified successor, or the
/// platform owner when no successor exists (resolved by stage 15).
/// </summary>
internal sealed record DirectorNotificationSource(
    string SourceKind,
    Guid SourceId,
    Guid RecipientId,
    long SourceVersion,
    DateTimeOffset DeadlineUtc);

/// <summary>
/// Message handed to the pluggable sender. Carries the stable outbox id and
/// dedup key as the provider idempotency key, and no school/contact content.
/// </summary>
internal sealed record DirectorNotificationMessage(
    Guid OutboxId,
    string DedupKey,
    Guid RecipientId,
    string Kind,
    DateTimeOffset? DeadlineUtc,
    string SourceKind,
    Guid SourceId,
    long SourceVersion,
    int ThresholdDays,
    int Attempt);

/// <summary>One leased outbox row handed to a single delivery attempt.</summary>
internal sealed record DirectorNotificationClaim(
    Guid Id,
    string DedupKey,
    Guid RecipientId,
    string Kind,
    DateTimeOffset DueAtUtc,
    DateTimeOffset? DeadlineUtc,
    string SourceKind,
    Guid SourceId,
    long SourceVersion,
    int ThresholdDays,
    int Attempts,
    Guid ClaimToken,
    DateTimeOffset ClaimExpiresAtUtc);

/// <summary>Outcome of recording one failed delivery attempt.</summary>
internal enum DirectorNotificationFailureOutcome
{
    RetryScheduled = 0,
    DeadLettered = 1,
    LeaseLost = 2,
}

/// <summary>Counts from one delivery tick. No recipient or content is included.</summary>
internal sealed record DirectorNotificationDeliverySummary(
    bool Enabled,
    int Claimed,
    int Delivered,
    int Retried,
    int DeadLettered,
    int Cancelled,
    int LeaseLost);

/// <summary>Counts from one planning tick. No recipient or content is included.</summary>
internal sealed record DirectorNotificationPlanningSummary(
    bool Enabled,
    int Sources,
    int Planned,
    int Enqueued,
    int Cancelled);

/// <summary>Combined counts from one hosted-worker cycle.</summary>
internal sealed record DirectorNotificationCycleSummary(
    DirectorNotificationPlanningSummary Planning,
    DirectorNotificationDeliverySummary Delivery);

/// <summary>
/// Pure threshold planning (V23): expand one deadline into its reminder
/// series with missed-threshold catch-up. Thresholds already due keep only
/// the nearest useful one (smallest remaining offset); older missed
/// thresholds are skipped instead of bursting. Once the deadline itself has
/// passed nothing is planned -- a late "expires soon" alert is stale.
/// </summary>
internal static class DirectorNotificationPlanner
{
    internal static IReadOnlyList<DirectorNotificationPlan> Plan(DirectorNotificationSource source, DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (!DirectorNotificationSourceKinds.IsKnown(source.SourceKind))
        {
            throw new ArgumentOutOfRangeException(nameof(source), source.SourceKind, "Unknown notification source kind.");
        }

        if (source.RecipientId == Guid.Empty || source.SourceId == Guid.Empty || source.SourceVersion < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(source), "Source id, recipient id and a non-negative source version are required.");
        }

        DateTimeOffset now = nowUtc.ToUniversalTime();
        DateTimeOffset deadline = source.DeadlineUtc.ToUniversalTime();
        if (deadline <= now)
        {
            return [];
        }

        int[] thresholds = DirectorNotificationThresholds.ForSource(source.SourceKind);
        int? nearestDueThreshold = null;
        var futureThresholds = new List<int>();
        foreach (int days in thresholds)
        {
            DateTimeOffset dueAt = deadline.AddDays(-days);
            if (dueAt <= now)
            {
                // Missed (or exactly due) thresholds collapse to the nearest
                // useful alert: the smallest offset still due.
                if (nearestDueThreshold is null || days < nearestDueThreshold.Value)
                {
                    nearestDueThreshold = days;
                }
            }
            else
            {
                futureThresholds.Add(days);
            }
        }

        var plans = new List<DirectorNotificationPlan>(thresholds.Length);
        if (nearestDueThreshold is int dueDays)
        {
            plans.Add(CreatePlan(source, dueDays, deadline));
        }

        foreach (int days in futureThresholds)
        {
            plans.Add(CreatePlan(source, days, deadline));
        }

        plans.Sort(static (left, right) => left.DueAtUtc.CompareTo(right.DueAtUtc));
        return plans;
    }

    /// <summary>Licence series for one director: 7d, 3d and last day before the licence ends.</summary>
    internal static IReadOnlyList<DirectorNotificationPlan> PlanLicenseReminders(
        DateTimeOffset nowUtc, Guid directorId, long licenseRevision, DateTimeOffset licenseEndsAtUtc) =>
        Plan(new DirectorNotificationSource(
            DirectorNotificationSourceKinds.License, directorId, directorId, licenseRevision, licenseEndsAtUtc), nowUtc);

    /// <summary>Archive series for one recipient: 30d, 7d and last day before the purge instant.</summary>
    internal static IReadOnlyList<DirectorNotificationPlan> PlanArchiveReminders(
        DateTimeOffset nowUtc, Guid archiveId, Guid recipientId, long generation, DateTimeOffset purgeAtUtc) =>
        Plan(new DirectorNotificationSource(
            DirectorNotificationSourceKinds.Archive, archiveId, recipientId, generation, purgeAtUtc), nowUtc);

    /// <summary>
    /// Stable idempotent dedup key for one threshold of one source version.
    /// The licence revision is part of the key so a renewal (new revision,
    /// new deadline) never collides with the superseded series; the archive
    /// generation and recipient are part of the key so a new generation starts
    /// fresh and both owner and verified successor can be alerted independently.
    /// </summary>
    internal static string DedupKey(string sourceKind, Guid sourceId, long sourceVersion, int thresholdDays) =>
        DedupKey(sourceKind, sourceId, sourceVersion, thresholdDays, Guid.Empty);

    internal static string DedupKey(
        string sourceKind, Guid sourceId, long sourceVersion, int thresholdDays, Guid recipientId) =>
        sourceKind switch
        {
            DirectorNotificationSourceKinds.License => string.Create(
                CultureInfo.InvariantCulture, $"license-reminder:{sourceId:D}:{sourceVersion}:{thresholdDays}"),
            DirectorNotificationSourceKinds.Archive => recipientId == Guid.Empty
                ? string.Create(CultureInfo.InvariantCulture, $"archive-reminder:{sourceId:D}:{sourceVersion}:{thresholdDays}")
                : string.Create(CultureInfo.InvariantCulture, $"archive-reminder:{sourceId:D}:{sourceVersion}:{thresholdDays}:{recipientId:D}"),
            _ => throw new ArgumentOutOfRangeException(nameof(sourceKind), sourceKind, "Unknown notification source kind."),
        };

    internal static bool IsSupersededThreshold(
        string? sourceKind, DateTimeOffset deadlineUtc, int thresholdDays, DateTimeOffset nowUtc)
    {
        if (thresholdDays <= 0 || !DirectorNotificationSourceKinds.IsKnown(sourceKind))
        {
            return false;
        }

        DateTimeOffset now = nowUtc.ToUniversalTime();
        DateTimeOffset deadline = deadlineUtc.ToUniversalTime();
        foreach (int candidate in DirectorNotificationThresholds.ForSource(sourceKind!))
        {
            if (candidate < thresholdDays && deadline.AddDays(-candidate) <= now)
            {
                return true;
            }
        }

        return false;
    }

    internal static string HoldEscalationPrefix(Guid archiveId) =>
        string.Create(CultureInfo.InvariantCulture, $"archive-hold-escalation:{archiveId:D}:");

    internal static string HoldEscalationDedupKey(Guid archiveId, Guid holdId, long dayIndex) =>
        string.Create(CultureInfo.InvariantCulture, $"archive-hold-escalation:{archiveId:D}:{holdId:D}:{dayIndex}");

    internal static bool TryParseHoldEscalationDedupKey(
        string? dedupKey, out Guid archiveId, out Guid holdId, out long dayIndex)
    {
        archiveId = Guid.Empty;
        holdId = Guid.Empty;
        dayIndex = 0;
        if (string.IsNullOrWhiteSpace(dedupKey))
        {
            return false;
        }

        string[] parts = dedupKey.Split(':');
        return parts.Length == 4
            && string.Equals(parts[0], "archive-hold-escalation", StringComparison.Ordinal)
            && Guid.TryParse(parts[1], out archiveId) && archiveId != Guid.Empty
            && Guid.TryParse(parts[2], out holdId) && holdId != Guid.Empty
            && long.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out dayIndex)
            && dayIndex >= 0;
    }

    internal static DirectorNotificationPlan? PlanHoldEscalation(
        DateTimeOffset nowUtc, Guid archiveId, Guid holdId, Guid ownerId, DateTimeOffset reviewDueAtUtc)
    {
        if (archiveId == Guid.Empty || holdId == Guid.Empty || ownerId == Guid.Empty)
        {
            throw new ArgumentOutOfRangeException(nameof(archiveId), "Archive, hold and owner ids are required.");
        }

        DateTimeOffset now = nowUtc.ToUniversalTime();
        DateTimeOffset reviewDue = reviewDueAtUtc.ToUniversalTime();
        if (now < reviewDue)
        {
            return null;
        }

        long dayIndex = (long)Math.Floor((now - reviewDue).TotalHours / 24.0);
        DateTimeOffset dueAt = reviewDue.AddDays(dayIndex);
        return new DirectorNotificationPlan(
            HoldEscalationDedupKey(archiveId, holdId, dayIndex),
            dayIndex == 0 ? DirectorNotificationKinds.ArchiveHoldOverdue : DirectorNotificationKinds.ArchiveHoldEscalation,
            ownerId,
            dueAt,
            reviewDue.AddDays(dayIndex + 1),
            string.Empty,
            Guid.Empty,
            dayIndex,
            ThresholdDays: 0);
    }

    private static DirectorNotificationPlan CreatePlan(DirectorNotificationSource source, int thresholdDays, DateTimeOffset deadline) =>
        new(
            DedupKey(source.SourceKind, source.SourceId, source.SourceVersion, thresholdDays, source.RecipientId),
            DirectorNotificationKinds.ForThreshold(source.SourceKind, thresholdDays),
            source.RecipientId,
            deadline.AddDays(-thresholdDays),
            deadline,
            source.SourceKind,
            source.SourceId,
            source.SourceVersion,
            thresholdDays);

    /// <summary>
    /// Deterministic exponential retry delay after the given failed attempt
    /// number (1-based): initial delay doubled per failure, capped. No jitter
    /// in this slice -- determinism keeps the durable schedule auditable; a
    /// parent deployment may still spread load via distinct due times.
    /// </summary>
    internal static TimeSpan NextRetryDelay(int failedAttempt, DirectorNotificationOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (failedAttempt < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(failedAttempt), failedAttempt, "Attempt numbering is 1-based.");
        }

        TimeSpan delay = options.RetryInitialDelay;
        for (int i = 1; i < failedAttempt; i++)
        {
            if (delay >= options.RetryMaxDelay || delay.Ticks > options.RetryMaxDelay.Ticks / 2)
            {
                return options.RetryMaxDelay;
            }

            delay = TimeSpan.FromTicks(delay.Ticks * 2);
        }

        return delay > options.RetryMaxDelay ? options.RetryMaxDelay : delay;
    }
}

/// <summary>
/// Tunable switches for the notification scheduler/worker (V23). Everything
/// defaults off: an absent configuration section changes no behaviour and
/// the hosted worker is never registered. An enabled deployment must supply
/// an explicit positive interval -- no cadence is assumed.
/// </summary>
internal sealed class DirectorNotificationOptions
{
    /// <summary>Master switch. Default false.</summary>
    internal bool Enabled { get; init; }

    /// <summary>Worker cycle interval. Required (positive) when enabled.</summary>
    internal TimeSpan? Interval { get; init; }

    /// <summary>Maximum outbox rows claimed per delivery tick.</summary>
    internal int BatchSize { get; init; } = 50;

    /// <summary>Claim lease handed to one worker per tick.</summary>
    internal TimeSpan LeaseDuration { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>Delivery attempts before a row dead-letters for owner review.</summary>
    internal int MaxAttempts { get; init; } = 5;

    /// <summary>First retry delay after a failed attempt; doubled per failure.</summary>
    internal TimeSpan RetryInitialDelay { get; init; } = TimeSpan.FromMinutes(1);

    /// <summary>Retry delay cap.</summary>
    internal TimeSpan RetryMaxDelay { get; init; } = TimeSpan.FromHours(1);

    internal bool IsEffectivelyEnabled => Enabled;

    /// <summary>
    /// Registration-time validation: an enabled worker must carry an explicit
    /// positive interval and sane bounds. A disabled worker is always
    /// registrable (it refuses at run time without touching the store).
    /// </summary>
    internal void ValidateForRegistration()
    {
        if (!Enabled)
        {
            return;
        }

        if (Interval is null || Interval.Value <= TimeSpan.Zero)
        {
            throw new ArgumentException(
                "Director notifications require an explicit positive Interval when enabled; no cadence is assumed.",
                nameof(Interval));
        }

        if (BatchSize < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(BatchSize), BatchSize, "BatchSize must be positive when enabled.");
        }

        if (MaxAttempts < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxAttempts), MaxAttempts, "MaxAttempts must be positive when enabled.");
        }

        if (LeaseDuration <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(LeaseDuration), LeaseDuration, "LeaseDuration must be positive when enabled.");
        }

        if (RetryInitialDelay <= TimeSpan.Zero || RetryMaxDelay < RetryInitialDelay)
        {
            throw new ArgumentException(
                "Retry delays must be positive with RetryMaxDelay >= RetryInitialDelay when enabled.",
                nameof(RetryInitialDelay));
        }
    }
}
