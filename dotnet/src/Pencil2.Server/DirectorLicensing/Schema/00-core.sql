CREATE SCHEMA IF NOT EXISTS director;
REVOKE ALL ON SCHEMA director FROM PUBLIC;

CREATE TABLE IF NOT EXISTS director.accounts (
    id uuid PRIMARY KEY,
    full_name text NOT NULL,
    contact text NOT NULL UNIQUE,
    verified_at timestamptz,
    password_hash text NOT NULL,
    security_version bigint NOT NULL DEFAULT 1,
    status text NOT NULL DEFAULT 'Pending',
    created_at timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE IF NOT EXISTS director.school_requests (
    id uuid PRIMARY KEY,
    director_id uuid NOT NULL REFERENCES director.accounts(id),
    tenant_id uuid,
    kind text NOT NULL,
    school_code text NOT NULL,
    school_name text NOT NULL,
    academy text NOT NULL,
    directorate text NOT NULL,
    commune text,
    cycles text[] NOT NULL,
    status text NOT NULL,
    revision bigint NOT NULL DEFAULT 1,
    message text,
    created_at timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX IF NOT EXISTS school_requests_director ON director.school_requests(director_id,created_at);

CREATE TABLE IF NOT EXISTS director.school_profiles (
    tenant_id uuid PRIMARY KEY,
    school_code text NOT NULL UNIQUE,
    school_name text NOT NULL,
    academy text NOT NULL,
    directorate text NOT NULL,
    commune text,
    cycles text[] NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE IF NOT EXISTS director.assignments (
    id uuid PRIMARY KEY,
    director_id uuid NOT NULL REFERENCES director.accounts(id),
    tenant_id uuid NOT NULL,
    local_user_id bigint,
    status text NOT NULL,
    version bigint NOT NULL DEFAULT 1,
    starts_at timestamptz,
    ends_at timestamptz,
    CHECK (ends_at IS NULL OR starts_at IS NULL OR ends_at >= starts_at)
);
CREATE UNIQUE INDEX IF NOT EXISTS assignments_one_school_leader
    ON director.assignments(tenant_id) WHERE status IN ('Active','Ending');
CREATE INDEX IF NOT EXISTS assignments_person ON director.assignments(director_id, status);
CREATE UNIQUE INDEX IF NOT EXISTS assignments_one_designation
    ON director.assignments(director_id) WHERE status IN ('Active','Ending');

CREATE TABLE IF NOT EXISTS director.licenses (
    director_id uuid PRIMARY KEY REFERENCES director.accounts(id),
    kind text NOT NULL CHECK (kind IN ('Paid','Trial','Grant')),
    starts_at timestamptz NOT NULL,
    ends_at timestamptz NOT NULL,
    revision bigint NOT NULL DEFAULT 1,
    operation_id uuid NOT NULL UNIQUE,
    CHECK (ends_at > starts_at)
);
CREATE TABLE IF NOT EXISTS director.license_ledger (
    operation_id uuid PRIMARY KEY,
    director_id uuid NOT NULL REFERENCES director.accounts(id),
    request_id uuid UNIQUE,
    kind text NOT NULL,
    starts_at timestamptz NOT NULL,
    ends_at timestamptz NOT NULL,
    payment_ref text UNIQUE,
    created_at timestamptz NOT NULL DEFAULT now(),
    CHECK (ends_at > starts_at)
);
CREATE INDEX IF NOT EXISTS license_ledger_person ON director.license_ledger(director_id);

CREATE TABLE IF NOT EXISTS director.entitlement_sources (
    tenant_id uuid PRIMARY KEY,
    mode text NOT NULL CHECK (mode IN ('Legacy','Shadow','Personal','Frozen')),
    revision bigint NOT NULL DEFAULT 1,
    migration_operation_id uuid UNIQUE,
    switched_at timestamptz
);

CREATE TABLE IF NOT EXISTS director.trials (
    director_id uuid PRIMARY KEY REFERENCES director.accounts(id),
    tenant_id uuid NOT NULL,
    workspace_id uuid UNIQUE,
    status text NOT NULL,
    starts_at timestamptz,
    ends_at timestamptz,
    revision bigint NOT NULL DEFAULT 1,
    CHECK (ends_at IS NULL OR ends_at > starts_at)
);
CREATE TABLE IF NOT EXISTS director.archives (
    id uuid PRIMARY KEY,
    tenant_id uuid NOT NULL,
    generation bigint NOT NULL,
    cutoff timestamptz NOT NULL,
    purge_at timestamptz NOT NULL,
    status text NOT NULL,
    revision bigint NOT NULL DEFAULT 1,
    claim_id uuid,
    manifest_ref text,
    UNIQUE (tenant_id,generation),
    CHECK (purge_at = cutoff + interval '2160 hours')
);

CREATE TABLE IF NOT EXISTS director.events (
    id uuid PRIMARY KEY,
    actor_id uuid NOT NULL,
    resource_id uuid NOT NULL,
    kind text NOT NULL,
    occurred_at timestamptz NOT NULL DEFAULT now()
);
CREATE TABLE IF NOT EXISTS director.outbox (
    id uuid PRIMARY KEY,
    dedup_key text NOT NULL UNIQUE,
    recipient_id uuid NOT NULL,
    kind text NOT NULL,
    due_at timestamptz NOT NULL,
    delivered_at timestamptz,
    attempts integer NOT NULL DEFAULT 0
);
CREATE INDEX IF NOT EXISTS outbox_pending ON director.outbox(due_at) WHERE delivered_at IS NULL;

CREATE OR REPLACE FUNCTION director.reject_history_change()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    RAISE EXCEPTION 'Director history is append-only' USING ERRCODE='42501';
END;
$$;
DROP TRIGGER IF EXISTS immutable_ledger ON director.license_ledger;
CREATE TRIGGER immutable_ledger BEFORE UPDATE OR DELETE OR TRUNCATE ON director.license_ledger
    FOR EACH STATEMENT EXECUTE FUNCTION director.reject_history_change();
DROP TRIGGER IF EXISTS immutable_events ON director.events;
CREATE TRIGGER immutable_events BEFORE UPDATE OR DELETE OR TRUNCATE ON director.events
    FOR EACH STATEMENT EXECUTE FUNCTION director.reject_history_change();
