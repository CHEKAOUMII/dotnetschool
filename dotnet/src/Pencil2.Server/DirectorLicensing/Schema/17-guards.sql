-- Stage 17B (controlled per-tenant entitlement cutover): database
-- enforcement preventing legacy renew/extend writes after migration.
--
-- Source of truth for the two SQL blocks below is
-- Pencil2.Migrator DirectorLicenseCutoverSchema (MarkerSchemaSql and
-- LegacyWriteGuardsSql in Schools/DirectorLicenses/Cutover/); the parent
-- packages and applies this file with the registry/director schema owner.
-- The cutover service itself ensures the marker block idempotently inside
-- its transaction; the legacy-write guards are applied once by the parent.
--
-- What this adds:
--   * director.entitlement_rollovers — immutable, append-only rollover
--     marker (one row per applied transition, keyed by operation id, with
--     from/to mode, director link, preserved period, discovery snapshot
--     fingerprint, actor, reason and switch instant). A partial unique
--     index allows at most one Personal marker per tenant.
--   * director.entitlement_sources transition matrix enforced as a trigger:
--     Legacy -> Shadow/Frozen, Shadow -> Personal/Legacy/Frozen,
--     Personal -> Frozen; Personal cannot be inserted directly (Shadow
--     first); revision is monotonic and trigger-owned. A CHECK requires a
--     migration operation id in Personal mode.
--   * Legacy-write freeze: for tenants in Personal or Frozen mode, INSERT/
--     UPDATE on registry.tenant_subscriptions and INSERT on
--     registry.subscription_ledger raise 42501. Shadow and Legacy tenants
--     are unaffected (in Shadow the legacy source still decides), and
--     registry.tenants operational status is never touched here.
--
-- Settlement of a Frozen tenant is a separate documented owner procedure:
-- move the entitlement source first under schema-owner control, never by
-- writing the legacy balance directly. Advisory lock (134546, 3021).
-- Repeatable: every statement is idempotent or existence-guarded.

SELECT pg_advisory_xact_lock(134546, 3021);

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
