-- Notifications unit (V23 scheduler + durable claiming/delivery, slices of
-- stages 09/15): supplement to the parent-owned core director.outbox table.
--
-- The core table (Schema/00-core.sql) already provides:
--   id uuid primary key, dedup_key text unique, recipient_id uuid,
--   kind text, due_at timestamptz, delivered_at timestamptz null,
--   attempts int default 0.
-- This file does NOT recreate it. It adds only the claiming/delivery columns
-- the notification worker needs, plus indexes. Apply after the core schema.
-- Idempotent: safe to apply twice.
--
-- Deliberately no payload column: a notification carries no school, student,
-- staff or contact content -- only recipient id, kind, source id/version,
-- threshold and deadline (see DirectorNotificationMessage). Delivery state
-- must never roll back a licence decision; a failed send retries here and
-- eventually dead-letters for owner review.
--
-- Status vocabulary (case-sensitive):
--   Pending   -- waiting for its due/next-attempt time
--   Claimed   -- leased by one worker until claim_expires_at (fencing token)
--   Delivered -- provider accepted; delivered_at set, terminal
--   Failed    -- attempts exhausted, terminal dead-letter for owner review
--   Cancelled -- superseded (renewal/version change), recipient ineligible,
--                or stale threshold (deadline already passed), terminal

create schema if not exists director;

alter table director.outbox
    add column if not exists status text not null default 'Pending',
    add column if not exists claim_token uuid null,
    add column if not exists claim_expires_at timestamptz null,
    add column if not exists next_attempt_at timestamptz null,
    add column if not exists last_error text null,
    add column if not exists source_kind text null,
    add column if not exists source_id uuid null,
    add column if not exists source_version bigint null,
    add column if not exists threshold_days int null,
    add column if not exists deadline_at timestamptz null,
    add column if not exists version bigint not null default 1,
    add column if not exists created_at timestamptz not null default now(),
    add column if not exists updated_at timestamptz not null default now();

-- Rows delivered before this supplement existed keep their delivered state.
update director.outbox
set status = 'Delivered', updated_at = now()
where delivered_at is not null and status = 'Pending';

do $status$
begin
    if not exists (select 1 from pg_constraint where conname = 'ck_director_outbox_status') then
        alter table director.outbox
            add constraint ck_director_outbox_status
            check (status in ('Pending', 'Claimed', 'Delivered', 'Failed', 'Cancelled'));
    end if;
end
$status$;

do $claim$
begin
    if not exists (select 1 from pg_constraint where conname = 'ck_director_outbox_claim_shape') then
        alter table director.outbox
            add constraint ck_director_outbox_claim_shape
            check ((status = 'Claimed') = (claim_token is not null and claim_expires_at is not null));
    end if;
end
$claim$;

do $delivered$
begin
    if not exists (select 1 from pg_constraint where conname = 'ck_director_outbox_delivered_shape') then
        alter table director.outbox
            add constraint ck_director_outbox_delivered_shape
            check (status <> 'Delivered' or delivered_at is not null);
    end if;
end
$delivered$;

do $attempts$
begin
    if not exists (select 1 from pg_constraint where conname = 'ck_director_outbox_attempts') then
        alter table director.outbox
            add constraint ck_director_outbox_attempts
            check (attempts >= 0 and version >= 1);
    end if;
end
$attempts$;

do $threshold$
begin
    if not exists (select 1 from pg_constraint where conname = 'ck_director_outbox_threshold') then
        alter table director.outbox
            add constraint ck_director_outbox_threshold
            check (threshold_days is null or threshold_days in (1, 3, 7, 30));
    end if;
end
$threshold$;

do $source$
begin
    if not exists (select 1 from pg_constraint where conname = 'ck_director_outbox_source') then
        alter table director.outbox
            add constraint ck_director_outbox_source
            check ((source_kind is null and source_id is null and source_version is null and threshold_days is null and deadline_at is null)
                or (source_kind in ('License', 'Archive') and source_id is not null and source_version is not null));
    end if;
end
$source$;

-- Claimable rows in due order; SKIP LOCKED turns this index into the worker's
-- queue. Expression form matches COALESCE(next_attempt_at, due_at) in queries.
create index if not exists ix_director_outbox_claimable
    on director.outbox ((coalesce(next_attempt_at, due_at)), id)
    where status in ('Pending', 'Claimed') and delivered_at is null;

create index if not exists ix_director_outbox_recipient_status
    on director.outbox (recipient_id, status);

-- Renewal/version cancellation targets one source's pending series.
create index if not exists ix_director_outbox_source_status
    on director.outbox (source_kind, source_id, source_version, status)
    where source_kind is not null;
