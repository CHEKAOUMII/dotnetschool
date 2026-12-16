namespace Pencil2.Migrator.Schools.DirectorLicenses.Cutover;

/// <summary>
/// SQL owned by unit 17B. <see cref="MarkerSchemaSql"/> is the subset the
/// cutover service ensures idempotently inside its own transaction (the
/// immutable rollover marker). <see cref="LegacyWriteGuardsSql"/> is the
/// database enforcement that prevents legacy renew/extend writes after a
/// tenant reaches Personal or Frozen; the parent packages both blocks,
/// verbatim, as <c>DirectorLicensing/Schema/17-guards.sql</c> and applies
/// them with the registry/director schema owner. Every statement is
/// repeatable (<c>IF NOT EXISTS</c> / <c>CREATE OR REPLACE</c> /
/// existence-guarded <c>DO</c> blocks), mirroring the house migration style.
/// </summary>
/// <remarks>
/// Advisory lock key <c>(134546, 3021)</c> is distinct from the registry
/// schema lock (3001), the unit-02 feature lock (3001), wave-7 subscriptions
/// (3015) and wave-9 ledger (3019). No role names are hardcoded and no
/// privileges are widened: the script only revokes PUBLIC on its own new
/// marker table and adds triggers/checks. Settlement of a Frozen tenant is
/// a documented owner procedure outside this API: the owner moves the
/// entitlement source first (with the guard trigger temporarily handled by
/// the schema owner), never by writing the legacy balance directly.
/// </remarks>
public static class DirectorLicenseCutoverSchema
{
    /// <summary>
    /// Immutable rollover marker: one append-only row per applied transition,
    /// keyed by the cutover operation id, plus a partial unique index so a
    /// tenant can reach Personal at most once even under a race.
    /// </summary>
    public const string MarkerSchemaSql = """
        CREATE SCHEMA IF NOT EXISTS director;

        CREATE TABLE IF NOT EXISTS director.entitlement_rollovers (
            operation_id uuid NOT NULL,
            tenant_id uuid NOT NULL,
            from_mode text NOT NULL
                CHECK (from_mode IN ('Legacy', 'Shadow', 'Personal', 'Frozen')),
            to_mode text NOT NULL
                CHECK (to_mode IN ('Legacy', 'Shadow', 'Personal', 'Frozen')),
            director_id uuid,
            local_user_id bigint,
            period_start timestamptz,
            period_end timestamptz,
            snapshot_fingerprint text NOT NULL
                CHECK (snapshot_fingerprint ~ '^[0-9a-f]{64}$'),
            actor text NOT NULL CHECK (btrim(actor) <> ''),
            reason text NOT NULL CHECK (btrim(reason) <> ''),
            switched_at timestamptz NOT NULL,
            CONSTRAINT pk_entitlement_rollovers PRIMARY KEY (operation_id),
            CONSTRAINT ck_entitlement_rollovers_period_pair
                CHECK ((period_start IS NULL) = (period_end IS NULL)),
            CONSTRAINT ck_entitlement_rollovers_period_order
                CHECK (period_end IS NULL OR period_end > period_start)
        );

        CREATE UNIQUE INDEX IF NOT EXISTS ux_rollovers_one_personal_per_tenant
            ON director.entitlement_rollovers (tenant_id) WHERE to_mode = 'Personal';
        CREATE INDEX IF NOT EXISTS ix_rollovers_tenant_switched
            ON director.entitlement_rollovers (tenant_id, switched_at);

        CREATE OR REPLACE FUNCTION director.entitlement_rollovers_append_only_guard()
        RETURNS trigger
        LANGUAGE plpgsql
        SET search_path = pg_catalog, director, pg_temp
        AS $guard$
        BEGIN
            RAISE EXCEPTION 'director.entitlement_rollovers is append-only'
                USING ERRCODE = '42501';
        END
        $guard$;

        REVOKE ALL ON FUNCTION director.entitlement_rollovers_append_only_guard() FROM PUBLIC;

        DROP TRIGGER IF EXISTS entitlement_rollovers_no_update ON director.entitlement_rollovers;
        CREATE TRIGGER entitlement_rollovers_no_update
            BEFORE UPDATE ON director.entitlement_rollovers
            FOR EACH ROW EXECUTE FUNCTION director.entitlement_rollovers_append_only_guard();

        DROP TRIGGER IF EXISTS entitlement_rollovers_no_delete ON director.entitlement_rollovers;
        CREATE TRIGGER entitlement_rollovers_no_delete
            BEFORE DELETE ON director.entitlement_rollovers
            FOR EACH ROW EXECUTE FUNCTION director.entitlement_rollovers_append_only_guard();

        DROP TRIGGER IF EXISTS entitlement_rollovers_no_truncate ON director.entitlement_rollovers;
        CREATE TRIGGER entitlement_rollovers_no_truncate
            BEFORE TRUNCATE ON director.entitlement_rollovers
            FOR EACH STATEMENT EXECUTE FUNCTION director.entitlement_rollovers_append_only_guard();

        REVOKE ALL ON director.entitlement_rollovers FROM PUBLIC;
        """;

    /// <summary>
    /// Post-cutover database enforcement: entitlement-source transition
    /// matrix and revision monotonicity, Personal-requires-an-operation
    /// check, and legacy-write freeze on <c>registry.tenant_subscriptions</c>
    /// / <c>registry.subscription_ledger</c> for Personal/Frozen tenants.
    /// Existence-guarded so it is a no-op (apart from its functions) on a
    /// database where the core/unit-02 tables have not been applied yet.
    /// </summary>
    public const string LegacyWriteGuardsSql = """
        CREATE SCHEMA IF NOT EXISTS director;

        SELECT pg_advisory_xact_lock(134546, 3021);

        DO $personal_op$
        BEGIN
            IF to_regclass('director.entitlement_sources') IS NOT NULL
               AND NOT EXISTS (
                   SELECT 1 FROM pg_constraint
                   WHERE conname = 'ck_entitlement_sources_personal_operation'
                     AND conrelid = 'director.entitlement_sources'::regclass)
            THEN
                ALTER TABLE director.entitlement_sources
                    ADD CONSTRAINT ck_entitlement_sources_personal_operation
                    CHECK (mode <> 'Personal' OR migration_operation_id IS NOT NULL);
            END IF;
        END
        $personal_op$;

        CREATE OR REPLACE FUNCTION director.entitlement_sources_insert_guard()
        RETURNS trigger
        LANGUAGE plpgsql
        SET search_path = pg_catalog, director, pg_temp
        AS $guard$
        BEGIN
            IF NEW.mode = 'Personal' THEN
                RAISE EXCEPTION 'director.entitlement_sources cannot be inserted directly in Personal mode for tenant %; Personal requires a prior Shadow row', NEW.tenant_id
                    USING ERRCODE = '42501';
            END IF;
            RETURN NEW;
        END
        $guard$;

        REVOKE ALL ON FUNCTION director.entitlement_sources_insert_guard() FROM PUBLIC;

        DO $insert_trigger$
        BEGIN
            IF to_regclass('director.entitlement_sources') IS NOT NULL THEN
                EXECUTE 'DROP TRIGGER IF EXISTS entitlement_sources_insert_mode_guard ON director.entitlement_sources';
                EXECUTE 'CREATE TRIGGER entitlement_sources_insert_mode_guard '
                    || 'BEFORE INSERT ON director.entitlement_sources FOR EACH ROW '
                    || 'EXECUTE FUNCTION director.entitlement_sources_insert_guard()';
            END IF;
        END
        $insert_trigger$;

        CREATE OR REPLACE FUNCTION director.entitlement_sources_transition_guard()
        RETURNS trigger
        LANGUAGE plpgsql
        SET search_path = pg_catalog, director, pg_temp
        AS $guard$
        BEGIN
            IF NEW.tenant_id IS DISTINCT FROM OLD.tenant_id THEN
                RAISE EXCEPTION 'director.entitlement_sources.tenant_id is immutable'
                    USING ERRCODE = '42501';
            END IF;
            IF NEW.revision < OLD.revision THEN
                RAISE EXCEPTION 'director.entitlement_sources.revision cannot decrease'
                    USING ERRCODE = '42501';
            END IF;
            IF NOT (
                   OLD.mode = NEW.mode
                OR (OLD.mode = 'Legacy' AND NEW.mode IN ('Shadow', 'Frozen'))
                OR (OLD.mode = 'Shadow' AND NEW.mode IN ('Personal', 'Legacy', 'Frozen'))
                OR (OLD.mode = 'Personal' AND NEW.mode = 'Frozen'))
            THEN
                RAISE EXCEPTION 'director.entitlement_sources transition % -> % is not allowed for tenant %', OLD.mode, NEW.mode, OLD.tenant_id
                    USING ERRCODE = '42501';
            END IF;
            NEW.revision := OLD.revision + 1;
            RETURN NEW;
        END
        $guard$;

        REVOKE ALL ON FUNCTION director.entitlement_sources_transition_guard() FROM PUBLIC;

        DO $transition_trigger$
        BEGIN
            IF to_regclass('director.entitlement_sources') IS NOT NULL THEN
                EXECUTE 'DROP TRIGGER IF EXISTS entitlement_sources_transition_guard ON director.entitlement_sources';
                EXECUTE 'CREATE TRIGGER entitlement_sources_transition_guard '
                    || 'BEFORE UPDATE ON director.entitlement_sources FOR EACH ROW '
                    || 'EXECUTE FUNCTION director.entitlement_sources_transition_guard()';
            END IF;
        END
        $transition_trigger$;

        CREATE OR REPLACE FUNCTION director.cutover_legacy_write_guard()
        RETURNS trigger
        LANGUAGE plpgsql
        SECURITY DEFINER
        SET search_path = pg_catalog, director, pg_temp
        AS $guard$
        DECLARE
            current_mode text;
        BEGIN
            SELECT s.mode INTO current_mode
            FROM director.entitlement_sources s
            WHERE s.tenant_id = NEW.tenant_id
            FOR SHARE;
            IF current_mode IN ('Personal', 'Frozen') THEN
                RAISE EXCEPTION 'Legacy subscription writes are frozen for tenant % after entitlement cutover (mode %)', NEW.tenant_id, current_mode
                    USING ERRCODE = '42501';
            END IF;
            RETURN NEW;
        END
        $guard$;

        REVOKE ALL ON FUNCTION director.cutover_legacy_write_guard() FROM PUBLIC;

        DO $legacy_triggers$
        BEGIN
            IF to_regclass('registry.tenant_subscriptions') IS NOT NULL
               AND to_regclass('director.entitlement_sources') IS NOT NULL THEN
                EXECUTE 'DROP TRIGGER IF EXISTS cutover_legacy_write_guard_ts ON registry.tenant_subscriptions';
                EXECUTE 'CREATE TRIGGER cutover_legacy_write_guard_ts '
                    || 'BEFORE INSERT OR UPDATE ON registry.tenant_subscriptions FOR EACH ROW '
                    || 'EXECUTE FUNCTION director.cutover_legacy_write_guard()';
            END IF;
            IF to_regclass('registry.subscription_ledger') IS NOT NULL
               AND to_regclass('director.entitlement_sources') IS NOT NULL THEN
                EXECUTE 'DROP TRIGGER IF EXISTS cutover_legacy_write_guard_ledger ON registry.subscription_ledger';
                EXECUTE 'CREATE TRIGGER cutover_legacy_write_guard_ledger '
                    || 'BEFORE INSERT ON registry.subscription_ledger FOR EACH ROW '
                    || 'EXECUTE FUNCTION director.cutover_legacy_write_guard()';
            END IF;
        END
        $legacy_triggers$;
        """;

    /// <summary>
    /// The full unit-17B guard script: marker schema followed by legacy-write
    /// enforcement. This is the text packaged as <c>17-guards.sql</c>.
    /// </summary>
    public static string GuardsSql => MarkerSchemaSql + "\n" + LegacyWriteGuardsSql;
}
