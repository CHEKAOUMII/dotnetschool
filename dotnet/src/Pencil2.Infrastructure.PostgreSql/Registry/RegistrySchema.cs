using System.Data;
using Npgsql;

namespace Pencil2.Infrastructure.PostgreSql.Registry;

/// <summary>
/// Owns the central registry database schema (<c>registry</c> schema), which is
/// deliberately separate from the per-school EF Core migrations in
/// <see cref="Pencil2.Infrastructure.PostgreSql.Migrations"/>: the registry only
/// stores routing and lifecycle facts about tenants, never school records or
/// user passwords (multi-school spec §1.1, wave-1 decision batch 03).
/// </summary>
/// <remarks>
/// <see cref="MigrateAsync"/> is repeatable: every statement is idempotent
/// (<c>IF NOT EXISTS</c> / <c>CREATE OR REPLACE</c>) so it can run on a fresh
/// registry database and again on an already-migrated one. It must be called
/// on an already-open connection (typically owned by the operator/provisioner,
/// never by the HTTP server role). <see cref="GrantAsync"/> then applies the
/// separated, minimal privileges for the runtime roles; roles themselves are
/// created by the operator/fixture outside this code.
/// </remarks>
public static class RegistrySchema
{
    /// <summary>
    /// Creates or upgrades the <c>registry</c> schema on an open registry
    /// connection: <c>registry.tenants</c>, the <c>registry.routing</c> view,
    /// and the append-only <c>registry.audit_events</c> table. Safe to repeat.
    /// </summary>
    /// <param name="connection">An open connection to the registry database.</param>
    /// <param name="ct">Cancellation token.</param>
    public static async Task MigrateAsync(NpgsqlConnection connection, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        EnsureOpen(connection);

        await using var transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(MigrationSql, connection, transaction);
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        await transaction.CommitAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Applies the separated minimal privileges for the three runtime registry
    /// roles on an open, already-migrated registry connection. Roles must
    /// already exist; this method never creates roles or handles secrets.
    /// </summary>
    /// <remarks>
    /// <list type="bullet">
    /// <item><paramref name="router"/> may read only the <c>registry.routing</c>
    /// view (tenant destination, status and generations) — never
    /// <c>registry.tenants</c> directly and never audit rows.</item>
    /// <item><paramref name="appender"/> may only <c>INSERT</c> into
    /// <c>registry.audit_events</c> (append-only audit); it cannot read, update
    /// or delete audit rows.</item>
    /// <item><paramref name="support"/> is read-only: it may read the routing
    /// view and the audit events for diagnosis, but cannot change tenants or
    /// audit rows.</item>
    /// </list>
    /// Existing privileges of the three roles on registry objects are revoked
    /// first, so re-running this method converges the roles to exactly these
    /// privileges. Role names are quoted as identifiers, never interpolated
    /// raw into SQL.
    /// </remarks>
    /// <param name="connection">An open connection to the migrated registry database.</param>
    /// <param name="router">Name of the routing (read-only view) role.</param>
    /// <param name="appender">Name of the audit-append (insert-only) role.</param>
    /// <param name="support">Name of the read-only support role.</param>
    /// <param name="ct">Cancellation token.</param>
    public static async Task GrantAsync(
        NpgsqlConnection connection,
        string router,
        string appender,
        string support,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        string routerIdentifier = QuoteRoleName(router, nameof(router));
        string appenderIdentifier = QuoteRoleName(appender, nameof(appender));
        string supportIdentifier = QuoteRoleName(support, nameof(support));
        if (string.Equals(routerIdentifier, appenderIdentifier, StringComparison.OrdinalIgnoreCase)
            || string.Equals(routerIdentifier, supportIdentifier, StringComparison.OrdinalIgnoreCase)
            || string.Equals(appenderIdentifier, supportIdentifier, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                "The router, appender and support registry roles must be three distinct roles.");
        }

        EnsureOpen(connection);

        string sql = $$"""
            REVOKE ALL PRIVILEGES ON SCHEMA registry FROM {{routerIdentifier}}, {{appenderIdentifier}}, {{supportIdentifier}};
            REVOKE ALL PRIVILEGES ON registry.tenants, registry.routing, registry.audit_events
                FROM {{routerIdentifier}}, {{appenderIdentifier}}, {{supportIdentifier}};

            GRANT USAGE ON SCHEMA registry TO {{routerIdentifier}};
            GRANT SELECT ON registry.routing TO {{routerIdentifier}};

            GRANT USAGE ON SCHEMA registry TO {{appenderIdentifier}};
            GRANT INSERT ON registry.audit_events TO {{appenderIdentifier}};

            GRANT USAGE ON SCHEMA registry TO {{supportIdentifier}};
            GRANT SELECT (tenant_id, status, revision, access_generation) ON registry.routing TO {{supportIdentifier}};
            GRANT SELECT ON registry.audit_events TO {{supportIdentifier}};
            """;

        await using var transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        await transaction.CommitAsync(ct).ConfigureAwait(false);
    }

    private static void EnsureOpen(NpgsqlConnection connection)
    {
        if (connection.State != ConnectionState.Open)
        {
            throw new InvalidOperationException(
                "RegistrySchema requires an open registry connection; open the connection before calling MigrateAsync or GrantAsync.");
        }
    }

    private static string QuoteRoleName(string role, string paramName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(role, paramName);
        string trimmed = role.Trim();
        if (trimmed.Contains('\0'))
        {
            throw new ArgumentException("A registry role name must not contain a NUL character.", paramName);
        }

        return "\"" + trimmed.Replace("\"", "\"\"") + "\"";
    }

    private const string MigrationSql = """
        SELECT pg_advisory_xact_lock(134546, 3001);
        CREATE SCHEMA IF NOT EXISTS registry;
        REVOKE ALL ON SCHEMA registry FROM PUBLIC;

        CREATE TABLE IF NOT EXISTS registry.tenants (
            tenant_id uuid NOT NULL,
            login_code_normalized text NOT NULL,
            tenant_kind text NOT NULL,
            school_code_normalized text NULL,
            school_code_verified_at timestamptz NULL,
            display_name text NOT NULL,
            status text NOT NULL DEFAULT 'Provisioning',
            cluster_id text NOT NULL,
            database_name text NOT NULL,
            credential_ref text NOT NULL,
            credential_version bigint NOT NULL DEFAULT 1,
            schema_version text NULL,
            verified_at timestamptz NULL,
            access_generation bigint NOT NULL DEFAULT 1,
            revision bigint NOT NULL DEFAULT 1,
            created_at_utc timestamptz NOT NULL DEFAULT now(),
            updated_at_utc timestamptz NOT NULL DEFAULT now(),
            CONSTRAINT pk_tenants PRIMARY KEY (tenant_id),
            CONSTRAINT ck_tenants_login_code_normalized
                CHECK (login_code_normalized ~ '^[A-Z0-9]+(-[A-Z0-9]+)*$'),
            CONSTRAINT ck_tenants_tenant_kind
                CHECK (tenant_kind IN ('Production', 'Trial', 'Training', 'Demo')),
            CONSTRAINT ck_tenants_status
                CHECK (status IN ('Provisioning', 'Active', 'Suspended', 'Maintenance', 'AwaitingActivation', 'Archived')),
            CONSTRAINT ck_tenants_display_name CHECK (btrim(display_name) <> ''),
            CONSTRAINT ck_tenants_school_code
                CHECK (school_code_normalized IS NULL OR (school_code_normalized <> '' AND school_code_normalized = upper(btrim(school_code_normalized)))),
            CONSTRAINT ck_tenants_production_school_code
                CHECK (tenant_kind <> 'Production' OR
                    (school_code_normalized IS NOT NULL AND school_code_verified_at IS NOT NULL)),
            CONSTRAINT ck_tenants_cluster_id CHECK (btrim(cluster_id) <> ''),
            CONSTRAINT ck_tenants_database_name CHECK (btrim(database_name) <> ''),
            CONSTRAINT ck_tenants_credential_ref CHECK (btrim(credential_ref) <> ''),
            CONSTRAINT ck_tenants_credential_version CHECK (credential_version >= 1),
            CONSTRAINT ck_tenants_access_generation CHECK (access_generation >= 1),
            CONSTRAINT ck_tenants_revision CHECK (revision >= 1),
            CONSTRAINT ck_tenants_schema_verified
                CHECK (verified_at IS NULL OR schema_version IS NOT NULL)
        );

        CREATE UNIQUE INDEX IF NOT EXISTS ux_tenants_login_code_normalized
            ON registry.tenants (login_code_normalized);
        CREATE UNIQUE INDEX IF NOT EXISTS ux_tenants_cluster_database
            ON registry.tenants (cluster_id, database_name);
        CREATE UNIQUE INDEX IF NOT EXISTS ux_tenants_school_code_normalized
            ON registry.tenants (school_code_normalized)
            WHERE tenant_kind = 'Production';
        CREATE INDEX IF NOT EXISTS ix_tenants_status
            ON registry.tenants (status);

        CREATE TABLE IF NOT EXISTS registry.audit_events (
            operation_id uuid NOT NULL,
            tenant_id uuid NOT NULL,
            actor text NOT NULL,
            action text NOT NULL,
            reason text NOT NULL,
            outcome text NOT NULL,
            error_code text NULL,
            occurred_at_utc timestamptz NOT NULL DEFAULT now()
        );

        CREATE INDEX IF NOT EXISTS ix_audit_events_operation_id
            ON registry.audit_events (operation_id);
        CREATE INDEX IF NOT EXISTS ix_audit_events_tenant_occurred
            ON registry.audit_events (tenant_id, occurred_at_utc);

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
            IF (NEW.status = 'Suspended' AND OLD.status <> 'Suspended')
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

        DROP TRIGGER IF EXISTS tenants_before_update ON registry.tenants;
        CREATE TRIGGER tenants_before_update
            BEFORE UPDATE ON registry.tenants
            FOR EACH ROW EXECUTE FUNCTION registry.tenants_before_update_guard();

        CREATE OR REPLACE FUNCTION registry.audit_events_append_only_guard()
        RETURNS trigger
        LANGUAGE plpgsql
        AS $guard$
        BEGIN
            RAISE EXCEPTION 'registry.audit_events is append-only'
                USING ERRCODE = '42501';
        END
        $guard$;

        DROP TRIGGER IF EXISTS audit_events_no_update ON registry.audit_events;
        CREATE TRIGGER audit_events_no_update
            BEFORE UPDATE ON registry.audit_events
            FOR EACH ROW EXECUTE FUNCTION registry.audit_events_append_only_guard();

        DROP TRIGGER IF EXISTS audit_events_no_delete ON registry.audit_events;
        CREATE TRIGGER audit_events_no_delete
            BEFORE DELETE ON registry.audit_events
            FOR EACH ROW EXECUTE FUNCTION registry.audit_events_append_only_guard();

        DROP TRIGGER IF EXISTS audit_events_no_truncate ON registry.audit_events;
        CREATE TRIGGER audit_events_no_truncate
            BEFORE TRUNCATE ON registry.audit_events
            FOR EACH STATEMENT EXECUTE FUNCTION registry.audit_events_append_only_guard();

        CREATE OR REPLACE VIEW registry.routing AS
        SELECT
            tenant_id,
            login_code_normalized,
            status,
            cluster_id,
            database_name,
            credential_ref,
            credential_version,
            revision,
            access_generation,
            tenant_kind
        FROM registry.tenants;

        REVOKE ALL ON registry.tenants FROM PUBLIC;
        REVOKE ALL ON registry.routing FROM PUBLIC;
        REVOKE ALL ON registry.audit_events FROM PUBLIC;
        """;
}
