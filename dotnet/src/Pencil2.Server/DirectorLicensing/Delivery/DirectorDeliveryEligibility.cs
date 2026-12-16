// Recipient standing re-checks and archive-recipient resolution for the
// delivery gateway (stages 09/15, contracts sections 2/7/8).
//
// A notification is sent only while its recipient is still eligible:
//   * licence source  -> the director account is Active and verified;
//   * archive source  -> the archive is not in a terminal/purging state and
//     the recipient is either the single Active platform owner, or an
//     Active verified director who is the archive's proven claimant
//     (Reserved/Restoring claim) or holds a Verified assignment for the
//     archive's tenant covering now. Plain Active assignments do NOT
//     qualify for archive reminders (mirrors the stage-15 claim rules).
// A missing/ineligible recipient cancels the outbox row (no retry); a
// store outage throws DirectorNotificationDeliveryUnavailableException so
// the delivery service retries instead of cancelling or sending blind.
//
// Archive recipient resolution for planning (contracts section 8 and the
// stage-09 source provider): proven claimant first, else the single
// covering Verified successor, else the single Active platform owner.
// Ambiguity (several successors, several owners) falls back to the owner
// only when exactly one owner exists; otherwise nobody is planned, which
// is the fail-closed outcome. All SQL uses only columns defined by
// Schema/00-core.sql (accounts, assignments, archives), Identity.sql
// (none needed here) and the unit SQL files (owner_accounts,
// archive_claims); statuses are case-sensitive.
using Npgsql;
using NpgsqlTypes;

namespace Pencil2.Server.DirectorLicensing;

/// <summary>Exact delivery SQL. Column/table names are the shipped schemas, not inventions.</summary>
internal static class DirectorDeliverySql
{
    internal const string DirectorAccountById = """
        SELECT status, verified_at FROM director.accounts WHERE id = @id;
        """;

    internal const string DirectorContactById = """
        SELECT contact FROM director.accounts
        WHERE id = @id AND status = 'Active' AND verified_at IS NOT NULL;
        """;

    internal const string OwnerById = """
        SELECT status FROM director.owner_accounts WHERE id = @id;
        """;

    internal const string OwnerContactById = """
        SELECT contact FROM director.owner_accounts
        WHERE id = @id AND status = 'Active';
        """;

    internal const string ActiveOwners = """
        SELECT id FROM director.owner_accounts WHERE status = 'Active' ORDER BY id LIMIT 2;
        """;

    internal const string ArchiveById = """
        SELECT tenant_id, status FROM director.archives WHERE id = @id;
        """;

    internal const string AssignmentsForDirectorTenant = """
        SELECT status, starts_at, ends_at FROM director.assignments
        WHERE director_id = @director_id AND tenant_id = @tenant_id;
        """;

    internal const string ClaimsForArchive = """
        SELECT director_id, status FROM director.archive_claims WHERE archive_id = @archive_id;
        """;

    internal const string ActiveClaimDirector = """
        SELECT c.director_id
        FROM director.archive_claims c
        JOIN director.accounts a ON a.id = c.director_id
        WHERE c.archive_id = @archive_id AND c.tenant_id = @tenant_id
          AND c.status IN ('Reserved', 'Restoring')
          AND a.status = 'Active' AND a.verified_at IS NOT NULL
        ORDER BY c.reserved_at DESC, c.id DESC
        LIMIT 1;
        """;

    internal const string OpenHoldByArchiveAndId = """
        SELECT 1 FROM director.archive_holds
        WHERE id = @hold_id AND archive_id = @archive_id AND released_at IS NULL
        LIMIT 1;
        """;

    internal const string VerifiedSuccessorAssignments = """
        SELECT a.director_id, a.starts_at, a.ends_at
        FROM director.assignments a
        JOIN director.accounts acc ON acc.id = a.director_id
        WHERE a.tenant_id = @tenant_id AND a.status = 'Verified'
          AND acc.status = 'Active' AND acc.verified_at IS NOT NULL
        ORDER BY a.director_id, a.starts_at, a.id;
        """;
}

/// <summary>One <c>director.accounts</c> row as the eligibility check reads it.</summary>
internal sealed record DirectorDeliveryDirectorRow(string Status, DateTimeOffset? VerifiedAtUtc);

/// <summary>One <c>director.assignments</c> row as the eligibility check reads it.</summary>
internal sealed record DirectorDeliveryAssignmentRow(string Status, DateTimeOffset? StartsAtUtc, DateTimeOffset? EndsAtUtc);

/// <summary>One <c>director.archives</c> row as the eligibility check reads it.</summary>
internal sealed record DirectorDeliveryArchiveRow(Guid TenantId, string Status);

/// <summary>Read port for the eligibility/resolution stores. Implementations throw on outage, return null/empty on absence.</summary>
internal interface IDirectorDeliveryEligibilityStore
{
    Task<DirectorDeliveryDirectorRow?> LoadDirectorAsync(Guid directorId, CancellationToken ct);

    Task<string?> LoadOwnerStatusAsync(Guid ownerId, CancellationToken ct);

    Task<string?> LoadDirectorContactAsync(Guid directorId, CancellationToken ct);

    Task<string?> LoadOwnerContactAsync(Guid ownerId, CancellationToken ct);

    Task<DirectorDeliveryArchiveRow?> LoadArchiveAsync(Guid archiveId, CancellationToken ct);

    Task<IReadOnlyList<DirectorDeliveryAssignmentRow>> LoadAssignmentsAsync(
        Guid directorId, Guid tenantId, CancellationToken ct);

    /// <summary>(director id, stored claim status) for every claim row of one archive.</summary>
    Task<IReadOnlyList<(Guid DirectorId, string Status)>> LoadClaimsAsync(Guid archiveId, CancellationToken ct);

    /// <summary>True when the hold exists for the archive and has not been released.</summary>
    Task<bool> IsOpenHoldAsync(Guid archiveId, Guid holdId, CancellationToken ct);
}

/// <summary>Pure standing rules, unit-testable without PostgreSQL. Statuses are case-sensitive stored strings.</summary>
internal static class DirectorDeliveryEligibilityRules
{
    internal static bool IsActiveVerifiedDirector(string? status, DateTimeOffset? verifiedAtUtc) =>
        string.Equals(status, DirectorIdentityAccountStatuses.Active, StringComparison.Ordinal)
        && verifiedAtUtc is not null;

    internal static bool IsActiveOwner(string? status) =>
        string.Equals(status, "Active", StringComparison.Ordinal);

    /// <summary>Half-open coverage, mirroring DirectorArchiveRules.Covers: a null start never covers.</summary>
    internal static bool Covers(DateTimeOffset? startsAtUtc, DateTimeOffset? endsAtUtc, DateTimeOffset instantUtc)
    {
        DateTimeOffset instant = instantUtc.ToUniversalTime();
        if (startsAtUtc is null || startsAtUtc.Value.ToUniversalTime() > instant)
        {
            return false;
        }

        return endsAtUtc is null || instant < endsAtUtc.Value.ToUniversalTime();
    }

    internal static bool IsCoveringVerifiedAssignment(DirectorDeliveryAssignmentRow row, DateTimeOffset nowUtc) =>
        string.Equals(row.Status, DirectorAssignmentStatuses.Verified, StringComparison.Ordinal)
        && Covers(row.StartsAtUtc, row.EndsAtUtc, nowUtc);

    internal static bool IsActiveClaimFor(Guid claimDirectorId, string? claimStatus, Guid recipientId) =>
        claimDirectorId == recipientId
        && (string.Equals(claimStatus, DirectorArchiveStatuses.Reserved, StringComparison.Ordinal)
            || string.Equals(claimStatus, DirectorArchiveStatuses.Restoring, StringComparison.Ordinal));

    /// <summary>Archives that are reserved/restoring, restored, purging or deleted get no purge countdown reminder.</summary>
    internal static bool IsReminderExhaustedArchive(string? status) =>
        string.Equals(status, DirectorArchiveStatuses.Reserved, StringComparison.Ordinal)
        || string.Equals(status, DirectorArchiveStatuses.Restoring, StringComparison.Ordinal)
        || string.Equals(status, DirectorArchiveStatuses.Restored, StringComparison.Ordinal)
        || string.Equals(status, DirectorArchiveStatuses.Purging, StringComparison.Ordinal)
        || string.Equals(status, DirectorArchiveStatuses.OperationallyDeleted, StringComparison.Ordinal)
        || string.Equals(status, DirectorArchiveStatuses.BackupExpiryVerified, StringComparison.Ordinal);
}

/// <summary>
/// Pure archive-recipient rule (contracts section 8): when a single active
/// owner exists, alert BOTH the owner and the single covering verified
/// successor together (if one exists), or the owner alone otherwise.
/// Ambiguous or absent owner fails closed.
/// </summary>
internal static class DirectorDeliveryArchiveRecipientRules
{
    internal static IReadOnlyList<Guid> ResolveRecipients(
        IReadOnlyList<Guid> coveringSuccessorDirectorIds,
        IReadOnlyList<Guid> activeOwnerIds)
    {
        ArgumentNullException.ThrowIfNull(coveringSuccessorDirectorIds);
        ArgumentNullException.ThrowIfNull(activeOwnerIds);

        Guid[] owners = activeOwnerIds.Where(id => id != Guid.Empty).Distinct().ToArray();
        if (owners.Length != 1)
        {
            return [];
        }

        Guid owner = owners[0];
        Guid[] successors = coveringSuccessorDirectorIds.Where(id => id != Guid.Empty).Distinct().ToArray();
        if (successors.Length == 1 && successors[0] != owner)
        {
            return [owner, successors[0]];
        }

        return [owner];
    }

    internal static Guid? Resolve(
        Guid? activeClaimDirectorId,
        IReadOnlyList<Guid> coveringSuccessorDirectorIds,
        IReadOnlyList<Guid> activeOwnerIds)
    {
        ArgumentNullException.ThrowIfNull(coveringSuccessorDirectorIds);
        ArgumentNullException.ThrowIfNull(activeOwnerIds);

        if (activeClaimDirectorId is { } claimant && claimant != Guid.Empty)
        {
            return claimant;
        }

        Guid[] successors = coveringSuccessorDirectorIds.Where(id => id != Guid.Empty).Distinct().ToArray();
        if (successors.Length == 1)
        {
            return successors[0];
        }

        Guid[] owners = activeOwnerIds.Where(id => id != Guid.Empty).Distinct().ToArray();
        return owners.Length == 1 ? owners[0] : null;
    }
}

/// <summary>Authoritative pre-send eligibility for <see cref="DirectorNotificationDeliveryService"/>.</summary>
internal sealed class DirectorDeliveryEligibility : IDirectorNotificationEligibility
{
    private readonly IDirectorDeliveryEligibilityStore _store;
    private readonly TimeProvider _clock;

    internal DirectorDeliveryEligibility(IDirectorDeliveryEligibilityStore store, TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        _store = store;
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<bool> IsEligibleAsync(DirectorNotificationMessage message, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(message);
        ct.ThrowIfCancellationRequested();
        if (message.RecipientId == Guid.Empty)
        {
            return false;
        }

        DateTimeOffset now = _clock.GetUtcNow().ToUniversalTime();

        if (string.IsNullOrEmpty(message.SourceKind))
        {
            if (!DirectorNotificationKinds.IsDeliverableNonThresholdKind(message.Kind))
            {
                return false;
            }

            if (DirectorNotificationKinds.IsHoldEscalationKind(message.Kind))
            {
                if (!DirectorNotificationPlanner.TryParseHoldEscalationDedupKey(
                        message.DedupKey, out Guid archiveId, out Guid holdId, out _))
                {
                    return false;
                }

                DirectorDeliveryArchiveRow? heldArchive =
                    await _store.LoadArchiveAsync(archiveId, ct).ConfigureAwait(false);
                if (heldArchive is null || !string.Equals(heldArchive.Status, DirectorArchiveStatuses.Hold, StringComparison.Ordinal))
                {
                    return false;
                }

                if (!await _store.IsOpenHoldAsync(archiveId, holdId, ct).ConfigureAwait(false))
                {
                    return false;
                }

                string? escalationOwnerStatus =
                    await _store.LoadOwnerStatusAsync(message.RecipientId, ct).ConfigureAwait(false);
                return DirectorDeliveryEligibilityRules.IsActiveOwner(escalationOwnerStatus);
            }

            if (DirectorNotificationKinds.IsOwnerRecipientKind(message.Kind))
            {
                string? decisionOwnerStatus =
                    await _store.LoadOwnerStatusAsync(message.RecipientId, ct).ConfigureAwait(false);
                return DirectorDeliveryEligibilityRules.IsActiveOwner(decisionOwnerStatus);
            }

            DirectorDeliveryDirectorRow? recipientDirector =
                await _store.LoadDirectorAsync(message.RecipientId, ct).ConfigureAwait(false);
            return recipientDirector is not null
                && DirectorDeliveryEligibilityRules.IsActiveVerifiedDirector(recipientDirector.Status, recipientDirector.VerifiedAtUtc);
        }

        if (!DirectorNotificationSourceKinds.IsKnown(message.SourceKind))
        {
            return false;
        }

        if (string.Equals(message.SourceKind, DirectorNotificationSourceKinds.License, StringComparison.Ordinal))
        {
            DirectorDeliveryDirectorRow? director =
                await _store.LoadDirectorAsync(message.RecipientId, ct).ConfigureAwait(false);
            return director is not null
                && DirectorDeliveryEligibilityRules.IsActiveVerifiedDirector(director.Status, director.VerifiedAtUtc);
        }

        // Archive source: re-read the archive itself; a missing, reserved,
        // restoring, restored, purging or deleted archive stops purge alerts.
        DirectorDeliveryArchiveRow? archive =
            await _store.LoadArchiveAsync(message.SourceId, ct).ConfigureAwait(false);
        if (archive is null || DirectorDeliveryEligibilityRules.IsReminderExhaustedArchive(archive.Status))
        {
            return false;
        }

        DirectorDeliveryDirectorRow? directorRow =
            await _store.LoadDirectorAsync(message.RecipientId, ct).ConfigureAwait(false);
        if (directorRow is not null)
        {
            if (!DirectorDeliveryEligibilityRules.IsActiveVerifiedDirector(directorRow.Status, directorRow.VerifiedAtUtc))
            {
                return false;
            }

            IReadOnlyList<DirectorDeliveryAssignmentRow> assignments = await _store
                .LoadAssignmentsAsync(message.RecipientId, archive.TenantId, ct).ConfigureAwait(false);
            return assignments.Any(row => DirectorDeliveryEligibilityRules.IsCoveringVerifiedAssignment(row, now));
        }

        // Not a director account: only the Active platform owner may receive archive reminders.
        string? ownerStatus = await _store.LoadOwnerStatusAsync(message.RecipientId, ct).ConfigureAwait(false);
        return DirectorDeliveryEligibilityRules.IsActiveOwner(ownerStatus);
    }
}

/// <summary>Eligibility used when the gateway is requested but not configured: refuse as a retryable outage, never allow.</summary>
internal sealed class DirectorDeliveryFailClosedEligibility : IDirectorNotificationEligibility
{
    public Task<bool> IsEligibleAsync(DirectorNotificationMessage message, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(message);
        ct.ThrowIfCancellationRequested();
        throw new DirectorNotificationDeliveryUnavailableException();
    }
}

/// <summary>Npgsql store over the Identity (director) and Owner (owner_accounts) data sources.</summary>
internal sealed class DirectorDeliveryNpgsqlEligibilityStore : IDirectorDeliveryEligibilityStore
{
    private readonly NpgsqlDataSource? _identity;
    private readonly NpgsqlDataSource? _owner;

    internal DirectorDeliveryNpgsqlEligibilityStore(NpgsqlDataSource? identity, NpgsqlDataSource? owner)
    {
        _identity = identity;
        _owner = owner;
    }

    public async Task<DirectorDeliveryDirectorRow?> LoadDirectorAsync(Guid directorId, CancellationToken ct)
    {
        await using NpgsqlConnection connection = await RequireIdentityAsync(ct).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(DirectorDeliverySql.DirectorAccountById, connection);
        command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = directorId });
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await reader.ReadAsync(ct).ConfigureAwait(false)
            ? new DirectorDeliveryDirectorRow(
                reader.GetString(0),
                reader.IsDBNull(1) ? null : reader.GetFieldValue<DateTimeOffset>(1).ToUniversalTime())
            : null;
    }

    public async Task<string?> LoadOwnerStatusAsync(Guid ownerId, CancellationToken ct)
    {
        await using NpgsqlConnection connection = await RequireOwnerAsync(ct).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(DirectorDeliverySql.OwnerById, connection);
        command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = ownerId });
        object? scalar = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return scalar as string;
    }

    public async Task<string?> LoadDirectorContactAsync(Guid directorId, CancellationToken ct)
    {
        await using NpgsqlConnection connection = await RequireIdentityAsync(ct).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(DirectorDeliverySql.DirectorContactById, connection);
        command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = directorId });
        return await command.ExecuteScalarAsync(ct).ConfigureAwait(false) as string;
    }

    public async Task<string?> LoadOwnerContactAsync(Guid ownerId, CancellationToken ct)
    {
        await using NpgsqlConnection connection = await RequireOwnerAsync(ct).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(DirectorDeliverySql.OwnerContactById, connection);
        command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = ownerId });
        return await command.ExecuteScalarAsync(ct).ConfigureAwait(false) as string;
    }

    public async Task<DirectorDeliveryArchiveRow?> LoadArchiveAsync(Guid archiveId, CancellationToken ct)
    {
        await using NpgsqlConnection connection = await RequireIdentityAsync(ct).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(DirectorDeliverySql.ArchiveById, connection);
        command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = archiveId });
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await reader.ReadAsync(ct).ConfigureAwait(false)
            ? new DirectorDeliveryArchiveRow(reader.GetFieldValue<Guid>(0), reader.GetString(1))
            : null;
    }

    public async Task<IReadOnlyList<DirectorDeliveryAssignmentRow>> LoadAssignmentsAsync(
        Guid directorId, Guid tenantId, CancellationToken ct)
    {
        await using NpgsqlConnection connection = await RequireIdentityAsync(ct).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(DirectorDeliverySql.AssignmentsForDirectorTenant, connection);
        command.Parameters.Add(new NpgsqlParameter("director_id", NpgsqlDbType.Uuid) { Value = directorId });
        command.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });
        var rows = new List<DirectorDeliveryAssignmentRow>();
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            rows.Add(new DirectorDeliveryAssignmentRow(
                reader.GetString(0),
                reader.IsDBNull(1) ? null : reader.GetFieldValue<DateTimeOffset>(1).ToUniversalTime(),
                reader.IsDBNull(2) ? null : reader.GetFieldValue<DateTimeOffset>(2).ToUniversalTime()));
        }

        return rows;
    }

    public async Task<IReadOnlyList<(Guid DirectorId, string Status)>> LoadClaimsAsync(Guid archiveId, CancellationToken ct)
    {
        await using NpgsqlConnection connection = await RequireIdentityAsync(ct).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(DirectorDeliverySql.ClaimsForArchive, connection);
        command.Parameters.Add(new NpgsqlParameter("archive_id", NpgsqlDbType.Uuid) { Value = archiveId });
        var rows = new List<(Guid DirectorId, string Status)>();
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            rows.Add((reader.GetFieldValue<Guid>(0), reader.GetString(1)));
        }

        return rows;
    }

    public async Task<bool> IsOpenHoldAsync(Guid archiveId, Guid holdId, CancellationToken ct)
    {
        await using NpgsqlConnection connection = await RequireOwnerAsync(ct).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(DirectorDeliverySql.OpenHoldByArchiveAndId, connection);
        command.Parameters.Add(new NpgsqlParameter("archive_id", NpgsqlDbType.Uuid) { Value = archiveId });
        command.Parameters.Add(new NpgsqlParameter("hold_id", NpgsqlDbType.Uuid) { Value = holdId });
        object? scalar = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return scalar is not null;
    }

    private async Task<NpgsqlConnection> RequireIdentityAsync(CancellationToken ct)
    {
        if (_identity is null)
        {
            throw new DirectorNotificationDeliveryUnavailableException();
        }

        return await _identity.OpenConnectionAsync(ct).ConfigureAwait(false);
    }

    private async Task<NpgsqlConnection> RequireOwnerAsync(CancellationToken ct)
    {
        // The owner data source is optional for pure-director deployments: a
        // missing owner source means "no owner row can be proven", which the
        // caller treats as ineligible rather than as an outage. A present
        // but unreachable source propagates as a normal store error.
        if (_owner is null)
        {
            throw new DirectorNotificationDeliveryUnavailableException();
        }

        return await _owner.OpenConnectionAsync(ct).ConfigureAwait(false);
    }
}

/// <summary>
/// Archive recipient resolver consumed by DirectorNotificationRegistrySourceProvider:
/// claimant, else single covering Verified successor, else single Active owner.
/// Director-side query failures degrade to the owner lookup only; cancellation propagates.
/// </summary>
internal sealed class DirectorDeliveryArchiveRecipientResolver
{
    private readonly NpgsqlDataSource _identity;
    private readonly NpgsqlDataSource? _owner;
    private readonly TimeProvider _clock;

    internal DirectorDeliveryArchiveRecipientResolver(
        NpgsqlDataSource identity, NpgsqlDataSource? owner, TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(identity);
        _identity = identity;
        _owner = owner;
        _clock = clock ?? TimeProvider.System;
    }

    internal async Task<IReadOnlyList<Guid>> ResolveAllAsync(Guid archiveId, Guid tenantId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Guid[] successors = [];
        try
        {
            await using NpgsqlConnection connection = await _identity.OpenConnectionAsync(ct).ConfigureAwait(false);
            await using var successorCommand =
                new NpgsqlCommand(DirectorDeliverySql.VerifiedSuccessorAssignments, connection);
            successorCommand.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });
            DateTimeOffset now = _clock.GetUtcNow().ToUniversalTime();
            var covering = new List<Guid>();
            await using NpgsqlDataReader reader =
                await successorCommand.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                var row = new DirectorDeliveryAssignmentRow(
                    DirectorAssignmentStatuses.Verified,
                    reader.IsDBNull(1) ? null : reader.GetFieldValue<DateTimeOffset>(1).ToUniversalTime(),
                    reader.IsDBNull(2) ? null : reader.GetFieldValue<DateTimeOffset>(2).ToUniversalTime());
                if (DirectorDeliveryEligibilityRules.IsCoveringVerifiedAssignment(row, now))
                {
                    covering.Add(reader.GetFieldValue<Guid>(0));
                }
            }

            successors = covering.ToArray();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            successors = [];
        }

        Guid[] owners = [];
        if (_owner is not null)
        {
            try
            {
                await using NpgsqlConnection ownerConnection = await _owner.OpenConnectionAsync(ct).ConfigureAwait(false);
                await using var ownerCommand = new NpgsqlCommand(DirectorDeliverySql.ActiveOwners, ownerConnection);
                await using NpgsqlDataReader reader = await ownerCommand.ExecuteReaderAsync(ct).ConfigureAwait(false);
                var found = new List<Guid>();
                while (await reader.ReadAsync(ct).ConfigureAwait(false))
                {
                    found.Add(reader.GetFieldValue<Guid>(0));
                }

                owners = found.ToArray();
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception)
            {
                owners = [];
            }
        }

        return DirectorDeliveryArchiveRecipientRules.ResolveRecipients(successors, owners);
    }

    internal async Task<Guid?> ResolveAsync(Guid archiveId, Guid tenantId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Guid? claimant = null;
        Guid[] successors = [];
        try
        {
            await using NpgsqlConnection connection = await _identity.OpenConnectionAsync(ct).ConfigureAwait(false);

            await using (var claimCommand = new NpgsqlCommand(DirectorDeliverySql.ActiveClaimDirector, connection))
            {
                claimCommand.Parameters.Add(new NpgsqlParameter("archive_id", NpgsqlDbType.Uuid) { Value = archiveId });
                claimCommand.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });
                object? scalar = await claimCommand.ExecuteScalarAsync(ct).ConfigureAwait(false);
                claimant = scalar is Guid claimId && claimId != Guid.Empty ? claimId : null;
            }

            if (claimant is null)
            {
                await using var successorCommand =
                    new NpgsqlCommand(DirectorDeliverySql.VerifiedSuccessorAssignments, connection);
                successorCommand.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });
                DateTimeOffset now = _clock.GetUtcNow().ToUniversalTime();
                var covering = new List<Guid>();
                await using NpgsqlDataReader reader =
                    await successorCommand.ExecuteReaderAsync(ct).ConfigureAwait(false);
                while (await reader.ReadAsync(ct).ConfigureAwait(false))
                {
                    var row = new DirectorDeliveryAssignmentRow(
                        DirectorAssignmentStatuses.Verified,
                        reader.IsDBNull(1) ? null : reader.GetFieldValue<DateTimeOffset>(1).ToUniversalTime(),
                        reader.IsDBNull(2) ? null : reader.GetFieldValue<DateTimeOffset>(2).ToUniversalTime());
                    if (DirectorDeliveryEligibilityRules.IsCoveringVerifiedAssignment(row, now))
                    {
                        covering.Add(reader.GetFieldValue<Guid>(0));
                    }
                }

                successors = covering.ToArray();
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            claimant = null;
            successors = [];
        }

        Guid[] owners = [];
        if (_owner is not null)
        {
            try
            {
                await using NpgsqlConnection ownerConnection = await _owner.OpenConnectionAsync(ct).ConfigureAwait(false);
                await using var ownerCommand = new NpgsqlCommand(DirectorDeliverySql.ActiveOwners, ownerConnection);
                await using NpgsqlDataReader reader = await ownerCommand.ExecuteReaderAsync(ct).ConfigureAwait(false);
                var found = new List<Guid>();
                while (await reader.ReadAsync(ct).ConfigureAwait(false))
                {
                    found.Add(reader.GetFieldValue<Guid>(0));
                }

                owners = found.ToArray();
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception)
            {
                owners = [];
            }
        }

        return DirectorDeliveryArchiveRecipientRules.Resolve(claimant, successors, owners);
    }
}
