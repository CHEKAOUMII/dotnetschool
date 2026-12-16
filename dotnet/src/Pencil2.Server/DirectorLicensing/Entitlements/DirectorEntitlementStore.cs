using Npgsql;
using NpgsqlTypes;

namespace Pencil2.Server.DirectorLicensing;

/// <summary>
/// Read-only loader for entitlement state on the caller-owned
/// <c>Entitlements</c> data source (<c>DirectorDatabase.Entitlements</c>):
/// the tenant's mode row, its candidate assignments, and the licence/trial
/// rows of the candidate directors. It never writes — trial start is unit
/// 12A's and licence writes are unit 09's. Every query is parameterised;
/// status and mode strings pass through verbatim and are parsed
/// case-sensitively by the snapshot types, so unknown stored values fail
/// closed in the evaluator instead of throwing here. The data source is
/// never disposed by this type.
/// </summary>
internal sealed class DirectorEntitlementStore
{
    private readonly NpgsqlDataSource _entitlements;

    internal DirectorEntitlementStore(NpgsqlDataSource entitlements)
    {
        ArgumentNullException.ThrowIfNull(entitlements);
        _entitlements = entitlements;
    }

    /// <summary>
    /// Loads everything the evaluator needs for one tenant: mode row (or the
    /// not-migrated Legacy default), assignments in Verified/Active/Ending
    /// for the tenant, and each candidate director's licence and trial rows.
    /// </summary>
    internal async Task<DirectorEntitlementFacts> LoadForTenantAsync(
        Guid tenantId, CancellationToken ct = default)
    {
        if (tenantId == Guid.Empty)
        {
            throw new ArgumentException("Tenant id must not be empty.", nameof(tenantId));
        }

        ct.ThrowIfCancellationRequested();
        await using NpgsqlConnection connection = await _entitlements
            .OpenConnectionAsync(ct).ConfigureAwait(false);

        DirectorEntitlementModeSnapshot mode = await LoadModeAsync(connection, tenantId, ct)
            .ConfigureAwait(false);
        List<DirectorAssignmentSnapshot> assignments = await LoadTenantAssignmentsAsync(
            connection, tenantId, ct).ConfigureAwait(false);

        var licenses = new Dictionary<Guid, DirectorLicenseSnapshot?>();
        var trials = new Dictionary<Guid, DirectorTrialSnapshot?>();
        var seen = new HashSet<Guid>();
        foreach (DirectorAssignmentSnapshot assignment in assignments)
        {
            if (!seen.Add(assignment.DirectorId))
            {
                continue;
            }

            licenses[assignment.DirectorId] = await LoadLicenseAsync(
                connection, assignment.DirectorId, ct).ConfigureAwait(false);
            trials[assignment.DirectorId] = await LoadTrialAsync(
                connection, assignment.DirectorId, ct).ConfigureAwait(false);
        }

        return new DirectorEntitlementFacts(mode, assignments, licenses, trials);
    }

    /// <summary>
    /// Loads one director's licence, trial and assignments (optionally only
    /// for <paramref name="tenantId"/>) for the trial-open path. The mode row
    /// is included when a tenant is supplied; trial decisions ignore it.
    /// </summary>
    internal async Task<DirectorDirectorFacts> LoadForDirectorAsync(
        Guid directorId, Guid? tenantId, CancellationToken ct = default)
    {
        if (directorId == Guid.Empty)
        {
            throw new ArgumentException("Director id must not be empty.", nameof(directorId));
        }

        ct.ThrowIfCancellationRequested();
        await using NpgsqlConnection connection = await _entitlements
            .OpenConnectionAsync(ct).ConfigureAwait(false);

        DirectorEntitlementModeSnapshot mode = tenantId is { } tid
            ? await LoadModeAsync(connection, tid, ct).ConfigureAwait(false)
            : DirectorEntitlementModeSnapshot.NotMigrated;
        DirectorLicenseSnapshot? license = await LoadLicenseAsync(connection, directorId, ct)
            .ConfigureAwait(false);
        DirectorTrialSnapshot? trial = await LoadTrialAsync(connection, directorId, ct)
            .ConfigureAwait(false);
        List<DirectorAssignmentSnapshot> assignments = await LoadDirectorAssignmentsAsync(
            connection, directorId, tenantId, ct).ConfigureAwait(false);

        return new DirectorDirectorFacts(mode, license, trial, assignments);
    }

    private static async Task<DirectorEntitlementModeSnapshot> LoadModeAsync(
        NpgsqlConnection connection, Guid tenantId, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand(
            """
            SELECT mode, revision, migration_operation_id, switched_at
            FROM director.entitlement_sources
            WHERE tenant_id = @tenant_id
            """,
            connection);
        command.Parameters.Add(UuidParameter("tenant_id", tenantId));
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return DirectorEntitlementModeSnapshot.NotMigrated;
        }

        string? rawMode = reader.IsDBNull(0) ? null : reader.GetString(0);
        return new DirectorEntitlementModeSnapshot(
            RowPresent: true,
            Mode: DirectorEntitlementModes.Parse(rawMode),
            RawMode: rawMode,
            Revision: reader.IsDBNull(1) ? null : reader.GetInt64(1),
            MigrationOperationId: reader.IsDBNull(2) ? null : reader.GetGuid(2),
            SwitchedAtUtc: ReadTimestamp(reader, 3));
    }

    private static async Task<List<DirectorAssignmentSnapshot>> LoadTenantAssignmentsAsync(
        NpgsqlConnection connection, Guid tenantId, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand(
            """
            SELECT id, director_id, tenant_id, local_user_id, status, version, starts_at, ends_at
            FROM director.assignments
            WHERE tenant_id = @tenant_id
              AND status IN ('Verified', 'Active', 'Ending')
            ORDER BY id
            """,
            connection);
        command.Parameters.Add(UuidParameter("tenant_id", tenantId));
        var assignments = new List<DirectorAssignmentSnapshot>();
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            assignments.Add(ReadAssignment(reader));
        }

        return assignments;
    }

    private static async Task<List<DirectorAssignmentSnapshot>> LoadDirectorAssignmentsAsync(
        NpgsqlConnection connection, Guid directorId, Guid? tenantId, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand(
            """
            SELECT id, director_id, tenant_id, local_user_id, status, version, starts_at, ends_at
            FROM director.assignments
            WHERE director_id = @director_id
              AND (@tenant_id IS NULL OR tenant_id = @tenant_id)
            ORDER BY id
            """,
            connection);
        command.Parameters.Add(UuidParameter("director_id", directorId));
        command.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid)
        {
            Value = (object?)tenantId ?? DBNull.Value,
        });
        var assignments = new List<DirectorAssignmentSnapshot>();
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            assignments.Add(ReadAssignment(reader));
        }

        return assignments;
    }

    private static async Task<DirectorLicenseSnapshot?> LoadLicenseAsync(
        NpgsqlConnection connection, Guid directorId, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand(
            """
            SELECT kind, starts_at, ends_at, revision, operation_id
            FROM director.licenses
            WHERE director_id = @director_id
            """,
            connection);
        command.Parameters.Add(UuidParameter("director_id", directorId));
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return null;
        }

        return new DirectorLicenseSnapshot(
            directorId,
            reader.IsDBNull(0) ? null : reader.GetString(0),
            ReadTimestamp(reader, 1) ?? DateTimeOffset.UnixEpoch,
            ReadTimestamp(reader, 2) ?? DateTimeOffset.UnixEpoch,
            reader.IsDBNull(3) ? 1 : reader.GetInt64(3),
            reader.IsDBNull(4) ? Guid.Empty : reader.GetGuid(4));
    }

    private static async Task<DirectorTrialSnapshot?> LoadTrialAsync(
        NpgsqlConnection connection, Guid directorId, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand(
            """
            SELECT tenant_id, workspace_id, status, starts_at, ends_at, revision
            FROM director.trials
            WHERE director_id = @director_id
            """,
            connection);
        command.Parameters.Add(UuidParameter("director_id", directorId));
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return null;
        }

        return new DirectorTrialSnapshot(
            directorId,
            reader.GetGuid(0),
            reader.GetGuid(1),
            reader.IsDBNull(2) ? null : reader.GetString(2),
            ReadTimestamp(reader, 3),
            ReadTimestamp(reader, 4),
            reader.IsDBNull(5) ? 1 : reader.GetInt64(5));
    }

    private static DirectorAssignmentSnapshot ReadAssignment(NpgsqlDataReader reader) => new(
        reader.GetGuid(0),
        reader.GetGuid(1),
        reader.GetGuid(2),
        reader.IsDBNull(3) ? null : reader.GetInt64(3),
        reader.IsDBNull(4) ? null : reader.GetString(4),
        reader.IsDBNull(5) ? 1 : reader.GetInt64(5),
        ReadTimestamp(reader, 6),
        ReadTimestamp(reader, 7));

    private static DateTimeOffset? ReadTimestamp(NpgsqlDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal)
            ? null
            : reader.GetFieldValue<DateTimeOffset>(ordinal).ToUniversalTime();

    private static NpgsqlParameter UuidParameter(string name, Guid value) =>
        new(name, NpgsqlDbType.Uuid) { Value = value };
}

/// <summary>
/// One director's stored rows for the trial-open path (unit 11/12A):
/// mode (when a tenant was supplied), licence, trial and assignments.
/// </summary>
internal sealed record DirectorDirectorFacts(
    DirectorEntitlementModeSnapshot Mode,
    DirectorLicenseSnapshot? License,
    DirectorTrialSnapshot? Trial,
    IReadOnlyList<DirectorAssignmentSnapshot> Assignments);
