-- ============================================================================
-- Lookup audit kit A1-A10 (Step 1, docs/database-lookups-analysis.md section 5)
-- Run against a COPY of the source (Electron) database. Read-only: SELECT only.
--
-- Conventions in this file:
--   * A1-A10 SQL is verbatim from the analysis doc, including its notes.
--   * Lines of the form `-- == <ID> ==` are machine markers used by the C#
--     harness test (AuditHarnessTests) to split the kit into runnable blocks.
--     They are comments and do not change any statement.
--   * A5-EXPORT / A11 / A12 are marked SUPPLEMENT: helpers beyond the doc kit.
-- ============================================================================

-- == A1 ==
-- A1. NULL/empty rate per lookup-backed column
SELECT 'students.section', COUNT(*), SUM(section IS NULL OR TRIM(section)='') FROM students
UNION ALL SELECT 'students.level', COUNT(*), SUM(level IS NULL OR TRIM(level)='') FROM students
UNION ALL SELECT 'grades.subject', COUNT(*), SUM(subject IS NULL OR TRIM(subject)='') FROM grades;

-- == A2 ==
-- A2. cycle_code NULL audit (backfill-or-quarantine list for §4).
-- students/timetable_data/support_sessions are ALTER-added: confirm columns live first.
-- (Run docs/audits/column-confirmation.sql first. Omit a table here if its
-- cycle_code column does not exist live.)
SELECT 'correspondence', COUNT(*) FROM correspondence WHERE cycle_code IS NULL
UNION ALL SELECT 'exams', COUNT(*) FROM exams WHERE cycle_code IS NULL
UNION ALL SELECT 'student_files', COUNT(*) FROM student_files WHERE cycle_code IS NULL
UNION ALL SELECT 'student_movements', COUNT(*) FROM student_movements WHERE cycle_code IS NULL
UNION ALL SELECT 'student_profile_data', COUNT(*) FROM student_profile_data WHERE cycle_code IS NULL
UNION ALL SELECT 'tests', COUNT(*) FROM tests WHERE cycle_code IS NULL
UNION ALL SELECT 'students', COUNT(*) FROM students WHERE cycle_code IS NULL
UNION ALL SELECT 'timetable_data', COUNT(*) FROM timetable_data WHERE cycle_code IS NULL
UNION ALL SELECT 'support_sessions', COUNT(*) FROM support_sessions WHERE cycle_code IS NULL;

-- == A3 ==
-- A3. Exact-match coverage vs sections (upper bound of mismatch; normalized pass in harness).
-- Needs the live DB (students.cycle_code is ALTER-added). NULL-cycle rows are
-- counted in A2, not here: NULL never joins, and must not inflate mismatches.
SELECT s.section, s.school_year, COUNT(*) n FROM students s
LEFT JOIN sections x ON x.section_code = s.section AND x.school_year = s.school_year AND x.cycle_code = s.cycle_code
WHERE s.section IS NOT NULL AND TRIM(s.section) <> '' AND s.cycle_code IS NOT NULL AND x.id IS NULL
GROUP BY 1,2 ORDER BY n DESC;

-- == A4 ==
-- A4. Alias collisions: one normalized alias, two canonicals
-- (re-run through the step-0 normalizer: raw spellings may merge differently).
SELECT alias_normalized, COUNT(DISTINCT teacher_id) FROM teacher_aliases
GROUP BY 1 HAVING COUNT(DISTINCT teacher_id) > 1;

-- == A5 ==
-- A5. Level-derivation coverage (gates the §4 end state)
-- DISTINCT (section, level) export → harness: % derivable by section matchers.

-- == A5-EXPORT ==
-- SUPPLEMENT (harness input, not in the doc): DISTINCT export feeding the A5
-- level-derivation harness. Save the result as CSV and pass it to AuditHarness.
SELECT DISTINCT section, level FROM students ORDER BY 1, 2;

-- == A6 ==
-- A6. ''-default rate in teacher_teaching_assignments (unresolved dimensions)
SELECT COUNT(*) total,
  SUM(level_code = '') empty_level, SUM(section = '') empty_section,
  SUM(subject_code = '') empty_subject
FROM teacher_teaching_assignments;

-- == A7a ==
-- A7a. Rule subject codes with no catalog row (NOT EXISTS: NULL-safe even if the
-- catalog ever holds a NULL — TEXT PKs permit it; case variants need the harness pass).
SELECT DISTINCT c.subject_code FROM subject_coefficients c
WHERE NOT EXISTS (SELECT 1 FROM education_subjects s WHERE s.subject_code = c.subject_code);
SELECT DISTINCT c.subject_code FROM exam_count_rules c
WHERE NOT EXISTS (SELECT 1 FROM education_subjects s WHERE s.subject_code = c.subject_code);
SELECT DISTINCT c.subject_code FROM subject_weight_rules c
WHERE NOT EXISTS (SELECT 1 FROM education_subjects s WHERE s.subject_code = c.subject_code);

-- == A7b ==
-- A7b. Rule level codes with no catalog row ('*' excluded: sentinel rows land in step 2a).
-- (Weights has no level column, so two tables is complete coverage.)
SELECT DISTINCT c.cycle_code, c.level_code FROM subject_coefficients c
LEFT JOIN education_levels l ON l.level_code = c.level_code AND l.cycle_code = c.cycle_code
WHERE c.level_code <> '*' AND l.level_code IS NULL;
SELECT DISTINCT c.cycle_code, c.level_code FROM exam_count_rules c
LEFT JOIN education_levels l ON l.level_code = c.level_code AND l.cycle_code = c.cycle_code
WHERE c.level_code <> '*' AND l.level_code IS NULL;

-- == A7c ==
-- A7c. Streams: only subject_coefficients carries stream_code, and no stream master
-- exists yet (step 2a adds one). Until then, list observed values:
SELECT DISTINCT cycle_code, stream_code FROM subject_coefficients
WHERE stream_code <> '*' ORDER BY 1, 2;

-- == A8 ==
-- A8. school_year format variants (human judges; NormalizeYear is trim-only).
-- Generator: emits one line per table holding school_year; paste with UNION ALL.
SELECT 'SELECT ''' || name || ''' tbl, school_year, COUNT(*) n FROM "' || name || '" GROUP BY school_year'
FROM sqlite_master WHERE type = 'table' AND sql LIKE '%school_year%';

-- == A9 ==
-- A9. Student codes in more than one cycle (needs live DB: cycle_code is ALTER-added)
SELECT code, school_year, COUNT(DISTINCT cycle_code) cycles, COUNT(*) rows
FROM students GROUP BY code, school_year HAVING COUNT(DISTINCT cycle_code) > 1;

-- == A10 ==
-- A10. name_aliases inventory by entity type (before retiring the table:
-- every type needs a per-entity home or an explicit drop).
SELECT entity_type, COUNT(*) n FROM name_aliases GROUP BY 1 ORDER BY n DESC;

-- == A11 ==
-- SUPPLEMENT (not in the doc): grades.(section, level) fill rates.
-- Informs the open decision "grades.(section, level): same FK treatment or drop".
SELECT COUNT(*) total,
  SUM(section IS NULL OR TRIM(section) = '') null_section,
  SUM(level IS NULL OR TRIM(level) = '') null_level
FROM grades;
SELECT section, level, COUNT(*) n FROM grades
WHERE (section IS NOT NULL AND TRIM(section) <> '')
   OR (level IS NOT NULL AND TRIM(level) <> '')
GROUP BY 1, 2 ORDER BY n DESC LIMIT 50;

-- == A12 ==
-- SUPPLEMENT (not in the doc): teacher-alias year-scope evidence.
-- Informs the open decision "teacher aliases: per-year vs year-less".
-- Same normalized alias + same teacher in 2+ years argues for year-less rollover:
SELECT alias_normalized, teacher_id, COUNT(DISTINCT school_year) years
FROM teacher_aliases GROUP BY 1, 2 HAVING COUNT(DISTINCT school_year) > 1;
-- Same normalized alias pointing at 2+ teachers argues for keeping per-year scope:
SELECT alias_normalized, COUNT(DISTINCT teacher_id) teachers
FROM teacher_aliases GROUP BY 1 HAVING COUNT(DISTINCT teacher_id) > 1;
