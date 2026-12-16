-- Stage 12B (TrialMerge): registry tables for preview/commit of isolated
-- trial work after a valid handover. Applied by the parent into the
-- isolated director registry; shared tables (trials, assignments,
-- licenses, archives, events) are defined by the core schema.
-- Destination approval rows are written by the owner/lifecycle flow only;
-- the director client can never create one. The trusted dataset tables in
-- each trial/destination school database (director_trial.*) are created
-- by the lifecycle worker, not by this registry migration.

create table if not exists director.trial_destination_approvals(
    id uuid primary key,
    tenant_id uuid not null,
    assignment_id uuid not null,
    archive_id uuid null,
    archive_generation bigint null,
    archive_revision bigint null,
    destination_kind text not null,
    destination_version bigint not null,
    allowed_scopes text[] not null default '{}',
    status text not null default 'Approved',
    revision bigint not null default 1,
    approved_by uuid not null,
    approval_operation_id uuid not null unique,
    created_at timestamptz not null default now(),
    revoked_at timestamptz null,
    consumed_operation_id uuid null,
    constraint trial_destination_approvals_kind_chk
        check(destination_kind in ('RestoredArchive', 'NewGeneration')),
    constraint trial_destination_approvals_status_chk
        check(status in ('Approved', 'Revoked', 'Consumed')),
    constraint trial_destination_approvals_archive_chk
        check(destination_kind <> 'RestoredArchive'
            or (archive_id is not null and archive_generation is not null
                and archive_revision is not null)));

-- At most one live approval per tenant; a consumed/revoked approval frees
-- the tenant for a later lifecycle approval.
create unique index if not exists trial_destination_approvals_one_live_idx
    on director.trial_destination_approvals(tenant_id)
    where status = 'Approved';

create table if not exists director.trial_merge_previews(
    id uuid primary key,
    director_id uuid not null,
    workspace_id uuid not null,
    tenant_id uuid not null,
    assignment_id uuid not null,
    assignment_version bigint not null,
    approval_id uuid not null,
    approval_revision bigint not null,
    destination_version bigint not null,
    destination_kind text not null,
    trial_revision bigint not null,
    archive_revision bigint null,
    source_fingerprint text not null,
    destination_fingerprint text not null,
    preview_fingerprint text not null,
    plan_json text not null,
    status text not null default 'Preview',
    expires_at timestamptz not null,
    consumed_operation_id uuid null,
    created_at timestamptz not null default now(),
    constraint trial_merge_previews_status_chk
        check(status in ('Preview', 'Reserved', 'Committed', 'Superseded', 'Expired')));

create index if not exists trial_merge_previews_director_workspace_idx
    on director.trial_merge_previews(director_id, workspace_id, created_at desc);

create table if not exists director.trial_merge_operations(
    operation_id uuid primary key,
    preview_id uuid not null unique,
    director_id uuid not null,
    workspace_id uuid not null,
    tenant_id uuid not null,
    payload_hash text not null,
    plan_fingerprint text not null,
    plan_json text not null,
    status text not null default 'Prepared',
    inserted_count integer null,
    skipped_existing_count integer null,
    skipped_conflict_count integer null,
    destination_version_after bigint null,
    failure_code text null,
    trial_revision_after_freeze bigint not null,
    created_at timestamptz not null default now(),
    completed_at timestamptz null,
    constraint trial_merge_operations_status_chk
        check(status in ('Prepared', 'Succeeded', 'Failed')));

create index if not exists trial_merge_operations_director_idx
    on director.trial_merge_operations(director_id, created_at desc);
