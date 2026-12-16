// Delivery and planning services for director notifications (V23).
//
// Delivery is at-least-once: a row is claimed under a short lease, the
// recipient's standing is re-checked, stale thresholds are skipped, then
// the pluggable sender is called with the stable outbox id/dedup key as the
// provider idempotency key. A send failure never touches any licence or
// archive state -- it only schedules the next durable retry here, and after
// MaxAttempts the row dead-letters for owner review. The default sender
// fails closed: the parent host must wire the approved provider (selected
// once a real channel is approved) before enabling this worker; until then
// enabling it can only dead-letter rows, never pretend a message was sent.
using Npgsql;
using NpgsqlTypes;

namespace Pencil2.Server.DirectorLicensing;

/// <summary>
/// Sends one planned notification through the approved external channel.
/// Implementations must deduplicate on <see cref="DirectorNotificationMessage.DedupKey"/>
/// (or the outbox id) because delivery is at-least-once, and must never log
/// recipient contact data (none is present in the message).
/// </summary>
internal interface IDirectorNotificationSender
{
    Task SendAsync(DirectorNotificationMessage message, CancellationToken ct);
}

/// <summary>Raised by the fail-closed sender when no approved provider is wired.</summary>
internal sealed class DirectorNotificationDeliveryUnavailableException : Exception
{
    internal DirectorNotificationDeliveryUnavailableException()
        : base("Director notification delivery is unavailable.")
    {
    }
}

/// <summary>
/// Default sender: always refuses. With no approved provider wired, every
/// attempt fails, retries with backoff and finally dead-letters -- the row
/// stays durable and visible for owner review instead of being silently
/// marked delivered. Production must never fall back to a synthetic sender
/// from this assembly; test doubles live only in the test project.
/// </summary>
internal sealed class DirectorNotificationFailClosedSender : IDirectorNotificationSender
{
    public Task SendAsync(DirectorNotificationMessage message, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(message);
        ct.ThrowIfCancellationRequested();
        throw new DirectorNotificationDeliveryUnavailableException();
    }
}

/// <summary>
/// Re-checks the recipient's standing immediately before sending (V23: no
/// send to a recipient who has lost eligibility since enqueue). The default
/// allows every recipient; the parent host wires the authoritative check
/// (director account still active / successor still assigned) for its
/// deployment. Returning false cancels the row without sending.
/// </summary>
internal interface IDirectorNotificationEligibility
{
    Task<bool> IsEligibleAsync(DirectorNotificationMessage message, CancellationToken ct);
}

/// <summary>Default eligibility: every recipient is eligible (parent may replace).</summary>
internal sealed class DirectorNotificationAllowAllEligibility : IDirectorNotificationEligibility
{
    public Task<bool> IsEligibleAsync(DirectorNotificationMessage message, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(message);
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(true);
    }
}

/// <summary>One delivery tick: claim due rows, re-check, send, record the outcome.</summary>
internal sealed class DirectorNotificationDeliveryService
{
    private readonly IDirectorNotificationStore _store;
    private readonly IDirectorNotificationSender _sender;
    private readonly IDirectorNotificationEligibility _eligibility;
    private readonly TimeProvider _clock;
    private readonly DirectorNotificationOptions _options;

    internal DirectorNotificationDeliveryService(
        IDirectorNotificationStore store,
        IDirectorNotificationSender sender,
        IDirectorNotificationEligibility eligibility,
        TimeProvider clock,
        DirectorNotificationOptions options)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(sender);
        ArgumentNullException.ThrowIfNull(eligibility);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(options);
        _store = store;
        _sender = sender;
        _eligibility = eligibility;
        _clock = clock;
        _options = options;
    }

    /// <summary>
    /// One tick. When disabled this returns before touching the store. Each
    /// claimed row is independent: a sender failure for one row schedules
    /// its retry and never stops the rest of the batch; cancellation always
    /// propagates and leaves the claim to expire for reclaim.
    /// </summary>
    internal async Task<DirectorNotificationDeliverySummary> RunOnceAsync(CancellationToken ct)
    {
        if (!_options.IsEffectivelyEnabled)
        {
            return new DirectorNotificationDeliverySummary(false, 0, 0, 0, 0, 0, 0);
        }

        DateTimeOffset now = _clock.GetUtcNow().ToUniversalTime();
        IReadOnlyList<DirectorNotificationClaim> claims =
            await _store.ClaimDueAsync(now, _options.LeaseDuration, _options.BatchSize, ct).ConfigureAwait(false);

        int delivered = 0;
        int retried = 0;
        int deadLettered = 0;
        int cancelled = 0;
        int leaseLost = 0;

        foreach (DirectorNotificationClaim claim in claims)
        {
            ct.ThrowIfCancellationRequested();
            var message = new DirectorNotificationMessage(
                claim.Id,
                claim.DedupKey,
                claim.RecipientId,
                claim.Kind,
                claim.DeadlineUtc,
                claim.SourceKind,
                claim.SourceId,
                claim.SourceVersion,
                claim.ThresholdDays,
                claim.Attempts + 1);

            // Stale or superseded threshold: the deadline passed while the worker
            // was down, or a nearer threshold for the same source is already due
            // -- cancel instead so only the nearest useful alert is sent.
            if (claim.ThresholdDays > 0 && claim.DeadlineUtc is { } deadline
                && (now >= deadline.ToUniversalTime()
                    || DirectorNotificationPlanner.IsSupersededThreshold(
                        claim.SourceKind, deadline, claim.ThresholdDays, now)))
            {
                if (await _store.CancelClaimedAsync(claim.Id, claim.ClaimToken, now, ct).ConfigureAwait(false))
                {
                    cancelled++;
                }
                else
                {
                    leaseLost++;
                }

                continue;
            }

            bool eligible;
            try
            {
                eligible = await _eligibility.IsEligibleAsync(message, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                // An eligibility outage is a failed attempt, not a silent
                // allow: retry with backoff like any other delivery failure.
                DirectorNotificationFailureOutcome outcome = await RecordFailureAsync(claim, now, ex, ct).ConfigureAwait(false);
                CountFailure(outcome, ref retried, ref deadLettered, ref leaseLost);
                continue;
            }

            if (!eligible)
            {
                if (await _store.CancelClaimedAsync(claim.Id, claim.ClaimToken, now, ct).ConfigureAwait(false))
                {
                    cancelled++;
                }
                else
                {
                    leaseLost++;
                }

                continue;
            }

            try
            {
                await _sender.SendAsync(message, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                DirectorNotificationFailureOutcome outcome = await RecordFailureAsync(claim, now, ex, ct).ConfigureAwait(false);
                CountFailure(outcome, ref retried, ref deadLettered, ref leaseLost);
                continue;
            }

            if (await _store.CompleteDeliveryAsync(claim.Id, claim.ClaimToken, now, ct).ConfigureAwait(false))
            {
                delivered++;
            }
            else
            {
                // Lease expired mid-send and the row was reclaimed (or the
                // fencing token changed): the send may have happened, so the
                // reclaiming worker resends with the same provider dedup key.
                // Never mark delivered under a stale token.
                leaseLost++;
            }
        }

        return new DirectorNotificationDeliverySummary(
            true, claims.Count, delivered, retried, deadLettered, cancelled, leaseLost);
    }

    private async Task<DirectorNotificationFailureOutcome> RecordFailureAsync(
        DirectorNotificationClaim claim, DateTimeOffset now, Exception error, CancellationToken ct)
    {
        int failedAttempt = claim.Attempts + 1;
        bool deadLetter = failedAttempt >= _options.MaxAttempts;
        DateTimeOffset nextAttempt = now.Add(
            DirectorNotificationPlanner.NextRetryDelay(failedAttempt, _options));
        return await _store.RecordFailureAsync(
            claim.Id, claim.ClaimToken, now, nextAttempt, deadLetter,
            DirectorNotificationNpgsqlStore.SanitizeErrorCode(error.GetType().Name), ct).ConfigureAwait(false);
    }

    private static void CountFailure(
        DirectorNotificationFailureOutcome outcome, ref int retried, ref int deadLettered, ref int leaseLost)
    {
        switch (outcome)
        {
            case DirectorNotificationFailureOutcome.RetryScheduled:
                retried++;
                break;
            case DirectorNotificationFailureOutcome.DeadLettered:
                deadLettered++;
                break;
            default:
                leaseLost++;
                break;
        }
    }
}

/// <summary>Supplies the live deadline sources one planning tick expands.</summary>
internal interface IDirectorNotificationSourceProvider
{
    Task<IReadOnlyList<DirectorNotificationSource>> LoadAsync(DateTimeOffset nowUtc, CancellationToken ct);
}

internal sealed record DirectorNotificationOverdueHold(
    Guid ArchiveId,
    Guid HoldId,
    Guid OwnerId,
    DateTimeOffset ReviewDueAtUtc);

internal sealed record DirectorNotificationSupplements(
    IReadOnlyList<Guid> InactiveArchiveIds,
    IReadOnlyList<DirectorNotificationOverdueHold> OverdueHolds,
    IReadOnlyList<Guid> NonOverdueHoldArchiveIds);

internal interface IDirectorNotificationSupplementProvider
{
    Task<DirectorNotificationSupplements> LoadSupplementsAsync(DateTimeOffset nowUtc, CancellationToken ct);
}

/// <summary>
/// Registry-backed source provider. Licences come straight from
/// <c>director.licenses</c> (recipient = the director). Archives in
/// Archiving/Sealed/Hold before purge_at resolve both the active platform
/// owner and any covering verified successor (or the owner alone). When an
/// Owner data source is supplied, open overdue holds are also loaded so
/// immediate and daily escalations are planned while the hold stays open.
/// </summary>
internal sealed class DirectorNotificationRegistrySourceProvider
    : IDirectorNotificationSourceProvider, IDirectorNotificationSupplementProvider
{
    private readonly NpgsqlDataSource _dataSource;
    private readonly Func<Guid, Guid, CancellationToken, Task<IReadOnlyList<Guid>>>? _archiveRecipientsResolver;
    private readonly NpgsqlDataSource? _ownerDataSource;

    internal DirectorNotificationRegistrySourceProvider(
        NpgsqlDataSource dataSource,
        Func<Guid, Guid, CancellationToken, Task<Guid?>>? archiveRecipientResolver = null)
        : this(
            dataSource,
            archiveRecipientResolver is null
                ? null
                : async (archiveId, tenantId, ct) =>
                {
                    Guid? single = await archiveRecipientResolver(archiveId, tenantId, ct).ConfigureAwait(false);
                    return single is { } id && id != Guid.Empty ? [id] : [];
                },
            ownerDataSource: null)
    {
    }

    internal DirectorNotificationRegistrySourceProvider(
        NpgsqlDataSource dataSource,
        Func<Guid, Guid, CancellationToken, Task<IReadOnlyList<Guid>>>? archiveRecipientsResolver,
        NpgsqlDataSource? ownerDataSource = null)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        _dataSource = dataSource;
        _archiveRecipientsResolver = archiveRecipientsResolver;
        _ownerDataSource = ownerDataSource;
    }

    public async Task<IReadOnlyList<DirectorNotificationSource>> LoadAsync(DateTimeOffset nowUtc, CancellationToken ct)
    {
        DateTimeOffset now = nowUtc.ToUniversalTime();
        var sources = new List<DirectorNotificationSource>();
        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);

        await using (var licenses = new NpgsqlCommand(LicensesSql, connection))
        {
            licenses.Parameters.Add(new NpgsqlParameter("now", NpgsqlDbType.TimestampTz) { Value = now });
            await using NpgsqlDataReader reader = await licenses.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                Guid directorId = reader.GetFieldValue<Guid>(0);
                sources.Add(new DirectorNotificationSource(
                    DirectorNotificationSourceKinds.License,
                    directorId,
                    directorId,
                    reader.GetFieldValue<long>(1),
                    reader.GetFieldValue<DateTimeOffset>(2)));
            }
        }

        if (_archiveRecipientsResolver is not null)
        {
            var archives = new List<(Guid ArchiveId, Guid TenantId, long Generation, DateTimeOffset PurgeAtUtc)>();
            await using (var archiveCommand = new NpgsqlCommand(ArchivesSql, connection))
            {
                archiveCommand.Parameters.Add(new NpgsqlParameter("now", NpgsqlDbType.TimestampTz) { Value = now });
                await using NpgsqlDataReader reader = await archiveCommand.ExecuteReaderAsync(ct).ConfigureAwait(false);
                while (await reader.ReadAsync(ct).ConfigureAwait(false))
                {
                    archives.Add((
                        reader.GetFieldValue<Guid>(0),
                        reader.GetFieldValue<Guid>(1),
                        reader.GetFieldValue<long>(2),
                        reader.GetFieldValue<DateTimeOffset>(3)));
                }
            }

            foreach ((Guid archiveId, Guid tenantId, long generation, DateTimeOffset purgeAtUtc) in archives)
            {
                IReadOnlyList<Guid> recipients = await _archiveRecipientsResolver(archiveId, tenantId, ct).ConfigureAwait(false);
                foreach (Guid recipientId in recipients.Where(id => id != Guid.Empty).Distinct())
                {
                    sources.Add(new DirectorNotificationSource(
                        DirectorNotificationSourceKinds.Archive,
                        archiveId,
                        recipientId,
                        generation,
                        purgeAtUtc));
                }
            }
        }

        return sources;
    }

    public async Task<DirectorNotificationSupplements> LoadSupplementsAsync(DateTimeOffset nowUtc, CancellationToken ct)
    {
        DateTimeOffset now = nowUtc.ToUniversalTime();
        var inactiveArchiveIds = new List<Guid>();
        var pendingHoldKeys = new List<(Guid ArchiveId, Guid HoldId)>();

        await using (NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(ct).ConfigureAwait(false))
        {
            if (_archiveRecipientsResolver is not null)
            {
                await using var inactiveCommand = new NpgsqlCommand(InactiveArchivesSql, connection);
                await using NpgsqlDataReader reader = await inactiveCommand.ExecuteReaderAsync(ct).ConfigureAwait(false);
                while (await reader.ReadAsync(ct).ConfigureAwait(false))
                {
                    inactiveArchiveIds.Add(reader.GetFieldValue<Guid>(0));
                }
            }

            await using (var pendingHoldsCommand = new NpgsqlCommand(PendingHoldEscalationsSql, connection))
            {
                await using NpgsqlDataReader reader = await pendingHoldsCommand.ExecuteReaderAsync(ct).ConfigureAwait(false);
                while (await reader.ReadAsync(ct).ConfigureAwait(false))
                {
                    string key = reader.GetString(0);
                    if (DirectorNotificationPlanner.TryParseHoldEscalationDedupKey(
                            key, out Guid archiveId, out Guid holdId, out _))
                    {
                        pendingHoldKeys.Add((archiveId, holdId));
                    }
                }
            }
        }

        var overdueHolds = new List<DirectorNotificationOverdueHold>();
        var activeOverdueSet = new HashSet<(Guid ArchiveId, Guid HoldId)>();
        if (_ownerDataSource is not null)
        {
            await using NpgsqlConnection ownerConnection = await _ownerDataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
            var activeOwners = new List<Guid>(2);
            await using (var ownerCommand = new NpgsqlCommand(ActiveOwnersSql, ownerConnection))
            {
                await using NpgsqlDataReader ownerReader = await ownerCommand.ExecuteReaderAsync(ct).ConfigureAwait(false);
                while (await ownerReader.ReadAsync(ct).ConfigureAwait(false))
                {
                    activeOwners.Add(ownerReader.GetFieldValue<Guid>(0));
                }
            }

            if (activeOwners.Count == 1)
            {
                Guid ownerId = activeOwners[0];
                await using var holdCommand = new NpgsqlCommand(OverdueHoldsSql, ownerConnection);
                holdCommand.Parameters.Add(new NpgsqlParameter("now", NpgsqlDbType.TimestampTz) { Value = now });
                await using NpgsqlDataReader holdReader = await holdCommand.ExecuteReaderAsync(ct).ConfigureAwait(false);
                while (await holdReader.ReadAsync(ct).ConfigureAwait(false))
                {
                    Guid archiveId = holdReader.GetFieldValue<Guid>(0);
                    Guid holdId = holdReader.GetFieldValue<Guid>(1);
                    DateTimeOffset reviewDueAt = holdReader.GetFieldValue<DateTimeOffset>(2).ToUniversalTime();
                    overdueHolds.Add(new DirectorNotificationOverdueHold(archiveId, holdId, ownerId, reviewDueAt));
                    activeOverdueSet.Add((archiveId, holdId));
                }
            }
        }

        Guid[] nonOverdueHoldArchiveIds = pendingHoldKeys
            .Where(pair => !activeOverdueSet.Contains(pair))
            .Select(pair => pair.ArchiveId)
            .Distinct()
            .ToArray();

        return new DirectorNotificationSupplements(inactiveArchiveIds, overdueHolds, nonOverdueHoldArchiveIds);
    }

    private const string LicensesSql = """
        SELECT director_id, revision, ends_at
        FROM director.licenses
        WHERE ends_at > @now
        ORDER BY director_id;
        """;

    // Reminder-relevant archive states: only archives still on the purge
    // clock (Archiving, Sealed, Hold). Reserved/Restoring/Restored and
    // purging/deleted states stop purge-countdown reminders immediately.
    private const string ArchivesSql = """
        SELECT id, tenant_id, generation, purge_at
        FROM director.archives
        WHERE purge_at > @now
          AND status IN ('Archiving', 'Sealed', 'Hold')
        ORDER BY purge_at, id;
        """;

    private const string InactiveArchivesSql = """
        SELECT id
        FROM director.archives
        WHERE status IN ('Reserved', 'Restoring', 'Restored', 'Purging', 'OperationallyDeleted', 'BackupExpiryVerified')
        ORDER BY id;
        """;

    private const string PendingHoldEscalationsSql = """
        SELECT dedup_key
        FROM director.outbox
        WHERE source_kind IS NULL
          AND dedup_key LIKE 'archive-hold-escalation:%'
          AND delivered_at IS NULL
          AND status IN ('Pending', 'Claimed');
        """;

    private const string ActiveOwnersSql = """
        SELECT id FROM director.owner_accounts WHERE status = 'Active' ORDER BY id LIMIT 2;
        """;

    private const string OverdueHoldsSql = """
        SELECT h.archive_id, h.id, h.review_due_at
        FROM director.archive_holds h
        JOIN director.archives a ON a.id = h.archive_id
        WHERE h.released_at IS NULL
          AND a.status = 'Hold'
          AND h.review_due_at <= @now
        ORDER BY h.review_due_at, h.id;
        """;
}

/// <summary>
/// One planning tick: expand every live deadline source into its threshold
/// series, cancel pending rows of superseded source versions (renewal) and
/// superseded missed thresholds, stop purge reminders on reserved/terminal
/// archives, plan immediate + daily escalations for overdue holds, and enqueue
/// the rest idempotently.
/// </summary>
internal sealed class DirectorNotificationScheduler
{
    private readonly IDirectorNotificationStore _store;
    private readonly IDirectorNotificationSourceProvider _sources;
    private readonly TimeProvider _clock;
    private readonly DirectorNotificationOptions _options;

    internal DirectorNotificationScheduler(
        IDirectorNotificationStore store,
        IDirectorNotificationSourceProvider sources,
        TimeProvider clock,
        DirectorNotificationOptions options)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(options);
        _store = store;
        _sources = sources;
        _clock = clock;
        _options = options;
    }

    internal async Task<DirectorNotificationPlanningSummary> RunOnceAsync(CancellationToken ct)
    {
        if (!_options.IsEffectivelyEnabled)
        {
            return new DirectorNotificationPlanningSummary(false, 0, 0, 0, 0);
        }

        DateTimeOffset now = _clock.GetUtcNow().ToUniversalTime();
        IReadOnlyList<DirectorNotificationSource> sources =
            await _sources.LoadAsync(now, ct).ConfigureAwait(false);

        int planned = 0;
        int enqueued = 0;
        int cancelled = 0;
        foreach (DirectorNotificationSource source in sources)
        {
            ct.ThrowIfCancellationRequested();

            // Renewal supersedes the previous series by version: pending
            // rows of older versions are cancelled before the new series is
            // enqueued, so a renewed licence never also alerts on the old
            // deadline. Delivered rows are history and stay untouched.
            cancelled += await _store.CancelPendingForSourceAsync(
                source.SourceKind, source.SourceId, source.SourceVersion, now, ct).ConfigureAwait(false);

            IReadOnlyList<DirectorNotificationPlan> plans = DirectorNotificationPlanner.Plan(source, now);
            int? nearestDueThreshold = null;
            foreach (DirectorNotificationPlan plan in plans)
            {
                if (plan.DueAtUtc <= now
                    && (nearestDueThreshold is null || plan.ThresholdDays < nearestDueThreshold.Value))
                {
                    nearestDueThreshold = plan.ThresholdDays;
                }
            }

            if (nearestDueThreshold is int minKept)
            {
                cancelled += await _store.CancelSupersededThresholdsAsync(
                    source.SourceKind, source.SourceId, source.SourceVersion, source.RecipientId,
                    minKept, now, ct).ConfigureAwait(false);
            }

            planned += plans.Count;
            foreach (DirectorNotificationPlan plan in plans)
            {
                if (await _store.EnqueueAsync(plan, ct).ConfigureAwait(false))
                {
                    enqueued++;
                }
            }
        }

        if (_sources is IDirectorNotificationSupplementProvider supplementProvider)
        {
            DirectorNotificationSupplements supplements =
                await supplementProvider.LoadSupplementsAsync(now, ct).ConfigureAwait(false);

            foreach (Guid archiveId in supplements.InactiveArchiveIds)
            {
                ct.ThrowIfCancellationRequested();
                cancelled += await _store.CancelPendingForSourceAsync(
                    DirectorNotificationSourceKinds.Archive, archiveId, null, now, ct).ConfigureAwait(false);
            }

            foreach (Guid archiveId in supplements.NonOverdueHoldArchiveIds)
            {
                ct.ThrowIfCancellationRequested();
                cancelled += await _store.CancelPendingHoldEscalationsAsync(
                    archiveId, keepDedupKey: null, now, ct).ConfigureAwait(false);
            }

            foreach (DirectorNotificationOverdueHold hold in supplements.OverdueHolds)
            {
                ct.ThrowIfCancellationRequested();
                DirectorNotificationPlan? escalation = DirectorNotificationPlanner.PlanHoldEscalation(
                    now, hold.ArchiveId, hold.HoldId, hold.OwnerId, hold.ReviewDueAtUtc);
                if (escalation is null)
                {
                    continue;
                }

                planned++;
                cancelled += await _store.CancelPendingHoldEscalationsAsync(
                    hold.ArchiveId, escalation.DedupKey, now, ct).ConfigureAwait(false);
                if (await _store.EnqueueAsync(escalation, ct).ConfigureAwait(false))
                {
                    enqueued++;
                    string eventKind = string.Equals(
                        escalation.Kind, DirectorNotificationKinds.ArchiveHoldOverdue, StringComparison.Ordinal)
                        ? "ArchiveHoldOverdue"
                        : "ArchiveHoldDailyEscalated";
                    await _store.RecordEventAsync(hold.OwnerId, hold.ArchiveId, eventKind, now, ct)
                        .ConfigureAwait(false);
                }
            }
        }

        return new DirectorNotificationPlanningSummary(true, sources.Count, planned, enqueued, cancelled);
    }
}
