-- Phase 2 read-only checks for the Pencil2 0032 schema.
-- The named plan parameters represent ordinary year, cycle, filter and paging inputs.
-- Collision output contains database row IDs only. group_id is the minimum row ID in its group.

-- check: page_count
PRAGMA page_count;

-- check: page_size
PRAGMA page_size;

-- check: freelist_count
PRAGMA freelist_count;

-- check: auto_vacuum
PRAGMA auto_vacuum;

-- check: temp_store
PRAGMA temp_store;

-- check: trusted_schema
PRAGMA trusted_schema;

-- check: secure_delete
PRAGMA secure_delete;

-- check: compile_options
PRAGMA compile_options;

-- check: integrity_check
PRAGMA integrity_check;

-- check: foreign_keys
PRAGMA foreign_keys;

-- check: journal_mode
PRAGMA journal_mode;

-- check: synchronous
PRAGMA synchronous;

-- check: busy_timeout
PRAGMA busy_timeout;

-- check: cache_size
PRAGMA cache_size;

-- check: mmap_size
PRAGMA mmap_size;

-- check: cipher_version
PRAGMA cipher_version;

-- check: fk_check
SELECT count(*) AS n FROM pragma_foreign_key_check;

-- check: versions
SELECT sqlite_version() AS engine, (SELECT max(MigrationId) FROM __EFMigrationsHistory) AS migration;

-- check: counts
SELECT '__EFMigrationsHistory' AS tbl,count(*) AS n FROM "__EFMigrationsHistory"
UNION ALL
SELECT '__EFMigrationsLock' AS tbl,count(*) AS n FROM "__EFMigrationsLock"
UNION ALL
SELECT 'absence_days' AS tbl,count(*) AS n FROM "absence_days"
UNION ALL
SELECT 'absences' AS tbl,count(*) AS n FROM "absences"
UNION ALL
SELECT 'audit_log' AS tbl,count(*) AS n FROM "audit_log"
UNION ALL
SELECT 'calculation_issuances' AS tbl,count(*) AS n FROM "calculation_issuances"
UNION ALL
SELECT 'class_council_decisions' AS tbl,count(*) AS n FROM "class_council_decisions"
UNION ALL
SELECT 'class_session_status' AS tbl,count(*) AS n FROM "class_session_status"
UNION ALL
SELECT 'compensation_tracking' AS tbl,count(*) AS n FROM "compensation_tracking"
UNION ALL
SELECT 'correspondence' AS tbl,count(*) AS n FROM "correspondence"
UNION ALL
SELECT 'cycle_profile_assignments' AS tbl,count(*) AS n FROM "cycle_profile_assignments"
UNION ALL
SELECT 'cycle_profiles' AS tbl,count(*) AS n FROM "cycle_profiles"
UNION ALL
SELECT 'cycles' AS tbl,count(*) AS n FROM "cycles"
UNION ALL
SELECT 'education_levels' AS tbl,count(*) AS n FROM "education_levels"
UNION ALL
SELECT 'education_subjects' AS tbl,count(*) AS n FROM "education_subjects"
UNION ALL
SELECT 'exam_count_rules' AS tbl,count(*) AS n FROM "exam_count_rules"
UNION ALL
SELECT 'exam_paper_receipt_events' AS tbl,count(*) AS n FROM "exam_paper_receipt_events"
UNION ALL
SELECT 'exam_paper_receipts' AS tbl,count(*) AS n FROM "exam_paper_receipts"
UNION ALL
SELECT 'fet_section_mappings' AS tbl,count(*) AS n FROM "fet_section_mappings"
UNION ALL
SELECT 'grade_import_batches' AS tbl,count(*) AS n FROM "grade_import_batches"
UNION ALL
SELECT 'grade_import_changes' AS tbl,count(*) AS n FROM "grade_import_changes"
UNION ALL
SELECT 'grades' AS tbl,count(*) AS n FROM "grades"
UNION ALL
SELECT 'import_batches' AS tbl,count(*) AS n FROM "import_batches"
UNION ALL
SELECT 'inspectors' AS tbl,count(*) AS n FROM "inspectors"
UNION ALL
SELECT 'level_aliases' AS tbl,count(*) AS n FROM "level_aliases"
UNION ALL
SELECT 'login_attempts' AS tbl,count(*) AS n FROM "login_attempts"
UNION ALL
SELECT 'page_role_access' AS tbl,count(*) AS n FROM "page_role_access"
UNION ALL
SELECT 'rule_change_log' AS tbl,count(*) AS n FROM "rule_change_log"
UNION ALL
SELECT 'rule_cycle_policies' AS tbl,count(*) AS n FROM "rule_cycle_policies"
UNION ALL
SELECT 'school_file_letters' AS tbl,count(*) AS n FROM "school_file_letters"
UNION ALL
SELECT 'school_holidays' AS tbl,count(*) AS n FROM "school_holidays"
UNION ALL
SELECT 'school_identity' AS tbl,count(*) AS n FROM "school_identity"
UNION ALL
SELECT 'school_years' AS tbl,count(*) AS n FROM "school_years"
UNION ALL
SELECT 'section_aliases' AS tbl,count(*) AS n FROM "section_aliases"
UNION ALL
SELECT 'sections' AS tbl,count(*) AS n FROM "sections"
UNION ALL
SELECT 'settings' AS tbl,count(*) AS n FROM "settings"
UNION ALL
SELECT 'sqlite_sequence' AS tbl,count(*) AS n FROM "sqlite_sequence"
UNION ALL
SELECT 'staff_attendance' AS tbl,count(*) AS n FROM "staff_attendance"
UNION ALL
SELECT 'stage_rule_sets' AS tbl,count(*) AS n FROM "stage_rule_sets"
UNION ALL
SELECT 'stream_master' AS tbl,count(*) AS n FROM "stream_master"
UNION ALL
SELECT 'student_files' AS tbl,count(*) AS n FROM "student_files"
UNION ALL
SELECT 'student_massar_transfers' AS tbl,count(*) AS n FROM "student_massar_transfers"
UNION ALL
SELECT 'student_movements' AS tbl,count(*) AS n FROM "student_movements"
UNION ALL
SELECT 'student_orientation' AS tbl,count(*) AS n FROM "student_orientation"
UNION ALL
SELECT 'student_profile_data' AS tbl,count(*) AS n FROM "student_profile_data"
UNION ALL
SELECT 'student_risk_snapshot' AS tbl,count(*) AS n FROM "student_risk_snapshot"
UNION ALL
SELECT 'students' AS tbl,count(*) AS n FROM "students"
UNION ALL
SELECT 'subject_aliases' AS tbl,count(*) AS n FROM "subject_aliases"
UNION ALL
SELECT 'subject_coefficients' AS tbl,count(*) AS n FROM "subject_coefficients"
UNION ALL
SELECT 'subject_weight_rules' AS tbl,count(*) AS n FROM "subject_weight_rules"
UNION ALL
SELECT 'support_sessions' AS tbl,count(*) AS n FROM "support_sessions"
UNION ALL
SELECT 'system_tags' AS tbl,count(*) AS n FROM "system_tags"
UNION ALL
SELECT 'teacher_aliases' AS tbl,count(*) AS n FROM "teacher_aliases"
UNION ALL
SELECT 'teacher_cycle_affiliations' AS tbl,count(*) AS n FROM "teacher_cycle_affiliations"
UNION ALL
SELECT 'teacher_profile_details' AS tbl,count(*) AS n FROM "teacher_profile_details"
UNION ALL
SELECT 'teacher_qualifications' AS tbl,count(*) AS n FROM "teacher_qualifications"
UNION ALL
SELECT 'teacher_service_history' AS tbl,count(*) AS n FROM "teacher_service_history"
UNION ALL
SELECT 'teacher_teaching_assignments' AS tbl,count(*) AS n FROM "teacher_teaching_assignments"
UNION ALL
SELECT 'teachers' AS tbl,count(*) AS n FROM "teachers"
UNION ALL
SELECT 'timetable_data' AS tbl,count(*) AS n FROM "timetable_data"
UNION ALL
SELECT 'unresolved_reference' AS tbl,count(*) AS n FROM "unresolved_reference"
UNION ALL
SELECT 'user_cycle_access' AS tbl,count(*) AS n FROM "user_cycle_access"
UNION ALL
SELECT 'users' AS tbl,count(*) AS n FROM "users"
UNION ALL
SELECT 'work_certificates' AS tbl,count(*) AS n FROM "work_certificates";

-- check: dup_student_year
WITH candidates AS (
  SELECT rowid AS audit_row, count(*) OVER (PARTITION BY upper(trim(code)), school_year) AS copies, min(rowid) OVER (PARTITION BY upper(trim(code)), school_year) AS group_id FROM "students" WHERE "deleted_at" IS NULL)
SELECT group_id, audit_row FROM candidates WHERE copies > 1 ORDER BY group_id,audit_row;

-- check: dup_teacher_ppr
WITH candidates AS (
  SELECT rowid AS audit_row, count(*) OVER (PARTITION BY upper(trim(ppr)), school_year) AS copies, min(rowid) OVER (PARTITION BY upper(trim(ppr)), school_year) AS group_id FROM "teachers" WHERE deleted_at IS NULL AND nullif(trim(ppr),'') IS NOT NULL)
SELECT group_id, audit_row FROM candidates WHERE copies > 1 ORDER BY group_id,audit_row;

-- check: dup_section_name
WITH candidates AS (
  SELECT rowid AS audit_row, count(*) OVER (PARTITION BY cycle_code, school_year, upper(trim(normalized_name))) AS copies, min(rowid) OVER (PARTITION BY cycle_code, school_year, upper(trim(normalized_name))) AS group_id FROM "sections" WHERE "deleted_at" IS NULL)
SELECT group_id, audit_row FROM candidates WHERE copies > 1 ORDER BY group_id,audit_row;

-- check: dup_section_code
WITH candidates AS (
  SELECT rowid AS audit_row, count(*) OVER (PARTITION BY cycle_code, school_year, upper(trim(section_code))) AS copies, min(rowid) OVER (PARTITION BY cycle_code, school_year, upper(trim(section_code))) AS group_id FROM "sections" WHERE "deleted_at" IS NULL)
SELECT group_id, audit_row FROM candidates WHERE copies > 1 ORDER BY group_id,audit_row;

-- check: dup_subject_code
WITH candidates AS (
  SELECT rowid AS audit_row, count(*) OVER (PARTITION BY upper(trim(subject_code))) AS copies, min(rowid) OVER (PARTITION BY upper(trim(subject_code))) AS group_id FROM "education_subjects" WHERE "deleted_at" IS NULL)
SELECT group_id, audit_row FROM candidates WHERE copies > 1 ORDER BY group_id,audit_row;

-- check: dup_movement_reuse
WITH candidates AS (
  SELECT rowid AS audit_row, count(*) OVER (PARTITION BY MovementId) AS copies, min(rowid) OVER (PARTITION BY MovementId) AS group_id FROM "student_massar_transfers" WHERE DeletedAt IS NULL AND MovementId IS NOT NULL)
SELECT group_id, audit_row FROM candidates WHERE copies > 1 ORDER BY group_id,audit_row;

-- check: dup_letter_pair
WITH candidates AS (
  SELECT rowid AS audit_row, count(*) OVER (PARTITION BY BatchId, TransferId) AS copies, min(rowid) OVER (PARTITION BY BatchId, TransferId) AS group_id FROM "school_file_letters" WHERE "DeletedAt" IS NULL)
SELECT group_id, audit_row FROM candidates WHERE copies > 1 ORDER BY group_id,audit_row;

-- check: dup_transfer_event
WITH candidates AS (
  SELECT rowid AS audit_row, count(*) OVER (PARTITION BY SchoolYear, CycleCode, Direction, upper(trim(StudentCode)), TransferDate) AS copies, min(rowid) OVER (PARTITION BY SchoolYear, CycleCode, Direction, upper(trim(StudentCode)), TransferDate) AS group_id FROM "student_massar_transfers" WHERE "DeletedAt" IS NULL)
SELECT group_id, audit_row FROM candidates WHERE copies > 1 ORDER BY group_id,audit_row;

-- check: dup_email
WITH candidates AS (
  SELECT rowid AS audit_row, count(*) OVER (PARTITION BY trim(email) COLLATE NOCASE) AS copies, min(rowid) OVER (PARTITION BY trim(email) COLLATE NOCASE) AS group_id FROM "users" WHERE nullif(trim(email),'') IS NOT NULL)
SELECT group_id, audit_row FROM candidates WHERE copies > 1 ORDER BY group_id,audit_row;

-- check: dup_login_name
WITH candidates AS (
  SELECT rowid AS audit_row, count(*) OVER (PARTITION BY trim(name) COLLATE NOCASE) AS copies, min(rowid) OVER (PARTITION BY trim(name) COLLATE NOCASE) AS group_id FROM "users" WHERE 1)
SELECT group_id, audit_row FROM candidates WHERE copies > 1 ORDER BY group_id,audit_row;

-- check: dup_daily_attendance
WITH candidates AS (
  SELECT rowid AS audit_row, count(*) OVER (PARTITION BY upper(trim(student_code)), school_year, absence_date) AS copies, min(rowid) OVER (PARTITION BY upper(trim(student_code)), school_year, absence_date) AS group_id FROM "absence_days" WHERE "deleted_at" IS NULL)
SELECT group_id, audit_row FROM candidates WHERE copies > 1 ORDER BY group_id,audit_row;

-- check: dup_absence_total
WITH candidates AS (
  SELECT rowid AS audit_row, count(*) OVER (PARTITION BY upper(trim(student_code)), school_year, month, absence_type) AS copies, min(rowid) OVER (PARTITION BY upper(trim(student_code)), school_year, month, absence_type) AS group_id FROM "absences" WHERE "deleted_at" IS NULL)
SELECT group_id, audit_row FROM candidates WHERE copies > 1 ORDER BY group_id,audit_row;

-- check: dup_session
WITH candidates AS (
  SELECT rowid AS audit_row, count(*) OVER (PARTITION BY school_year, cycle_code, upper(trim(section)), session_date, slot) AS copies, min(rowid) OVER (PARTITION BY school_year, cycle_code, upper(trim(section)), session_date, slot) AS group_id FROM "class_session_status" WHERE "deleted_at" IS NULL)
SELECT group_id, audit_row FROM candidates WHERE copies > 1 ORDER BY group_id,audit_row;

-- check: dup_assignment_scope
WITH candidates AS (
  SELECT rowid AS audit_row, count(*) OVER (PARTITION BY teacher_id, school_year, cycle_code, upper(trim(level_code)), upper(trim(section)), upper(trim(subject_code))) AS copies, min(rowid) OVER (PARTITION BY teacher_id, school_year, cycle_code, upper(trim(level_code)), upper(trim(section)), upper(trim(subject_code))) AS group_id FROM "teacher_teaching_assignments" WHERE 1)
SELECT group_id, audit_row FROM candidates WHERE copies > 1 ORDER BY group_id,audit_row;

-- check: dup_assignment_across_teachers
WITH candidates AS (
  SELECT rowid AS audit_row, count(*) OVER (PARTITION BY school_year, cycle_code, upper(trim(section)), upper(trim(subject_code))) AS copies, min(rowid) OVER (PARTITION BY school_year, cycle_code, upper(trim(section)), upper(trim(subject_code))) AS group_id FROM "teacher_teaching_assignments" WHERE is_active=1 AND section IS NOT NULL AND subject_code IS NOT NULL)
SELECT group_id, audit_row FROM candidates WHERE copies > 1 ORDER BY group_id,audit_row;

-- check: dup_assessment
WITH candidates AS (
  SELECT rowid AS audit_row, count(*) OVER (PARTITION BY school_year, upper(trim(student_code)), upper(trim(subject_code)), upper(trim(assessment)), semester) AS copies, min(rowid) OVER (PARTITION BY school_year, upper(trim(student_code)), upper(trim(subject_code)), upper(trim(assessment)), semester) AS group_id FROM "grades" WHERE deleted_at IS NULL AND subject_code IS NOT NULL AND assessment IS NOT NULL)
SELECT group_id, audit_row FROM candidates WHERE copies > 1 ORDER BY group_id,audit_row;

-- check: dup_legacy_grade
WITH candidates AS (
  SELECT rowid AS audit_row, count(*) OVER (PARTITION BY school_year, upper(trim(student_code)), upper(trim(subject)), semester) AS copies, min(rowid) OVER (PARTITION BY school_year, upper(trim(student_code)), upper(trim(subject)), semester) AS group_id FROM "grades" WHERE deleted_at IS NULL AND subject_code IS NULL)
SELECT group_id, audit_row FROM candidates WHERE copies > 1 ORDER BY group_id,audit_row;

-- check: dup_certificate
WITH candidates AS (
  SELECT rowid AS audit_row, count(*) OVER (PARTITION BY school_year, number, language) AS copies, min(rowid) OVER (PARTITION BY school_year, number, language) AS group_id FROM "work_certificates" WHERE 1)
SELECT group_id, audit_row FROM candidates WHERE copies > 1 ORDER BY group_id,audit_row;

-- check: login_overlap
SELECT u.id AS username_row, e.id AS email_row FROM users u JOIN users e ON trim(u.name)=trim(e.email) COLLATE NOCASE AND u.id<>e.id;

-- check: letter_restore
SELECT count(*) AS n FROM school_file_letters h JOIN school_file_letters a ON a.BatchId=h.BatchId AND a.TransferId=h.TransferId WHERE h.DeletedAt IS NOT NULL AND a.DeletedAt IS NULL;

-- check: audit_bytes
SELECT sum(length(cast(before_json as blob))) AS before_bytes,sum(length(cast(after_json as blob))) AS after_bytes FROM audit_log;

-- check: timetable_bytes
SELECT sum(length(cast(data_json as blob))) AS data_bytes,sum(length(cast(policy_json as blob))) AS policy_bytes FROM timetable_data;

-- check: audit_privacy
SELECT entity_type, count(*) AS entries, sum(cycle_code IS NULL) AS missing_cycle,sum(CASE WHEN EXISTS (SELECT 1 FROM json_each(CASE WHEN json_valid(a.before_json) THEN a.before_json ELSE '{}' END) WHERE lower(key) IN ('studentname','studentcode') AND type='text' AND length(value)>0 AND lower(value) NOT IN ('[redacted]','***')) OR EXISTS (SELECT 1 FROM json_each(CASE WHEN json_valid(a.after_json) THEN a.after_json ELSE '{}' END) WHERE lower(key) IN ('studentname','studentcode') AND type='text' AND length(value)>0 AND lower(value) NOT IN ('[redacted]','***')) THEN 1 ELSE 0 END) AS identifiable_field_entries FROM audit_log a WHERE lower(replace(entity_type,'_','')) IN ('schoolfileletter','schoolfileletters','studenttransfer','studentmassartransfers') GROUP BY entity_type;

-- check: soft
SELECT 'absence_days → cycles (cycle_code)' AS relation, count(*) AS n FROM "absence_days" c JOIN "cycles" p ON c."cycle_code"=p."code" WHERE p."deleted_at" IS NOT NULL AND c."deleted_at" IS NULL
UNION ALL
SELECT 'absences → cycles (cycle_code)' AS relation, count(*) AS n FROM "absences" c JOIN "cycles" p ON c."cycle_code"=p."code" WHERE p."deleted_at" IS NOT NULL AND c."deleted_at" IS NULL
UNION ALL
SELECT 'class_council_decisions → students (student_id,school_year)' AS relation, count(*) AS n FROM "class_council_decisions" c JOIN "students" p ON c."student_id"=p."id" AND c."school_year"=p."school_year" WHERE p."deleted_at" IS NOT NULL AND c."deleted_at" IS NULL
UNION ALL
SELECT 'class_council_decisions → cycles (cycle_code)' AS relation, count(*) AS n FROM "class_council_decisions" c JOIN "cycles" p ON c."cycle_code"=p."code" WHERE p."deleted_at" IS NOT NULL AND c."deleted_at" IS NULL
UNION ALL
SELECT 'class_council_decisions → class_council_decisions (supersedes_decision_id)' AS relation, count(*) AS n FROM "class_council_decisions" c JOIN "class_council_decisions" p ON c."supersedes_decision_id"=p."id" WHERE p."deleted_at" IS NOT NULL AND c."deleted_at" IS NULL
UNION ALL
SELECT 'class_session_status → cycles (cycle_code)' AS relation, count(*) AS n FROM "class_session_status" c JOIN "cycles" p ON c."cycle_code"=p."code" WHERE p."deleted_at" IS NOT NULL AND c."deleted_at" IS NULL
UNION ALL
SELECT 'compensation_tracking → teachers (teacher_id,school_year)' AS relation, count(*) AS n FROM "compensation_tracking" c JOIN "teachers" p ON c."teacher_id"=p."id" AND c."school_year"=p."school_year" WHERE p."deleted_at" IS NOT NULL AND c."deleted_at" IS NULL
UNION ALL
SELECT 'compensation_tracking → cycles (cycle_code)' AS relation, count(*) AS n FROM "compensation_tracking" c JOIN "cycles" p ON c."cycle_code"=p."code" WHERE p."deleted_at" IS NOT NULL AND c."deleted_at" IS NULL
UNION ALL
SELECT 'correspondence → cycles (cycle_code)' AS relation, count(*) AS n FROM "correspondence" c JOIN "cycles" p ON c."cycle_code"=p."code" WHERE p."deleted_at" IS NOT NULL AND c."deleted_at" IS NULL
UNION ALL
SELECT 'cycle_profile_assignments → stage_rule_sets (rule_set_id)' AS relation, count(*) AS n FROM "cycle_profile_assignments" c JOIN "stage_rule_sets" p ON c."rule_set_id"=p."id" WHERE p."deleted_at" IS NOT NULL AND c."deleted_at" IS NULL
UNION ALL
SELECT 'cycle_profile_assignments → cycle_profiles (cycle_code,profile_version)' AS relation, count(*) AS n FROM "cycle_profile_assignments" c JOIN "cycle_profiles" p ON c."cycle_code"=p."cycle_code" AND c."profile_version"=p."profile_version" WHERE p."deleted_at" IS NOT NULL AND c."deleted_at" IS NULL
UNION ALL
SELECT 'exam_count_rules → stage_rule_sets (rule_set_id)' AS relation, count(*) AS n FROM "exam_count_rules" c JOIN "stage_rule_sets" p ON c."rule_set_id"=p."id" WHERE p."deleted_at" IS NOT NULL AND c."deleted_at" IS NULL
UNION ALL
SELECT 'exam_count_rules → education_subjects (subject_code)' AS relation, count(*) AS n FROM "exam_count_rules" c JOIN "education_subjects" p ON c."subject_code"=p."subject_code" WHERE p."deleted_at" IS NOT NULL AND c."deleted_at" IS NULL
UNION ALL
SELECT 'exam_count_rules → education_levels (level_code,cycle_code)' AS relation, count(*) AS n FROM "exam_count_rules" c JOIN "education_levels" p ON c."level_code"=p."level_code" AND c."cycle_code"=p."cycle_code" WHERE p."deleted_at" IS NOT NULL AND c."deleted_at" IS NULL
UNION ALL
SELECT 'exam_count_rules → cycles (cycle_code)' AS relation, count(*) AS n FROM "exam_count_rules" c JOIN "cycles" p ON c."cycle_code"=p."code" WHERE p."deleted_at" IS NOT NULL AND c."deleted_at" IS NULL
UNION ALL
SELECT 'exam_paper_receipt_events → exam_paper_receipts (receipt_id)' AS relation, count(*) AS n FROM "exam_paper_receipt_events" c JOIN "exam_paper_receipts" p ON c."receipt_id"=p."id" WHERE p."deleted_at" IS NOT NULL
UNION ALL
SELECT 'exam_paper_receipts → teachers (teacher_id,school_year)' AS relation, count(*) AS n FROM "exam_paper_receipts" c JOIN "teachers" p ON c."teacher_id"=p."id" AND c."school_year"=p."school_year" WHERE p."deleted_at" IS NOT NULL AND c."deleted_at" IS NULL
UNION ALL
SELECT 'exam_paper_receipts → sections (section,cycle_code,school_year)' AS relation, count(*) AS n FROM "exam_paper_receipts" c JOIN "sections" p ON c."section"=p."section_code" AND c."cycle_code"=p."cycle_code" AND c."school_year"=p."school_year" WHERE p."deleted_at" IS NOT NULL AND c."deleted_at" IS NULL
UNION ALL
SELECT 'exam_paper_receipts → education_subjects (subject_code)' AS relation, count(*) AS n FROM "exam_paper_receipts" c JOIN "education_subjects" p ON c."subject_code"=p."subject_code" WHERE p."deleted_at" IS NOT NULL AND c."deleted_at" IS NULL
UNION ALL
SELECT 'exam_paper_receipts → cycles (cycle_code)' AS relation, count(*) AS n FROM "exam_paper_receipts" c JOIN "cycles" p ON c."cycle_code"=p."code" WHERE p."deleted_at" IS NOT NULL AND c."deleted_at" IS NULL
UNION ALL
SELECT 'fet_section_mappings → sections (section_code,cycle_code,school_year)' AS relation, count(*) AS n FROM "fet_section_mappings" c JOIN "sections" p ON c."section_code"=p."section_code" AND c."cycle_code"=p."cycle_code" AND c."school_year"=p."school_year" WHERE p."deleted_at" IS NOT NULL AND c."deleted_at" IS NULL
UNION ALL
SELECT 'grade_import_batches → education_subjects (subject_code)' AS relation, count(*) AS n FROM "grade_import_batches" c JOIN "education_subjects" p ON c."subject_code"=p."subject_code" WHERE p."deleted_at" IS NOT NULL
UNION ALL
SELECT 'grade_import_batches → cycles (cycle_code)' AS relation, count(*) AS n FROM "grade_import_batches" c JOIN "cycles" p ON c."cycle_code"=p."code" WHERE p."deleted_at" IS NOT NULL
UNION ALL
SELECT 'grade_import_changes → grades (grade_id)' AS relation, count(*) AS n FROM "grade_import_changes" c JOIN "grades" p ON c."grade_id"=p."id" WHERE p."deleted_at" IS NOT NULL
UNION ALL
SELECT 'grades → teachers (teacher_id,school_year)' AS relation, count(*) AS n FROM "grades" c JOIN "teachers" p ON c."teacher_id"=p."id" AND c."school_year"=p."school_year" WHERE p."deleted_at" IS NOT NULL AND c."deleted_at" IS NULL
UNION ALL
SELECT 'grades → students (student_id,school_year)' AS relation, count(*) AS n FROM "grades" c JOIN "students" p ON c."student_id"=p."id" AND c."school_year"=p."school_year" WHERE p."deleted_at" IS NOT NULL AND c."deleted_at" IS NULL
UNION ALL
SELECT 'grades → education_subjects (subject_code)' AS relation, count(*) AS n FROM "grades" c JOIN "education_subjects" p ON c."subject_code"=p."subject_code" WHERE p."deleted_at" IS NOT NULL AND c."deleted_at" IS NULL
UNION ALL
SELECT 'grades → education_subjects (subject)' AS relation, count(*) AS n FROM "grades" c JOIN "education_subjects" p ON c."subject"=p."subject_code" WHERE p."deleted_at" IS NOT NULL AND c."deleted_at" IS NULL
UNION ALL
SELECT 'grades → cycles (cycle_code)' AS relation, count(*) AS n FROM "grades" c JOIN "cycles" p ON c."cycle_code"=p."code" WHERE p."deleted_at" IS NOT NULL AND c."deleted_at" IS NULL
UNION ALL
SELECT 'import_batches → cycles (cycle_code)' AS relation, count(*) AS n FROM "import_batches" c JOIN "cycles" p ON c."cycle_code"=p."code" WHERE p."deleted_at" IS NOT NULL
UNION ALL
SELECT 'level_aliases → education_levels (level_code,cycle_code)' AS relation, count(*) AS n FROM "level_aliases" c JOIN "education_levels" p ON c."level_code"=p."level_code" AND c."cycle_code"=p."cycle_code" WHERE p."deleted_at" IS NOT NULL AND c."deleted_at" IS NULL
UNION ALL
SELECT 'rule_cycle_policies → stage_rule_sets (rule_set_id)' AS relation, count(*) AS n FROM "rule_cycle_policies" c JOIN "stage_rule_sets" p ON c."rule_set_id"=p."id" WHERE p."deleted_at" IS NOT NULL AND c."deleted_at" IS NULL
UNION ALL
SELECT 'rule_cycle_policies → cycles (cycle_code)' AS relation, count(*) AS n FROM "rule_cycle_policies" c JOIN "cycles" p ON c."cycle_code"=p."code" WHERE p."deleted_at" IS NOT NULL AND c."deleted_at" IS NULL
UNION ALL
SELECT 'school_file_letters → student_massar_transfers (TransferId)' AS relation, count(*) AS n FROM "school_file_letters" c JOIN "student_massar_transfers" p ON c."TransferId"=p."Id" WHERE p."DeletedAt" IS NOT NULL AND c."DeletedAt" IS NULL
UNION ALL
SELECT 'sections → stream_master (stream_code,cycle_code)' AS relation, count(*) AS n FROM "sections" c JOIN "stream_master" p ON c."stream_code"=p."stream_code" AND c."cycle_code"=p."cycle_code" WHERE p."deleted_at" IS NOT NULL AND c."deleted_at" IS NULL
UNION ALL
SELECT 'sections → education_levels (level_code,cycle_code)' AS relation, count(*) AS n FROM "sections" c JOIN "education_levels" p ON c."level_code"=p."level_code" AND c."cycle_code"=p."cycle_code" WHERE p."deleted_at" IS NOT NULL AND c."deleted_at" IS NULL
UNION ALL
SELECT 'sections → cycles (cycle_code)' AS relation, count(*) AS n FROM "sections" c JOIN "cycles" p ON c."cycle_code"=p."code" WHERE p."deleted_at" IS NOT NULL AND c."deleted_at" IS NULL
UNION ALL
SELECT 'staff_attendance → teachers (teacher_id,school_year)' AS relation, count(*) AS n FROM "staff_attendance" c JOIN "teachers" p ON c."teacher_id"=p."id" AND c."school_year"=p."school_year" WHERE p."deleted_at" IS NOT NULL AND c."deleted_at" IS NULL
UNION ALL
SELECT 'student_files → students (student_id,school_year)' AS relation, count(*) AS n FROM "student_files" c JOIN "students" p ON c."student_id"=p."id" AND c."school_year"=p."school_year" WHERE p."deleted_at" IS NOT NULL AND c."deleted_at" IS NULL
UNION ALL
SELECT 'student_movements → students (student_id,school_year)' AS relation, count(*) AS n FROM "student_movements" c JOIN "students" p ON c."student_id"=p."id" AND c."school_year"=p."school_year" WHERE p."deleted_at" IS NOT NULL AND c."deleted_at" IS NULL
UNION ALL
SELECT 'student_orientation → students (student_id,school_year)' AS relation, count(*) AS n FROM "student_orientation" c JOIN "students" p ON c."student_id"=p."id" AND c."school_year"=p."school_year" WHERE p."deleted_at" IS NOT NULL AND c."deleted_at" IS NULL
UNION ALL
SELECT 'student_orientation → cycles (cycle_code)' AS relation, count(*) AS n FROM "student_orientation" c JOIN "cycles" p ON c."cycle_code"=p."code" WHERE p."deleted_at" IS NOT NULL AND c."deleted_at" IS NULL
UNION ALL
SELECT 'student_profile_data → students (student_id,school_year)' AS relation, count(*) AS n FROM "student_profile_data" c JOIN "students" p ON c."student_id"=p."id" AND c."school_year"=p."school_year" WHERE p."deleted_at" IS NOT NULL AND c."deleted_at" IS NULL
UNION ALL
SELECT 'student_risk_snapshot → students (student_id,school_year)' AS relation, count(*) AS n FROM "student_risk_snapshot" c JOIN "students" p ON c."student_id"=p."id" AND c."school_year"=p."school_year" WHERE p."deleted_at" IS NOT NULL AND c."deleted_at" IS NULL
UNION ALL
SELECT 'students → sections (section,cycle_code,school_year)' AS relation, count(*) AS n FROM "students" c JOIN "sections" p ON c."section"=p."section_code" AND c."cycle_code"=p."cycle_code" AND c."school_year"=p."school_year" WHERE p."deleted_at" IS NOT NULL AND c."deleted_at" IS NULL
UNION ALL
SELECT 'students → cycles (cycle_code)' AS relation, count(*) AS n FROM "students" c JOIN "cycles" p ON c."cycle_code"=p."code" WHERE p."deleted_at" IS NOT NULL AND c."deleted_at" IS NULL
UNION ALL
SELECT 'subject_aliases → education_subjects (subject_code)' AS relation, count(*) AS n FROM "subject_aliases" c JOIN "education_subjects" p ON c."subject_code"=p."subject_code" WHERE p."deleted_at" IS NOT NULL AND c."deleted_at" IS NULL
UNION ALL
SELECT 'subject_aliases → cycles (cycle_code)' AS relation, count(*) AS n FROM "subject_aliases" c JOIN "cycles" p ON c."cycle_code"=p."code" WHERE p."deleted_at" IS NOT NULL AND c."deleted_at" IS NULL
UNION ALL
SELECT 'subject_coefficients → stream_master (stream_code,cycle_code)' AS relation, count(*) AS n FROM "subject_coefficients" c JOIN "stream_master" p ON c."stream_code"=p."stream_code" AND c."cycle_code"=p."cycle_code" WHERE p."deleted_at" IS NOT NULL AND c."deleted_at" IS NULL
UNION ALL
SELECT 'subject_coefficients → stage_rule_sets (rule_set_id)' AS relation, count(*) AS n FROM "subject_coefficients" c JOIN "stage_rule_sets" p ON c."rule_set_id"=p."id" WHERE p."deleted_at" IS NOT NULL AND c."deleted_at" IS NULL
UNION ALL
SELECT 'subject_coefficients → education_subjects (subject_code)' AS relation, count(*) AS n FROM "subject_coefficients" c JOIN "education_subjects" p ON c."subject_code"=p."subject_code" WHERE p."deleted_at" IS NOT NULL AND c."deleted_at" IS NULL
UNION ALL
SELECT 'subject_coefficients → education_levels (level_code,cycle_code)' AS relation, count(*) AS n FROM "subject_coefficients" c JOIN "education_levels" p ON c."level_code"=p."level_code" AND c."cycle_code"=p."cycle_code" WHERE p."deleted_at" IS NOT NULL AND c."deleted_at" IS NULL
UNION ALL
SELECT 'subject_coefficients → cycles (cycle_code)' AS relation, count(*) AS n FROM "subject_coefficients" c JOIN "cycles" p ON c."cycle_code"=p."code" WHERE p."deleted_at" IS NOT NULL AND c."deleted_at" IS NULL
UNION ALL
SELECT 'subject_weight_rules → stage_rule_sets (rule_set_id)' AS relation, count(*) AS n FROM "subject_weight_rules" c JOIN "stage_rule_sets" p ON c."rule_set_id"=p."id" WHERE p."deleted_at" IS NOT NULL AND c."deleted_at" IS NULL
UNION ALL
SELECT 'subject_weight_rules → education_subjects (subject_code)' AS relation, count(*) AS n FROM "subject_weight_rules" c JOIN "education_subjects" p ON c."subject_code"=p."subject_code" WHERE p."deleted_at" IS NOT NULL AND c."deleted_at" IS NULL
UNION ALL
SELECT 'subject_weight_rules → cycles (cycle_code)' AS relation, count(*) AS n FROM "subject_weight_rules" c JOIN "cycles" p ON c."cycle_code"=p."code" WHERE p."deleted_at" IS NOT NULL AND c."deleted_at" IS NULL
UNION ALL
SELECT 'teacher_aliases → teachers (teacher_id,school_year)' AS relation, count(*) AS n FROM "teacher_aliases" c JOIN "teachers" p ON c."teacher_id"=p."id" AND c."school_year"=p."school_year" WHERE p."deleted_at" IS NOT NULL AND c."deleted_at" IS NULL
UNION ALL
SELECT 'teacher_cycle_affiliations → teachers (teacher_id,school_year)' AS relation, count(*) AS n FROM "teacher_cycle_affiliations" c JOIN "teachers" p ON c."teacher_id"=p."id" AND c."school_year"=p."school_year" WHERE p."deleted_at" IS NOT NULL
UNION ALL
SELECT 'teacher_cycle_affiliations → cycles (cycle_code)' AS relation, count(*) AS n FROM "teacher_cycle_affiliations" c JOIN "cycles" p ON c."cycle_code"=p."code" WHERE p."deleted_at" IS NOT NULL
UNION ALL
SELECT 'teacher_profile_details → teachers (teacher_id,school_year)' AS relation, count(*) AS n FROM "teacher_profile_details" c JOIN "teachers" p ON c."teacher_id"=p."id" AND c."school_year"=p."school_year" WHERE p."deleted_at" IS NOT NULL AND c."deleted_at" IS NULL
UNION ALL
SELECT 'teacher_qualifications → teacher_profile_details (teacher_profile_details_id)' AS relation, count(*) AS n FROM "teacher_qualifications" c JOIN "teacher_profile_details" p ON c."teacher_profile_details_id"=p."id" WHERE p."deleted_at" IS NOT NULL
UNION ALL
SELECT 'teacher_service_history → teacher_profile_details (teacher_profile_details_id)' AS relation, count(*) AS n FROM "teacher_service_history" c JOIN "teacher_profile_details" p ON c."teacher_profile_details_id"=p."id" WHERE p."deleted_at" IS NOT NULL
UNION ALL
SELECT 'teacher_teaching_assignments → teachers (teacher_id,school_year)' AS relation, count(*) AS n FROM "teacher_teaching_assignments" c JOIN "teachers" p ON c."teacher_id"=p."id" AND c."school_year"=p."school_year" WHERE p."deleted_at" IS NOT NULL
UNION ALL
SELECT 'teacher_teaching_assignments → sections (section,cycle_code,school_year)' AS relation, count(*) AS n FROM "teacher_teaching_assignments" c JOIN "sections" p ON c."section"=p."section_code" AND c."cycle_code"=p."cycle_code" AND c."school_year"=p."school_year" WHERE p."deleted_at" IS NOT NULL
UNION ALL
SELECT 'teacher_teaching_assignments → education_subjects (subject_code)' AS relation, count(*) AS n FROM "teacher_teaching_assignments" c JOIN "education_subjects" p ON c."subject_code"=p."subject_code" WHERE p."deleted_at" IS NOT NULL
UNION ALL
SELECT 'teacher_teaching_assignments → education_levels (level_code,cycle_code)' AS relation, count(*) AS n FROM "teacher_teaching_assignments" c JOIN "education_levels" p ON c."level_code"=p."level_code" AND c."cycle_code"=p."cycle_code" WHERE p."deleted_at" IS NOT NULL
UNION ALL
SELECT 'teacher_teaching_assignments → cycles (cycle_code)' AS relation, count(*) AS n FROM "teacher_teaching_assignments" c JOIN "cycles" p ON c."cycle_code"=p."code" WHERE p."deleted_at" IS NOT NULL
UNION ALL
SELECT 'user_cycle_access → cycles (cycle_code)' AS relation, count(*) AS n FROM "user_cycle_access" c JOIN "cycles" p ON c."cycle_code"=p."code" WHERE p."deleted_at" IS NOT NULL
UNION ALL
SELECT 'transfers → movements', count(*) FROM student_massar_transfers t JOIN student_movements m ON m.id=t.MovementId WHERE t.DeletedAt IS NULL AND m.deleted_at IS NOT NULL;

-- check: domains
SELECT 'grade_domain' AS check_name,(SELECT count(*) FROM "grades" WHERE (grade IS NOT NULL AND (typeof(grade) NOT IN ('integer','real') OR grade NOT BETWEEN 0 AND 20)) OR (absence IS NOT NULL AND absence <> 'justified') OR (grade IS NOT NULL AND absence IS NOT NULL)) AS n
UNION ALL
SELECT 'undo_old' AS check_name,(SELECT count(*) FROM "grade_import_changes" WHERE (old_grade IS NOT NULL AND (typeof(old_grade) NOT IN ('integer','real') OR old_grade NOT BETWEEN 0 AND 20)) OR (old_absence IS NOT NULL AND old_absence <> 'justified') OR (old_grade IS NOT NULL AND old_absence IS NOT NULL)) AS n
UNION ALL
SELECT 'undo_new' AS check_name,(SELECT count(*) FROM "grade_import_changes" WHERE (new_grade IS NOT NULL AND (typeof(new_grade) NOT IN ('integer','real') OR new_grade NOT BETWEEN 0 AND 20)) OR (new_absence IS NOT NULL AND new_absence <> 'justified') OR (new_grade IS NOT NULL AND new_absence IS NOT NULL)) AS n
UNION ALL
SELECT 'absences_hours' AS check_name,(SELECT count(*) FROM "absences" WHERE hours IS NOT NULL AND (typeof(hours) NOT IN ('integer','real') OR hours<0)) AS n
UNION ALL
SELECT 'absences_days' AS check_name,(SELECT count(*) FROM "absences" WHERE days IS NOT NULL AND (typeof(days) NOT IN ('integer','real') OR days<0)) AS n
UNION ALL
SELECT 'absence_days_hours' AS check_name,(SELECT count(*) FROM "absence_days" WHERE hours IS NOT NULL AND (typeof(hours) NOT IN ('integer','real') OR hours<0)) AS n
UNION ALL
SELECT 'correspondence_total_hours' AS check_name,(SELECT count(*) FROM "correspondence" WHERE total_hours IS NOT NULL AND (typeof(total_hours) NOT IN ('integer','real') OR total_hours<0)) AS n
UNION ALL
SELECT 'class_council_decisions_term1_average' AS check_name,(SELECT count(*) FROM "class_council_decisions" WHERE term1_average IS NOT NULL AND (typeof(term1_average) NOT IN ('integer','real') OR term1_average<0 OR term1_average>20)) AS n
UNION ALL
SELECT 'class_council_decisions_term2_average' AS check_name,(SELECT count(*) FROM "class_council_decisions" WHERE term2_average IS NOT NULL AND (typeof(term2_average) NOT IN ('integer','real') OR term2_average<0 OR term2_average>20)) AS n
UNION ALL
SELECT 'class_council_decisions_general_average' AS check_name,(SELECT count(*) FROM "class_council_decisions" WHERE general_average IS NOT NULL AND (typeof(general_average) NOT IN ('integer','real') OR general_average<0 OR general_average>20)) AS n
UNION ALL
SELECT 'calculation_issuances_term1_average' AS check_name,(SELECT count(*) FROM "calculation_issuances" WHERE term1_average IS NOT NULL AND (typeof(term1_average) NOT IN ('integer','real') OR term1_average<0 OR term1_average>20)) AS n
UNION ALL
SELECT 'calculation_issuances_term2_average' AS check_name,(SELECT count(*) FROM "calculation_issuances" WHERE term2_average IS NOT NULL AND (typeof(term2_average) NOT IN ('integer','real') OR term2_average<0 OR term2_average>20)) AS n
UNION ALL
SELECT 'calculation_issuances_general_average' AS check_name,(SELECT count(*) FROM "calculation_issuances" WHERE general_average IS NOT NULL AND (typeof(general_average) NOT IN ('integer','real') OR general_average<0 OR general_average>20)) AS n
UNION ALL
SELECT 'student_orientation_average' AS check_name,(SELECT count(*) FROM "student_orientation" WHERE average IS NOT NULL AND (typeof(average) NOT IN ('integer','real') OR average<0 OR average>20)) AS n
UNION ALL
SELECT 'grades_owner' AS check_name,(SELECT count(*) FROM "grades" WHERE student_id IS NOT NULL AND NOT EXISTS(SELECT 1 FROM students s WHERE s.id="grades".student_id AND s.code="grades".student_code AND s.school_year="grades".school_year AND s.cycle_code IS "grades".cycle_code)) AS n
UNION ALL
SELECT 'student_orientation_owner' AS check_name,(SELECT count(*) FROM "student_orientation" WHERE student_id IS NOT NULL AND NOT EXISTS(SELECT 1 FROM students s WHERE s.id="student_orientation".student_id AND s.code="student_orientation".student_code AND s.school_year="student_orientation".school_year AND s.cycle_code IS "student_orientation".cycle_code)) AS n
UNION ALL
SELECT 'class_council_decisions_owner' AS check_name,(SELECT count(*) FROM "class_council_decisions" WHERE student_id IS NOT NULL AND NOT EXISTS(SELECT 1 FROM students s WHERE s.id="class_council_decisions".student_id AND s.code="class_council_decisions".student_code AND s.school_year="class_council_decisions".school_year AND s.cycle_code IS "class_council_decisions".cycle_code)) AS n
UNION ALL
SELECT 'student_profile_data_owner' AS check_name,(SELECT count(*) FROM "student_profile_data" WHERE student_id IS NOT NULL AND NOT EXISTS(SELECT 1 FROM students s WHERE s.id="student_profile_data".student_id AND s.code="student_profile_data".student_code AND s.school_year="student_profile_data".school_year AND s.cycle_code IS "student_profile_data".cycle_code)) AS n
UNION ALL
SELECT 'student_risk_snapshot_owner' AS check_name,(SELECT count(*) FROM "student_risk_snapshot" WHERE student_id IS NOT NULL AND NOT EXISTS(SELECT 1 FROM students s WHERE s.id="student_risk_snapshot".student_id AND s.code="student_risk_snapshot".student_code AND s.school_year="student_risk_snapshot".school_year)) AS n
UNION ALL
SELECT 'absences_owner' AS check_name,(SELECT count(*) FROM "absences" WHERE student_id IS NOT NULL AND NOT EXISTS(SELECT 1 FROM students s WHERE s.id="absences".student_id AND s.code="absences".student_code AND s.school_year="absences".school_year AND s.cycle_code IS "absences".cycle_code)) AS n
UNION ALL
SELECT 'absence_days_owner' AS check_name,(SELECT count(*) FROM "absence_days" WHERE student_id IS NOT NULL AND NOT EXISTS(SELECT 1 FROM students s WHERE s.id="absence_days".student_id AND s.code="absence_days".student_code AND s.school_year="absence_days".school_year AND s.cycle_code IS "absence_days".cycle_code)) AS n
UNION ALL
SELECT 'correspondence_owner' AS check_name,(SELECT count(*) FROM "correspondence" WHERE student_id IS NOT NULL AND NOT EXISTS(SELECT 1 FROM students s WHERE s.id="correspondence".student_id AND s.code="correspondence".student_code AND s.school_year="correspondence".school_year AND s.cycle_code IS "correspondence".cycle_code)) AS n
UNION ALL
SELECT 'invalid_transfer_link' AS check_name,(SELECT count(*) FROM "student_massar_transfers" WHERE MovementId IS NOT NULL AND NOT EXISTS(SELECT 1 FROM student_movements m JOIN students s ON s.id=m.student_id WHERE m.id=MovementId AND m.school_year=SchoolYear AND m.cycle_code=CycleCode AND s.code=StudentCode AND m.movement_date=TransferDate AND m.movement_type=Direction)) AS n
UNION ALL
SELECT 'pending_roster' AS check_name,(SELECT count(*) FROM "student_massar_transfers" WHERE NOT EXISTS(SELECT 1 FROM students s WHERE s.code=StudentCode AND s.school_year=SchoolYear AND s.cycle_code=CycleCode AND s.deleted_at IS NULL)) AS n
UNION ALL
SELECT 'unknown_transfer_cycle' AS check_name,(SELECT count(*) FROM "student_massar_transfers" WHERE NOT EXISTS(SELECT 1 FROM cycles c WHERE c.code=CycleCode)) AS n
UNION ALL
SELECT 'invalid_cert' AS check_name,(SELECT count(*) FROM "work_certificates" WHERE number NOT BETWEEN 1 AND 999999999 OR language NOT IN ('Arabic','French') OR NOT EXISTS (SELECT 1 FROM teachers t WHERE t.id=work_certificates.teacher_id AND t.school_year=work_certificates.school_year)) AS n
UNION ALL
SELECT 'legacy_grades' AS check_name,(SELECT count(*) FROM "grades" WHERE subject_code IS NULL) AS n
UNION ALL
SELECT 'subject_disagrees' AS check_name,(SELECT count(*) FROM "grades" WHERE subject_code IS NOT NULL AND subject<>subject_code) AS n;

-- check: years
SELECT 'absence_days.school_year' AS field,count(*) AS n FROM "absence_days" WHERE "school_year" IS NULL OR "school_year" NOT GLOB '[0-9][0-9][0-9][0-9]/[0-9][0-9][0-9][0-9]' OR cast(substr("school_year",6,4) as int)<>cast(substr("school_year",1,4) as int)+1
UNION ALL
SELECT 'absences.school_year' AS field,count(*) AS n FROM "absences" WHERE "school_year" IS NULL OR "school_year" NOT GLOB '[0-9][0-9][0-9][0-9]/[0-9][0-9][0-9][0-9]' OR cast(substr("school_year",6,4) as int)<>cast(substr("school_year",1,4) as int)+1
UNION ALL
SELECT 'calculation_issuances.document_school_year' AS field,count(*) AS n FROM "calculation_issuances" WHERE "document_school_year" IS NULL OR "document_school_year" NOT GLOB '[0-9][0-9][0-9][0-9]/[0-9][0-9][0-9][0-9]' OR cast(substr("document_school_year",6,4) as int)<>cast(substr("document_school_year",1,4) as int)+1
UNION ALL
SELECT 'calculation_issuances.data_school_year' AS field,count(*) AS n FROM "calculation_issuances" WHERE "data_school_year" IS NULL OR "data_school_year" NOT GLOB '[0-9][0-9][0-9][0-9]/[0-9][0-9][0-9][0-9]' OR cast(substr("data_school_year",6,4) as int)<>cast(substr("data_school_year",1,4) as int)+1
UNION ALL
SELECT 'class_council_decisions.school_year' AS field,count(*) AS n FROM "class_council_decisions" WHERE "school_year" IS NULL OR "school_year" NOT GLOB '[0-9][0-9][0-9][0-9]/[0-9][0-9][0-9][0-9]' OR cast(substr("school_year",6,4) as int)<>cast(substr("school_year",1,4) as int)+1
UNION ALL
SELECT 'class_session_status.school_year' AS field,count(*) AS n FROM "class_session_status" WHERE "school_year" IS NULL OR "school_year" NOT GLOB '[0-9][0-9][0-9][0-9]/[0-9][0-9][0-9][0-9]' OR cast(substr("school_year",6,4) as int)<>cast(substr("school_year",1,4) as int)+1
UNION ALL
SELECT 'compensation_tracking.school_year' AS field,count(*) AS n FROM "compensation_tracking" WHERE "school_year" IS NULL OR "school_year" NOT GLOB '[0-9][0-9][0-9][0-9]/[0-9][0-9][0-9][0-9]' OR cast(substr("school_year",6,4) as int)<>cast(substr("school_year",1,4) as int)+1
UNION ALL
SELECT 'correspondence.school_year' AS field,count(*) AS n FROM "correspondence" WHERE "school_year" IS NULL OR "school_year" NOT GLOB '[0-9][0-9][0-9][0-9]/[0-9][0-9][0-9][0-9]' OR cast(substr("school_year",6,4) as int)<>cast(substr("school_year",1,4) as int)+1
UNION ALL
SELECT 'cycle_profile_assignments.school_year' AS field,count(*) AS n FROM "cycle_profile_assignments" WHERE "school_year" IS NULL OR "school_year" NOT GLOB '[0-9][0-9][0-9][0-9]/[0-9][0-9][0-9][0-9]' OR cast(substr("school_year",6,4) as int)<>cast(substr("school_year",1,4) as int)+1
UNION ALL
SELECT 'exam_paper_receipt_events.school_year' AS field,count(*) AS n FROM "exam_paper_receipt_events" WHERE "school_year" IS NULL OR "school_year" NOT GLOB '[0-9][0-9][0-9][0-9]/[0-9][0-9][0-9][0-9]' OR cast(substr("school_year",6,4) as int)<>cast(substr("school_year",1,4) as int)+1
UNION ALL
SELECT 'exam_paper_receipts.school_year' AS field,count(*) AS n FROM "exam_paper_receipts" WHERE "school_year" IS NULL OR "school_year" NOT GLOB '[0-9][0-9][0-9][0-9]/[0-9][0-9][0-9][0-9]' OR cast(substr("school_year",6,4) as int)<>cast(substr("school_year",1,4) as int)+1
UNION ALL
SELECT 'fet_section_mappings.school_year' AS field,count(*) AS n FROM "fet_section_mappings" WHERE "school_year" IS NULL OR "school_year" NOT GLOB '[0-9][0-9][0-9][0-9]/[0-9][0-9][0-9][0-9]' OR cast(substr("school_year",6,4) as int)<>cast(substr("school_year",1,4) as int)+1
UNION ALL
SELECT 'grade_import_batches.school_year' AS field,count(*) AS n FROM "grade_import_batches" WHERE "school_year" IS NULL OR "school_year" NOT GLOB '[0-9][0-9][0-9][0-9]/[0-9][0-9][0-9][0-9]' OR cast(substr("school_year",6,4) as int)<>cast(substr("school_year",1,4) as int)+1
UNION ALL
SELECT 'grades.school_year' AS field,count(*) AS n FROM "grades" WHERE "school_year" IS NULL OR "school_year" NOT GLOB '[0-9][0-9][0-9][0-9]/[0-9][0-9][0-9][0-9]' OR cast(substr("school_year",6,4) as int)<>cast(substr("school_year",1,4) as int)+1
UNION ALL
SELECT 'import_batches.school_year' AS field,count(*) AS n FROM "import_batches" WHERE "school_year" IS NULL OR "school_year" NOT GLOB '[0-9][0-9][0-9][0-9]/[0-9][0-9][0-9][0-9]' OR cast(substr("school_year",6,4) as int)<>cast(substr("school_year",1,4) as int)+1
UNION ALL
SELECT 'inspectors.school_year' AS field,count(*) AS n FROM "inspectors" WHERE "school_year" IS NULL OR "school_year" NOT GLOB '[0-9][0-9][0-9][0-9]/[0-9][0-9][0-9][0-9]' OR cast(substr("school_year",6,4) as int)<>cast(substr("school_year",1,4) as int)+1
UNION ALL
SELECT 'school_holidays.school_year' AS field,count(*) AS n FROM "school_holidays" WHERE "school_year" IS NULL OR "school_year" NOT GLOB '[0-9][0-9][0-9][0-9]/[0-9][0-9][0-9][0-9]' OR cast(substr("school_year",6,4) as int)<>cast(substr("school_year",1,4) as int)+1
UNION ALL
SELECT 'school_years.school_year' AS field,count(*) AS n FROM "school_years" WHERE "school_year" IS NULL OR "school_year" NOT GLOB '[0-9][0-9][0-9][0-9]/[0-9][0-9][0-9][0-9]' OR cast(substr("school_year",6,4) as int)<>cast(substr("school_year",1,4) as int)+1
UNION ALL
SELECT 'sections.school_year' AS field,count(*) AS n FROM "sections" WHERE "school_year" IS NULL OR "school_year" NOT GLOB '[0-9][0-9][0-9][0-9]/[0-9][0-9][0-9][0-9]' OR cast(substr("school_year",6,4) as int)<>cast(substr("school_year",1,4) as int)+1
UNION ALL
SELECT 'staff_attendance.school_year' AS field,count(*) AS n FROM "staff_attendance" WHERE "school_year" IS NULL OR "school_year" NOT GLOB '[0-9][0-9][0-9][0-9]/[0-9][0-9][0-9][0-9]' OR cast(substr("school_year",6,4) as int)<>cast(substr("school_year",1,4) as int)+1
UNION ALL
SELECT 'stage_rule_sets.school_year' AS field,count(*) AS n FROM "stage_rule_sets" WHERE "school_year" IS NULL OR "school_year" NOT GLOB '[0-9][0-9][0-9][0-9]/[0-9][0-9][0-9][0-9]' OR cast(substr("school_year",6,4) as int)<>cast(substr("school_year",1,4) as int)+1
UNION ALL
SELECT 'student_files.school_year' AS field,count(*) AS n FROM "student_files" WHERE "school_year" IS NULL OR "school_year" NOT GLOB '[0-9][0-9][0-9][0-9]/[0-9][0-9][0-9][0-9]' OR cast(substr("school_year",6,4) as int)<>cast(substr("school_year",1,4) as int)+1
UNION ALL
SELECT 'student_massar_transfers.SchoolYear' AS field,count(*) AS n FROM "student_massar_transfers" WHERE "SchoolYear" IS NULL OR "SchoolYear" NOT GLOB '[0-9][0-9][0-9][0-9]/[0-9][0-9][0-9][0-9]' OR cast(substr("SchoolYear",6,4) as int)<>cast(substr("SchoolYear",1,4) as int)+1
UNION ALL
SELECT 'student_movements.school_year' AS field,count(*) AS n FROM "student_movements" WHERE "school_year" IS NULL OR "school_year" NOT GLOB '[0-9][0-9][0-9][0-9]/[0-9][0-9][0-9][0-9]' OR cast(substr("school_year",6,4) as int)<>cast(substr("school_year",1,4) as int)+1
UNION ALL
SELECT 'student_orientation.school_year' AS field,count(*) AS n FROM "student_orientation" WHERE "school_year" IS NULL OR "school_year" NOT GLOB '[0-9][0-9][0-9][0-9]/[0-9][0-9][0-9][0-9]' OR cast(substr("school_year",6,4) as int)<>cast(substr("school_year",1,4) as int)+1
UNION ALL
SELECT 'student_profile_data.school_year' AS field,count(*) AS n FROM "student_profile_data" WHERE "school_year" IS NULL OR "school_year" NOT GLOB '[0-9][0-9][0-9][0-9]/[0-9][0-9][0-9][0-9]' OR cast(substr("school_year",6,4) as int)<>cast(substr("school_year",1,4) as int)+1
UNION ALL
SELECT 'student_risk_snapshot.school_year' AS field,count(*) AS n FROM "student_risk_snapshot" WHERE "school_year" IS NULL OR "school_year" NOT GLOB '[0-9][0-9][0-9][0-9]/[0-9][0-9][0-9][0-9]' OR cast(substr("school_year",6,4) as int)<>cast(substr("school_year",1,4) as int)+1
UNION ALL
SELECT 'students.school_year' AS field,count(*) AS n FROM "students" WHERE "school_year" IS NULL OR "school_year" NOT GLOB '[0-9][0-9][0-9][0-9]/[0-9][0-9][0-9][0-9]' OR cast(substr("school_year",6,4) as int)<>cast(substr("school_year",1,4) as int)+1
UNION ALL
SELECT 'support_sessions.school_year' AS field,count(*) AS n FROM "support_sessions" WHERE "school_year" IS NULL OR "school_year" NOT GLOB '[0-9][0-9][0-9][0-9]/[0-9][0-9][0-9][0-9]' OR cast(substr("school_year",6,4) as int)<>cast(substr("school_year",1,4) as int)+1
UNION ALL
SELECT 'system_tags.school_year' AS field,count(*) AS n FROM "system_tags" WHERE "school_year" IS NULL OR "school_year" NOT GLOB '[0-9][0-9][0-9][0-9]/[0-9][0-9][0-9][0-9]' OR cast(substr("school_year",6,4) as int)<>cast(substr("school_year",1,4) as int)+1
UNION ALL
SELECT 'teacher_aliases.school_year' AS field,count(*) AS n FROM "teacher_aliases" WHERE "school_year" IS NULL OR "school_year" NOT GLOB '[0-9][0-9][0-9][0-9]/[0-9][0-9][0-9][0-9]' OR cast(substr("school_year",6,4) as int)<>cast(substr("school_year",1,4) as int)+1
UNION ALL
SELECT 'teacher_cycle_affiliations.school_year' AS field,count(*) AS n FROM "teacher_cycle_affiliations" WHERE "school_year" IS NULL OR "school_year" NOT GLOB '[0-9][0-9][0-9][0-9]/[0-9][0-9][0-9][0-9]' OR cast(substr("school_year",6,4) as int)<>cast(substr("school_year",1,4) as int)+1
UNION ALL
SELECT 'teacher_profile_details.school_year' AS field,count(*) AS n FROM "teacher_profile_details" WHERE "school_year" IS NULL OR "school_year" NOT GLOB '[0-9][0-9][0-9][0-9]/[0-9][0-9][0-9][0-9]' OR cast(substr("school_year",6,4) as int)<>cast(substr("school_year",1,4) as int)+1
UNION ALL
SELECT 'teacher_teaching_assignments.school_year' AS field,count(*) AS n FROM "teacher_teaching_assignments" WHERE "school_year" IS NULL OR "school_year" NOT GLOB '[0-9][0-9][0-9][0-9]/[0-9][0-9][0-9][0-9]' OR cast(substr("school_year",6,4) as int)<>cast(substr("school_year",1,4) as int)+1
UNION ALL
SELECT 'teachers.school_year' AS field,count(*) AS n FROM "teachers" WHERE "school_year" IS NULL OR "school_year" NOT GLOB '[0-9][0-9][0-9][0-9]/[0-9][0-9][0-9][0-9]' OR cast(substr("school_year",6,4) as int)<>cast(substr("school_year",1,4) as int)+1
UNION ALL
SELECT 'timetable_data.school_year' AS field,count(*) AS n FROM "timetable_data" WHERE "school_year" IS NULL OR "school_year" NOT GLOB '[0-9][0-9][0-9][0-9]/[0-9][0-9][0-9][0-9]' OR cast(substr("school_year",6,4) as int)<>cast(substr("school_year",1,4) as int)+1
UNION ALL
SELECT 'work_certificates.school_year' AS field,count(*) AS n FROM "work_certificates" WHERE "school_year" IS NULL OR "school_year" NOT GLOB '[0-9][0-9][0-9][0-9]/[0-9][0-9][0-9][0-9]' OR cast(substr("school_year",6,4) as int)<>cast(substr("school_year",1,4) as int)+1;

-- check: actors
SELECT 'audit_log.actor_user_id' AS field,typeof("actor_user_id") AS storage,count(*) AS n FROM "audit_log" WHERE "actor_user_id" IS NOT NULL GROUP BY typeof("actor_user_id")
UNION ALL
SELECT 'calculation_issuances.actor_user_id' AS field,typeof("actor_user_id") AS storage,count(*) AS n FROM "calculation_issuances" WHERE "actor_user_id" IS NOT NULL GROUP BY typeof("actor_user_id")
UNION ALL
SELECT 'class_council_decisions.reviewed_by_user_id' AS field,typeof("reviewed_by_user_id") AS storage,count(*) AS n FROM "class_council_decisions" WHERE "reviewed_by_user_id" IS NOT NULL GROUP BY typeof("reviewed_by_user_id")
UNION ALL
SELECT 'class_council_decisions.approved_by_user_id' AS field,typeof("approved_by_user_id") AS storage,count(*) AS n FROM "class_council_decisions" WHERE "approved_by_user_id" IS NOT NULL GROUP BY typeof("approved_by_user_id")
UNION ALL
SELECT 'exam_paper_receipt_events.actor_user_id' AS field,typeof("actor_user_id") AS storage,count(*) AS n FROM "exam_paper_receipt_events" WHERE "actor_user_id" IS NOT NULL GROUP BY typeof("actor_user_id")
UNION ALL
SELECT 'exam_paper_receipts.recorded_by_user_id' AS field,typeof("recorded_by_user_id") AS storage,count(*) AS n FROM "exam_paper_receipts" WHERE "recorded_by_user_id" IS NOT NULL GROUP BY typeof("recorded_by_user_id")
UNION ALL
SELECT 'exam_paper_receipts.corrected_by_user_id' AS field,typeof("corrected_by_user_id") AS storage,count(*) AS n FROM "exam_paper_receipts" WHERE "corrected_by_user_id" IS NOT NULL GROUP BY typeof("corrected_by_user_id")
UNION ALL
SELECT 'grade_import_batches.actor_user_id' AS field,typeof("actor_user_id") AS storage,count(*) AS n FROM "grade_import_batches" WHERE "actor_user_id" IS NOT NULL GROUP BY typeof("actor_user_id")
UNION ALL
SELECT 'import_batches.actor_user_id' AS field,typeof("actor_user_id") AS storage,count(*) AS n FROM "import_batches" WHERE "actor_user_id" IS NOT NULL GROUP BY typeof("actor_user_id")
UNION ALL
SELECT 'school_years.reopened_by_user_id' AS field,typeof("reopened_by_user_id") AS storage,count(*) AS n FROM "school_years" WHERE "reopened_by_user_id" IS NOT NULL GROUP BY typeof("reopened_by_user_id")
UNION ALL
SELECT 'student_orientation.approved_by_user_id' AS field,typeof("approved_by_user_id") AS storage,count(*) AS n FROM "student_orientation" WHERE "approved_by_user_id" IS NOT NULL GROUP BY typeof("approved_by_user_id")
UNION ALL
SELECT 'teacher_teaching_assignments.decided_by_user_id' AS field,typeof("decided_by_user_id") AS storage,count(*) AS n FROM "teacher_teaching_assignments" WHERE "decided_by_user_id" IS NOT NULL GROUP BY typeof("decided_by_user_id");

-- check: plan_roster
EXPLAIN QUERY PLAN SELECT * FROM students WHERE deleted_at IS NULL AND school_year=$y AND cycle_code=$c ORDER BY section,full_name LIMIT $lim;

-- check: plan_attendance
EXPLAIN QUERY PLAN SELECT * FROM absences WHERE deleted_at IS NULL AND school_year=$y AND cycle_code=$c ORDER BY student_code,month;

-- check: plan_grade_page
EXPLAIN QUERY PLAN SELECT * FROM grades WHERE deleted_at IS NULL AND school_year=$y AND cycle_code=$c ORDER BY section,student_code,subject,semester LIMIT $lim;

-- check: plan_grade_report
EXPLAIN QUERY PLAN SELECT * FROM grades WHERE deleted_at IS NULL AND school_year=$y AND cycle_code=$c AND section=$s ORDER BY section,student_code,subject,semester;

-- check: plan_grade_subject
EXPLAIN QUERY PLAN SELECT * FROM grades WHERE deleted_at IS NULL AND school_year=$y AND cycle_code=$c AND subject_code=$sub AND semester=$term;

-- check: plan_assignment
EXPLAIN QUERY PLAN SELECT * FROM teacher_teaching_assignments WHERE cycle_code=$c AND school_year=$y AND confidence=$conf AND is_active=1;

-- check: plan_compensation
EXPLAIN QUERY PLAN SELECT * FROM compensation_tracking WHERE deleted_at IS NULL AND school_year=$y AND teacher_id=$tid;

-- check: plan_grade_teacher
EXPLAIN QUERY PLAN SELECT * FROM grades WHERE school_year=$y AND teacher_id=$tid;

-- check: plan_assignment_teacher
EXPLAIN QUERY PLAN SELECT * FROM teacher_teaching_assignments WHERE teacher_id=$tid AND school_year=$y;

-- check: plan_transfers
EXPLAIN QUERY PLAN SELECT * FROM student_massar_transfers WHERE DeletedAt IS NULL AND SchoolYear=$y AND CycleCode=$c AND Direction=$dir ORDER BY TransferDate DESC,StudentCode;

-- check: plan_file_letters
EXPLAIN QUERY PLAN SELECT * FROM school_file_letters l WHERE l.DeletedAt IS NULL AND EXISTS(SELECT 1 FROM student_massar_transfers t WHERE t.Id=l.TransferId AND t.DeletedAt IS NULL AND t.SchoolYear=$y AND t.CycleCode=$c AND t.Direction=$dir) ORDER BY l.LetterDate DESC,l.Id DESC;

-- check: dates
SELECT 'absence_days.absence_date' AS field,count(*) AS n FROM "absence_days" WHERE "absence_date" IS NOT NULL AND (strftime('%Y-%m-%d',"absence_date",'+0 days') IS NULL OR substr("absence_date",1,10) IS NOT strftime('%Y-%m-%d',"absence_date",'+0 days'))
UNION ALL
SELECT 'absences.absence_date' AS field,count(*) AS n FROM "absences" WHERE "absence_date" IS NOT NULL AND (strftime('%Y-%m-%d',"absence_date",'+0 days') IS NULL OR substr("absence_date",1,10) IS NOT strftime('%Y-%m-%d',"absence_date",'+0 days'))
UNION ALL
SELECT 'calculation_issuances.reference_date' AS field,count(*) AS n FROM "calculation_issuances" WHERE "reference_date" IS NOT NULL AND (strftime('%Y-%m-%d',"reference_date",'+0 days') IS NULL OR substr("reference_date",1,10) IS NOT strftime('%Y-%m-%d',"reference_date",'+0 days'))
UNION ALL
SELECT 'class_council_decisions.reference_date' AS field,count(*) AS n FROM "class_council_decisions" WHERE "reference_date" IS NOT NULL AND (strftime('%Y-%m-%d',"reference_date",'+0 days') IS NULL OR substr("reference_date",1,10) IS NOT strftime('%Y-%m-%d',"reference_date",'+0 days'))
UNION ALL
SELECT 'class_session_status.session_date' AS field,count(*) AS n FROM "class_session_status" WHERE "session_date" IS NOT NULL AND (strftime('%Y-%m-%d',"session_date",'+0 days') IS NULL OR substr("session_date",1,10) IS NOT strftime('%Y-%m-%d',"session_date",'+0 days'))
UNION ALL
SELECT 'compensation_tracking.absence_date' AS field,count(*) AS n FROM "compensation_tracking" WHERE "absence_date" IS NOT NULL AND (strftime('%Y-%m-%d',"absence_date",'+0 days') IS NULL OR substr("absence_date",1,10) IS NOT strftime('%Y-%m-%d',"absence_date",'+0 days'))
UNION ALL
SELECT 'compensation_tracking.compensated_date' AS field,count(*) AS n FROM "compensation_tracking" WHERE "compensated_date" IS NOT NULL AND (strftime('%Y-%m-%d',"compensated_date",'+0 days') IS NULL OR substr("compensated_date",1,10) IS NOT strftime('%Y-%m-%d',"compensated_date",'+0 days'))
UNION ALL
SELECT 'correspondence.letter_date' AS field,count(*) AS n FROM "correspondence" WHERE "letter_date" IS NOT NULL AND (strftime('%Y-%m-%d',"letter_date",'+0 days') IS NULL OR substr("letter_date",1,10) IS NOT strftime('%Y-%m-%d',"letter_date",'+0 days'))
UNION ALL
SELECT 'inspectors.last_visit_date' AS field,count(*) AS n FROM "inspectors" WHERE "last_visit_date" IS NOT NULL AND (strftime('%Y-%m-%d',"last_visit_date",'+0 days') IS NULL OR substr("last_visit_date",1,10) IS NOT strftime('%Y-%m-%d',"last_visit_date",'+0 days'))
UNION ALL
SELECT 'school_file_letters.LetterDate' AS field,count(*) AS n FROM "school_file_letters" WHERE "LetterDate" IS NOT NULL AND (strftime('%Y-%m-%d',"LetterDate",'+0 days') IS NULL OR substr("LetterDate",1,10) IS NOT strftime('%Y-%m-%d',"LetterDate",'+0 days'))
UNION ALL
SELECT 'school_file_letters.DispatchedOn' AS field,count(*) AS n FROM "school_file_letters" WHERE "DispatchedOn" IS NOT NULL AND (strftime('%Y-%m-%d',"DispatchedOn",'+0 days') IS NULL OR substr("DispatchedOn",1,10) IS NOT strftime('%Y-%m-%d',"DispatchedOn",'+0 days'))
UNION ALL
SELECT 'school_file_letters.ReceivedOn' AS field,count(*) AS n FROM "school_file_letters" WHERE "ReceivedOn" IS NOT NULL AND (strftime('%Y-%m-%d',"ReceivedOn",'+0 days') IS NULL OR substr("ReceivedOn",1,10) IS NOT strftime('%Y-%m-%d',"ReceivedOn",'+0 days'))
UNION ALL
SELECT 'school_holidays.holiday_date' AS field,count(*) AS n FROM "school_holidays" WHERE "holiday_date" IS NOT NULL AND (strftime('%Y-%m-%d',"holiday_date",'+0 days') IS NULL OR substr("holiday_date",1,10) IS NOT strftime('%Y-%m-%d',"holiday_date",'+0 days'))
UNION ALL
SELECT 'school_years.start_date' AS field,count(*) AS n FROM "school_years" WHERE "start_date" IS NOT NULL AND (strftime('%Y-%m-%d',"start_date",'+0 days') IS NULL OR substr("start_date",1,10) IS NOT strftime('%Y-%m-%d',"start_date",'+0 days'))
UNION ALL
SELECT 'school_years.end_date' AS field,count(*) AS n FROM "school_years" WHERE "end_date" IS NOT NULL AND (strftime('%Y-%m-%d',"end_date",'+0 days') IS NULL OR substr("end_date",1,10) IS NOT strftime('%Y-%m-%d',"end_date",'+0 days'))
UNION ALL
SELECT 'staff_attendance.attendance_date' AS field,count(*) AS n FROM "staff_attendance" WHERE "attendance_date" IS NOT NULL AND (strftime('%Y-%m-%d',"attendance_date",'+0 days') IS NULL OR substr("attendance_date",1,10) IS NOT strftime('%Y-%m-%d',"attendance_date",'+0 days'))
UNION ALL
SELECT 'student_massar_transfers.TransferDate' AS field,count(*) AS n FROM "student_massar_transfers" WHERE "TransferDate" IS NOT NULL AND (strftime('%Y-%m-%d',"TransferDate",'+0 days') IS NULL OR substr("TransferDate",1,10) IS NOT strftime('%Y-%m-%d',"TransferDate",'+0 days'))
UNION ALL
SELECT 'student_massar_transfers.CertificateDate' AS field,count(*) AS n FROM "student_massar_transfers" WHERE "CertificateDate" IS NOT NULL AND (strftime('%Y-%m-%d',"CertificateDate",'+0 days') IS NULL OR substr("CertificateDate",1,10) IS NOT strftime('%Y-%m-%d',"CertificateDate",'+0 days'))
UNION ALL
SELECT 'student_massar_transfers.RequestDate' AS field,count(*) AS n FROM "student_massar_transfers" WHERE "RequestDate" IS NOT NULL AND (strftime('%Y-%m-%d',"RequestDate",'+0 days') IS NULL OR substr("RequestDate",1,10) IS NOT strftime('%Y-%m-%d',"RequestDate",'+0 days'))
UNION ALL
SELECT 'student_movements.movement_date' AS field,count(*) AS n FROM "student_movements" WHERE "movement_date" IS NOT NULL AND (strftime('%Y-%m-%d',"movement_date",'+0 days') IS NULL OR substr("movement_date",1,10) IS NOT strftime('%Y-%m-%d',"movement_date",'+0 days'))
UNION ALL
SELECT 'students.birth_date' AS field,count(*) AS n FROM "students" WHERE "birth_date" IS NOT NULL AND (strftime('%Y-%m-%d',"birth_date",'+0 days') IS NULL OR substr("birth_date",1,10) IS NOT strftime('%Y-%m-%d',"birth_date",'+0 days'))
UNION ALL
SELECT 'support_sessions.session_date' AS field,count(*) AS n FROM "support_sessions" WHERE "session_date" IS NOT NULL AND (strftime('%Y-%m-%d',"session_date",'+0 days') IS NULL OR substr("session_date",1,10) IS NOT strftime('%Y-%m-%d',"session_date",'+0 days'))
UNION ALL
SELECT 'system_tags.tag_date' AS field,count(*) AS n FROM "system_tags" WHERE "tag_date" IS NOT NULL AND (strftime('%Y-%m-%d',"tag_date",'+0 days') IS NULL OR substr("tag_date",1,10) IS NOT strftime('%Y-%m-%d',"tag_date",'+0 days'))
UNION ALL
SELECT 'teacher_profile_details.institution_appointment_date' AS field,count(*) AS n FROM "teacher_profile_details" WHERE "institution_appointment_date" IS NOT NULL AND (strftime('%Y-%m-%d',"institution_appointment_date",'+0 days') IS NULL OR substr("institution_appointment_date",1,10) IS NOT strftime('%Y-%m-%d',"institution_appointment_date",'+0 days'))
UNION ALL
SELECT 'teacher_service_history.from_date' AS field,count(*) AS n FROM "teacher_service_history" WHERE "from_date" IS NOT NULL AND (strftime('%Y-%m-%d',"from_date",'+0 days') IS NULL OR substr("from_date",1,10) IS NOT strftime('%Y-%m-%d',"from_date",'+0 days'))
UNION ALL
SELECT 'teacher_service_history.to_date' AS field,count(*) AS n FROM "teacher_service_history" WHERE "to_date" IS NOT NULL AND (strftime('%Y-%m-%d',"to_date",'+0 days') IS NULL OR substr("to_date",1,10) IS NOT strftime('%Y-%m-%d',"to_date",'+0 days'))
UNION ALL
SELECT 'teachers.birth_date' AS field,count(*) AS n FROM "teachers" WHERE "birth_date" IS NOT NULL AND (strftime('%Y-%m-%d',"birth_date",'+0 days') IS NULL OR substr("birth_date",1,10) IS NOT strftime('%Y-%m-%d',"birth_date",'+0 days'))
UNION ALL
SELECT 'teachers.hire_date' AS field,count(*) AS n FROM "teachers" WHERE "hire_date" IS NOT NULL AND (strftime('%Y-%m-%d',"hire_date",'+0 days') IS NULL OR substr("hire_date",1,10) IS NOT strftime('%Y-%m-%d',"hire_date",'+0 days'))
UNION ALL
SELECT 'work_certificates.issue_date' AS field,count(*) AS n FROM "work_certificates" WHERE "issue_date" IS NOT NULL AND (strftime('%Y-%m-%d',"issue_date",'+0 days') IS NULL OR substr("issue_date",1,10) IS NOT strftime('%Y-%m-%d',"issue_date",'+0 days'))
UNION ALL
SELECT 'work_certificates.hire_date' AS field,count(*) AS n FROM "work_certificates" WHERE "hire_date" IS NOT NULL AND (strftime('%Y-%m-%d',"hire_date",'+0 days') IS NULL OR substr("hire_date",1,10) IS NOT strftime('%Y-%m-%d',"hire_date",'+0 days'));

-- check: timestamps
SELECT 'absence_days.created_at' AS field,count(*) AS n FROM "absence_days" WHERE "created_at" IS NOT NULL AND (julianday("created_at") IS NULL OR instr("created_at",'T')=0 OR (substr("created_at",-1)<>'Z' AND substr("created_at",-6)<>'+00:00'))
UNION ALL
SELECT 'absences.created_at' AS field,count(*) AS n FROM "absences" WHERE "created_at" IS NOT NULL AND (julianday("created_at") IS NULL OR instr("created_at",'T')=0 OR (substr("created_at",-1)<>'Z' AND substr("created_at",-6)<>'+00:00'))
UNION ALL
SELECT 'calculation_issuances.created_at' AS field,count(*) AS n FROM "calculation_issuances" WHERE "created_at" IS NOT NULL AND (julianday("created_at") IS NULL OR instr("created_at",'T')=0 OR (substr("created_at",-1)<>'Z' AND substr("created_at",-6)<>'+00:00'))
UNION ALL
SELECT 'class_council_decisions.created_at' AS field,count(*) AS n FROM "class_council_decisions" WHERE "created_at" IS NOT NULL AND (julianday("created_at") IS NULL OR instr("created_at",'T')=0 OR (substr("created_at",-1)<>'Z' AND substr("created_at",-6)<>'+00:00'))
UNION ALL
SELECT 'class_session_status.created_at' AS field,count(*) AS n FROM "class_session_status" WHERE "created_at" IS NOT NULL AND (julianday("created_at") IS NULL OR instr("created_at",'T')=0 OR (substr("created_at",-1)<>'Z' AND substr("created_at",-6)<>'+00:00'))
UNION ALL
SELECT 'compensation_tracking.created_at' AS field,count(*) AS n FROM "compensation_tracking" WHERE "created_at" IS NOT NULL AND (julianday("created_at") IS NULL OR instr("created_at",'T')=0 OR (substr("created_at",-1)<>'Z' AND substr("created_at",-6)<>'+00:00'))
UNION ALL
SELECT 'correspondence.created_at' AS field,count(*) AS n FROM "correspondence" WHERE "created_at" IS NOT NULL AND (julianday("created_at") IS NULL OR instr("created_at",'T')=0 OR (substr("created_at",-1)<>'Z' AND substr("created_at",-6)<>'+00:00'))
UNION ALL
SELECT 'cycle_profile_assignments.created_at' AS field,count(*) AS n FROM "cycle_profile_assignments" WHERE "created_at" IS NOT NULL AND (julianday("created_at") IS NULL OR instr("created_at",'T')=0 OR (substr("created_at",-1)<>'Z' AND substr("created_at",-6)<>'+00:00'))
UNION ALL
SELECT 'cycle_profiles.created_at' AS field,count(*) AS n FROM "cycle_profiles" WHERE "created_at" IS NOT NULL AND (julianday("created_at") IS NULL OR instr("created_at",'T')=0 OR (substr("created_at",-1)<>'Z' AND substr("created_at",-6)<>'+00:00'))
UNION ALL
SELECT 'cycles.created_at' AS field,count(*) AS n FROM "cycles" WHERE "created_at" IS NOT NULL AND (julianday("created_at") IS NULL OR instr("created_at",'T')=0 OR (substr("created_at",-1)<>'Z' AND substr("created_at",-6)<>'+00:00'))
UNION ALL
SELECT 'education_levels.created_at' AS field,count(*) AS n FROM "education_levels" WHERE "created_at" IS NOT NULL AND (julianday("created_at") IS NULL OR instr("created_at",'T')=0 OR (substr("created_at",-1)<>'Z' AND substr("created_at",-6)<>'+00:00'))
UNION ALL
SELECT 'education_subjects.created_at' AS field,count(*) AS n FROM "education_subjects" WHERE "created_at" IS NOT NULL AND (julianday("created_at") IS NULL OR instr("created_at",'T')=0 OR (substr("created_at",-1)<>'Z' AND substr("created_at",-6)<>'+00:00'))
UNION ALL
SELECT 'exam_count_rules.created_at' AS field,count(*) AS n FROM "exam_count_rules" WHERE "created_at" IS NOT NULL AND (julianday("created_at") IS NULL OR instr("created_at",'T')=0 OR (substr("created_at",-1)<>'Z' AND substr("created_at",-6)<>'+00:00'))
UNION ALL
SELECT 'exam_paper_receipts.created_at' AS field,count(*) AS n FROM "exam_paper_receipts" WHERE "created_at" IS NOT NULL AND (julianday("created_at") IS NULL OR instr("created_at",'T')=0 OR (substr("created_at",-1)<>'Z' AND substr("created_at",-6)<>'+00:00'))
UNION ALL
SELECT 'fet_section_mappings.created_at' AS field,count(*) AS n FROM "fet_section_mappings" WHERE "created_at" IS NOT NULL AND (julianday("created_at") IS NULL OR instr("created_at",'T')=0 OR (substr("created_at",-1)<>'Z' AND substr("created_at",-6)<>'+00:00'))
UNION ALL
SELECT 'grade_import_batches.created_at' AS field,count(*) AS n FROM "grade_import_batches" WHERE "created_at" IS NOT NULL AND (julianday("created_at") IS NULL OR instr("created_at",'T')=0 OR (substr("created_at",-1)<>'Z' AND substr("created_at",-6)<>'+00:00'))
UNION ALL
SELECT 'grades.created_at' AS field,count(*) AS n FROM "grades" WHERE "created_at" IS NOT NULL AND (julianday("created_at") IS NULL OR instr("created_at",'T')=0 OR (substr("created_at",-1)<>'Z' AND substr("created_at",-6)<>'+00:00'))
UNION ALL
SELECT 'inspectors.created_at' AS field,count(*) AS n FROM "inspectors" WHERE "created_at" IS NOT NULL AND (julianday("created_at") IS NULL OR instr("created_at",'T')=0 OR (substr("created_at",-1)<>'Z' AND substr("created_at",-6)<>'+00:00'))
UNION ALL
SELECT 'level_aliases.created_at' AS field,count(*) AS n FROM "level_aliases" WHERE "created_at" IS NOT NULL AND (julianday("created_at") IS NULL OR instr("created_at",'T')=0 OR (substr("created_at",-1)<>'Z' AND substr("created_at",-6)<>'+00:00'))
UNION ALL
SELECT 'rule_cycle_policies.created_at' AS field,count(*) AS n FROM "rule_cycle_policies" WHERE "created_at" IS NOT NULL AND (julianday("created_at") IS NULL OR instr("created_at",'T')=0 OR (substr("created_at",-1)<>'Z' AND substr("created_at",-6)<>'+00:00'))
UNION ALL
SELECT 'school_holidays.created_at' AS field,count(*) AS n FROM "school_holidays" WHERE "created_at" IS NOT NULL AND (julianday("created_at") IS NULL OR instr("created_at",'T')=0 OR (substr("created_at",-1)<>'Z' AND substr("created_at",-6)<>'+00:00'))
UNION ALL
SELECT 'school_years.created_at' AS field,count(*) AS n FROM "school_years" WHERE "created_at" IS NOT NULL AND (julianday("created_at") IS NULL OR instr("created_at",'T')=0 OR (substr("created_at",-1)<>'Z' AND substr("created_at",-6)<>'+00:00'))
UNION ALL
SELECT 'section_aliases.created_at' AS field,count(*) AS n FROM "section_aliases" WHERE "created_at" IS NOT NULL AND (julianday("created_at") IS NULL OR instr("created_at",'T')=0 OR (substr("created_at",-1)<>'Z' AND substr("created_at",-6)<>'+00:00'))
UNION ALL
SELECT 'sections.created_at' AS field,count(*) AS n FROM "sections" WHERE "created_at" IS NOT NULL AND (julianday("created_at") IS NULL OR instr("created_at",'T')=0 OR (substr("created_at",-1)<>'Z' AND substr("created_at",-6)<>'+00:00'))
UNION ALL
SELECT 'staff_attendance.created_at' AS field,count(*) AS n FROM "staff_attendance" WHERE "created_at" IS NOT NULL AND (julianday("created_at") IS NULL OR instr("created_at",'T')=0 OR (substr("created_at",-1)<>'Z' AND substr("created_at",-6)<>'+00:00'))
UNION ALL
SELECT 'stage_rule_sets.created_at' AS field,count(*) AS n FROM "stage_rule_sets" WHERE "created_at" IS NOT NULL AND (julianday("created_at") IS NULL OR instr("created_at",'T')=0 OR (substr("created_at",-1)<>'Z' AND substr("created_at",-6)<>'+00:00'))
UNION ALL
SELECT 'stream_master.created_at' AS field,count(*) AS n FROM "stream_master" WHERE "created_at" IS NOT NULL AND (julianday("created_at") IS NULL OR instr("created_at",'T')=0 OR (substr("created_at",-1)<>'Z' AND substr("created_at",-6)<>'+00:00'))
UNION ALL
SELECT 'student_files.created_at' AS field,count(*) AS n FROM "student_files" WHERE "created_at" IS NOT NULL AND (julianday("created_at") IS NULL OR instr("created_at",'T')=0 OR (substr("created_at",-1)<>'Z' AND substr("created_at",-6)<>'+00:00'))
UNION ALL
SELECT 'student_movements.created_at' AS field,count(*) AS n FROM "student_movements" WHERE "created_at" IS NOT NULL AND (julianday("created_at") IS NULL OR instr("created_at",'T')=0 OR (substr("created_at",-1)<>'Z' AND substr("created_at",-6)<>'+00:00'))
UNION ALL
SELECT 'student_orientation.created_at' AS field,count(*) AS n FROM "student_orientation" WHERE "created_at" IS NOT NULL AND (julianday("created_at") IS NULL OR instr("created_at",'T')=0 OR (substr("created_at",-1)<>'Z' AND substr("created_at",-6)<>'+00:00'))
UNION ALL
SELECT 'student_profile_data.created_at' AS field,count(*) AS n FROM "student_profile_data" WHERE "created_at" IS NOT NULL AND (julianday("created_at") IS NULL OR instr("created_at",'T')=0 OR (substr("created_at",-1)<>'Z' AND substr("created_at",-6)<>'+00:00'))
UNION ALL
SELECT 'student_risk_snapshot.created_at' AS field,count(*) AS n FROM "student_risk_snapshot" WHERE "created_at" IS NOT NULL AND (julianday("created_at") IS NULL OR instr("created_at",'T')=0 OR (substr("created_at",-1)<>'Z' AND substr("created_at",-6)<>'+00:00'))
UNION ALL
SELECT 'students.created_at' AS field,count(*) AS n FROM "students" WHERE "created_at" IS NOT NULL AND (julianday("created_at") IS NULL OR instr("created_at",'T')=0 OR (substr("created_at",-1)<>'Z' AND substr("created_at",-6)<>'+00:00'))
UNION ALL
SELECT 'subject_aliases.created_at' AS field,count(*) AS n FROM "subject_aliases" WHERE "created_at" IS NOT NULL AND (julianday("created_at") IS NULL OR instr("created_at",'T')=0 OR (substr("created_at",-1)<>'Z' AND substr("created_at",-6)<>'+00:00'))
UNION ALL
SELECT 'subject_coefficients.created_at' AS field,count(*) AS n FROM "subject_coefficients" WHERE "created_at" IS NOT NULL AND (julianday("created_at") IS NULL OR instr("created_at",'T')=0 OR (substr("created_at",-1)<>'Z' AND substr("created_at",-6)<>'+00:00'))
UNION ALL
SELECT 'subject_weight_rules.created_at' AS field,count(*) AS n FROM "subject_weight_rules" WHERE "created_at" IS NOT NULL AND (julianday("created_at") IS NULL OR instr("created_at",'T')=0 OR (substr("created_at",-1)<>'Z' AND substr("created_at",-6)<>'+00:00'))
UNION ALL
SELECT 'system_tags.created_at' AS field,count(*) AS n FROM "system_tags" WHERE "created_at" IS NOT NULL AND (julianday("created_at") IS NULL OR instr("created_at",'T')=0 OR (substr("created_at",-1)<>'Z' AND substr("created_at",-6)<>'+00:00'))
UNION ALL
SELECT 'teacher_aliases.created_at' AS field,count(*) AS n FROM "teacher_aliases" WHERE "created_at" IS NOT NULL AND (julianday("created_at") IS NULL OR instr("created_at",'T')=0 OR (substr("created_at",-1)<>'Z' AND substr("created_at",-6)<>'+00:00'))
UNION ALL
SELECT 'teacher_profile_details.created_at' AS field,count(*) AS n FROM "teacher_profile_details" WHERE "created_at" IS NOT NULL AND (julianday("created_at") IS NULL OR instr("created_at",'T')=0 OR (substr("created_at",-1)<>'Z' AND substr("created_at",-6)<>'+00:00'))
UNION ALL
SELECT 'teachers.created_at' AS field,count(*) AS n FROM "teachers" WHERE "created_at" IS NOT NULL AND (julianday("created_at") IS NULL OR instr("created_at",'T')=0 OR (substr("created_at",-1)<>'Z' AND substr("created_at",-6)<>'+00:00'))
UNION ALL
SELECT 'unresolved_reference.created_at' AS field,count(*) AS n FROM "unresolved_reference" WHERE "created_at" IS NOT NULL AND (julianday("created_at") IS NULL OR instr("created_at",'T')=0 OR (substr("created_at",-1)<>'Z' AND substr("created_at",-6)<>'+00:00'))
UNION ALL
SELECT 'users.created_at' AS field,count(*) AS n FROM "users" WHERE "created_at" IS NOT NULL AND (julianday("created_at") IS NULL OR instr("created_at",'T')=0 OR (substr("created_at",-1)<>'Z' AND substr("created_at",-6)<>'+00:00'))
UNION ALL
SELECT 'work_certificates.created_at' AS field,count(*) AS n FROM "work_certificates" WHERE "created_at" IS NOT NULL AND (julianday("created_at") IS NULL OR instr("created_at",'T')=0 OR (substr("created_at",-1)<>'Z' AND substr("created_at",-6)<>'+00:00'))
UNION ALL
SELECT 'calculation_issuances.updated_at' AS field,count(*) AS n FROM "calculation_issuances" WHERE "updated_at" IS NOT NULL AND (julianday("updated_at") IS NULL OR instr("updated_at",'T')=0 OR (substr("updated_at",-1)<>'Z' AND substr("updated_at",-6)<>'+00:00'))
UNION ALL
SELECT 'class_council_decisions.updated_at' AS field,count(*) AS n FROM "class_council_decisions" WHERE "updated_at" IS NOT NULL AND (julianday("updated_at") IS NULL OR instr("updated_at",'T')=0 OR (substr("updated_at",-1)<>'Z' AND substr("updated_at",-6)<>'+00:00'))
UNION ALL
SELECT 'compensation_tracking.updated_at' AS field,count(*) AS n FROM "compensation_tracking" WHERE "updated_at" IS NOT NULL AND (julianday("updated_at") IS NULL OR instr("updated_at",'T')=0 OR (substr("updated_at",-1)<>'Z' AND substr("updated_at",-6)<>'+00:00'))
UNION ALL
SELECT 'cycle_profile_assignments.updated_at' AS field,count(*) AS n FROM "cycle_profile_assignments" WHERE "updated_at" IS NOT NULL AND (julianday("updated_at") IS NULL OR instr("updated_at",'T')=0 OR (substr("updated_at",-1)<>'Z' AND substr("updated_at",-6)<>'+00:00'))
UNION ALL
SELECT 'cycle_profiles.updated_at' AS field,count(*) AS n FROM "cycle_profiles" WHERE "updated_at" IS NOT NULL AND (julianday("updated_at") IS NULL OR instr("updated_at",'T')=0 OR (substr("updated_at",-1)<>'Z' AND substr("updated_at",-6)<>'+00:00'))
UNION ALL
SELECT 'cycles.updated_at' AS field,count(*) AS n FROM "cycles" WHERE "updated_at" IS NOT NULL AND (julianday("updated_at") IS NULL OR instr("updated_at",'T')=0 OR (substr("updated_at",-1)<>'Z' AND substr("updated_at",-6)<>'+00:00'))
UNION ALL
SELECT 'education_levels.updated_at' AS field,count(*) AS n FROM "education_levels" WHERE "updated_at" IS NOT NULL AND (julianday("updated_at") IS NULL OR instr("updated_at",'T')=0 OR (substr("updated_at",-1)<>'Z' AND substr("updated_at",-6)<>'+00:00'))
UNION ALL
SELECT 'education_subjects.updated_at' AS field,count(*) AS n FROM "education_subjects" WHERE "updated_at" IS NOT NULL AND (julianday("updated_at") IS NULL OR instr("updated_at",'T')=0 OR (substr("updated_at",-1)<>'Z' AND substr("updated_at",-6)<>'+00:00'))
UNION ALL
SELECT 'exam_count_rules.updated_at' AS field,count(*) AS n FROM "exam_count_rules" WHERE "updated_at" IS NOT NULL AND (julianday("updated_at") IS NULL OR instr("updated_at",'T')=0 OR (substr("updated_at",-1)<>'Z' AND substr("updated_at",-6)<>'+00:00'))
UNION ALL
SELECT 'exam_paper_receipts.updated_at' AS field,count(*) AS n FROM "exam_paper_receipts" WHERE "updated_at" IS NOT NULL AND (julianday("updated_at") IS NULL OR instr("updated_at",'T')=0 OR (substr("updated_at",-1)<>'Z' AND substr("updated_at",-6)<>'+00:00'))
UNION ALL
SELECT 'fet_section_mappings.updated_at' AS field,count(*) AS n FROM "fet_section_mappings" WHERE "updated_at" IS NOT NULL AND (julianday("updated_at") IS NULL OR instr("updated_at",'T')=0 OR (substr("updated_at",-1)<>'Z' AND substr("updated_at",-6)<>'+00:00'))
UNION ALL
SELECT 'grades.updated_at' AS field,count(*) AS n FROM "grades" WHERE "updated_at" IS NOT NULL AND (julianday("updated_at") IS NULL OR instr("updated_at",'T')=0 OR (substr("updated_at",-1)<>'Z' AND substr("updated_at",-6)<>'+00:00'))
UNION ALL
SELECT 'inspectors.updated_at' AS field,count(*) AS n FROM "inspectors" WHERE "updated_at" IS NOT NULL AND (julianday("updated_at") IS NULL OR instr("updated_at",'T')=0 OR (substr("updated_at",-1)<>'Z' AND substr("updated_at",-6)<>'+00:00'))
UNION ALL
SELECT 'level_aliases.updated_at' AS field,count(*) AS n FROM "level_aliases" WHERE "updated_at" IS NOT NULL AND (julianday("updated_at") IS NULL OR instr("updated_at",'T')=0 OR (substr("updated_at",-1)<>'Z' AND substr("updated_at",-6)<>'+00:00'))
UNION ALL
SELECT 'rule_cycle_policies.updated_at' AS field,count(*) AS n FROM "rule_cycle_policies" WHERE "updated_at" IS NOT NULL AND (julianday("updated_at") IS NULL OR instr("updated_at",'T')=0 OR (substr("updated_at",-1)<>'Z' AND substr("updated_at",-6)<>'+00:00'))
UNION ALL
SELECT 'school_holidays.updated_at' AS field,count(*) AS n FROM "school_holidays" WHERE "updated_at" IS NOT NULL AND (julianday("updated_at") IS NULL OR instr("updated_at",'T')=0 OR (substr("updated_at",-1)<>'Z' AND substr("updated_at",-6)<>'+00:00'))
UNION ALL
SELECT 'school_years.updated_at' AS field,count(*) AS n FROM "school_years" WHERE "updated_at" IS NOT NULL AND (julianday("updated_at") IS NULL OR instr("updated_at",'T')=0 OR (substr("updated_at",-1)<>'Z' AND substr("updated_at",-6)<>'+00:00'))
UNION ALL
SELECT 'section_aliases.updated_at' AS field,count(*) AS n FROM "section_aliases" WHERE "updated_at" IS NOT NULL AND (julianday("updated_at") IS NULL OR instr("updated_at",'T')=0 OR (substr("updated_at",-1)<>'Z' AND substr("updated_at",-6)<>'+00:00'))
UNION ALL
SELECT 'sections.updated_at' AS field,count(*) AS n FROM "sections" WHERE "updated_at" IS NOT NULL AND (julianday("updated_at") IS NULL OR instr("updated_at",'T')=0 OR (substr("updated_at",-1)<>'Z' AND substr("updated_at",-6)<>'+00:00'))
UNION ALL
SELECT 'staff_attendance.updated_at' AS field,count(*) AS n FROM "staff_attendance" WHERE "updated_at" IS NOT NULL AND (julianday("updated_at") IS NULL OR instr("updated_at",'T')=0 OR (substr("updated_at",-1)<>'Z' AND substr("updated_at",-6)<>'+00:00'))
UNION ALL
SELECT 'stage_rule_sets.updated_at' AS field,count(*) AS n FROM "stage_rule_sets" WHERE "updated_at" IS NOT NULL AND (julianday("updated_at") IS NULL OR instr("updated_at",'T')=0 OR (substr("updated_at",-1)<>'Z' AND substr("updated_at",-6)<>'+00:00'))
UNION ALL
SELECT 'stream_master.updated_at' AS field,count(*) AS n FROM "stream_master" WHERE "updated_at" IS NOT NULL AND (julianday("updated_at") IS NULL OR instr("updated_at",'T')=0 OR (substr("updated_at",-1)<>'Z' AND substr("updated_at",-6)<>'+00:00'))
UNION ALL
SELECT 'student_files.updated_at' AS field,count(*) AS n FROM "student_files" WHERE "updated_at" IS NOT NULL AND (julianday("updated_at") IS NULL OR instr("updated_at",'T')=0 OR (substr("updated_at",-1)<>'Z' AND substr("updated_at",-6)<>'+00:00'))
UNION ALL
SELECT 'student_movements.updated_at' AS field,count(*) AS n FROM "student_movements" WHERE "updated_at" IS NOT NULL AND (julianday("updated_at") IS NULL OR instr("updated_at",'T')=0 OR (substr("updated_at",-1)<>'Z' AND substr("updated_at",-6)<>'+00:00'))
UNION ALL
SELECT 'student_orientation.updated_at' AS field,count(*) AS n FROM "student_orientation" WHERE "updated_at" IS NOT NULL AND (julianday("updated_at") IS NULL OR instr("updated_at",'T')=0 OR (substr("updated_at",-1)<>'Z' AND substr("updated_at",-6)<>'+00:00'))
UNION ALL
SELECT 'student_profile_data.updated_at' AS field,count(*) AS n FROM "student_profile_data" WHERE "updated_at" IS NOT NULL AND (julianday("updated_at") IS NULL OR instr("updated_at",'T')=0 OR (substr("updated_at",-1)<>'Z' AND substr("updated_at",-6)<>'+00:00'))
UNION ALL
SELECT 'student_risk_snapshot.updated_at' AS field,count(*) AS n FROM "student_risk_snapshot" WHERE "updated_at" IS NOT NULL AND (julianday("updated_at") IS NULL OR instr("updated_at",'T')=0 OR (substr("updated_at",-1)<>'Z' AND substr("updated_at",-6)<>'+00:00'))
UNION ALL
SELECT 'students.updated_at' AS field,count(*) AS n FROM "students" WHERE "updated_at" IS NOT NULL AND (julianday("updated_at") IS NULL OR instr("updated_at",'T')=0 OR (substr("updated_at",-1)<>'Z' AND substr("updated_at",-6)<>'+00:00'))
UNION ALL
SELECT 'subject_aliases.updated_at' AS field,count(*) AS n FROM "subject_aliases" WHERE "updated_at" IS NOT NULL AND (julianday("updated_at") IS NULL OR instr("updated_at",'T')=0 OR (substr("updated_at",-1)<>'Z' AND substr("updated_at",-6)<>'+00:00'))
UNION ALL
SELECT 'subject_coefficients.updated_at' AS field,count(*) AS n FROM "subject_coefficients" WHERE "updated_at" IS NOT NULL AND (julianday("updated_at") IS NULL OR instr("updated_at",'T')=0 OR (substr("updated_at",-1)<>'Z' AND substr("updated_at",-6)<>'+00:00'))
UNION ALL
SELECT 'subject_weight_rules.updated_at' AS field,count(*) AS n FROM "subject_weight_rules" WHERE "updated_at" IS NOT NULL AND (julianday("updated_at") IS NULL OR instr("updated_at",'T')=0 OR (substr("updated_at",-1)<>'Z' AND substr("updated_at",-6)<>'+00:00'))
UNION ALL
SELECT 'system_tags.updated_at' AS field,count(*) AS n FROM "system_tags" WHERE "updated_at" IS NOT NULL AND (julianday("updated_at") IS NULL OR instr("updated_at",'T')=0 OR (substr("updated_at",-1)<>'Z' AND substr("updated_at",-6)<>'+00:00'))
UNION ALL
SELECT 'teacher_aliases.updated_at' AS field,count(*) AS n FROM "teacher_aliases" WHERE "updated_at" IS NOT NULL AND (julianday("updated_at") IS NULL OR instr("updated_at",'T')=0 OR (substr("updated_at",-1)<>'Z' AND substr("updated_at",-6)<>'+00:00'))
UNION ALL
SELECT 'teacher_profile_details.updated_at' AS field,count(*) AS n FROM "teacher_profile_details" WHERE "updated_at" IS NOT NULL AND (julianday("updated_at") IS NULL OR instr("updated_at",'T')=0 OR (substr("updated_at",-1)<>'Z' AND substr("updated_at",-6)<>'+00:00'))
UNION ALL
SELECT 'teachers.updated_at' AS field,count(*) AS n FROM "teachers" WHERE "updated_at" IS NOT NULL AND (julianday("updated_at") IS NULL OR instr("updated_at",'T')=0 OR (substr("updated_at",-1)<>'Z' AND substr("updated_at",-6)<>'+00:00'))
UNION ALL
SELECT 'timetable_data.updated_at' AS field,count(*) AS n FROM "timetable_data" WHERE "updated_at" IS NOT NULL AND (julianday("updated_at") IS NULL OR instr("updated_at",'T')=0 OR (substr("updated_at",-1)<>'Z' AND substr("updated_at",-6)<>'+00:00'))
UNION ALL
SELECT 'unresolved_reference.updated_at' AS field,count(*) AS n FROM "unresolved_reference" WHERE "updated_at" IS NOT NULL AND (julianday("updated_at") IS NULL OR instr("updated_at",'T')=0 OR (substr("updated_at",-1)<>'Z' AND substr("updated_at",-6)<>'+00:00'))
UNION ALL
SELECT 'work_certificates.updated_at' AS field,count(*) AS n FROM "work_certificates" WHERE "updated_at" IS NOT NULL AND (julianday("updated_at") IS NULL OR instr("updated_at",'T')=0 OR (substr("updated_at",-1)<>'Z' AND substr("updated_at",-6)<>'+00:00'))
UNION ALL
SELECT 'school_file_letters.CreatedAt' AS field,count(*) AS n FROM "school_file_letters" WHERE "CreatedAt" IS NOT NULL AND (julianday("CreatedAt") IS NULL OR instr("CreatedAt",'T')=0 OR (substr("CreatedAt",-1)<>'Z' AND substr("CreatedAt",-6)<>'+00:00'))
UNION ALL
SELECT 'student_massar_transfers.CreatedAt' AS field,count(*) AS n FROM "student_massar_transfers" WHERE "CreatedAt" IS NOT NULL AND (julianday("CreatedAt") IS NULL OR instr("CreatedAt",'T')=0 OR (substr("CreatedAt",-1)<>'Z' AND substr("CreatedAt",-6)<>'+00:00'))
UNION ALL
SELECT 'school_file_letters.UpdatedAt' AS field,count(*) AS n FROM "school_file_letters" WHERE "UpdatedAt" IS NOT NULL AND (julianday("UpdatedAt") IS NULL OR instr("UpdatedAt",'T')=0 OR (substr("UpdatedAt",-1)<>'Z' AND substr("UpdatedAt",-6)<>'+00:00'))
UNION ALL
SELECT 'student_massar_transfers.UpdatedAt' AS field,count(*) AS n FROM "student_massar_transfers" WHERE "UpdatedAt" IS NOT NULL AND (julianday("UpdatedAt") IS NULL OR instr("UpdatedAt",'T')=0 OR (substr("UpdatedAt",-1)<>'Z' AND substr("UpdatedAt",-6)<>'+00:00'));

-- check: grade_blank
SELECT count(*) AS n FROM grades WHERE grade IS NULL AND absence IS NULL;

-- check: grade_subject_state
SELECT count(*) AS total,coalesce(sum(subject_code IS NULL),0) AS legacy,coalesce(sum(subject_code IS NOT NULL AND subject<>subject_code),0) AS disagree FROM grades;

-- check: month
SELECT count(*) AS n FROM absences WHERE trim(month)='';

-- check: archive_conflict
SELECT h.rowid AS archived_row, a.rowid AS active_row FROM students h JOIN students a ON upper(trim(h.code))=upper(trim(a.code)) AND h.school_year=a.school_year WHERE h.deleted_at IS NOT NULL AND a.deleted_at IS NULL;

-- check: letter_audit_hist
SELECT count(*) AS n FROM audit_log WHERE lower(replace(entity_type,'_','')) LIKE '%schoolfileletter%';

-- check: entities
SELECT name FROM pragma_module_list WHERE name IN ('dbstat','sqlite_dbpage');

-- check: date_detail
SELECT id AS row_id, CASE WHEN institution_appointment_date GLOB '[0-9][0-9]/[0-9][0-9]/[0-9][0-9][0-9][0-9]' AND strftime('%Y-%m-%d',substr(institution_appointment_date,7,4)||'-'||substr(institution_appointment_date,4,2)||'-'||substr(institution_appointment_date,1,2),'+0 days')=substr(institution_appointment_date,7,4)||'-'||substr(institution_appointment_date,4,2)||'-'||substr(institution_appointment_date,1,2) THEN 'valid legacy dd/MM/yyyy' ELSE 'manual format review' END AS category FROM teacher_profile_details WHERE institution_appointment_date IS NOT NULL AND (strftime('%Y-%m-%d',institution_appointment_date,'+0 days') IS NULL OR substr(institution_appointment_date,1,10) IS NOT strftime('%Y-%m-%d',institution_appointment_date,'+0 days'));

-- check: restore_candidates
SELECT 'teacher_ppr' AS rule,h.rowid AS archived_row,a.rowid AS active_row FROM teachers h JOIN teachers a ON upper(trim(h.ppr))=upper(trim(a.ppr)) AND h.school_year=a.school_year AND trim(h.ppr)<>'' WHERE h.deleted_at IS NOT NULL AND a.deleted_at IS NULL
UNION ALL
SELECT 'movement_link' AS rule,h.rowid AS archived_row,a.rowid AS active_row FROM student_massar_transfers h JOIN student_massar_transfers a ON h.MovementId=a.MovementId WHERE h.DeletedAt IS NOT NULL AND a.DeletedAt IS NULL
UNION ALL
SELECT 'transfer_identity' AS rule,h.rowid AS archived_row,a.rowid AS active_row FROM student_massar_transfers h JOIN student_massar_transfers a ON h.SchoolYear=a.SchoolYear AND h.CycleCode=a.CycleCode AND h.Direction=a.Direction AND upper(trim(h.StudentCode))=upper(trim(a.StudentCode)) AND h.TransferDate=a.TransferDate WHERE h.DeletedAt IS NOT NULL AND a.DeletedAt IS NULL
UNION ALL
SELECT 'letter_pair' AS rule,h.rowid AS archived_row,a.rowid AS active_row FROM school_file_letters h JOIN school_file_letters a ON h.BatchId=a.BatchId AND h.TransferId=a.TransferId WHERE h.DeletedAt IS NOT NULL AND a.DeletedAt IS NULL;

-- check: file_letter_year
SELECT count(*) AS n FROM school_file_letters l LEFT JOIN student_massar_transfers t ON t.Id=l.TransferId WHERE l.DeletedAt IS NULL AND (t.Id IS NULL OR t.DeletedAt IS NOT NULL OR nullif(trim(t.SchoolYear),'') IS NULL OR nullif(trim(t.CycleCode),'') IS NULL);

-- check: implicit_archived
SELECT 'absences' AS child,count(*) AS n FROM absences c JOIN students p ON p.id=c.student_id AND p.school_year=c.school_year WHERE p.deleted_at IS NOT NULL AND c.deleted_at IS NULL
UNION ALL
SELECT 'absence_days' AS child,count(*) AS n FROM absence_days c JOIN students p ON p.id=c.student_id AND p.school_year=c.school_year WHERE p.deleted_at IS NOT NULL AND c.deleted_at IS NULL
UNION ALL
SELECT 'correspondence' AS child,count(*) AS n FROM correspondence c JOIN students p ON p.id=c.student_id AND p.school_year=c.school_year WHERE p.deleted_at IS NOT NULL AND c.deleted_at IS NULL
UNION ALL
SELECT 'work_certificates' AS child,count(*) AS n FROM work_certificates c JOIN teachers p ON p.id=c.teacher_id AND p.school_year=c.school_year WHERE p.deleted_at IS NOT NULL AND c.deleted_at IS NULL;

-- check: actor_resolve
SELECT 'audit_log' AS ledger,count(*) AS n FROM audit_log l WHERE l.actor_user_id IS NOT NULL AND NOT EXISTS(SELECT 1 FROM users u WHERE u.id=l.actor_user_id)
UNION ALL
SELECT 'import_batches' AS ledger,count(*) AS n FROM import_batches l WHERE l.actor_user_id IS NOT NULL AND NOT EXISTS(SELECT 1 FROM users u WHERE u.id=l.actor_user_id)
UNION ALL
SELECT 'grade_import_batches' AS ledger,count(*) AS n FROM grade_import_batches l WHERE l.actor_user_id IS NOT NULL AND NOT EXISTS(SELECT 1 FROM users u WHERE u.id=l.actor_user_id);

-- check: closed_cycle
WITH RECURSIVE chain(origin,id,visited,loop) AS (SELECT id,supersedes_decision_id,printf(',%d,',id),0 FROM class_council_decisions UNION ALL SELECT c.origin,d.supersedes_decision_id,c.visited||d.id||',',instr(c.visited,printf(',%d,',d.id))>0 FROM chain c JOIN class_council_decisions d ON d.id=c.id WHERE c.loop=0) SELECT count(DISTINCT origin) AS affected FROM chain WHERE loop=1;
