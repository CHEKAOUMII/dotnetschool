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

        // Director personal license (unit 02): converge databases created
        // before the Archiving status existed. MigrationSql already carries
        // the current shape for fresh databases and re-applies the guard for
        // existing ones; the incremental pass additionally rewrites the
        // status check on pre-existing tables (CREATE TABLE IF NOT EXISTS
        // cannot) and creates the feature-migration marker table. Both
        // passes are idempotent, so existing callers keep one entry point.
        await DirectorLicenseRegistrySchema.MigrateAsync(connection, ct).ConfigureAwait(false);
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
        string? subscriptions = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        string routerIdentifier = QuoteRoleName(router, nameof(router));
        string appenderIdentifier = QuoteRoleName(appender, nameof(appender));
        string supportIdentifier = QuoteRoleName(support, nameof(support));
        // Wave-9: optional fourth role for the subscription service only
        // (tenant_subscriptions read/write + append-only ledger insert).
        // Null (every pre-wave-9 call site) leaves grants exactly as before.
        string? subscriptionsIdentifier = subscriptions is null
            ? null
            : QuoteRoleName(subscriptions, nameof(subscriptions));
        if (string.Equals(routerIdentifier, appenderIdentifier, StringComparison.OrdinalIgnoreCase)
            || string.Equals(routerIdentifier, supportIdentifier, StringComparison.OrdinalIgnoreCase)
            || string.Equals(appenderIdentifier, supportIdentifier, StringComparison.OrdinalIgnoreCase)
            || (subscriptionsIdentifier is not null
                && (string.Equals(subscriptionsIdentifier, routerIdentifier, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(subscriptionsIdentifier, appenderIdentifier, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(subscriptionsIdentifier, supportIdentifier, StringComparison.OrdinalIgnoreCase))))
        {
            throw new ArgumentException(
                "The router, appender, support and subscriptions registry roles must be distinct roles.");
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

        // Wave-11 (agent-4 P2-1): convergence must also cover the tables
        // added after the original three objects, otherwise stale wider
        // grants survive every re-run. Existence-guarded: provisioning,
        // fleet and invitation tables are created by the Migrator schema
        // steps and may legitimately be absent on a base registry. When no
        // subscriptions role is supplied this still converges the three
        // known roles; a former subscriptions role cannot be revoked by
        // name when the caller no longer passes it (documented residual).
        string revokeeList = subscriptionsIdentifier is null
            ? $"{routerIdentifier}, {appenderIdentifier}, {supportIdentifier}"
            : $"{routerIdentifier}, {appenderIdentifier}, {supportIdentifier}, {subscriptionsIdentifier}";
        string convergenceSql = $$"""
            DO $conv$
            DECLARE r text;
            BEGIN
                FOREACH r IN ARRAY ARRAY['registry.tenant_subscriptions','registry.subscription_ledger',
                    'registry.provisioning_operations','registry.provisioning_steps',
                    'registry.fleet_progress','registry.invitations',
                    'registry.director_license_migrations']
                LOOP
                    IF to_regclass(r) IS NOT NULL THEN
                        EXECUTE format('REVOKE ALL PRIVILEGES ON %s FROM {{revokeeList}}', r);
                    END IF;
                END LOOP;
            END
            $conv$;
            """;
        await using var convergenceCommand =
            new NpgsqlCommand(convergenceSql, connection, transaction);
        await convergenceCommand.ExecuteNonQueryAsync(ct).ConfigureAwait(false);

        // Director personal license (unit 02): the feature-owned
        // `director` schema (business tables are created separately by
        // their units) must never be readable by the routing, audit-append,
        // support or subscription roles, nor by PUBLIC. Guarded so a
        // registry without the director schema yet converges unchanged.
        string directorConvergenceSql = $$"""
            DO $director$
            DECLARE r text;
            BEGIN
                IF EXISTS (SELECT 1 FROM information_schema.schemata WHERE schema_name = 'director') THEN
                    EXECUTE 'REVOKE ALL ON SCHEMA director FROM PUBLIC, {{revokeeList}}';
                    FOR r IN SELECT 'director.' || quote_ident(tablename) FROM pg_tables WHERE schemaname = 'director' LOOP
                        EXECUTE format('REVOKE ALL PRIVILEGES ON %s FROM PUBLIC, {{revokeeList}}', r);
                    END LOOP;
                    FOR r IN SELECT 'director.' || quote_ident(sequencename) FROM pg_sequences WHERE schemaname = 'director' LOOP
                        EXECUTE format('REVOKE ALL PRIVILEGES ON SEQUENCE %s FROM PUBLIC, {{revokeeList}}', r);
                    END LOOP;
                END IF;
            END
            $director$;
            """;
        await using var directorConvergenceCommand =
            new NpgsqlCommand(directorConvergenceSql, connection, transaction);
        await directorConvergenceCommand.ExecuteNonQueryAsync(ct).ConfigureAwait(false);

        await using var command = new NpgsqlCommand(sql, connection, transaction);
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);

        if (subscriptionsIdentifier is not null)
        {
            string subscriptionSql = $"""
                REVOKE ALL PRIVILEGES ON SCHEMA registry FROM {subscriptionsIdentifier};
                REVOKE ALL PRIVILEGES ON registry.tenants, registry.routing, registry.audit_events,
                    registry.tenant_subscriptions, registry.subscription_ledger
                    FROM {subscriptionsIdentifier};

                GRANT USAGE ON SCHEMA registry TO {subscriptionsIdentifier};
                GRANT SELECT, INSERT, UPDATE ON registry.tenant_subscriptions TO {subscriptionsIdentifier};
                GRANT SELECT, INSERT ON registry.subscription_ledger TO {subscriptionsIdentifier};
                GRANT REFERENCES (tenant_id) ON registry.tenants TO {subscriptionsIdentifier};
                """;
            await using var subscriptionCommand =
                new NpgsqlCommand(subscriptionSql, connection, transaction);
            await subscriptionCommand.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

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
                CHECK (status IN ('Provisioning', 'Active', 'Suspended', 'Maintenance', 'AwaitingActivation', 'Archiving', 'Archived')),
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

        -- Incremental widening for databases whose tenants table predates
        -- the Archiving status (CREATE TABLE IF NOT EXISTS above cannot
        -- change an existing check). Widening only: every previously valid
        -- status stays valid, so older readers of registry.routing keep
        -- working; the routing view itself is unchanged.
        ALTER TABLE registry.tenants DROP CONSTRAINT IF EXISTS ck_tenants_status;
        ALTER TABLE registry.tenants ADD CONSTRAINT ck_tenants_status
            CHECK (status IN ('Provisioning', 'Active', 'Suspended', 'Maintenance', 'AwaitingActivation', 'Archiving', 'Archived'));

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
            tenant_kind,
            school_code_normalized
        FROM registry.tenants;

        REVOKE ALL ON registry.tenants FROM PUBLIC;
        REVOKE ALL ON registry.routing FROM PUBLIC;
        REVOKE ALL ON registry.audit_events FROM PUBLIC;

        -- Wave-9 subscription ledger (coordinator fold of
        -- wave9-subscription-ledger-migration.sql.txt, Wave9SubscriptionLedger):
        -- tenant_subscriptions contract row + append-only hash-chained
        -- subscription_ledger. Idempotent; no commercial value is seeded and
        -- enforcement stays behind the disabled-by-default gate.
        CREATE TABLE IF NOT EXISTS registry.tenant_subscriptions (
            tenant_id uuid NOT NULL,
            stored_state text NOT NULL DEFAULT 'Unknown',
            period_start_utc timestamptz NULL,
            period_end_utc timestamptz NULL,
            grace_end_utc timestamptz NULL,
            retention_end_utc timestamptz NULL,
            last_renewal_operation_id text NULL,
            last_suspension_operation_id text NULL,
            revision bigint NOT NULL DEFAULT 1,
            updated_at_utc timestamptz NOT NULL DEFAULT now(),
            CONSTRAINT pk_tenant_subscriptions PRIMARY KEY (tenant_id),
            CONSTRAINT fk_tenant_subscriptions_tenant
                FOREIGN KEY (tenant_id) REFERENCES registry.tenants (tenant_id)
                ON DELETE RESTRICT,
            CONSTRAINT ck_tenant_subscriptions_stored_state
                CHECK (stored_state IN ('Unknown', 'Active', 'Grace', 'ReadOnly', 'Expired', 'NotStarted')),
            CONSTRAINT ck_tenant_subscriptions_period_pair
                CHECK ((period_start_utc IS NULL) = (period_end_utc IS NULL)),
            CONSTRAINT ck_tenant_subscriptions_period_order
                CHECK (period_end_utc IS NULL OR period_end_utc > period_start_utc),
            CONSTRAINT ck_tenant_subscriptions_grace_requires_period
                CHECK (grace_end_utc IS NULL OR period_end_utc IS NOT NULL),
            CONSTRAINT ck_tenant_subscriptions_grace_state_requires_end
                CHECK (stored_state <> 'Grace' OR grace_end_utc IS NOT NULL),
            CONSTRAINT ck_tenant_subscriptions_grace_order
                CHECK (grace_end_utc IS NULL OR grace_end_utc > period_end_utc),
            CONSTRAINT ck_tenant_subscriptions_retention_requires_period
                CHECK (retention_end_utc IS NULL OR period_start_utc IS NOT NULL),
            CONSTRAINT ck_tenant_subscriptions_retention_order
                CHECK (retention_end_utc IS NULL OR retention_end_utc >= period_start_utc),
            CONSTRAINT ck_tenant_subscriptions_renewal_operation
                CHECK (last_renewal_operation_id IS NULL OR btrim(last_renewal_operation_id) <> ''),
            CONSTRAINT ck_tenant_subscriptions_suspension_operation
                CHECK (last_suspension_operation_id IS NULL OR btrim(last_suspension_operation_id) <> ''),
            CONSTRAINT ck_tenant_subscriptions_revision CHECK (revision >= 1)
        );

        CREATE INDEX IF NOT EXISTS ix_tenant_subscriptions_stored_state
            ON registry.tenant_subscriptions (stored_state);

        CREATE OR REPLACE FUNCTION registry.tenant_subscriptions_before_update_guard()
        RETURNS trigger
        LANGUAGE plpgsql
        AS $guard$
        BEGIN
            IF NEW.tenant_id IS DISTINCT FROM OLD.tenant_id THEN
                RAISE EXCEPTION 'registry.tenant_subscriptions.tenant_id is immutable'
                    USING ERRCODE = '42501';
            END IF;
            IF NEW.revision < OLD.revision THEN
                RAISE EXCEPTION 'registry.tenant_subscriptions.revision cannot decrease'
                    USING ERRCODE = '42501';
            END IF;
            NEW.revision := OLD.revision + 1;
            NEW.updated_at_utc := clock_timestamp();
            RETURN NEW;
        END
        $guard$;

        DROP TRIGGER IF EXISTS tenant_subscriptions_before_update ON registry.tenant_subscriptions;
        CREATE TRIGGER tenant_subscriptions_before_update
            BEFORE UPDATE ON registry.tenant_subscriptions
            FOR EACH ROW EXECUTE FUNCTION registry.tenant_subscriptions_before_update_guard();

        CREATE TABLE IF NOT EXISTS registry.subscription_ledger (
            seq bigint GENERATED ALWAYS AS IDENTITY,
            tenant_id uuid NOT NULL,
            operation_id uuid NOT NULL,
            kind text NOT NULL,
            from_state text NOT NULL,
            to_state text NOT NULL,
            period_start_utc timestamptz NULL,
            period_end_utc timestamptz NULL,
            grace_end_utc timestamptz NULL,
            retention_end_utc timestamptz NULL,
            revision_after bigint NOT NULL,
            actor text NOT NULL,
            reason text NOT NULL,
            occurred_at_utc timestamptz NOT NULL,
            prev_fingerprint text NULL,
            entry_fingerprint text NOT NULL,
            CONSTRAINT pk_subscription_ledger PRIMARY KEY (seq),
            CONSTRAINT fk_subscription_ledger_tenant
                FOREIGN KEY (tenant_id) REFERENCES registry.tenants (tenant_id)
                ON DELETE RESTRICT,
            CONSTRAINT uq_subscription_ledger_operation UNIQUE (operation_id),
            CONSTRAINT ck_subscription_ledger_kind
                CHECK (kind IN ('ContractEstablished', 'ContractRenewed', 'ContractExtended',
                                'SubscriptionSuspended', 'StateAdvanced')),
            CONSTRAINT ck_subscription_ledger_from_state
                CHECK (from_state IN ('Unknown', 'Active', 'Grace', 'ReadOnly', 'Expired', 'NotStarted')),
            CONSTRAINT ck_subscription_ledger_to_state
                CHECK (to_state IN ('Unknown', 'Active', 'Grace', 'ReadOnly', 'Expired', 'NotStarted')),
            CONSTRAINT ck_subscription_ledger_period_pair
                CHECK ((period_start_utc IS NULL) = (period_end_utc IS NULL)),
            CONSTRAINT ck_subscription_ledger_period_order
                CHECK (period_end_utc IS NULL OR period_end_utc > period_start_utc),
            CONSTRAINT ck_subscription_ledger_grace_requires_period
                CHECK (grace_end_utc IS NULL OR period_end_utc IS NOT NULL),
            CONSTRAINT ck_subscription_ledger_grace_order
                CHECK (grace_end_utc IS NULL OR grace_end_utc > period_end_utc),
            CONSTRAINT ck_subscription_ledger_retention_requires_period
                CHECK (retention_end_utc IS NULL OR period_start_utc IS NOT NULL),
            CONSTRAINT ck_subscription_ledger_retention_order
                CHECK (retention_end_utc IS NULL OR retention_end_utc >= period_start_utc),
            CONSTRAINT ck_subscription_ledger_revision_after CHECK (revision_after >= 1),
            CONSTRAINT ck_subscription_ledger_actor CHECK (btrim(actor) <> ''),
            CONSTRAINT ck_subscription_ledger_reason CHECK (btrim(reason) <> ''),
            CONSTRAINT ck_subscription_ledger_prev_fingerprint
                CHECK (prev_fingerprint IS NULL OR prev_fingerprint ~ '^[0-9a-f]{64}$'),
            CONSTRAINT ck_subscription_ledger_entry_fingerprint
                CHECK (entry_fingerprint ~ '^[0-9a-f]{64}$')
        );

        CREATE INDEX IF NOT EXISTS ix_subscription_ledger_tenant_seq
            ON registry.subscription_ledger (tenant_id, seq);

        CREATE OR REPLACE FUNCTION registry.subscription_ledger_append_only_guard()
        RETURNS trigger
        LANGUAGE plpgsql
        AS $guard$
        BEGIN
            RAISE EXCEPTION 'registry.subscription_ledger is append-only'
                USING ERRCODE = '42501';
        END
        $guard$;

        DROP TRIGGER IF EXISTS subscription_ledger_no_update ON registry.subscription_ledger;
        CREATE TRIGGER subscription_ledger_no_update
            BEFORE UPDATE ON registry.subscription_ledger
            FOR EACH ROW EXECUTE FUNCTION registry.subscription_ledger_append_only_guard();

        DROP TRIGGER IF EXISTS subscription_ledger_no_delete ON registry.subscription_ledger;
        CREATE TRIGGER subscription_ledger_no_delete
            BEFORE DELETE ON registry.subscription_ledger
            FOR EACH ROW EXECUTE FUNCTION registry.subscription_ledger_append_only_guard();

        DROP TRIGGER IF EXISTS subscription_ledger_no_truncate ON registry.subscription_ledger;
        CREATE TRIGGER subscription_ledger_no_truncate
            BEFORE TRUNCATE ON registry.subscription_ledger
            FOR EACH STATEMENT EXECUTE FUNCTION registry.subscription_ledger_append_only_guard();

        REVOKE ALL ON registry.tenant_subscriptions FROM PUBLIC;
        REVOKE ALL ON registry.subscription_ledger FROM PUBLIC;
        """;
}
