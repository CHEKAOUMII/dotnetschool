using System.Data;
using Npgsql;
using Pencil2.Infrastructure.PostgreSql.Registry;

namespace Pencil2.Migrator.Schools.Registry;

/// <summary>
/// Additional registry tables used by <see cref="SchoolRegistry"/>, created on
/// top of the existing <see cref="RegistrySchema"/> (<c>registry.tenants</c>,
/// <c>registry.routing</c>, append-only <c>registry.audit_events</c>):
/// <c>registry.provisioning_operations</c> (one stable-id receipt per mutating
/// call) and <c>registry.provisioning_steps</c> (per-step attempt history with
/// a partial unique index allowing at most one running attempt per step).
/// Tenant/step state lives in these mutable tables; <c>audit_events</c>
/// remains the append-only record. Migration is repeatable
/// (<c>IF NOT EXISTS</c> throughout) and first guarantees the base registry
/// schema exists, so the integrator only calls this one entry point.
/// </summary>
public static class SchoolRegistrySchema
{
    /// <summary>
    /// Creates or upgrades the base registry schema plus the provisioning
    /// tables on an already-open registry (provisioner) connection. Safe to
    /// repeat and to run concurrently: every batch is idempotent and the
    /// provisioning batch takes its own advisory transaction lock, distinct
    /// from the base schema lock key.
    /// </summary>
    /// <param name="connection">An open connection to the registry database.</param>
    /// <param name="ct">Cancellation token.</param>
    public static async Task MigrateAsync(NpgsqlConnection connection, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        EnsureOpen(connection);

        await RegistrySchema.MigrateAsync(connection, ct).ConfigureAwait(false);

        await using NpgsqlTransaction transaction =
            await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        await using NpgsqlCommand command = new NpgsqlCommand(MigrationSql, connection, transaction);
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        await transaction.CommitAsync(ct).ConfigureAwait(false);
    }

    private static void EnsureOpen(NpgsqlConnection connection)
    {
        if (connection.State != ConnectionState.Open)
        {
            throw new InvalidOperationException(
                "SchoolRegistrySchema requires an open registry connection; open the connection before calling MigrateAsync.");
        }
    }

    private const string MigrationSql = """
        SELECT pg_advisory_xact_lock(20261214, 3002);
        CREATE SCHEMA IF NOT EXISTS registry;
        REVOKE ALL ON SCHEMA registry FROM PUBLIC;

        CREATE TABLE IF NOT EXISTS registry.fleet_progress (
            sequence_id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
            run_id uuid NOT NULL,
            tenant_id uuid NOT NULL,
            batch_index integer NOT NULL,
            step text NOT NULL,
            actual_head text NULL,
            failure_code text NULL,
            recorded_at_utc timestamptz NOT NULL
        );
        REVOKE ALL ON registry.fleet_progress FROM PUBLIC;
        CREATE INDEX IF NOT EXISTS ix_fleet_progress_run
            ON registry.fleet_progress (run_id, tenant_id, sequence_id);

        CREATE TABLE IF NOT EXISTS registry.provisioning_operations (
            operation_id uuid NOT NULL,
            tenant_id uuid NOT NULL,
            login_code_normalized text NULL,
            action text NOT NULL,
            actor text NOT NULL,
            reason text NOT NULL,
            status text NOT NULL,
            error_code text NULL,
            result_status text NULL,
            cluster_id text NULL,
            database_name text NULL,
            delivery_recipient text NULL,
            delivery_channel text NULL,
            delivered_at_utc timestamptz NULL,
            created_at_utc timestamptz NOT NULL DEFAULT now(),
            updated_at_utc timestamptz NOT NULL DEFAULT now(),
            CONSTRAINT pk_provisioning_operations PRIMARY KEY (operation_id),
            CONSTRAINT ck_provisioning_operations_action
                CHECK (action IN ('Reserve', 'Activate', 'Suspend', 'Reactivate', 'Resume')),
            CONSTRAINT ck_provisioning_operations_status
                CHECK (status IN ('Running', 'Succeeded', 'Failed')),
            CONSTRAINT ck_provisioning_operations_actor CHECK (btrim(actor) <> ''),
            CONSTRAINT ck_provisioning_operations_reason CHECK (btrim(reason) <> ''),
            CONSTRAINT ck_provisioning_operations_error_code
                CHECK (error_code IS NULL OR error_code ~ '^[a-z][a-z0-9_.\-]{0,63}$'),
            CONSTRAINT ck_provisioning_operations_delivery
                CHECK ((delivery_channel IS NULL AND delivery_recipient IS NULL AND delivered_at_utc IS NULL)
                    OR (delivery_channel IN ('InPerson', 'SeparateSecureChannel')
                        AND btrim(delivery_recipient) <> ''
                        AND delivered_at_utc IS NOT NULL))
        );

        ALTER TABLE registry.provisioning_operations ADD COLUMN IF NOT EXISTS manifest_digest bytea;
        CREATE INDEX IF NOT EXISTS ix_provisioning_operations_tenant
            ON registry.provisioning_operations (tenant_id, created_at_utc);
        CREATE INDEX IF NOT EXISTS ix_provisioning_operations_login_code
            ON registry.provisioning_operations (login_code_normalized);

        CREATE TABLE IF NOT EXISTS registry.provisioning_steps (
            tenant_id uuid NOT NULL,
            operation_id uuid NOT NULL,
            step_key text NOT NULL,
            attempt_no integer NOT NULL,
            state text NOT NULL,
            error_code text NULL,
            error_detail text NULL,
            actor text NOT NULL,
            started_at_utc timestamptz NOT NULL DEFAULT now(),
            finished_at_utc timestamptz NULL,
            CONSTRAINT pk_provisioning_steps PRIMARY KEY (tenant_id, step_key, attempt_no),
            CONSTRAINT ck_provisioning_steps_step_key
                CHECK (step_key IN ('Reserve', 'CreateDatabase', 'ApplySchema', 'StampIdentity',
                    'SeedReferenceData', 'FirstDirecteur', 'Verify', 'Activate')),
            CONSTRAINT ck_provisioning_steps_state
                CHECK (state IN ('Running', 'Succeeded', 'Failed')),
            CONSTRAINT ck_provisioning_steps_attempt_no CHECK (attempt_no >= 1),
            CONSTRAINT ck_provisioning_steps_actor CHECK (btrim(actor) <> ''),
            CONSTRAINT ck_provisioning_steps_error_code
                CHECK (error_code IS NULL OR error_code ~ '^[a-z][a-z0-9_.\-]{0,63}$'),
            CONSTRAINT ck_provisioning_steps_error_detail
                CHECK (error_detail IS NULL OR char_length(error_detail) <= 500),
            CONSTRAINT ck_provisioning_steps_finished
                CHECK ((state = 'Running') = (finished_at_utc IS NULL))
        );

        CREATE UNIQUE INDEX IF NOT EXISTS ux_provisioning_steps_running
            ON registry.provisioning_steps (tenant_id, step_key)
            WHERE state = 'Running';
        CREATE INDEX IF NOT EXISTS ix_provisioning_steps_tenant
            ON registry.provisioning_steps (tenant_id, step_key, attempt_no);

        REVOKE ALL ON registry.provisioning_operations FROM PUBLIC;
        REVOKE ALL ON registry.provisioning_steps FROM PUBLIC;
        """;
}
