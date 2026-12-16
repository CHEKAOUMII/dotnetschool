-- Stage 03 (director accounts, authentication, recovery and devices): additional
-- tables only. Shared director.* tables (accounts, assignments, events, outbox, ...)
-- are owned by the parent core schema (Schema/00-core.sql) and are NOT recreated here.
-- No foreign keys are declared: units must not assume them (contracts section 2).
-- Status/purpose vocabularies are case-sensitive.

create schema if not exists director;

create table if not exists director.director_sessions (
    id uuid primary key,
    director_id uuid not null,
    token_hash text not null unique,
    security_version bigint not null,
    device_id uuid null,
    created_at timestamptz not null default now(),
    expires_at timestamptz not null,
    last_used_at timestamptz null,
    revoked_at timestamptz null
);
create index if not exists director_sessions_director_idx
    on director.director_sessions (director_id) where revoked_at is null;

create table if not exists director.contact_challenges (
    id uuid primary key,
    director_id uuid null,
    contact text not null,
    purpose text not null,
    code_hash text not null,
    attempts int not null default 0,
    max_attempts int not null default 5,
    created_at timestamptz not null default now(),
    expires_at timestamptz not null,
    consumed_at timestamptz null
);
create index if not exists contact_challenges_contact_purpose_idx
    on director.contact_challenges (contact, purpose, created_at desc)
    where consumed_at is null;

create table if not exists director.director_devices (
    id uuid primary key,
    director_id uuid not null,
    display_name text not null,
    key_hash text not null unique,
    status text not null default 'Active',
    created_at timestamptz not null default now(),
    last_used_at timestamptz null,
    revoked_at timestamptz null
);
create index if not exists director_devices_director_status_idx
    on director.director_devices (director_id, status);

create table if not exists director.identity_rate_limits (
    bucket text not null,
    subject_key text not null,
    window_start timestamptz not null,
    attempt_count bigint not null default 0,
    primary key (bucket, subject_key, window_start)
);

create table if not exists director.recovery_requests (
    id uuid primary key,
    director_id uuid null,
    contact text not null,
    kind text not null default 'Manual',
    status text not null default 'Pending',
    created_at timestamptz not null default now(),
    decided_at timestamptz null
);
create index if not exists recovery_requests_contact_created_idx
    on director.recovery_requests (contact, created_at desc);

create table if not exists director.account_closures (
    id uuid primary key,
    director_id uuid not null,
    status text not null default 'PendingAssignmentSettlement',
    requested_at timestamptz not null default now(),
    resolved_at timestamptz null
);
create unique index if not exists account_closures_one_open_per_director_idx
    on director.account_closures (director_id)
    where status in ('PendingAssignmentSettlement', 'ReadyToClose');
