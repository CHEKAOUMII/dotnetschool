-- Provisions Pencil2.Server operational tables under the bootstrap/migration owner role
-- so the least-privilege runtime role (POSTGRES_APP_USER) needs DML only, never DDL (ADR-0003).

CREATE TABLE IF NOT EXISTS public.server_sessions (
    token_hash TEXT PRIMARY KEY,
    user_id BIGINT NOT NULL,
    user_name TEXT NOT NULL,
    email TEXT NULL,
    role TEXT NOT NULL,
    allowed_cycles_json TEXT NOT NULL,
    login_generation BIGINT NOT NULL,
    created_at_utc TEXT NOT NULL,
    absolute_expires_at_utc TEXT NOT NULL,
    sliding_expires_at_utc TEXT NOT NULL
);
CREATE INDEX IF NOT EXISTS ix_server_sessions_user_id ON public.server_sessions (user_id);

CREATE TABLE IF NOT EXISTS public.server_user_session_generations (
    user_id BIGINT PRIMARY KEY,
    latest_generation BIGINT NOT NULL,
    min_valid_generation BIGINT NOT NULL,
    updated_at_utc TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS public.server_idempotency_outcomes (
    user_id BIGINT NOT NULL,
    route_key TEXT NOT NULL,
    operation_id TEXT NOT NULL,
    request_hash TEXT NOT NULL,
    is_in_flight BOOLEAN NOT NULL DEFAULT FALSE,
    status_code INTEGER NOT NULL,
    content_type TEXT NOT NULL,
    response_body_json TEXT NOT NULL,
    recorded_at_utc TEXT NOT NULL,
    PRIMARY KEY (user_id, route_key, operation_id)
);

CREATE TABLE IF NOT EXISTS public.server_config_state (
    id INTEGER PRIMARY KEY,
    version BIGINT NOT NULL,
    updated_at_utc TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS public.server_import_leases (
    lease_id TEXT PRIMARY KEY,
    attempt_id BIGINT NOT NULL,
    fencing_token BIGINT NOT NULL,
    actor_user_id BIGINT NOT NULL,
    cycle_code TEXT NOT NULL,
    school_year TEXT NOT NULL,
    target_kind TEXT NOT NULL,
    status TEXT NOT NULL,
    acquired_at_utc TEXT NOT NULL,
    last_heartbeat_at_utc TEXT NOT NULL,
    expires_at_utc TEXT NOT NULL,
    released_at_utc TEXT NULL
);
CREATE INDEX IF NOT EXISTS ix_server_import_leases_attempt_status ON public.server_import_leases (attempt_id, status);

CREATE TABLE IF NOT EXISTS public.server_import_attempt_fences (
    attempt_id BIGINT PRIMARY KEY,
    highest_fencing_token BIGINT NOT NULL,
    marked_interrupted BOOLEAN NOT NULL DEFAULT FALSE,
    updated_at_utc TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS public.server_staged_uploads (
    upload_id TEXT PRIMARY KEY,
    actor_user_id BIGINT NOT NULL,
    session_token_hash TEXT NOT NULL,
    cycle_code TEXT NOT NULL,
    school_year TEXT NOT NULL,
    target_kind TEXT NOT NULL,
    original_file_name TEXT NOT NULL,
    content_sha256 TEXT NOT NULL,
    size_bytes BIGINT NOT NULL,
    storage_relative_path TEXT NOT NULL,
    created_at_utc TEXT NOT NULL,
    expires_at_utc TEXT NOT NULL,
    consumed BOOLEAN NOT NULL DEFAULT FALSE
);
CREATE INDEX IF NOT EXISTS ix_server_staged_uploads_actor_session ON public.server_staged_uploads (actor_user_id, session_token_hash);

-- Explicit PUBLIC revocation: owner-created tables carry no PUBLIC grants by
-- default, and this keeps that fact true even if cluster defaults change.
-- Runtime DML arrives through the default privileges set by 01-create-app-role.sh.
REVOKE ALL ON public.server_sessions FROM PUBLIC;
REVOKE ALL ON public.server_user_session_generations FROM PUBLIC;
REVOKE ALL ON public.server_idempotency_outcomes FROM PUBLIC;
REVOKE ALL ON public.server_config_state FROM PUBLIC;
REVOKE ALL ON public.server_import_leases FROM PUBLIC;
REVOKE ALL ON public.server_import_attempt_fences FROM PUBLIC;
REVOKE ALL ON public.server_staged_uploads FROM PUBLIC;
