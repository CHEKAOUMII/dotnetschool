-- Wave11-4 grant audit (READ-ONLY). Synthetic lab only — never production.
-- Replace <ROLE> with the quoted runtime/support role name in your lab.
-- Expected (after patch 01): audit_log INSERT=true UPDATE=false DELETE=false;
-- __EFMigrationsHistory UPDATE=false; school_identity.identity UPDATE=false.

-- Database-level PUBLIC posture
SELECT datname,
       has_database_privilege('public', datname, 'CONNECT') AS public_connect
FROM pg_database WHERE datname = current_database();

-- Per-table privilege matrix for one role (school database)
SELECT c.relname AS table_name,
       has_table_privilege('<ROLE>', c.oid, 'SELECT') AS can_select,
       has_table_privilege('<ROLE>', c.oid, 'INSERT') AS can_insert,
       has_table_privilege('<ROLE>', c.oid, 'UPDATE') AS can_update,
       has_table_privilege('<ROLE>', c.oid, 'DELETE') AS can_delete
FROM pg_class c
JOIN pg_namespace n ON n.oid = c.relnamespace
WHERE n.nspname = 'public' AND c.relkind = 'r'
  AND c.relname IN ('audit_log','__EFMigrationsHistory','users','students','grades')
ORDER BY c.relname;

-- Protected identity table (expect: SELECT=true, UPDATE=false)
SELECT has_table_privilege('<ROLE>', 'school_identity.identity', 'SELECT') AS identity_select,
       has_table_privilege('<ROLE>', 'school_identity.identity', 'UPDATE') AS identity_update;

-- Schema CREATE must be denied for the runtime role (expect false)
SELECT has_schema_privilege('<ROLE>', 'public', 'CREATE') AS public_create;

-- Owners (expect: owner role NOLOGIN-owned objects; flag any table owned by the runtime role)
SELECT tablename, tableowner FROM pg_tables
WHERE schemaname = 'public' AND tableowner = '<ROLE>';

-- Registry convergence spot-checks (run on the registry DB; expect all false
-- for router/appender/support on tables outside their grant):
-- SELECT has_table_privilege('<SUPPORT>','registry.audit_events','SELECT');
-- SELECT has_table_privilege('<ROUTER>','registry.provisioning_steps','SELECT');
-- SELECT has_table_privilege('<ROUTER>','registry.subscription_ledger','SELECT');
-- SELECT has_table_privilege('<APPENDER>','registry.audit_events','INSERT');
-- SELECT has_table_privilege('<APPENDER>','registry.audit_events','SELECT');
