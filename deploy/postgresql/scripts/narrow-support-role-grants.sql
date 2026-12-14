-- Wave-10 path 5, security S2: narrow the standing registry support role.
--
-- STATUS: PROPOSAL SCRIPT, NOT APPLIED ANYWHERE BY THIS TRACK.
-- Applying it to a live/production registry is a coordinator / D08
-- (security owner) decision and an operator action. Application code never
-- executes this file. It was exercised only against a throwaway synthetic
-- PostgreSQL 19 laboratory registry (see the wave-10 agent-5 report).
--
-- Why: RegistrySchema.GrantAsync currently grants the support role
--   GRANT SELECT (tenant_id, status, revision, access_generation)
--       ON registry.routing
--   GRANT SELECT ON registry.audit_events
-- The second grant is a standing, cross-tenant read of every audit row
-- (free-text actor/action/reason/error_code for all tenants) with no
-- ticket, no dual approval, no MFA, no time bound and no Directeur consent
-- -- it bypasses the limited support-access model added in waves 8-10.
-- After this script the support role keeps ONLY its column-limited routing
-- diagnosis. Reading registry.audit_events moves to the incident-review
-- path (a separate auditor credential / the audited support service over
-- the INSERT-only appender + a mediated reader); who may read audit rows,
-- through which credential, is the open D08 decision recorded with the
-- script application. The INSERT-only appender role and the append-only
-- triggers are NOT touched: durable audit appends keep working.
--
-- Safety properties:
--   * Single transaction: any failure (wrong role name, missing objects)
--     rolls every statement back; the registry is left exactly as found.
--   * Repeatable: running it twice converges to the same grants (REVOKE of
--     a privilege not held is a WARNING, not an error; GRANT is idempotent).
--   * Convergent: it first revokes ALL privileges of the support role on
--     the three core registry objects, then re-grants only schema USAGE
--     and the four diagnostic routing columns. It never grants anything on
--     registry.audit_events, registry.tenants or the subscription tables.
--   * Placeholder-checked: if __PENCIL2_SUPPORT_ROLE__ is left unreplaced
--     the script fails on the unknown identifier and rolls back.
--
-- Operator checklist (in order):
--   1. Confirm the D08 decision: who may read registry.audit_events and
--      through which credential after narrowing; record owner + expiry of
--      any exception. Do not apply before that answer exists.
--   2. In RegistrySchema.GrantAsync (coordinator-owned file), delete the
--      line: GRANT SELECT ON registry.audit_events TO {{supportIdentifier}};
--      otherwise a later GrantAsync run re-widens the grant. Keep the
--      column-limited routing grant (RegistrySchema.cs line ~113 at wave-10
--      inspection).
--   3. Replace __PENCIL2_SUPPORT_ROLE__ below with the quoted deployment
--      role identifier, e.g. "pencil2_reg_support" (double-quoted exactly;
--      role names are environment-specific - never guess them).
--   4. Apply with ON_ERROR_STOP on, e.g.:
--        psql -v ON_ERROR_STOP=1 -f narrow-support-role-grants.sql
--      Existing support-role sessions keep the old privilege until they
--      reconnect: restart the support tooling or terminate its backends
--      (pg_terminate_backend for that role) right after COMMIT.
--   5. Verify (expected results in comments):
--        SELECT has_table_privilege('<support_role>', 'registry.audit_events', 'SELECT');
--          -- false
--        SELECT has_column_privilege('<support_role>', 'registry.routing', 'tenant_id', 'SELECT');
--          -- true (same for status, revision, access_generation)
--        SELECT has_column_privilege('<support_role>', 'registry.routing', 'credential_ref', 'SELECT');
--          -- false (same for login_code_normalized, cluster_id, database_name, credential_version)
--        SELECT has_table_privilege('<appender_role>', 'registry.audit_events', 'INSERT');
--          -- true (durable audit appends unaffected)
--      Then re-run the live P12A-01/P12A-02 halves deliberately: their
--      current expectations assert the wide audit read and must be updated
--      by the coordinator when this lands (wave-9 agent-6 report, point 4).
--   6. Rotate the support-role credential: it previously held a standing
--      cross-tenant audit read, so treat its past exposure accordingly.

BEGIN;

REVOKE ALL PRIVILEGES ON SCHEMA registry FROM __PENCIL2_SUPPORT_ROLE__;
REVOKE ALL PRIVILEGES ON registry.tenants, registry.routing, registry.audit_events
    FROM __PENCIL2_SUPPORT_ROLE__;

GRANT USAGE ON SCHEMA registry TO __PENCIL2_SUPPORT_ROLE__;
GRANT SELECT (tenant_id, status, revision, access_generation)
    ON registry.routing TO __PENCIL2_SUPPORT_ROLE__;

COMMIT;
