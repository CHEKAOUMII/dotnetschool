-- Unit 12A (isolated director trial allocation): additional tables owned by
-- this unit. The shared director.trials / director.assignments /
-- director.events tables are owned by the parent core schema
-- (DirectorLicensing/Schema/00-core.sql) and are NOT redefined here.
-- Idempotent: safe to run more than once (migration rehearsals run twice).

-- Provisioned pool of isolated trial workspaces. One row is one pre-provisioned
-- slot with its own database/storage identity and its own credential reference;
-- provisioning itself (creating the slot database/storage) happens outside the
-- web host in the lifecycle step, which then registers the slot here through
-- TrialAllocationService.ProvisionWorkspaceAsync. credential_ref and
-- storage_ref are opaque references only: never a connection string or secret,
-- and never taken from a client request.
CREATE TABLE IF NOT EXISTS director.trial_workspaces (
    workspace_id uuid PRIMARY KEY,
    generation bigint NOT NULL DEFAULT 1,
    status text NOT NULL,
    director_id uuid NULL,
    tenant_id uuid NULL,
    credential_ref text NOT NULL,
    storage_ref text NOT NULL,
    provisioned_at timestamptz NOT NULL DEFAULT now(),
    allocated_at timestamptz NULL,
    cleaned_at timestamptz NULL,
    revision bigint NOT NULL DEFAULT 1,
    CONSTRAINT trial_workspaces_status_check
        CHECK (status IN ('Available', 'Allocated', 'ReclaimPending')),
    CONSTRAINT trial_workspaces_generation_check
        CHECK (generation >= 1),
    CONSTRAINT trial_workspaces_revision_check
        CHECK (revision >= 1),
    CONSTRAINT trial_workspaces_refs_check
        CHECK (char_length(credential_ref) BETWEEN 1 AND 256
               AND char_length(storage_ref) BETWEEN 1 AND 256),
    CONSTRAINT trial_workspaces_holder_check
        CHECK ((status = 'Available' AND director_id IS NULL AND tenant_id IS NULL)
               OR (status IN ('Allocated', 'ReclaimPending')
                   AND director_id IS NOT NULL AND tenant_id IS NOT NULL))
);

-- A storage identity belongs to exactly one pool slot.
CREATE UNIQUE INDEX IF NOT EXISTS trial_workspaces_storage_ref_key
    ON director.trial_workspaces (storage_ref);

-- Stable allocation order for the available slots.
CREATE INDEX IF NOT EXISTS trial_workspaces_available_idx
    ON director.trial_workspaces (provisioned_at, workspace_id)
    WHERE status = 'Available';

-- At most one allocated pool slot per director (the director.trials primary
-- key already enforces one trial per person; this index is defence in depth
-- for direct pool manipulation).
CREATE UNIQUE INDEX IF NOT EXISTS trial_workspaces_one_allocated_per_director_idx
    ON director.trial_workspaces (director_id)
    WHERE status = 'Allocated' AND director_id IS NOT NULL;

-- Owner review of a suspected prior trial benefit (or a director's request
-- for reconsideration after a denial). owner_message is the text declared to
-- the director; no separate private owner note is stored in this table.
CREATE TABLE IF NOT EXISTS director.trial_reviews (
    id uuid PRIMARY KEY,
    director_id uuid NOT NULL,
    tenant_id uuid NOT NULL,
    status text NOT NULL,
    reason text NOT NULL,
    owner_message text NULL,
    revision bigint NOT NULL DEFAULT 1,
    created_at timestamptz NOT NULL DEFAULT now(),
    decided_at timestamptz NULL,
    CONSTRAINT trial_reviews_status_check
        CHECK (status IN ('Pending', 'Eligible', 'Denied', 'Suspended')),
    CONSTRAINT trial_reviews_revision_check
        CHECK (revision >= 1),
    CONSTRAINT trial_reviews_reason_check
        CHECK (char_length(reason) BETWEEN 1 AND 1000),
    CONSTRAINT trial_reviews_owner_message_check
        CHECK (owner_message IS NULL
               OR char_length(owner_message) BETWEEN 1 AND 1000),
    CONSTRAINT trial_reviews_decided_at_check
        CHECK ((status = 'Pending' AND decided_at IS NULL)
               OR (status <> 'Pending' AND decided_at IS NOT NULL))
);

-- At most one open review per director.
CREATE UNIQUE INDEX IF NOT EXISTS trial_reviews_one_pending_per_director_idx
    ON director.trial_reviews (director_id)
    WHERE status = 'Pending';

CREATE INDEX IF NOT EXISTS trial_reviews_director_idx
    ON director.trial_reviews (director_id, created_at);
