-- Stage 09 (subscription requests and owner decisions): additional tables
-- only. Shared director.* tables (accounts, assignments, school_profiles,
-- school_requests, licenses, license_ledger, events, outbox, ...) are owned
-- by the parent core schema (Schema/00-core.sql) and are NOT recreated here.
-- No foreign keys are declared: units must not assume them (contracts
-- section 2). Status/kind vocabularies are case-sensitive.
--
-- director.subscription_requests is the durable commercial request: the
-- director submits a kind only; the owner decision (with the announced
-- message kept apart from the internal note and the settlement reference)
-- is persisted with the revision it decided from, a fingerprint of the exact
-- decision inputs and the licence operation it produced, so a byte-identical
-- retry returns the stored result instead of applying twice. Exactly one
-- open (Pending / NeedsInfo) request may exist per director and kind, and
-- the (director, idempotency key) pair is unique so a retried create with
-- the same key resolves to the request it first created.

create schema if not exists director;

create table if not exists director.subscription_requests (
    id uuid primary key,
    director_id uuid not null,
    tenant_id uuid null,
    school_name text null,
    school_code text null,
    kind text not null check (kind in ('Purchase', 'Renewal')),
    status text not null default 'Pending'
        check (status in ('Pending', 'NeedsInfo', 'Approved', 'Rejected')),
    revision bigint not null default 1 check (revision >= 1),
    message text null,
    payment_ref text null,
    internal_note text null,
    idempotency_key text not null,
    create_fingerprint text not null,
    decision_operation_id uuid null unique,
    decision_action text null
        check (decision_action is null or decision_action in ('Approve', 'Reject', 'NeedsInfo')),
    decision_status text null
        check (decision_status is null or decision_status in ('Pending', 'NeedsInfo', 'Approved', 'Rejected')),
    decision_fingerprint text null,
    decided_from_revision bigint null,
    decided_by uuid null,
    decided_at timestamptz null,
    license_starts_at timestamptz null,
    license_ends_at timestamptz null,
    created_at timestamptz not null default now(),
    updated_at timestamptz not null default now()
);
create unique index if not exists subscription_requests_director_idempotency_idx
    on director.subscription_requests (director_id, idempotency_key);
create unique index if not exists subscription_requests_one_open_per_director_kind_idx
    on director.subscription_requests (director_id, kind)
    where status in ('Pending', 'NeedsInfo');
create index if not exists subscription_requests_director_created_idx
    on director.subscription_requests (director_id, created_at desc);
create index if not exists subscription_requests_status_created_idx
    on director.subscription_requests (status, created_at desc);
create index if not exists subscription_requests_payment_ref_idx
    on director.subscription_requests (payment_ref)
    where payment_ref is not null;

-- Append-only transition log for one subscription request: every insert in
-- the service writes one row in the same transaction as the transition it
-- describes (create, owner decision, director resubmit).
create table if not exists director.subscription_request_events (
    id uuid primary key,
    request_id uuid not null,
    actor_id uuid not null,
    kind text not null,
    from_status text null,
    to_status text null,
    from_revision bigint null,
    to_revision bigint null,
    operation_id uuid null,
    created_at timestamptz not null default now()
);
create index if not exists subscription_request_events_request_created_idx
    on director.subscription_request_events (request_id, created_at);
create unique index if not exists subscription_request_events_operation_idx
    on director.subscription_request_events (operation_id)
    where operation_id is not null;
