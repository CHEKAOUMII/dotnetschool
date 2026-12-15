using System.Data;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;
using Npgsql;
using NpgsqlTypes;
using Pencil2.Application.Auth;
using Pencil2.Infrastructure.Importer;

namespace Pencil2.Migrator.Schools.DirectorLicenses.Discovery;

/// <summary>
/// Real read-only PostgreSQL 19 discovery for unit 17A over the
/// pre-migration schema only: <c>registry.tenants</c>, the wave-9
/// <c>registry.tenant_subscriptions</c> / <c>registry.subscription_ledger</c>
/// when present, and <c>public.users</c> in each school database. Every read
/// runs in one REPEATABLE READ READ ONLY transaction, selects no person data
/// beyond an opaque email fingerprint, and writes nothing. It never requires
/// (or applies) the unit-02 schema.
/// </summary>
public static class DirectorLicensePostgresDiscovery
{
    /// <summary>
    /// Reads the registry snapshot (tenants, institutional subscriptions and
    /// ledger summaries) on an already-open registry connection. Director
    /// accounts live in per-school databases, so the returned rows carry
    /// <c>DirectorObservationProvided = false</c> until a caller probes each
    /// school database; the matcher reports those as needs-review, never as
    /// "no director".
    /// </summary>
    public static async Task<IReadOnlyList<DirectorLicenseLegacyInstitution>> ReadRegistrySnapshotAsync(
        NpgsqlConnection connection,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        EnsureOpenOnPostgreSql19(connection);

        await ExecuteAsync(connection, "BEGIN TRANSACTION ISOLATION LEVEL REPEATABLE READ READ ONLY;", ct)
            .ConfigureAwait(false);
        try
        {
            (bool tenantsPresent, bool subscriptionsPresent, bool ledgerPresent) =
                await ReadRegistryPresenceAsync(connection, ct).ConfigureAwait(false);
            if (!tenantsPresent)
            {
                throw new InvalidOperationException(
                    "The registry tenants table is missing; run discovery against a migrated registry database (pre-02 schema).");
            }

            List<DirectorLicenseLegacyInstitution> institutions =
                await ReadRegistryRowsAsync(connection, subscriptionsPresent, ledgerPresent, ct)
                    .ConfigureAwait(false);
            await ExecuteAsync(connection, "COMMIT;", ct).ConfigureAwait(false);
            return institutions;
        }
        catch
        {
            await RollbackQuietlyAsync(connection).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// Reads the director accounts of one school database on an already-open
    /// connection. Legacy stored roles are mapped through
    /// <see cref="LegacyAccountRole"/> (ADR 0004), so pre-migration values
    /// such as <c>principal</c> count as directors. Only an opaque SHA-256
    /// fingerprint of the normalized email is returned; when the account has
    /// no email the fingerprint is null (identity unproven, never guessed
    /// from the local username).
    /// </summary>
    /// <param name="schoolConnection">Open connection to the school database.</param>
    /// <param name="expectedTenantId">
    /// When supplied and the school identity table exists, the identity must
    /// match; a missing identity table is tolerated for older school schemas.
    /// </param>
    /// <param name="ct">Cancellation token.</param>
    public static async Task<IReadOnlyList<DirectorLicenseLegacyDirector>> ReadDirectorsAsync(
        NpgsqlConnection schoolConnection,
        Guid? expectedTenantId = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(schoolConnection);
        EnsureOpenOnPostgreSql19(schoolConnection);

        await ExecuteAsync(schoolConnection, "BEGIN TRANSACTION ISOLATION LEVEL REPEATABLE READ READ ONLY;", ct)
            .ConfigureAwait(false);
        try
        {
            bool usersPresent = await ScalarBoolAsync(
                schoolConnection,
                "SELECT to_regclass('public.users') IS NOT NULL;",
                ct).ConfigureAwait(false);
            if (!usersPresent)
            {
                throw new InvalidOperationException(
                    "The school users table is missing; discovery cannot count directors in an unprovisioned school database.");
            }

            HashSet<string> columns = await ReadUsersColumnsAsync(schoolConnection, ct).ConfigureAwait(false);
            if (!columns.Contains("id") || !columns.Contains("email")
                || !columns.Contains("role") || !columns.Contains("disabled"))
            {
                throw new InvalidOperationException(
                    "The school users table is missing expected account columns (id, email, role, disabled).");
            }

            if (expectedTenantId is not null)
            {
                await RequireTenantIdentityWhenPresentAsync(schoolConnection, expectedTenantId.Value, ct)
                    .ConfigureAwait(false);
            }

            List<DirectorLicenseLegacyDirector> directors =
                await ReadDirectorRowsAsync(schoolConnection, ct).ConfigureAwait(false);
            await ExecuteAsync(schoolConnection, "COMMIT;", ct).ConfigureAwait(false);
            return directors;
        }
        catch
        {
            await RollbackQuietlyAsync(schoolConnection).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// Composes the full 17A simulation: reads the registry snapshot, probes
    /// each school database through the caller-supplied resolver, then runs
    /// the pure matcher. A resolver returning null/blank for a tenant leaves
    /// that institution unobserved (needs-review) instead of falsely
    /// director-less. The resolver owns credential handling; this type only
    /// consumes the resulting read-only connection strings.
    /// </summary>
    public static async Task<DirectorLicenseDiscoveryReport> DiscoverAsync(
        string registryConnectionString,
        Func<DirectorLicenseLegacyInstitution, string?> schoolConnectionStringResolver,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(registryConnectionString);
        ArgumentNullException.ThrowIfNull(schoolConnectionStringResolver);
        await using NpgsqlConnection registryConnection =
            SchoolConnections.Create(registryConnectionString);
        await registryConnection.OpenAsync(ct).ConfigureAwait(false);
        return await DiscoverAsync(registryConnection, schoolConnectionStringResolver, ct)
            .ConfigureAwait(false);
    }

    /// <summary>Composes the full 17A simulation on an already-open registry connection.</summary>
    public static async Task<DirectorLicenseDiscoveryReport> DiscoverAsync(
        NpgsqlConnection registryConnection,
        Func<DirectorLicenseLegacyInstitution, string?> schoolConnectionStringResolver,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(registryConnection);
        ArgumentNullException.ThrowIfNull(schoolConnectionStringResolver);

        IReadOnlyList<DirectorLicenseLegacyInstitution> registrySnapshot =
            await ReadRegistrySnapshotAsync(registryConnection, ct).ConfigureAwait(false);

        var institutions = new List<DirectorLicenseLegacyInstitution>(registrySnapshot.Count);
        foreach (DirectorLicenseLegacyInstitution institution in registrySnapshot)
        {
            string? schoolConnectionString = schoolConnectionStringResolver(institution);
            if (string.IsNullOrWhiteSpace(schoolConnectionString))
            {
                institutions.Add(institution);
                continue;
            }

            await using NpgsqlConnection schoolConnection =
                SchoolConnections.Create(schoolConnectionString);
            await schoolConnection.OpenAsync(ct).ConfigureAwait(false);
            IReadOnlyList<DirectorLicenseLegacyDirector> directors =
                await ReadDirectorsAsync(schoolConnection, institution.TenantId, ct)
                    .ConfigureAwait(false);
            institutions.Add(institution with
            {
                Directors = directors,
                DirectorObservationProvided = true,
            });
        }

        return DirectorLicenseDiscoveryMatcher.Match(institutions);
    }

    private static async Task<(bool Tenants, bool Subscriptions, bool Ledger)> ReadRegistryPresenceAsync(
        NpgsqlConnection connection,
        CancellationToken ct)
    {
        await using NpgsqlCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT to_regclass('registry.tenants') IS NOT NULL,
                   to_regclass('registry.tenant_subscriptions') IS NOT NULL,
                   to_regclass('registry.subscription_ledger') IS NOT NULL;
            """;
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await reader.ReadAsync(ct).ConfigureAwait(false);
        return (reader.GetBoolean(0), reader.GetBoolean(1), reader.GetBoolean(2));
    }

    [SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "The SELECT is composed only from fixed fragments chosen by schema-presence probes; no caller or database value is interpolated into the SQL text.")]
    private static async Task<List<DirectorLicenseLegacyInstitution>> ReadRegistryRowsAsync(
        NpgsqlConnection connection,
        bool subscriptionsPresent,
        bool ledgerPresent,
        CancellationToken ct)
    {
        string subscriptionColumns = subscriptionsPresent
            ? "s.stored_state, s.period_start_utc, s.period_end_utc, s.grace_end_utc, s.retention_end_utc"
            : "NULL::text, NULL::timestamptz, NULL::timestamptz, NULL::timestamptz, NULL::timestamptz";
        string ledgerColumns = ledgerPresent
            ? "lc.entry_count, ll.period_start_utc, ll.period_end_utc"
            : "0::bigint, NULL::timestamptz, NULL::timestamptz";
        string sql = $"""
            SELECT
                t.tenant_id, t.status, t.tenant_kind, t.cluster_id, t.database_name, t.credential_ref,
                {subscriptionColumns},
                {ledgerColumns}
            FROM registry.tenants t
            {(subscriptionsPresent ? "LEFT JOIN registry.tenant_subscriptions s ON s.tenant_id = t.tenant_id" : string.Empty)}
            {(ledgerPresent
                ? """
                  LEFT JOIN LATERAL (
                      SELECT count(*)::bigint AS entry_count
                      FROM registry.subscription_ledger l
                      WHERE l.tenant_id = t.tenant_id) lc ON TRUE
                  LEFT JOIN LATERAL (
                      SELECT period_start_utc, period_end_utc
                      FROM registry.subscription_ledger l
                      WHERE l.tenant_id = t.tenant_id
                      ORDER BY l.seq DESC
                      LIMIT 1) ll ON TRUE
                  """
                : string.Empty)}
            ORDER BY t.tenant_id ASC;
            """;

        await using NpgsqlCommand command = connection.CreateCommand();
        command.CommandText = sql;
        var institutions = new List<DirectorLicenseLegacyInstitution>();
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            institutions.Add(new DirectorLicenseLegacyInstitution
            {
                TenantId = reader.GetGuid(0),
                TenantStatus = ReadText(reader, 1),
                TenantKind = ReadText(reader, 2),
                ClusterId = ReadText(reader, 3),
                DatabaseName = ReadText(reader, 4),
                CredentialRef = ReadText(reader, 5),
                SubscriptionState = ReadText(reader, 6),
                PeriodStartUtc = ReadTimestamp(reader, 7),
                PeriodEndUtc = ReadTimestamp(reader, 8),
                GraceEndUtc = ReadTimestamp(reader, 9),
                RetentionEndUtc = ReadTimestamp(reader, 10),
                LedgerEntryCount = reader.GetInt64(11),
                LedgerLatestPeriodStartUtc = ReadTimestamp(reader, 12),
                LedgerLatestPeriodEndUtc = ReadTimestamp(reader, 13),
                Directors = [],
                DirectorObservationProvided = false,
            });
        }

        return institutions;
    }

    private static async Task<List<DirectorLicenseLegacyDirector>> ReadDirectorRowsAsync(
        NpgsqlConnection connection,
        CancellationToken ct)
    {
        await using NpgsqlCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, email, role, disabled
            FROM public.users
            ORDER BY id ASC;
            """;
        var directors = new List<DirectorLicenseLegacyDirector>();
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            string? role = ReadText(reader, 2);
            if (!string.Equals(
                    LegacyAccountRole.ConvertRole(role).Role,
                    Roles.Directeur,
                    StringComparison.Ordinal))
            {
                continue;
            }

            directors.Add(new DirectorLicenseLegacyDirector(
                Fingerprint: FingerprintEmail(ReadText(reader, 1)),
                Disabled: reader.GetBoolean(3),
                LocalUserId: reader.GetInt64(0)));
        }

        return directors;
    }

    private static string? FingerprintEmail(string? email)
    {
        string normalized = (email ?? string.Empty).Trim().ToLowerInvariant();
        if (normalized.Length == 0)
        {
            return null;
        }

        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes("director-email:v1:" + normalized));
        return Convert.ToHexStringLower(hash);
    }

    private static async Task RequireTenantIdentityWhenPresentAsync(
        NpgsqlConnection connection,
        Guid expectedTenantId,
        CancellationToken ct)
    {
        bool identityPresent = await ScalarBoolAsync(
            connection,
            "SELECT to_regclass('school_identity.identity') IS NOT NULL;",
            ct).ConfigureAwait(false);
        if (!identityPresent)
        {
            return;
        }

        await using NpgsqlCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT count(*)::bigint,
                   count(*) FILTER (WHERE tenant_id = @tenant_id)::bigint
            FROM school_identity.identity;
            """;
        command.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = expectedTenantId });
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await reader.ReadAsync(ct).ConfigureAwait(false);
        long total = reader.GetInt64(0);
        long matching = reader.GetInt64(1);
        if (total != 1 || matching != 1)
        {
            throw new InvalidOperationException(
                "The school database tenant identity does not match the registry tenant; director discovery is refused.");
        }
    }

    private static async Task<HashSet<string>> ReadUsersColumnsAsync(NpgsqlConnection connection, CancellationToken ct)
    {
        var columns = new HashSet<string>(StringComparer.Ordinal);
        await using NpgsqlCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT column_name
            FROM information_schema.columns
            WHERE table_schema = 'public' AND table_name = 'users';
            """;
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            columns.Add(reader.GetString(0));
        }

        return columns;
    }

    private static string? ReadText(NpgsqlDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);

    private static DateTimeOffset? ReadTimestamp(NpgsqlDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetFieldValue<DateTimeOffset>(ordinal);

    private static async Task<bool> ScalarBoolAsync(
        NpgsqlConnection connection,
        string sql,
        CancellationToken ct)
    {
        await using NpgsqlCommand command = connection.CreateCommand();
        command.CommandText = sql;
        object? value = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return value is bool flag && flag;
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql, CancellationToken ct)
    {
        await using NpgsqlCommand command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task RollbackQuietlyAsync(NpgsqlConnection connection)
    {
        try
        {
            await ExecuteAsync(connection, "ROLLBACK;", CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // The original failure is the one to surface; disposal discards the rest.
        }
    }

    private static void EnsureOpenOnPostgreSql19(NpgsqlConnection connection)
    {
        if (connection.State != ConnectionState.Open)
        {
            throw new InvalidOperationException(
                "Director license discovery requires an open PostgreSQL 19 connection; open the connection before calling.");
        }

        if (connection.PostgreSqlVersion.Major != 19)
        {
            throw new InvalidOperationException(
                "Director license discovery requires PostgreSQL 19; the connected server is not PostgreSQL 19.");
        }
    }
}
