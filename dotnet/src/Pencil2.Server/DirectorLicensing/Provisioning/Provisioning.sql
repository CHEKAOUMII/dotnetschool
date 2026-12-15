-- Unit 07 (school provisioning + first-director invitation) additional tables.
--
-- Parent-owned core schema (00-core.sql) provides director.accounts,
-- director.school_requests, director.school_profiles, director.assignments and
-- director.events. This file adds ONLY:
--   * director.provisioning_operations -- one resumable operation per Approved
--     new-school request, with the trusted destination snapshot (cluster,
--     database name, credential reference) recorded by the provisioner.
--   * director.provisioning_steps -- per-step resume ledger for that operation.
--   * director.invitations -- the short-lived, single-use code bound to the
--     expected verified director account and to one school request. Only the
--     SHA-256 fingerprint of the code is stored, never the plaintext.
--
-- Idempotent: safe to apply twice. The web (HTTP) role receives no DDL
-- privilege and never applies this file; packaging/migration stays with the
-- parent, and execution stays with the trusted lifecycle provisioner outside
-- HTTP (see Pencil2.Migrator Schools/DirectorLicenses/Provisioning).

CREATE SCHEMA IF NOT EXISTS director;

CREATE TABLE IF NOT EXISTS director.provisioning_operations (
    id uuid NOT NULL PRIMARY KEY,
    school_request_id uuid NOT NULL,
    tenant_id uuid NOT NULL,
    director_id uuid NOT NULL,
    school_code text NOT NULL,
    cluster_id text NULL,
    database_name text NULL,
    credential_ref text NULL,
    status text NOT NULL,
    current_step text NOT NULL,
    attempt_count integer NOT NULL DEFAULT 0,
    last_error_code text NULL,
    revision bigint NOT NULL DEFAULT 1,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    CONSTRAINT ck_director_provisioning_operations_status
        CHECK (status IN ('Provisioning', 'WaitingForCredential', 'InvitationReady', 'Completed')),
    CONSTRAINT ck_director_provisioning_operations_step
        CHECK (current_step IN ('ReserveIdentity', 'EnsureTenantDatabase', 'VerifyTenantDatabaseIdentity', 'IssueInvitation', 'Completed'))
);

CREATE UNIQUE INDEX IF NOT EXISTS ux_director_provisioning_operations_request
    ON director.provisioning_operations (school_request_id);

CREATE UNIQUE INDEX IF NOT EXISTS ux_director_provisioning_operations_tenant
    ON director.provisioning_operations (tenant_id);

CREATE TABLE IF NOT EXISTS director.provisioning_steps (
    provisioning_operation_id uuid NOT NULL,
    step text NOT NULL,
    status text NOT NULL DEFAULT 'Pending',
    attempt_count integer NOT NULL DEFAULT 0,
    last_error_code text NULL,
    started_at timestamptz NULL,
    completed_at timestamptz NULL,
    updated_at timestamptz NOT NULL DEFAULT now(),
    CONSTRAINT pk_director_provisioning_steps
        PRIMARY KEY (provisioning_operation_id, step),
    CONSTRAINT ck_director_provisioning_steps_step
        CHECK (step IN ('ReserveIdentity', 'EnsureTenantDatabase', 'VerifyTenantDatabaseIdentity', 'IssueInvitation')),
    CONSTRAINT ck_director_provisioning_steps_status
        CHECK (status IN ('Pending', 'Running', 'Succeeded', 'Failed'))
);

CREATE TABLE IF NOT EXISTS director.invitations (
    id uuid NOT NULL PRIMARY KEY,
    provisioning_operation_id uuid NOT NULL,
    school_request_id uuid NOT NULL,
    tenant_id uuid NOT NULL,
    expected_director_id uuid NOT NULL,
    code_fingerprint text NOT NULL,
    status text NOT NULL,
    issued_at timestamptz NOT NULL,
    expires_at timestamptz NOT NULL,
    consumed_by uuid NULL,
    consumed_at timestamptz NULL,
    assignment_id uuid NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    CONSTRAINT ck_director_invitations_fingerprint
        CHECK (code_fingerprint ~ '^[0-9a-f]{64}$'),
    CONSTRAINT ck_director_invitations_status
        CHECK (status IN ('Issued', 'Consumed', 'Revoked', 'Superseded')),
    CONSTRAINT ck_director_invitations_lifetime
        CHECK (expires_at > issued_at),
    CONSTRAINT ck_director_invitations_consumed_shape
        CHECK (status <> 'Consumed'
            OR (consumed_by IS NOT NULL AND consumed_at IS NOT NULL AND assignment_id IS NOT NULL))
);

CREATE UNIQUE INDEX IF NOT EXISTS ux_director_invitations_fingerprint
    ON director.invitations (code_fingerprint);

CREATE UNIQUE INDEX IF NOT EXISTS ux_director_invitations_one_outstanding_per_operation
    ON director.invitations (provisioning_operation_id)
    WHERE status = 'Issued';

CREATE UNIQUE INDEX IF NOT EXISTS ux_director_invitations_one_outstanding_per_tenant
    ON director.invitations (tenant_id)
    WHERE status = 'Issued';

CREATE INDEX IF NOT EXISTS ix_director_invitations_director
    ON director.invitations (expected_director_id, issued_at DESC);
