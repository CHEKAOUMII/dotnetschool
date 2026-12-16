-- Stage 11 (director-personal-license unit SchoolSessions): binding between
-- an issued opaque school-session token hash and the director assignment it
-- was issued for. The validator joins this row live on every request and
-- re-checks the assignment row itself (status, version, window), the school
-- profile, the entitlement mode, the latest archive and the personal
-- licence, so a version bump or cutoff denies the session immediately
-- without relying on this table alone. Token hashes only; never raw tokens.
--
-- Parent grants (DirectorLicensing/Schema): the runtime role behind
-- DirectorDatabase.Entitlements needs SELECT on director.accounts,
-- director.assignments, director.school_profiles,
-- director.entitlement_sources, director.licenses, director.archives and
-- SELECT/INSERT/DELETE on director.school_session_bindings. If the parent
-- instead points the binding store at the identity data source, grant the
-- same binding-table rights there; the code paths are identical.
CREATE TABLE IF NOT EXISTS director.school_session_bindings (
    token_hash text PRIMARY KEY,
    assignment_id uuid NOT NULL,
    assignment_version bigint NOT NULL,
    director_id uuid NOT NULL,
    tenant_id uuid NOT NULL,
    local_user_id bigint NOT NULL,
    access_generation bigint NOT NULL,
    device_id uuid NULL,
    created_at timestamptz NOT NULL DEFAULT now()
);

ALTER TABLE director.school_session_bindings
    ADD COLUMN IF NOT EXISTS device_id uuid NULL;

CREATE INDEX IF NOT EXISTS ix_school_session_bindings_assignment
    ON director.school_session_bindings (assignment_id);

CREATE INDEX IF NOT EXISTS ix_school_session_bindings_tenant_local_user
    ON director.school_session_bindings (tenant_id, local_user_id);

CREATE INDEX IF NOT EXISTS ix_school_session_bindings_device
    ON director.school_session_bindings (device_id) WHERE device_id IS NOT NULL;
