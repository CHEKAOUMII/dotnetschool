-- Stage 14 (director departure / transfer cutover): additional tables only.
-- director.assignments, director.archives (tenant_id, generation, cutoff,
-- purge_at, status, revision, claim_id, manifest_ref), director.events and
-- director.outbox are owned by the parent core schema (Schema/00-core.sql)
-- and are NOT recreated here. Unit 14 inserts the single Archiving row into
-- director.archives at cutoff; unit 15 owns everything after that.
-- No foreign keys are declared: units must not assume them (contracts section 2).
-- Status/step vocabularies are case-sensitive. Idempotent: safe to apply twice.
--
-- transfer_operations mirrors contracts section 7 (operation_id, source,
-- target, step, archive_id, generation, cutoff, purge_at, status): one open
-- operation per source assignment, so two concurrent departures of the same
-- assignment can never both proceed to a destination ("no double access").
-- transfer_steps is the per-step resume ledger: every cutover step commits
-- independently, so a database failure mid-pipeline resumes from the last
-- succeeded step instead of repeating (or skipping) source closure.

create schema if not exists director;

create table if not exists director.transfer_operations (
    id uuid primary key,
    director_id uuid not null,
    source_assignment_id uuid not null,
    source_tenant_id uuid not null,
    target_tenant_id uuid null,
    target_assignment_id uuid null,
    status text not null
        check (status in ('Requested', 'Rejected', 'Scheduled', 'CutoffEffective',
                          'SourceClosed', 'AwaitingDestination', 'Completed')),
    revision bigint not null default 1 check (revision >= 1),
    cutoff timestamptz null,
    purge_at timestamptz null,
    archive_id uuid null,
    archive_generation bigint null,
    reason text null,
    source_assignment_version bigint not null check (source_assignment_version >= 1),
    created_at timestamptz not null default now(),
    updated_at timestamptz not null default now(),
    constraint ck_director_transfer_operations_cutoff_pair
        check ((cutoff is null) = (purge_at is null)),
    constraint ck_director_transfer_operations_purge_at
        check (cutoff is null or purge_at = cutoff + interval '2160 hours'),
    constraint ck_director_transfer_operations_target
        check (target_tenant_id is null or target_tenant_id <> source_tenant_id)
);
create unique index if not exists transfer_operations_one_open_per_assignment_idx
    on director.transfer_operations (source_assignment_id)
    where status in ('Requested', 'Scheduled', 'CutoffEffective', 'SourceClosed', 'AwaitingDestination');
create index if not exists transfer_operations_director_created_idx
    on director.transfer_operations (director_id, created_at desc);
create index if not exists transfer_operations_due_idx
    on director.transfer_operations (status, cutoff, id)
    where status in ('Scheduled', 'CutoffEffective', 'SourceClosed', 'AwaitingDestination');
create index if not exists transfer_operations_source_tenant_idx
    on director.transfer_operations (source_tenant_id);

create table if not exists director.transfer_steps (
    transfer_operation_id uuid not null,
    step text not null
        check (step in ('CloseSourceRegistry', 'SuspendOffices', 'RevokeSessions',
                        'StopBackgroundWork', 'InsertArchive', 'EvaluateDestination')),
    status text not null default 'Pending'
        check (status in ('Pending', 'Running', 'Succeeded', 'Failed')),
    attempt_count integer not null default 0 check (attempt_count >= 0),
    last_error_code text null,
    started_at timestamptz null,
    completed_at timestamptz null,
    updated_at timestamptz not null default now(),
    primary key (transfer_operation_id, step)
);
create index if not exists transfer_steps_open_idx
    on director.transfer_steps (transfer_operation_id, step)
    where status <> 'Succeeded';
