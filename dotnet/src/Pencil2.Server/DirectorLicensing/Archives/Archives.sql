-- Stage 15 (archive lifecycle management): additional tables only.
-- director.archives (id, tenant_id, generation, cutoff, purge_at, status,
-- revision, claim_id, manifest_ref, unique(tenant_id,generation)) and the
-- other shared director.* tables are owned by the parent core schema
-- (Schema/00-core.sql) and are NOT recreated here. Unit 14 (cutover) creates
-- the Archiving row; this unit only moves it through the lifecycle.
-- No foreign keys are declared: units must not assume them (contracts section 2).
-- Status vocabularies are case-sensitive. No destructive statement appears in
-- this file: purge execution is handled by an external lifecycle executor
-- outside HTTP and is never registered by this unit.

create schema if not exists director;

-- One open hold per archive (section 7: any pre-purge state -> Hold). The
-- partial unique index is the database backstop behind the service-level
-- SELECT ... FOR UPDATE + status check.
create table if not exists director.archive_holds (
    id uuid primary key,
    archive_id uuid not null,
    tenant_id uuid not null,
    generation bigint not null,
    previous_status text not null,
    reason text not null,
    review_due_at timestamptz not null,
    created_by uuid null,
    created_at timestamptz not null default now(),
    released_at timestamptz null,
    release_reason text null,
    released_by uuid null
);
create unique index if not exists archive_holds_one_open_per_archive_idx
    on director.archive_holds (archive_id) where released_at is null;
create index if not exists archive_holds_archive_created_idx
    on director.archive_holds (archive_id, created_at desc);

-- A proven claim (section 7: Sealed -> Reserved). id is the claim_id also
-- stored on director.archives.claim_id. Proven-at instants are the times at
-- which assignment and paid licence were verified server-side; both must be
-- strictly before purge_at for the reservation to be valid.
create table if not exists director.archive_claims (
    id uuid primary key,
    archive_id uuid not null,
    tenant_id uuid not null,
    generation bigint not null,
    director_id uuid not null,
    assignment_id uuid not null,
    license_revision bigint not null,
    assignment_proven_at timestamptz not null,
    license_proven_at timestamptz not null,
    reserved_at timestamptz not null,
    status text not null default 'Reserved',
    revocation_checkpoint_ref text null,
    updated_at timestamptz not null default now()
);
create unique index if not exists archive_claims_one_active_per_archive_idx
    on director.archive_claims (archive_id)
    where status in ('Reserved', 'Restoring');
create index if not exists archive_claims_tenant_generation_idx
    on director.archive_claims (tenant_id, generation);

-- Append-only lifecycle event log for this unit (from/to, revision after the
-- transition, actor, reason). Rows are never updated by this unit.
create table if not exists director.archive_events (
    id uuid primary key,
    archive_id uuid not null,
    tenant_id uuid not null,
    generation bigint not null,
    from_status text null,
    to_status text not null,
    actor_id uuid null,
    reason text null,
    revision bigint not null,
    occurred_at timestamptz not null default now()
);
create index if not exists archive_events_archive_occurred_idx
    on director.archive_events (archive_id, occurred_at, id);

-- One purge record per archive generation row. Created by the dry-run
-- purge-plan decision; its status row moves Planned -> Purging ->
-- PartiallyPurged -> OperationallyDeleted -> BackupExpiryVerified, and a
-- successful restore moves it to Cancelled. External decision / backup
-- expiry proofs are opaque references owned by other units; only the
-- reference is stored here.
create table if not exists director.archive_purge_records (
    id uuid primary key,
    archive_id uuid not null unique,
    tenant_id uuid not null,
    generation bigint not null,
    manifest_ref text not null,
    plan_id text not null,
    status text not null default 'Planned',
    external_decision_proof_ref text null,
    backup_expiry_proof_ref text null,
    backup_expiry_verified_at timestamptz null,
    created_at timestamptz not null default now(),
    updated_at timestamptz not null default now()
);

-- Generation-scoped purge plan items. item_ref is a logical scope key built
-- from tenant + generation + manifest (physical database/storage resolution
-- is the external executor's job, outside this unit). A partial failure
-- leaves the remaining rows Pending/Failed so a resume touches only those.
create table if not exists director.archive_purge_items (
    id uuid primary key,
    purge_record_id uuid not null,
    archive_id uuid not null,
    tenant_id uuid not null,
    generation bigint not null,
    item_kind text not null,
    item_ref text not null,
    status text not null default 'Pending',
    last_error text null,
    created_at timestamptz not null default now(),
    updated_at timestamptz not null default now(),
    unique (purge_record_id, item_kind, item_ref)
);
create index if not exists archive_purge_items_record_status_idx
    on director.archive_purge_items (purge_record_id, status);
