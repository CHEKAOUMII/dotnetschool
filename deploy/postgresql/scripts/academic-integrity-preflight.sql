-- Run on a PostgreSQL copy at migration 0002 or later. Returns counts only.
-- Any nonzero result needs reconciliation before applying 0003–0005.
-- Rows may contribute to more than one count. NULL student IDs are allowed.
BEGIN TRANSACTION ISOLATION LEVEL REPEATABLE READ READ ONLY;
SET LOCAL statement_timeout = '60s';

SELECT '0003_duplicate_assignment_groups' AS check_name, count(*) AS affected
FROM (
    SELECT 1 FROM public.teacher_teaching_assignments
    GROUP BY teacher_id, school_year, cycle_code, level_code, section, subject_code
    HAVING count(*) > 1
) d
UNION ALL
SELECT '0004_multiple_active_revisions', count(*)
FROM (
    SELECT 1 FROM public.stage_rule_sets
    WHERE status = 'active' AND deleted_at IS NULL
    GROUP BY school_year HAVING count(*) > 1
) d
UNION ALL
SELECT '0004_incomplete_assessment_key', count(*)
FROM public.grades
WHERE subject_code IS NOT NULL
  AND (subject_code !~ '[^[:space:]]' OR assessment IS NULL OR assessment !~ '[^[:space:]]')
UNION ALL
SELECT '0004_invalid_absence_days', count(*)
FROM public.absence_days
WHERE hours < 0 OR hours >= 'Infinity'::double precision
   OR absence_type NOT IN ('justified', 'unjustified')
UNION ALL
SELECT '0004_invalid_absence_totals', count(*)
FROM public.absences
WHERE hours < 0 OR hours >= 'Infinity'::double precision
   OR days < 0 OR days >= 'Infinity'::double precision
   OR absence_type NOT IN ('justified', 'unjustified')
UNION ALL
SELECT '0005_grade_owner', count(*)
FROM public.grades g
WHERE g.student_id IS NOT NULL AND NOT EXISTS (
    SELECT 1 FROM public.students s
    WHERE (s.id, s.school_year, s.cycle_code, s.code) =
          (g.student_id, g.school_year, g.cycle_code, g.student_code)
)
UNION ALL
SELECT '0005_absence_day_owner', count(*)
FROM public.absence_days d
WHERE d.student_id IS NOT NULL AND NOT EXISTS (
    SELECT 1 FROM public.students s
    WHERE (s.id, s.school_year, s.cycle_code, s.code) =
          (d.student_id, d.school_year, d.cycle_code, d.student_code)
)
UNION ALL
SELECT '0005_absence_total_owner', count(*)
FROM public.absences a
WHERE a.student_id IS NOT NULL AND NOT EXISTS (
    SELECT 1 FROM public.students s
    WHERE (s.id, s.school_year, s.cycle_code, s.code) =
          (a.student_id, a.school_year, a.cycle_code, a.student_code)
)
ORDER BY check_name;
ROLLBACK;
