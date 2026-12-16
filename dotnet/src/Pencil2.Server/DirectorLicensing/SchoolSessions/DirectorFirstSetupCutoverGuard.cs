using Npgsql;
using Pencil2.Server.Tenancy.Invitations;

namespace Pencil2.Server.DirectorLicensing;

/// <summary>
/// Registry-backed B3 (P2-3) cutover guard for first-setup progress: closes
/// <c>GET/PUT /api/v1/auth/invitations/first-setup/progress</c> (403) as soon
/// as a tenant is Frozen, has a blocking archive, or its personal assignment
/// has ended / reached cutoff (even if the lifecycle worker has not yet moved
/// <c>registry.tenants.status</c> to <c>Archiving</c>).
/// </summary>
internal sealed class DirectorFirstSetupCutoverGuard(
    NpgsqlDataSource? entitlements,
    TimeProvider clock) : IFirstSetupProgressCutoverGuard
{
    private readonly NpgsqlDataSource? _entitlements = entitlements;
    private readonly TimeProvider _clock = clock ?? throw new ArgumentNullException(nameof(clock));

    public async Task<bool> IsClosedByCutoverAsync(
        string normalizedLoginCode, Guid? tenantId, long? ownerUserId, CancellationToken ct)
    {
        if (_entitlements is null)
        {
            return false;
        }

        await using NpgsqlConnection connection = await _entitlements.OpenConnectionAsync(ct).ConfigureAwait(false);
        Guid? resolvedTenantId = tenantId is { } id && id != Guid.Empty ? id : null;
        if (resolvedTenantId is null && !string.IsNullOrWhiteSpace(normalizedLoginCode))
        {
            await using NpgsqlCommand lookup = SchoolSessionRegistryQueries.Command(connection, """
                SELECT tenant_id FROM director.school_profiles WHERE school_code = @p1;
                """, SchoolSessionRegistryQueries.P("p1", normalizedLoginCode));
            resolvedTenantId = await lookup.ExecuteScalarAsync(ct).ConfigureAwait(false) as Guid?;
        }

        if (resolvedTenantId is null)
        {
            return false;
        }

        string? mode = await SchoolSessionRegistryQueries.LoadModeAsync(connection, resolvedTenantId.Value, ct)
            .ConfigureAwait(false);
        if (mode is null
            || string.Equals(mode, SchoolSessionEntitlementModes.Legacy, StringComparison.Ordinal)
            || string.Equals(mode, SchoolSessionEntitlementModes.Shadow, StringComparison.Ordinal))
        {
            return false;
        }

        if (string.Equals(mode, SchoolSessionEntitlementModes.Frozen, StringComparison.Ordinal))
        {
            return true;
        }

        if (!string.Equals(mode, SchoolSessionEntitlementModes.Personal, StringComparison.Ordinal))
        {
            return true;
        }

        SchoolSessionArchiveSnapshot? archive = await SchoolSessionRegistryQueries
            .LoadArchiveAsync(connection, resolvedTenantId.Value, ct).ConfigureAwait(false);
        if (archive is not null
            && archive.Status is not ("Restored" or "OperationallyDeleted" or "BackupExpiryVerified"))
        {
            return true;
        }

        DateTimeOffset now = _clock.GetUtcNow().ToUniversalTime();
        if (ownerUserId is { } uid && uid > 0)
        {
            await using NpgsqlCommand userAssignment = SchoolSessionRegistryQueries.Command(connection, """
                SELECT status, starts_at, ends_at
                FROM director.assignments
                WHERE tenant_id = @p1 AND local_user_id = @p2
                ORDER BY version DESC, id DESC
                LIMIT 1;
                """, SchoolSessionRegistryQueries.P("p1", resolvedTenantId.Value), SchoolSessionRegistryQueries.P("p2", uid));
            await using NpgsqlDataReader reader = await userAssignment.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (!await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                return false;
            }

            return !IsAssignmentOpen(reader, now);
        }

        // No specific local user id yet (pre-resolution / endpoint check):
        // if any assignment exists for this tenant, at least one must still be open.
        await using NpgsqlCommand anyAssignment = SchoolSessionRegistryQueries.Command(connection, """
            SELECT status, starts_at, ends_at
            FROM director.assignments
            WHERE tenant_id = @p1;
            """, SchoolSessionRegistryQueries.P("p1", resolvedTenantId.Value));
        await using NpgsqlDataReader anyReader = await anyAssignment.ExecuteReaderAsync(ct).ConfigureAwait(false);
        bool sawAny = false;
        while (await anyReader.ReadAsync(ct).ConfigureAwait(false))
        {
            sawAny = true;
            if (IsAssignmentOpen(anyReader, now))
            {
                return false;
            }
        }

        return sawAny;
    }

    private static bool IsAssignmentOpen(NpgsqlDataReader reader, DateTimeOffset now)
    {
        string status = reader.GetString(0);
        DateTimeOffset? startsAt = reader.IsDBNull(1) ? null : reader.GetFieldValue<DateTimeOffset>(1).ToUniversalTime();
        DateTimeOffset? endsAt = reader.IsDBNull(2) ? null : reader.GetFieldValue<DateTimeOffset>(2).ToUniversalTime();

        if (!string.Equals(status, SchoolSessionAssignmentStatuses.Active, StringComparison.Ordinal)
            && !string.Equals(status, SchoolSessionAssignmentStatuses.Ending, StringComparison.Ordinal)
            && !string.Equals(status, SchoolSessionAssignmentStatuses.Verified, StringComparison.Ordinal))
        {
            return false;
        }

        if (startsAt is { } s && now < s)
        {
            return false;
        }

        if (endsAt is { } e && now >= e)
        {
            return false;
        }

        return true;
    }
}
