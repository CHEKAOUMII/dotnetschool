-- ============================================================================
-- Live column-set confirmation for ALTER-added cycle_code (Step 1)
-- Run against the SAME source-DB copy as the audit kit, BEFORE A2/A3/A9.
--
-- Background: the reconstructed CREATE TABLE statements in
-- docs/dotnet-migration/schema.final.sql show NO cycle_code column on
-- students (:628), timetable_data (:986), or support_sessions (:705), while
-- other tables (e.g. grades :228, sections :456) declare it inline. The
-- analysis doc records these three as ALTER-added and notes a live
-- sqlite_master check is still owed. These queries ARE that check.
--
-- How to read the results:
--   * C1 lists, for every table in the live DB, whether a cycle_code column
--     exists (1) or not (0). All nine A2 tables must show 1 before A2 runs.
--   * C2 shows the declared SQL for the three ALTER-added tables so a human
--     can confirm whether cycle_code is inline or ALTER-added on the live DB.
--     (ALTER-added columns keep the original CREATE TABLE text in
--     sqlite_master; PRAGMA table_info / table_xinfo is authoritative.)
--   * C3 dumps the authoritative live column list (PRAGMA table_xinfo) for
--     the three tables. Record the output in the policy template.
-- ============================================================================

-- == C1 ==
-- Per-table cycle_code presence across the whole live DB (1 = present).
SELECT m.name AS tbl,
  EXISTS (
    SELECT 1 FROM pragma_table_info(m.name) p WHERE p.name = 'cycle_code'
  ) AS has_cycle_code
FROM sqlite_master m
WHERE m.type = 'table' AND m.name NOT LIKE 'sqlite_%'
ORDER BY 1;

-- == C2 ==
-- Declared CREATE TABLE text for the three ALTER-added tables.
SELECT name AS tbl, sql FROM sqlite_master
WHERE type = 'table' AND name IN ('students', 'timetable_data', 'support_sessions');

-- == C3 ==
-- Authoritative live column lists (PRAGMA table_xinfo shows hidden/generated
-- columns too; cid order is the storage order).
SELECT 'students' AS tbl, cid, name, type, [notnull], dflt_value, pk
FROM pragma_table_xinfo('students');
SELECT 'timetable_data' AS tbl, cid, name, type, [notnull], dflt_value, pk
FROM pragma_table_xinfo('timetable_data');
SELECT 'support_sessions' AS tbl, cid, name, type, [notnull], dflt_value, pk
FROM pragma_table_xinfo('support_sessions');
