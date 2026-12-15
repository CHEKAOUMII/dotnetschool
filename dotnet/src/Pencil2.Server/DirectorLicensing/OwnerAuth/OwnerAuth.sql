-- Stage 04 (OwnerAuth unit): persistent platform-owner authentication and
-- one-time MFA decision proofs. Applied by the parent after the central
-- director core DDL; this file owns only the owner-auth tables below.
--
-- Provisioning (out of band, deployment tooling only -- never an HTTP
-- endpoint and never a committed credential): insert exactly one row into
-- director.owner_accounts for the single trusted platform owner.
--   * contact: normalized contact (trimmed, lower-cased) used at login.
--   * password_hash: '<base64 16-byte salt>.<base64 32-byte
--     PBKDF2-SHA256 hash>' with 600,000 iterations (same material format
--     the legacy platform-operator store accepts).
--   * totp_secret_base32: 32-character uppercase Base32 TOTP secret
--     (20-byte key). Protect this column with the Owner-role grants and
--     at-rest encryption of the deployment; it is never returned by the API.
--   * backup_code_hashes: SHA-256 hex of each single-use recovery code
--     after removing '-'/' ' separators and upper-casing. Plaintext codes
--     live only with the owner, outside the platform.
-- Only SHA-256 hashes of session tokens, CSRF tokens, proofs and recovery
-- tokens are stored; raw values are shown to the browser / owner once.

create schema if not exists director;

create table if not exists director.owner_accounts (
    id uuid primary key,
    contact text not null unique,
    password_hash text not null,
    totp_secret_base32 text not null,
    backup_code_hashes text[] not null default '{}',
    factor_generation bigint not null default 1 check (factor_generation >= 1),
    security_version bigint not null default 1 check (security_version >= 1),
    last_accepted_totp_step bigint not null default -1,
    status text not null default 'Active' check (status in ('Active', 'Disabled')),
    factor_revoked_at timestamptz null,
    created_at timestamptz not null default now(),
    updated_at timestamptz not null default now()
);

create table if not exists director.owner_sessions (
    id uuid primary key,
    owner_id uuid not null references director.owner_accounts (id),
    token_hash text not null unique,
    csrf_token_hash text not null,
    factor_generation bigint not null,
    security_version bigint not null,
    created_at timestamptz not null,
    expires_at timestamptz not null check (expires_at > created_at),
    revoked_at timestamptz null
);

create index if not exists owner_sessions_owner_idx
    on director.owner_sessions (owner_id, expires_at);

create table if not exists director.owner_decision_challenges (
    id uuid primary key,
    owner_id uuid not null references director.owner_accounts (id),
    session_id uuid not null references director.owner_sessions (id),
    session_token_hash text not null,
    factor_generation bigint not null,
    proof_hash text not null unique,
    resource text not null check (char_length(resource) between 1 and 64),
    resource_id uuid not null,
    revision bigint not null check (revision >= 0),
    action text not null check (char_length(action) between 1 and 64),
    payload_hash text not null,
    created_at timestamptz not null,
    expires_at timestamptz not null check (expires_at > created_at),
    consumed_at timestamptz null
);

create index if not exists owner_decision_challenges_open_idx
    on director.owner_decision_challenges (owner_id, expires_at)
    where consumed_at is null;

create table if not exists director.owner_recovery_challenges (
    id uuid primary key,
    owner_id uuid not null references director.owner_accounts (id),
    token_hash text not null unique,
    created_at timestamptz not null,
    expires_at timestamptz not null check (expires_at > created_at),
    consumed_at timestamptz null
);

create index if not exists owner_recovery_challenges_open_idx
    on director.owner_recovery_challenges (owner_id, expires_at)
    where consumed_at is null;

-- Durable login / recovery / challenge attempt windows (V26). Only a
-- SHA-256 hash of the normalized contact is stored, never the contact or
-- any supplied password/code.
create table if not exists director.owner_auth_attempts (
    id uuid primary key,
    account_id uuid null references director.owner_accounts (id),
    contact_hash text not null,
    succeeded boolean not null,
    attempted_at timestamptz not null
);

create index if not exists owner_auth_attempts_window_idx
    on director.owner_auth_attempts (contact_hash, attempted_at desc);
