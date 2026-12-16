using Pencil2.Application.Auth;
// Stage 11: registry-backed school-session services. All reads go through
// the entitlements data source (DirectorDatabase.Entitlements); no routing
// connection is ever used for these decisions and no client-supplied tenant
// can widen them: every query is scoped by the server-proven director,
// tenant and token hash. The pure decisions live in SchoolSessionPolicy.
using Npgsql;
using Pencil2.Domain.Identity;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Security;
using Pencil2.Server.Tenancy.Routing;

namespace Pencil2.Server.DirectorLicensing;

/// <summary>
/// Durable binding between an issued school-session token hash and its
/// assignment. Backed by <c>director.school_session_bindings</c>
/// (SchoolSessions.sql); the parent must grant the runtime role used here
/// INSERT/SELECT/DELETE on that table (see the SQL header).
/// </summary>
public interface ISchoolSessionBindingStore
{
    Task RecordAsync(SchoolSessionBindingRecord binding, CancellationToken ct);
    Task<SchoolSessionBindingRecord?> FindByTokenHashAsync(string tokenHash, CancellationToken ct);
    Task DeleteByTokenHashAsync(string tokenHash, CancellationToken ct);

    /// <summary>Deletes every binding issued for an assignment; returns how many rows were removed.</summary>
    Task<int> RevokeForAssignmentAsync(Guid assignmentId, CancellationToken ct);
}

/// <summary>Loads the registry snapshot behind an assignment open, scoped to the verified director.</summary>
internal interface ISchoolSessionSnapshotLoader
{
    /// <summary>Returns null when the assignment is missing or belongs to another director.</summary>
    Task<SchoolSessionOpenSnapshot?> LoadForOpenAsync(Guid directorId, Guid assignmentId, CancellationToken ct);
}

/// <summary>
/// Live per-request school-session validation. Implementations re-read the
/// registry on every call (no cached allow decision crosses requests) and
/// fail closed to <see cref="SchoolSessionDecisionKind.Unavailable"/> when
/// the registry cannot be checked.
/// </summary>
public interface ISchoolSessionAssignmentValidator
{
    Task<SchoolSessionDecision> ValidateAsync(
        OpaqueSessionRecord session, Guid tenantId, long accessGeneration, CancellationToken ct);

    /// <summary>
    /// Current entitlement mode for a tenant, or null when no row exists
    /// (not migrated). Throws when the registry cannot be read; callers that
    /// close a local-password path must treat a throw as fail-closed.
    /// </summary>
    Task<string?> GetModeAsync(Guid tenantId, CancellationToken ct);

    Task<Guid?> CurrentOfficeSponsorAsync(Guid tenantId, long userId, CancellationToken ct) =>
        Task.FromResult<Guid?>(null);
}

/// <summary>Resolves a server-proven tenant id to its verified destination (never a client-supplied code).</summary>
internal interface ISchoolSessionDestinationResolver
{
    Task<TenantDestination> ResolveAsync(Guid tenantId, CancellationToken ct);

    Task<TenantDestination> ResolveTrialMergeSourceAsync(Guid workspaceId, long generation, CancellationToken ct) =>
        ResolveAsync(workspaceId, ct);
}

/// <summary>Issues the opaque school session inside the caller's entered tenant operation.</summary>
internal interface ISchoolSessionIssuer
{
    Task<(string RawToken, OpaqueSessionRecord Session)> IssueAsync(SchoolSessionIssueRequest request, CancellationToken ct);
}

internal sealed class DirectorSchoolSessionBindingStore(
    NpgsqlDataSource? entitlements) : ISchoolSessionBindingStore
{
    private readonly NpgsqlDataSource? _entitlements = entitlements;

    public async Task RecordAsync(SchoolSessionBindingRecord binding, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(binding);
        NpgsqlDataSource dataSource = RequireDataSource();
        await using NpgsqlConnection connection = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction tx = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);

        if (binding.DeviceId is { } deviceId)
        {
            await using NpgsqlCommand hasDevices = new(
                "SELECT to_regclass('director.director_devices') IS NOT NULL;", connection, tx);
            if (await hasDevices.ExecuteScalarAsync(ct).ConfigureAwait(false) is true)
            {
                await using NpgsqlCommand checkDevice = new("""
                    SELECT status, revoked_at
                    FROM director.director_devices
                    WHERE id = @p1 AND director_id = @p2
                    FOR UPDATE;
                    """, connection, tx);
                checkDevice.Parameters.AddWithValue("p1", deviceId);
                checkDevice.Parameters.AddWithValue("p2", binding.DirectorId);
                await using NpgsqlDataReader reader = await checkDevice.ExecuteReaderAsync(ct).ConfigureAwait(false);
                if (!await reader.ReadAsync(ct).ConfigureAwait(false)
                    || !string.Equals(reader.GetString(0), "Active", StringComparison.Ordinal)
                    || !reader.IsDBNull(1))
                {
                    throw new InvalidOperationException("Personal device is not active for this director.");
                }
            }
        }

        await using NpgsqlCommand command = new("""
            INSERT INTO director.school_session_bindings
                (token_hash, assignment_id, assignment_version, director_id, tenant_id, local_user_id, access_generation, created_at, device_id)
            VALUES (@p1, @p2, @p3, @p4, @p5, @p6, @p7, @p8, @p9)
            ON CONFLICT (token_hash) DO UPDATE SET
                assignment_id = EXCLUDED.assignment_id,
                assignment_version = EXCLUDED.assignment_version,
                director_id = EXCLUDED.director_id,
                tenant_id = EXCLUDED.tenant_id,
                local_user_id = EXCLUDED.local_user_id,
                access_generation = EXCLUDED.access_generation,
                device_id = EXCLUDED.device_id;
            """, connection, tx);
        command.Parameters.Add(SchoolSessionRegistryQueries.P("p1", binding.TokenHash));
        command.Parameters.Add(SchoolSessionRegistryQueries.P("p2", binding.AssignmentId));
        command.Parameters.Add(SchoolSessionRegistryQueries.P("p3", binding.AssignmentVersion));
        command.Parameters.Add(SchoolSessionRegistryQueries.P("p4", binding.DirectorId));
        command.Parameters.Add(SchoolSessionRegistryQueries.P("p5", binding.TenantId));
        command.Parameters.Add(SchoolSessionRegistryQueries.P("p6", binding.LocalUserId));
        command.Parameters.Add(SchoolSessionRegistryQueries.P("p7", binding.AccessGeneration));
        command.Parameters.Add(SchoolSessionRegistryQueries.P("p8", binding.CreatedAtUtc.ToUniversalTime()));
        command.Parameters.Add(SchoolSessionRegistryQueries.P("p9", binding.DeviceId));
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    public async Task<SchoolSessionBindingRecord?> FindByTokenHashAsync(string tokenHash, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tokenHash);
        NpgsqlDataSource dataSource = RequireDataSource();
        await using NpgsqlConnection connection = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        return await SchoolSessionRegistryQueries.LoadBindingAsync(connection, tokenHash, ct).ConfigureAwait(false);
    }

    public async Task DeleteByTokenHashAsync(string tokenHash, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tokenHash);
        NpgsqlDataSource dataSource = RequireDataSource();
        await using NpgsqlConnection connection = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlCommand command = SchoolSessionRegistryQueries.Command(connection, """
            DELETE FROM director.school_session_bindings WHERE token_hash = @p1;
            """, SchoolSessionRegistryQueries.P("p1", tokenHash));
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task<int> RevokeForAssignmentAsync(Guid assignmentId, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(assignmentId, Guid.Empty);
        NpgsqlDataSource dataSource = RequireDataSource();
        await using NpgsqlConnection connection = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlCommand command = SchoolSessionRegistryQueries.Command(connection, """
            DELETE FROM director.school_session_bindings WHERE assignment_id = @p1;
            """, SchoolSessionRegistryQueries.P("p1", assignmentId));
        return await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private NpgsqlDataSource RequireDataSource() =>
        _entitlements ?? throw new InvalidOperationException(
            "School-session binding store has no entitlements data source; director licensing is not wired.");
}

internal sealed class DirectorSchoolSessionSnapshotLoader(NpgsqlDataSource? entitlements) : ISchoolSessionSnapshotLoader
{
    private readonly NpgsqlDataSource? _entitlements = entitlements;

    public async Task<SchoolSessionOpenSnapshot?> LoadForOpenAsync(Guid directorId, Guid assignmentId, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(directorId, Guid.Empty);
        ArgumentOutOfRangeException.ThrowIfEqual(assignmentId, Guid.Empty);
        NpgsqlDataSource dataSource = _entitlements ?? throw new InvalidOperationException(
            "School-session snapshot loader has no entitlements data source; director licensing is not wired.");
        await using NpgsqlConnection connection = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        return await SchoolSessionRegistryQueries.LoadOpenSnapshotAsync(connection, directorId, assignmentId, ct)
            .ConfigureAwait(false);
    }
}

internal sealed class DirectorSchoolSessionAssignmentValidator(
    NpgsqlDataSource? entitlements,
    TimeProvider clock,
    DirectorTrialSessions? trials = null) : ISchoolSessionAssignmentValidator
{
    private readonly NpgsqlDataSource? _entitlements = entitlements;
    private readonly TimeProvider _clock = clock ?? throw new ArgumentNullException(nameof(clock));

    public async Task<SchoolSessionDecision> ValidateAsync(
        OpaqueSessionRecord session, Guid tenantId, long accessGeneration, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentOutOfRangeException.ThrowIfEqual(tenantId, Guid.Empty);
        if (_entitlements is null)
        {
            return SchoolSessionDecision.Unavailable();
        }

        try
        {
            if (trials is not null && await trials.ValidateAsync(session, tenantId, accessGeneration, ct)
                    .ConfigureAwait(false) is { } trial)
            {
                return trial;
            }

            await using NpgsqlConnection connection = await _entitlements.OpenConnectionAsync(ct).ConfigureAwait(false);
            string? mode = await SchoolSessionRegistryQueries.LoadModeAsync(connection, tenantId, ct)
                .ConfigureAwait(false);
            if (mode is null
                || string.Equals(mode, SchoolSessionEntitlementModes.Legacy, StringComparison.Ordinal)
                || string.Equals(mode, SchoolSessionEntitlementModes.Shadow, StringComparison.Ordinal))
            {
                return SchoolSessionDecision.Legacy();
            }

            SchoolSessionBindingRecord? binding =
                await SchoolSessionRegistryQueries.LoadBindingAsync(connection, session.TokenHash, ct)
                    .ConfigureAwait(false);

            SchoolSessionAssignmentSnapshot? assignment = null;
            SchoolSessionAccountSnapshot? account = null;
            SchoolSessionLicenseSnapshot? license = null;
            bool profileExists = false;
            SchoolSessionArchiveSnapshot? archive = null;
            if (binding is not null
                && string.Equals(mode, SchoolSessionEntitlementModes.Personal, StringComparison.Ordinal))
            {
                assignment = await SchoolSessionRegistryQueries.LoadAssignmentAsync(
                    connection, binding.AssignmentId, binding.DirectorId, ct).ConfigureAwait(false);
                account = await SchoolSessionRegistryQueries.LoadAccountAsync(
                    connection, binding.DirectorId, ct).ConfigureAwait(false);
                license = await SchoolSessionRegistryQueries.LoadLicenseAsync(
                    connection, binding.DirectorId, ct).ConfigureAwait(false);
                profileExists = await SchoolSessionRegistryQueries.ProfileExistsAsync(connection, tenantId, ct)
                    .ConfigureAwait(false);
                archive = await SchoolSessionRegistryQueries.LoadArchiveAsync(connection, tenantId, ct)
                    .ConfigureAwait(false);
            }

            bool isDirecteur = string.Equals(
                Roles.Normalize(session.Role), Roles.Directeur, StringComparison.Ordinal);
            var snapshot = new SchoolSessionAccessSnapshot(
                mode, binding, session.UserId, isDirecteur, tenantId, accessGeneration,
                assignment, account, profileExists, license, archive);
            return SchoolSessionPolicy.DecideAccess(
                _clock.GetUtcNow().ToUniversalTime(), snapshot);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is NpgsqlException or TimeoutException or InvalidOperationException)
        {
            // Registry unreachable/miswired: deny with a retryable outcome,
            // never fall back to a cached or default allow.
            return SchoolSessionDecision.Unavailable();
        }
    }

    public async Task<Guid?> CurrentOfficeSponsorAsync(Guid tenantId, long userId, CancellationToken ct)
    {
        if (_entitlements is null || userId <= 0)
        {
            return null;
        }

        await using var command = _entitlements.CreateCommand("""
            SELECT a.id FROM director.assignments a
            JOIN director.accounts d ON d.id=a.director_id
            JOIN director.licenses l ON l.director_id=a.director_id
            JOIN director.entitlement_sources s ON s.tenant_id=a.tenant_id
            WHERE a.tenant_id=@tenant AND a.local_user_id=@user AND s.mode='Personal'
              AND d.verified_at IS NOT NULL AND d.status='Active' AND a.status IN ('Active','Ending')
              AND a.starts_at<=@now AND (a.ends_at IS NULL OR a.ends_at>@now)
              AND l.kind IN ('Paid','Grant') AND l.starts_at<=@now AND l.ends_at>@now
            """);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("user", userId);
        command.Parameters.AddWithValue("now", _clock.GetUtcNow());
        return await command.ExecuteScalarAsync(ct).ConfigureAwait(false) as Guid?;
    }

    public async Task<string?> GetModeAsync(Guid tenantId, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(tenantId, Guid.Empty);
        NpgsqlDataSource dataSource = _entitlements ?? throw new InvalidOperationException(
            "School-session validator has no entitlements data source; director licensing is not wired.");
        await using NpgsqlConnection connection = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        return await SchoolSessionRegistryQueries.LoadModeAsync(connection, tenantId, ct).ConfigureAwait(false);
    }
}

internal sealed class TenantRouterSchoolSessionDestinationResolver(TenantRouter? router) : ISchoolSessionDestinationResolver
{
    private readonly TenantRouter? _router = router;

    public Task<TenantDestination> ResolveAsync(Guid tenantId, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(tenantId, Guid.Empty);
        TenantRouter router = _router ?? throw new InvalidOperationException(
            "School-session destination resolver has no tenant router; tenant hosting is not wired.");
        return router.ResolveAsync(tenantId, ct);
    }

    public Task<TenantDestination> ResolveTrialMergeSourceAsync(Guid workspaceId, long generation, CancellationToken ct) =>
        (_router ?? throw new InvalidOperationException("Trial merge requires tenant routing."))
            .ResolveTrialMergeSourceAsync(workspaceId, generation, ct);
}

internal static class SchoolSessionRegistryQueries
{
    internal static async Task<string?> LoadModeAsync(NpgsqlConnection connection, Guid tenantId, CancellationToken ct)
    {
        await using NpgsqlCommand command = Command(connection, """
            SELECT mode FROM director.entitlement_sources WHERE tenant_id = @p1;
            """, P("p1", tenantId));
        return await command.ExecuteScalarAsync(ct).ConfigureAwait(false) as string;
    }

    internal static async Task<SchoolSessionBindingRecord?> LoadBindingAsync(
        NpgsqlConnection connection, string tokenHash, CancellationToken ct)
    {
        await using NpgsqlCommand command = Command(connection, """
            SELECT assignment_id, assignment_version, director_id, tenant_id, local_user_id, access_generation, created_at, device_id
            FROM director.school_session_bindings WHERE token_hash = @p1;
            """, P("p1", tokenHash));
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return null;
        }

        return new SchoolSessionBindingRecord(
            tokenHash,
            reader.GetFieldValue<Guid>(0),
            reader.GetFieldValue<long>(1),
            reader.GetFieldValue<Guid>(2),
            reader.GetFieldValue<Guid>(3),
            reader.GetFieldValue<long>(4),
            reader.GetFieldValue<long>(5),
            reader.GetFieldValue<DateTimeOffset>(6).ToUniversalTime(),
            reader.IsDBNull(7) ? null : reader.GetFieldValue<Guid>(7));
    }

    internal static async Task<SchoolSessionAssignmentSnapshot?> LoadAssignmentAsync(
        NpgsqlConnection connection, Guid assignmentId, Guid directorId, CancellationToken ct)
    {
        await using NpgsqlCommand command = Command(connection, """
            SELECT tenant_id, local_user_id, status, version, starts_at, ends_at
            FROM director.assignments WHERE id = @p1 AND director_id = @p2;
            """, P("p1", assignmentId), P("p2", directorId));
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return null;
        }

        return new SchoolSessionAssignmentSnapshot(
            assignmentId,
            directorId,
            reader.GetFieldValue<Guid>(0),
            reader.IsDBNull(1) ? null : reader.GetFieldValue<long>(1),
            reader.GetString(2),
            reader.GetFieldValue<long>(3),
            reader.IsDBNull(4) ? null : reader.GetFieldValue<DateTimeOffset>(4).ToUniversalTime(),
            reader.IsDBNull(5) ? null : reader.GetFieldValue<DateTimeOffset>(5).ToUniversalTime());
    }

    internal static async Task<SchoolSessionAccountSnapshot?> LoadAccountAsync(
        NpgsqlConnection connection, Guid directorId, CancellationToken ct)
    {
        await using NpgsqlCommand command = Command(connection, """
            SELECT verified_at, status FROM director.accounts WHERE id = @p1;
            """, P("p1", directorId));
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return null;
        }

        return new SchoolSessionAccountSnapshot(
            !reader.IsDBNull(0),
            reader.IsDBNull(1) ? string.Empty : reader.GetString(1));
    }

    internal static async Task<bool> ProfileExistsAsync(NpgsqlConnection connection, Guid tenantId, CancellationToken ct)
    {
        await using NpgsqlCommand command = Command(connection, """
            SELECT 1 FROM director.school_profiles WHERE tenant_id = @p1;
            """, P("p1", tenantId));
        return await command.ExecuteScalarAsync(ct).ConfigureAwait(false) is not null;
    }

    internal static async Task<SchoolSessionLicenseSnapshot?> LoadLicenseAsync(
        NpgsqlConnection connection, Guid directorId, CancellationToken ct)
    {
        await using NpgsqlCommand command = Command(connection, """
            SELECT kind, starts_at, ends_at FROM director.licenses WHERE director_id = @p1;
            """, P("p1", directorId));
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return null;
        }

        return new SchoolSessionLicenseSnapshot(
            reader.GetString(0),
            reader.GetFieldValue<DateTimeOffset>(1).ToUniversalTime(),
            reader.GetFieldValue<DateTimeOffset>(2).ToUniversalTime());
    }

    internal static async Task<SchoolSessionArchiveSnapshot?> LoadArchiveAsync(
        NpgsqlConnection connection, Guid tenantId, CancellationToken ct)
    {
        await using NpgsqlCommand command = Command(connection, """
            SELECT status, generation, cutoff, (to_jsonb(ar)->>'replacement_access_generation')::bigint
            FROM director.archives ar
            WHERE tenant_id = @p1 ORDER BY generation DESC LIMIT 1;
            """, P("p1", tenantId));
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return null;
        }

        return new SchoolSessionArchiveSnapshot(
            reader.GetString(0),
            reader.GetFieldValue<long>(1),
            reader.GetFieldValue<DateTimeOffset>(2).ToUniversalTime(),
            reader.IsDBNull(3) ? null : reader.GetInt64(3));
    }

    internal static async Task<SchoolSessionOpenSnapshot?> LoadOpenSnapshotAsync(
        NpgsqlConnection connection, Guid directorId, Guid assignmentId, CancellationToken ct)
    {
        SchoolSessionAssignmentSnapshot assignment;
        SchoolSessionAccountSnapshot account;
        await using (NpgsqlCommand command = Command(connection, """
            SELECT a.tenant_id, a.local_user_id, a.status, a.version, a.starts_at, a.ends_at,
                   acc.verified_at, acc.status
            FROM director.assignments a
            JOIN director.accounts acc ON acc.id = a.director_id
            WHERE a.id = @p1 AND a.director_id = @p2;
            """, P("p1", assignmentId), P("p2", directorId)))
        await using (NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            if (!await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                return null;
            }

            assignment = new SchoolSessionAssignmentSnapshot(
                assignmentId,
                directorId,
                reader.GetFieldValue<Guid>(0),
                reader.IsDBNull(1) ? null : reader.GetFieldValue<long>(1),
                reader.GetString(2),
                reader.GetFieldValue<long>(3),
                reader.IsDBNull(4) ? null : reader.GetFieldValue<DateTimeOffset>(4).ToUniversalTime(),
                reader.IsDBNull(5) ? null : reader.GetFieldValue<DateTimeOffset>(5).ToUniversalTime());
            account = new SchoolSessionAccountSnapshot(
                !reader.IsDBNull(6),
                reader.IsDBNull(7) ? string.Empty : reader.GetString(7));
        }

        Guid tenantId = assignment.TenantId;
        bool profileExists = await ProfileExistsAsync(connection, tenantId, ct).ConfigureAwait(false);
        string? mode = await LoadModeAsync(connection, tenantId, ct).ConfigureAwait(false);
        SchoolSessionLicenseSnapshot? license = await LoadLicenseAsync(connection, directorId, ct)
            .ConfigureAwait(false);
        SchoolSessionArchiveSnapshot? archive = await LoadArchiveAsync(connection, tenantId, ct)
            .ConfigureAwait(false);
        return new SchoolSessionOpenSnapshot(account, assignment, profileExists, mode, license, archive);
    }

    internal static NpgsqlCommand Command(NpgsqlConnection connection, string sql, params NpgsqlParameter[] parameters)
    {
        var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddRange(parameters);
        return command;
    }

    internal static NpgsqlParameter P(string name, object? value) => new(name, value ?? DBNull.Value);
}
