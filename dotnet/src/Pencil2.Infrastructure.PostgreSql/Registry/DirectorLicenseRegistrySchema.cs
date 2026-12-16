using System.Data;
using System.Security.Cryptography;
using System.Text;
using Npgsql;

namespace Pencil2.Infrastructure.PostgreSql.Registry;

/// <summary>
/// One independent feature migration for the director personal-license
/// registry (<c>director</c> schema business tables belong to their owning
/// units, not to this infrastructure unit). The <see cref="Name"/> is the
/// stable identity recorded in <c>registry.director_license_migrations</c>;
/// <see cref="Sql"/> is executed verbatim, exactly once, in its own
/// transaction, and is identified by the SHA-256 of its exact text.
/// </summary>
/// <param name="Name">Stable step name: 1-128 characters, first character a letter or digit, then letters, digits, '.', '_' or '-'.</param>
/// <param name="Sql">Idempotent PostgreSQL batch owned by the feature unit (for example its <c>director</c> schema DDL).</param>
public sealed record DirectorLicenseFeatureMigration(string Name, string Sql);

/// <summary>
/// Incremental director-license infrastructure upgrade for pre-existing
/// registry databases (unit 02), plus the execution interface for the
/// feature-specific <c>director</c> schema migrations that separate agents
/// own. This type deliberately creates no director business tables.
/// </summary>
/// <remarks>
/// <see cref="RegistrySchema.MigrateAsync"/> remains the single entry point
/// for existing callers and invokes <see cref="MigrateAsync(NpgsqlConnection, CancellationToken)"/>
/// after its own transaction commits. The core upgrade is repeatable: it
/// widens the tenant status check to admit <c>Archiving</c> in addition to
/// the previously supported values (existing rows and the unchanged
/// <c>registry.routing</c> view stay readable by older readers), replaces
/// the tenants update guard so entering <c>Suspended</c>, <c>Archiving</c>
/// or <c>Archived</c> raises <c>access_generation</c> monotonically, and
/// creates the append-never marker table used by
/// <see cref="ApplyFeatureMigrationAsync"/>. No personal data, credentials
/// or secrets are handled here; role names are never interpolated raw.
/// </remarks>
public static class DirectorLicenseRegistrySchema
{
    /// <summary>Tenant status admitted by the widened check (previously rejected).</summary>
    public const string ArchivingStatus = "Archiving";

    /// <summary>
    /// Applies the repeatable core upgrade on an open registry connection:
    /// status-check widening for <c>Archiving</c>, the access-generation
    /// guard for archive entry, the feature-migration marker table, and a
    /// PUBLIC revoke on the <c>director</c> schema when it already exists.
    /// Safe to run before or after <see cref="RegistrySchema.MigrateAsync"/>;
    /// on a database without <c>registry.tenants</c> the tenant statements
    /// are skipped and <see cref="RegistrySchema.MigrateAsync"/> creates the
    /// current shape.
    /// </summary>
    /// <param name="connection">An open connection to the registry database.</param>
    /// <param name="ct">Cancellation token.</param>
    public static async Task MigrateAsync(NpgsqlConnection connection, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        EnsureOpen(connection);

        await using var transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(CoreUpgradeSql, connection, transaction);
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        await transaction.CommitAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Applies the core upgrade, then executes each feature migration in
    /// order through <see cref="ApplyFeatureMigrationAsync"/> — separately,
    /// one transaction per step, so a failing step neither rolls back steps
    /// already recorded nor records itself.
    /// </summary>
    /// <remarks>
    /// All steps are validated (including that names are unique within the
    /// list) before the core upgrade runs, so an invalid list changes
    /// nothing.
    /// </remarks>
    /// <param name="connection">An open connection to the registry database.</param>
    /// <param name="featureMigrations">Ordered feature steps owned by their units.</param>
    /// <param name="ct">Cancellation token.</param>
    public static async Task MigrateAsync(
        NpgsqlConnection connection,
        IReadOnlyList<DirectorLicenseFeatureMigration> featureMigrations,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(featureMigrations);
        ValidateSteps(featureMigrations);

        await MigrateAsync(connection, ct).ConfigureAwait(false);
        foreach (DirectorLicenseFeatureMigration step in featureMigrations)
        {
            await ApplyFeatureMigrationAsync(connection, step, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Executes one feature migration exactly once. Repeating the same name
    /// with byte-identical SQL is a no-op; the same name with different SQL
    /// is a conflict and throws without executing anything. The step and
    /// its marker row commit atomically under the registry advisory lock.
    /// </summary>
    /// <param name="connection">An open connection to the registry database.</param>
    /// <param name="featureMigration">The named step to apply.</param>
    /// <param name="ct">Cancellation token.</param>
    public static async Task ApplyFeatureMigrationAsync(
        NpgsqlConnection connection,
        DirectorLicenseFeatureMigration featureMigration,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(featureMigration);
        ValidateStep(featureMigration);
        EnsureOpen(connection);

        string checksum = ComputeChecksum(featureMigration.Sql);
        await using var transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        await using (var ensure = new NpgsqlCommand(
            "SELECT pg_advisory_xact_lock(134546, 3001); " + MarkerTableSql, connection, transaction))
        {
            await ensure.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        string? recordedChecksum;
        await using (var read = new NpgsqlCommand(
            "SELECT checksum_sha256 FROM registry.director_license_migrations WHERE name = @name",
            connection,
            transaction))
        {
            read.Parameters.AddWithValue("name", featureMigration.Name);
            recordedChecksum = await read.ExecuteScalarAsync(ct).ConfigureAwait(false) as string;
        }

        if (recordedChecksum is not null)
        {
            if (!string.Equals(recordedChecksum, checksum, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"Director license feature migration '{featureMigration.Name}' was already applied "
                    + "with different SQL. Renaming the step or changing its recorded SQL is not supported.");
            }

            await transaction.CommitAsync(ct).ConfigureAwait(false);
            return;
        }

        await using (var step = new NpgsqlCommand(featureMigration.Sql, connection, transaction))
        {
            await step.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await using (var record = new NpgsqlCommand(
            """
            INSERT INTO registry.director_license_migrations (name, checksum_sha256)
            VALUES (@name, @checksum_sha256)
            """,
            connection,
            transaction))
        {
            record.Parameters.AddWithValue("name", featureMigration.Name);
            record.Parameters.AddWithValue("checksum_sha256", checksum);
            await record.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await transaction.CommitAsync(ct).ConfigureAwait(false);
    }

    private static void ValidateSteps(IReadOnlyList<DirectorLicenseFeatureMigration> steps)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (DirectorLicenseFeatureMigration step in steps)
        {
            ArgumentNullException.ThrowIfNull(step);
            ValidateStep(step);
            if (!names.Add(step.Name))
            {
                throw new ArgumentException(
                    $"Duplicate director license feature migration name '{step.Name}'.", nameof(steps));
            }
        }
    }

    private static void ValidateStep(DirectorLicenseFeatureMigration step)
    {
        if (!IsValidStepName(step.Name))
        {
            throw new ArgumentException(
                "A director license feature migration name must be 1-128 characters, start with a "
                + "letter or digit, and contain only letters, digits, '.', '_' or '-'.",
                nameof(step));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(step.Sql, nameof(step));
    }

    private static bool IsValidStepName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 128)
        {
            return false;
        }

        if (!char.IsLetterOrDigit(name[0]))
        {
            return false;
        }

        foreach (char character in name)
        {
            if (!char.IsLetterOrDigit(character)
                && character is not ('.' or '_' or '-'))
            {
                return false;
            }
        }

        return true;
    }

    private static string ComputeChecksum(string sql) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sql))).ToLowerInvariant();

    private static void EnsureOpen(NpgsqlConnection connection)
    {
        if (connection.State != ConnectionState.Open)
        {
            throw new InvalidOperationException(
                "DirectorLicenseRegistrySchema requires an open registry connection; open the connection first.");
        }
    }

    private const string MarkerTableSql = """
        CREATE TABLE IF NOT EXISTS registry.director_license_migrations (
            name text NOT NULL,
            checksum_sha256 text NOT NULL,
            applied_at_utc timestamptz NOT NULL DEFAULT now(),
            CONSTRAINT pk_director_license_migrations PRIMARY KEY (name),
            CONSTRAINT ck_director_license_migrations_name
                CHECK (name ~ '^[A-Za-z0-9][A-Za-z0-9._-]*$' AND length(name) <= 128),
            CONSTRAINT ck_director_license_migrations_checksum
                CHECK (checksum_sha256 ~ '^[0-9a-f]{64}$')
        );

        REVOKE ALL ON registry.director_license_migrations FROM PUBLIC;
        """;

    private const string CoreUpgradeSql = """
        SELECT pg_advisory_xact_lock(134546, 3001);
        CREATE SCHEMA IF NOT EXISTS registry;
        REVOKE ALL ON SCHEMA registry FROM PUBLIC;

        DO $status$
        BEGIN
            IF to_regclass('registry.tenants') IS NOT NULL THEN
                EXECUTE 'ALTER TABLE registry.tenants DROP CONSTRAINT IF EXISTS ck_tenants_status';
                EXECUTE 'ALTER TABLE registry.tenants ADD CONSTRAINT ck_tenants_status '
                    || 'CHECK (status IN (''Provisioning'', ''Active'', ''Suspended'', ''Maintenance'', '
                    || '''AwaitingActivation'', ''Archiving'', ''Archived''))';
            END IF;
        END
        $status$;

        CREATE OR REPLACE FUNCTION registry.tenants_before_update_guard()
        RETURNS trigger
        LANGUAGE plpgsql
        AS $guard$
        BEGIN
            IF NEW.tenant_id IS DISTINCT FROM OLD.tenant_id THEN
                RAISE EXCEPTION 'registry.tenants.tenant_id is immutable'
                    USING ERRCODE = '42501';
            END IF;
            IF NEW.tenant_kind IS DISTINCT FROM OLD.tenant_kind THEN
                RAISE EXCEPTION 'A new tenant is required for a different tenant kind'
                    USING ERRCODE = '42501';
            END IF;
            IF NEW.tenant_kind = 'Production'
               AND NEW.school_code_normalized IS DISTINCT FROM OLD.school_code_normalized
               AND NEW.school_code_verified_at IS NOT DISTINCT FROM OLD.school_code_verified_at THEN
                RAISE EXCEPTION 'An official school code change requires new verification'
                    USING ERRCODE = '42501';
            END IF;
            IF NEW.credential_version < OLD.credential_version THEN
                RAISE EXCEPTION 'registry.tenants.credential_version cannot decrease'
                    USING ERRCODE = '42501';
            END IF;
            IF NEW.access_generation < OLD.access_generation THEN
                RAISE EXCEPTION 'registry.tenants.access_generation cannot decrease'
                    USING ERRCODE = '42501';
            END IF;
            IF (NEW.status IN ('Suspended', 'Archiving', 'Archived')
                AND OLD.status IS DISTINCT FROM NEW.status)
               OR (NEW.cluster_id, NEW.database_name, NEW.credential_ref, NEW.credential_version)
                  IS DISTINCT FROM (OLD.cluster_id, OLD.database_name, OLD.credential_ref, OLD.credential_version)
            THEN
                NEW.access_generation := greatest(NEW.access_generation, OLD.access_generation + 1);
            END IF;
            NEW.revision := OLD.revision + 1;
            NEW.updated_at_utc := clock_timestamp();
            RETURN NEW;
        END
        $guard$;

        DO $trigger$
        BEGIN
            IF to_regclass('registry.tenants') IS NOT NULL THEN
                EXECUTE 'DROP TRIGGER IF EXISTS tenants_before_update ON registry.tenants';
                EXECUTE 'CREATE TRIGGER tenants_before_update '
                    || 'BEFORE UPDATE ON registry.tenants FOR EACH ROW '
                    || 'EXECUTE FUNCTION registry.tenants_before_update_guard()';
            END IF;
        END
        $trigger$;

        CREATE TABLE IF NOT EXISTS registry.director_license_migrations (
            name text NOT NULL,
            checksum_sha256 text NOT NULL,
            applied_at_utc timestamptz NOT NULL DEFAULT now(),
            CONSTRAINT pk_director_license_migrations PRIMARY KEY (name),
            CONSTRAINT ck_director_license_migrations_name
                CHECK (name ~ '^[A-Za-z0-9][A-Za-z0-9._-]*$' AND length(name) <= 128),
            CONSTRAINT ck_director_license_migrations_checksum
                CHECK (checksum_sha256 ~ '^[0-9a-f]{64}$')
        );

        REVOKE ALL ON registry.director_license_migrations FROM PUBLIC;

        DO $director$
        BEGIN
            IF EXISTS (SELECT 1 FROM information_schema.schemata WHERE schema_name = 'director') THEN
                EXECUTE 'REVOKE ALL ON SCHEMA director FROM PUBLIC';
            END IF;
        END
        $director$;
        """;
}
