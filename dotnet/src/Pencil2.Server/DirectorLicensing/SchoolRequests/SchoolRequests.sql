-- Stage 06 (school requests) additional indexes over the parent-owned
-- director.school_requests table from the central core DDL. No new tables:
-- persistence uses the supplied school_requests / school_profiles shapes.
-- One open request per director + normalized code, and one reserved
-- (approved-or-beyond) request per normalized code; the service also takes
-- per-code advisory locks so concurrent approvals serialize before these
-- indexes are ever the deciding mechanism.

CREATE UNIQUE INDEX IF NOT EXISTS school_requests_one_open_per_director_code
    ON director.school_requests (director_id, school_code)
    WHERE status IN ('Pending', 'NeedsInfo');

CREATE UNIQUE INDEX IF NOT EXISTS school_requests_one_reserved_per_code
    ON director.school_requests (school_code)
    WHERE status IN ('Approved', 'AwaitingHandover', 'Provisioning',
                     'WaitingForCredential', 'InvitationReady');

CREATE INDEX IF NOT EXISTS school_requests_director_status_created_idx
    ON director.school_requests (director_id, status, created_at);

CREATE INDEX IF NOT EXISTS school_requests_status_created_idx
    ON director.school_requests (status, created_at);
