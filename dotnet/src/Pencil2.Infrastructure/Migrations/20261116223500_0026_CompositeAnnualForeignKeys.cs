using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pencil2.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class _0026_CompositeAnnualForeignKeys : Migration
    {
        private const string CustomSchemaObjectsPreflightSql =
            """
            CREATE TEMP TABLE temp."_mig0026_allowed_indexes" (
                "tbl_name" TEXT NOT NULL,
                "name" TEXT NOT NULL,
                PRIMARY KEY ("tbl_name", "name")
            );

            INSERT INTO temp."_mig0026_allowed_indexes" ("tbl_name", "name") VALUES
                ('teachers', 'IX_teachers_ppr_school_year'),
                ('teachers', 'IX_teachers_school_year'),
                ('students', 'IX_students_code_school_year'),
                ('students', 'IX_students_cycle_code'),
                ('students', 'IX_students_school_year_cycle_code_normalized_full_name'),
                ('students', 'IX_students_school_year_cycle_code_section'),
                ('students', 'IX_students_school_year_cycle_code_status'),
                ('students', 'IX_students_section_cycle_code_school_year'),
                ('users', 'IX_users_email'),
                ('users', 'IX_users_name'),
                ('teacher_profile_details', 'IX_teacher_profile_details_teacher_id_school_year'),
                ('teacher_qualifications', 'IX_teacher_qualifications_teacher_profile_details_id_sort_order'),
                ('teacher_aliases', 'IX_teacher_aliases_school_year_alias_normalized'),
                ('teacher_aliases', 'IX_teacher_aliases_teacher_id_school_year'),
                ('teacher_aliases', 'IX_teacher_aliases_teacher_id_school_year_alias_normalized'),
                ('teacher_cycle_affiliations', 'IX_teacher_cycle_affiliations_cycle_code'),
                ('teacher_cycle_affiliations', 'IX_teacher_cycle_affiliations_teacher_id_school_year_cycle_code'),
                ('teacher_teaching_assignments', 'IX_teacher_teaching_assignments_cycle_code'),
                ('teacher_teaching_assignments', 'IX_teacher_teaching_assignments_cycle_code_school_year'),
                ('teacher_teaching_assignments', 'IX_teacher_teaching_assignments_cycle_code_school_year_confidence_is_active'),
                ('teacher_teaching_assignments', 'IX_teacher_teaching_assignments_level_code_cycle_code'),
                ('teacher_teaching_assignments', 'IX_teacher_teaching_assignments_section_cycle_code_school_year'),
                ('teacher_teaching_assignments', 'IX_teacher_teaching_assignments_subject_code'),
                ('teacher_teaching_assignments', 'IX_teacher_teaching_assignments_teacher_id_school_year'),
                ('teacher_teaching_assignments', 'ix_teacher_teaching_assignments_unique_scope'),
                ('student_files', 'IX_student_files_student_id_doc_key_school_year'),
                ('student_files', 'IX_student_files_student_id_school_year'),
                ('student_movements', 'IX_student_movements_school_year_cycle_code'),
                ('student_movements', 'IX_student_movements_student_id'),
                ('student_movements', 'IX_student_movements_student_id_school_year'),
                ('student_profile_data', 'IX_student_profile_data_student_code_tab_key_school_year'),
                ('student_profile_data', 'IX_student_profile_data_student_id'),
                ('student_profile_data', 'IX_student_profile_data_student_id_school_year'),
                ('student_risk_snapshot', 'IX_student_risk_snapshot_student_code_school_year'),
                ('student_risk_snapshot', 'IX_student_risk_snapshot_student_id'),
                ('student_risk_snapshot', 'IX_student_risk_snapshot_student_id_school_year'),
                ('grade_import_batches', 'IX_grade_import_batches_created_at'),
                ('grade_import_batches', 'IX_grade_import_batches_cycle_code'),
                ('grade_import_batches', 'IX_grade_import_batches_school_year_cycle_code_subject_code_semester'),
                ('grade_import_batches', 'IX_grade_import_batches_subject_code'),
                ('grade_import_changes', 'IX_grade_import_changes_batch_id'),
                ('grade_import_changes', 'IX_grade_import_changes_grade_id'),
                ('grades', 'IX_grades_cycle_code'),
                ('grades', 'ix_grades_identity_active'),
                ('grades', 'ix_grades_identity_null_semester_active'),
                ('grades', 'IX_grades_import_batch_id'),
                ('grades', 'ix_grades_legacy_active'),
                ('grades', 'ix_grades_legacy_null_semester_active'),
                ('grades', 'IX_grades_school_year_cycle_code'),
                ('grades', 'IX_grades_school_year_cycle_code_subject_code_semester'),
                ('grades', 'IX_grades_school_year_teacher_id'),
                ('grades', 'IX_grades_student_id_school_year'),
                ('grades', 'IX_grades_subject'),
                ('grades', 'IX_grades_subject_code'),
                ('grades', 'IX_grades_teacher_id_school_year'),
                ('import_batches', 'IX_import_batches_cycle_code'),
                ('import_batches', 'IX_import_batches_grade_batch_id'),
                ('import_batches', 'ix_import_batches_school_year_cycle_code_started_at_utc'),
                ('absences', 'IX_absences_cycle_code'),
                ('absences', 'IX_absences_school_year_cycle_code'),
                ('absences', 'IX_absences_school_year_student_code'),
                ('absences', 'IX_absences_student_code_month_school_year_absence_type'),
                ('absence_days', 'IX_absence_days_cycle_code'),
                ('absence_days', 'IX_absence_days_school_year_cycle_code_absence_date'),
                ('absence_days', 'IX_absence_days_student_code_absence_date_school_year'),
                ('class_session_status', 'IX_class_session_status_cycle_code'),
                ('class_session_status', 'IX_class_session_status_section_session_date_slot_school_year_cycle_code'),
                ('correspondence', 'IX_correspondence_cycle_code'),
                ('correspondence', 'IX_correspondence_school_year_cycle_code'),
                ('correspondence', 'IX_correspondence_school_year_student_code'),
                ('staff_attendance', 'IX_staff_attendance_school_year_attendance_date'),
                ('staff_attendance', 'IX_staff_attendance_teacher_id_school_year'),
                ('compensation_tracking', 'IX_compensation_tracking_absence_date_teacher_name_section_period_slot_school_year'),
                ('compensation_tracking', 'IX_compensation_tracking_cycle_code'),
                ('compensation_tracking', 'IX_compensation_tracking_school_year_teacher_id'),
                ('compensation_tracking', 'IX_compensation_tracking_teacher_id_school_year'),
                ('rule_cycle_policies', 'IX_rule_cycle_policies_cycle_code'),
                ('rule_cycle_policies', 'IX_rule_cycle_policies_rule_set_id_cycle_code');

            CREATE TEMP TABLE "_mig0026_preflight_violations" (
                "kind" TEXT NOT NULL,
                "tbl_name" TEXT NOT NULL,
                "obj_name" TEXT NOT NULL
            );

            CREATE TEMP TRIGGER "_mig0026_preflight_violations_guard"
            BEFORE INSERT ON "_mig0026_preflight_violations"
            BEGIN
                SELECT CASE
                    WHEN NEW."kind" = 'dropped_index_owner' AND NEW."obj_name" = 'IX_student_profile_data_student_code_tab_key_school_year'
                        THEN RAISE(ABORT, 'migration_0026_preflight: index "IX_student_profile_data_student_code_tab_key_school_year" is owned by an unexpected table (expected "student_profile_data")')
                    WHEN NEW."kind" = 'dropped_index_owner' AND NEW."obj_name" = 'IX_student_risk_snapshot_student_code_school_year'
                        THEN RAISE(ABORT, 'migration_0026_preflight: index "IX_student_risk_snapshot_student_code_school_year" is owned by an unexpected table (expected "student_risk_snapshot")')
                    WHEN NEW."kind" = 'temp_shadow'
                        THEN RAISE(ABORT, 'migration_0026_preflight: temp schema object shadows a rebuilt main table or trigger')
                    WHEN NEW."kind" = 'index' AND NEW."tbl_name" = 'teachers'
                        THEN RAISE(ABORT, 'migration_0026_preflight: unexpected custom index on rebuilt table "teachers"')
                    WHEN NEW."kind" = 'trigger' AND NEW."tbl_name" = 'teachers'
                        THEN RAISE(ABORT, 'migration_0026_preflight: unexpected custom trigger on rebuilt table "teachers"')
                    WHEN NEW."kind" = 'index' AND NEW."tbl_name" = 'students'
                        THEN RAISE(ABORT, 'migration_0026_preflight: unexpected custom index on rebuilt table "students"')
                    WHEN NEW."kind" = 'trigger' AND NEW."tbl_name" = 'students'
                        THEN RAISE(ABORT, 'migration_0026_preflight: unexpected custom trigger on rebuilt table "students"')
                    WHEN NEW."kind" = 'index' AND NEW."tbl_name" = 'users'
                        THEN RAISE(ABORT, 'migration_0026_preflight: unexpected custom index on rebuilt table "users"')
                    WHEN NEW."kind" = 'trigger' AND NEW."tbl_name" = 'users'
                        THEN RAISE(ABORT, 'migration_0026_preflight: unexpected custom trigger on rebuilt table "users"')
                    WHEN NEW."kind" = 'index' AND NEW."tbl_name" = 'teacher_profile_details'
                        THEN RAISE(ABORT, 'migration_0026_preflight: unexpected custom index on rebuilt table "teacher_profile_details"')
                    WHEN NEW."kind" = 'trigger' AND NEW."tbl_name" = 'teacher_profile_details'
                        THEN RAISE(ABORT, 'migration_0026_preflight: unexpected custom trigger on rebuilt table "teacher_profile_details"')
                    WHEN NEW."kind" = 'index' AND NEW."tbl_name" = 'teacher_qualifications'
                        THEN RAISE(ABORT, 'migration_0026_preflight: unexpected custom index on rebuilt table "teacher_qualifications"')
                    WHEN NEW."kind" = 'trigger' AND NEW."tbl_name" = 'teacher_qualifications'
                        THEN RAISE(ABORT, 'migration_0026_preflight: unexpected custom trigger on rebuilt table "teacher_qualifications"')
                    WHEN NEW."kind" = 'index' AND NEW."tbl_name" = 'teacher_aliases'
                        THEN RAISE(ABORT, 'migration_0026_preflight: unexpected custom index on rebuilt table "teacher_aliases"')
                    WHEN NEW."kind" = 'trigger' AND NEW."tbl_name" = 'teacher_aliases'
                        THEN RAISE(ABORT, 'migration_0026_preflight: unexpected custom trigger on rebuilt table "teacher_aliases"')
                    WHEN NEW."kind" = 'index' AND NEW."tbl_name" = 'teacher_cycle_affiliations'
                        THEN RAISE(ABORT, 'migration_0026_preflight: unexpected custom index on rebuilt table "teacher_cycle_affiliations"')
                    WHEN NEW."kind" = 'trigger' AND NEW."tbl_name" = 'teacher_cycle_affiliations'
                        THEN RAISE(ABORT, 'migration_0026_preflight: unexpected custom trigger on rebuilt table "teacher_cycle_affiliations"')
                    WHEN NEW."kind" = 'index' AND NEW."tbl_name" = 'teacher_teaching_assignments'
                        THEN RAISE(ABORT, 'migration_0026_preflight: unexpected custom index on rebuilt table "teacher_teaching_assignments"')
                    WHEN NEW."kind" = 'trigger' AND NEW."tbl_name" = 'teacher_teaching_assignments'
                        THEN RAISE(ABORT, 'migration_0026_preflight: unexpected custom trigger on rebuilt table "teacher_teaching_assignments"')
                    WHEN NEW."kind" = 'index' AND NEW."tbl_name" = 'student_files'
                        THEN RAISE(ABORT, 'migration_0026_preflight: unexpected custom index on rebuilt table "student_files"')
                    WHEN NEW."kind" = 'trigger' AND NEW."tbl_name" = 'student_files'
                        THEN RAISE(ABORT, 'migration_0026_preflight: unexpected custom trigger on rebuilt table "student_files"')
                    WHEN NEW."kind" = 'index' AND NEW."tbl_name" = 'student_movements'
                        THEN RAISE(ABORT, 'migration_0026_preflight: unexpected custom index on rebuilt table "student_movements"')
                    WHEN NEW."kind" = 'trigger' AND NEW."tbl_name" = 'student_movements'
                        THEN RAISE(ABORT, 'migration_0026_preflight: unexpected custom trigger on rebuilt table "student_movements"')
                    WHEN NEW."kind" = 'index' AND NEW."tbl_name" = 'student_profile_data'
                        THEN RAISE(ABORT, 'migration_0026_preflight: unexpected custom index on rebuilt table "student_profile_data"')
                    WHEN NEW."kind" = 'trigger' AND NEW."tbl_name" = 'student_profile_data'
                        THEN RAISE(ABORT, 'migration_0026_preflight: unexpected custom trigger on rebuilt table "student_profile_data"')
                    WHEN NEW."kind" = 'index' AND NEW."tbl_name" = 'student_risk_snapshot'
                        THEN RAISE(ABORT, 'migration_0026_preflight: unexpected custom index on rebuilt table "student_risk_snapshot"')
                    WHEN NEW."kind" = 'trigger' AND NEW."tbl_name" = 'student_risk_snapshot'
                        THEN RAISE(ABORT, 'migration_0026_preflight: unexpected custom trigger on rebuilt table "student_risk_snapshot"')
                    WHEN NEW."kind" = 'index' AND NEW."tbl_name" = 'grade_import_batches'
                        THEN RAISE(ABORT, 'migration_0026_preflight: unexpected custom index on rebuilt table "grade_import_batches"')
                    WHEN NEW."kind" = 'trigger' AND NEW."tbl_name" = 'grade_import_batches'
                        THEN RAISE(ABORT, 'migration_0026_preflight: unexpected custom trigger on rebuilt table "grade_import_batches"')
                    WHEN NEW."kind" = 'index' AND NEW."tbl_name" = 'grades'
                        THEN RAISE(ABORT, 'migration_0026_preflight: unexpected custom index on rebuilt table "grades"')
                    WHEN NEW."kind" = 'trigger' AND NEW."tbl_name" = 'grades'
                        THEN RAISE(ABORT, 'migration_0026_preflight: unexpected custom trigger on rebuilt table "grades"')
                    WHEN NEW."kind" = 'index' AND NEW."tbl_name" = 'grade_import_changes'
                        THEN RAISE(ABORT, 'migration_0026_preflight: unexpected custom index on rebuilt table "grade_import_changes"')
                    WHEN NEW."kind" = 'trigger' AND NEW."tbl_name" = 'grade_import_changes'
                        THEN RAISE(ABORT, 'migration_0026_preflight: unexpected custom trigger on rebuilt table "grade_import_changes"')
                    WHEN NEW."kind" = 'index' AND NEW."tbl_name" = 'import_batches'
                        THEN RAISE(ABORT, 'migration_0026_preflight: unexpected custom index on rebuilt table "import_batches"')
                    WHEN NEW."kind" = 'trigger' AND NEW."tbl_name" = 'import_batches'
                        THEN RAISE(ABORT, 'migration_0026_preflight: unexpected custom trigger on rebuilt table "import_batches"')
                    WHEN NEW."kind" = 'index' AND NEW."tbl_name" = 'absences'
                        THEN RAISE(ABORT, 'migration_0026_preflight: unexpected custom index on rebuilt table "absences"')
                    WHEN NEW."kind" = 'trigger' AND NEW."tbl_name" = 'absences'
                        THEN RAISE(ABORT, 'migration_0026_preflight: unexpected custom trigger on rebuilt table "absences"')
                    WHEN NEW."kind" = 'index' AND NEW."tbl_name" = 'absence_days'
                        THEN RAISE(ABORT, 'migration_0026_preflight: unexpected custom index on rebuilt table "absence_days"')
                    WHEN NEW."kind" = 'trigger' AND NEW."tbl_name" = 'absence_days'
                        THEN RAISE(ABORT, 'migration_0026_preflight: unexpected custom trigger on rebuilt table "absence_days"')
                    WHEN NEW."kind" = 'index' AND NEW."tbl_name" = 'class_session_status'
                        THEN RAISE(ABORT, 'migration_0026_preflight: unexpected custom index on rebuilt table "class_session_status"')
                    WHEN NEW."kind" = 'trigger' AND NEW."tbl_name" = 'class_session_status'
                        THEN RAISE(ABORT, 'migration_0026_preflight: unexpected custom trigger on rebuilt table "class_session_status"')
                    WHEN NEW."kind" = 'index' AND NEW."tbl_name" = 'correspondence'
                        THEN RAISE(ABORT, 'migration_0026_preflight: unexpected custom index on rebuilt table "correspondence"')
                    WHEN NEW."kind" = 'trigger' AND NEW."tbl_name" = 'correspondence'
                        THEN RAISE(ABORT, 'migration_0026_preflight: unexpected custom trigger on rebuilt table "correspondence"')
                    WHEN NEW."kind" = 'index' AND NEW."tbl_name" = 'staff_attendance'
                        THEN RAISE(ABORT, 'migration_0026_preflight: unexpected custom index on rebuilt table "staff_attendance"')
                    WHEN NEW."kind" = 'trigger' AND NEW."tbl_name" = 'staff_attendance'
                        THEN RAISE(ABORT, 'migration_0026_preflight: unexpected custom trigger on rebuilt table "staff_attendance"')
                    WHEN NEW."kind" = 'index' AND NEW."tbl_name" = 'compensation_tracking'
                        THEN RAISE(ABORT, 'migration_0026_preflight: unexpected custom index on rebuilt table "compensation_tracking"')
                    WHEN NEW."kind" = 'trigger' AND NEW."tbl_name" = 'compensation_tracking'
                        THEN RAISE(ABORT, 'migration_0026_preflight: unexpected custom trigger on rebuilt table "compensation_tracking"')
                    WHEN NEW."kind" = 'index' AND NEW."tbl_name" = 'login_attempts'
                        THEN RAISE(ABORT, 'migration_0026_preflight: unexpected custom index on rebuilt table "login_attempts"')
                    WHEN NEW."kind" = 'trigger' AND NEW."tbl_name" = 'login_attempts'
                        THEN RAISE(ABORT, 'migration_0026_preflight: unexpected custom trigger on rebuilt table "login_attempts"')
                    WHEN NEW."kind" = 'index' AND NEW."tbl_name" = 'rule_cycle_policies'
                        THEN RAISE(ABORT, 'migration_0026_preflight: unexpected custom index on rebuilt table "rule_cycle_policies"')
                    WHEN NEW."kind" = 'trigger' AND NEW."tbl_name" = 'rule_cycle_policies'
                        THEN RAISE(ABORT, 'migration_0026_preflight: unexpected custom trigger on rebuilt table "rule_cycle_policies"')
                    ELSE RAISE(ABORT, 'migration_0026_preflight: unexpected custom index or trigger detected on rebuilt tables')
                END;
            END;

            -- Verify owning table for indexes explicitly dropped during hygiene.
            INSERT INTO temp."_mig0026_preflight_violations" ("kind", "tbl_name", "obj_name")
            SELECT 'dropped_index_owner', LOWER(s."tbl_name"),
                   CASE
                       WHEN s."name" COLLATE NOCASE = 'IX_student_profile_data_student_code_tab_key_school_year'
                           THEN 'IX_student_profile_data_student_code_tab_key_school_year'
                       ELSE 'IX_student_risk_snapshot_student_code_school_year'
                   END
            FROM main."sqlite_schema" s
            WHERE s."type" = 'index'
              AND s."sql" IS NOT NULL
              AND (
                  (s."name" COLLATE NOCASE = 'IX_student_profile_data_student_code_tab_key_school_year' AND LOWER(s."tbl_name") <> 'student_profile_data')
                  OR (s."name" COLLATE NOCASE = 'IX_student_risk_snapshot_student_code_school_year' AND LOWER(s."tbl_name") <> 'student_risk_snapshot')
              );

            -- A TEMP table/view can shadow every unqualified main-table reference below, and a
            -- TEMP trigger can still mutate a main-table operation without appearing in main.sqlite_schema.
            INSERT INTO temp."_mig0026_preflight_violations" ("kind", "tbl_name", "obj_name")
            SELECT 'temp_shadow', LOWER(COALESCE(s."tbl_name", s."name")), s."name"
            FROM temp."sqlite_schema" s
            WHERE (
                    LOWER(s."name") GLOB '_mig0026_*'
                    AND LOWER(s."name") NOT IN (
                        '_mig0026_allowed_indexes',
                        '_mig0026_preflight_violations',
                        '_mig0026_preflight_violations_guard'
                    )
                )
                OR (
                    s."type" IN ('table', 'view')
                    AND LOWER(s."name") IN (
                        'teachers', 'students', 'users',
                        'teacher_profile_details', 'teacher_qualifications', 'teacher_aliases',
                        'teacher_cycle_affiliations', 'teacher_teaching_assignments',
                        'student_files', 'student_movements', 'student_profile_data', 'student_risk_snapshot',
                        'grade_import_batches', 'grades', 'grade_import_changes', 'import_batches',
                        'absences', 'absence_days', 'class_session_status', 'correspondence',
                        'staff_attendance', 'compensation_tracking', 'login_attempts', 'rule_cycle_policies',
                        'audit_log', 'cycles', 'sections', 'school_years', 'education_subjects',
                        'education_levels', 'teacher_service_history', 'stage_rule_sets',
                        'stream_master', 'subject_aliases', 'cycle_profiles', 'cycle_profile_assignments',
                        'timetable_data', 'user_cycle_access'
                    )
                )
                OR (
                    s."type" = 'trigger'
                    AND LOWER(s."tbl_name") IN (
                        'teachers', 'students', 'users',
                        'teacher_profile_details', 'teacher_qualifications', 'teacher_aliases',
                        'teacher_cycle_affiliations', 'teacher_teaching_assignments',
                        'student_files', 'student_movements', 'student_profile_data', 'student_risk_snapshot',
                        'grade_import_batches', 'grades', 'grade_import_changes', 'import_batches',
                        'absences', 'absence_days', 'class_session_status', 'correspondence',
                        'staff_attendance', 'compensation_tracking', 'login_attempts', 'rule_cycle_policies',
                        'audit_log', 'cycles', 'sections', 'school_years', 'education_subjects',
                        'education_levels', 'teacher_service_history', 'stage_rule_sets',
                        'stream_master', 'subject_aliases', 'cycle_profiles', 'cycle_profile_assignments',
                        'timetable_data', 'user_cycle_access'
                    )
                );

            -- Verify no unexpected explicit indexes or triggers exist on any rebuilt table.
            INSERT INTO temp."_mig0026_preflight_violations" ("kind", "tbl_name", "obj_name")
            SELECT s."type", LOWER(s."tbl_name"), s."name"
            FROM main."sqlite_schema" s
            WHERE LOWER(s."tbl_name") IN (
                'teachers', 'students', 'users',
                'teacher_profile_details', 'teacher_qualifications', 'teacher_aliases',
                'teacher_cycle_affiliations', 'teacher_teaching_assignments',
                'student_files', 'student_movements', 'student_profile_data', 'student_risk_snapshot',
                'grade_import_batches', 'grades', 'grade_import_changes', 'import_batches',
                'absences', 'absence_days', 'class_session_status', 'correspondence',
                'staff_attendance', 'compensation_tracking', 'login_attempts', 'rule_cycle_policies'
            )
              AND (
                  s."type" = 'trigger'
                  OR (
                      s."type" = 'index'
                      AND s."sql" IS NOT NULL
                      AND NOT EXISTS (
                          SELECT 1
                          FROM temp."_mig0026_allowed_indexes" a
                          WHERE a."tbl_name" = LOWER(s."tbl_name")
                            AND a."name" = s."name"
                      )
                  )
              );
            """;

        private const string CustomSchemaObjectsPreflightCleanupSql =
            """
            DROP TRIGGER IF EXISTS temp."_mig0026_preflight_violations_guard";
            DROP TABLE IF EXISTS temp."_mig0026_preflight_violations";
            DROP TABLE IF EXISTS temp."_mig0026_allowed_indexes";
            """;

        private static string BuildIndexDefinitionPreflightSql(params string[] canonicalIndexSources)
        {
            var definitions = new List<string>();
            foreach (string source in canonicalIndexSources)
            {
                foreach (string candidate in source.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    string definition = candidate
                        .Replace("\r\n", "\n", StringComparison.Ordinal)
                        .Replace('\n', ' ')
                        .Replace("'", "''", StringComparison.Ordinal);
                    if (definition.StartsWith("CREATE INDEX ", StringComparison.Ordinal)
                        || definition.StartsWith("CREATE UNIQUE INDEX ", StringComparison.Ordinal))
                    {
                        definitions.Add($"('{definition}')");
                    }
                }
            }

            return $"""
                CREATE TEMP TABLE temp."_mig0026_expected_index_definitions" (
                    "sql" TEXT PRIMARY KEY
                );
                INSERT INTO temp."_mig0026_expected_index_definitions" ("sql")
                VALUES
                    {string.Join($",{Environment.NewLine}                    ", definitions.Distinct(StringComparer.Ordinal))};

                INSERT INTO temp."_mig0026_preflight_violations" ("kind", "tbl_name", "obj_name")
                SELECT s."type", LOWER(s."tbl_name"), s."name"
                FROM main."sqlite_schema" s
                WHERE s."type" = 'index'
                  AND s."sql" IS NOT NULL
                  AND LOWER(s."tbl_name") IN (
                      'teachers', 'students', 'users',
                      'teacher_profile_details', 'teacher_qualifications', 'teacher_aliases',
                      'teacher_cycle_affiliations', 'teacher_teaching_assignments',
                      'student_files', 'student_movements', 'student_profile_data', 'student_risk_snapshot',
                      'grade_import_batches', 'grades', 'grade_import_changes', 'import_batches',
                      'absences', 'absence_days', 'class_session_status', 'correspondence',
                      'staff_attendance', 'compensation_tracking', 'login_attempts', 'rule_cycle_policies'
                  )
                  AND NOT EXISTS (
                      SELECT 1
                      FROM temp."_mig0026_expected_index_definitions" e
                      WHERE e."sql" = REPLACE(REPLACE(s."sql", CHAR(13) || CHAR(10), CHAR(10)), CHAR(10), ' ')
                  );

                DROP TABLE temp."_mig0026_expected_index_definitions";
                """;
        }

        private const string CaptureAutoincrementSequencesSql =
            """
            DROP TABLE IF EXISTS temp."_mig0026_seq_highs";
            CREATE TEMP TABLE temp."_mig0026_seq_highs" (
                "table_name" TEXT PRIMARY KEY,
                "high_seq" INTEGER NOT NULL
            );

            INSERT INTO temp."_mig0026_seq_highs" ("table_name", "high_seq")
            SELECT "table_name", MAX("val") AS "high_seq"
            FROM (
                SELECT "name" AS "table_name", "seq" AS "val"
                FROM main."sqlite_sequence"
                WHERE "name" IN (
                    'teachers', 'students', 'users',
                    'teacher_profile_details', 'teacher_qualifications', 'teacher_aliases',
                    'teacher_cycle_affiliations', 'teacher_teaching_assignments',
                    'student_files', 'student_movements', 'student_profile_data', 'student_risk_snapshot',
                    'grade_import_batches', 'grades', 'grade_import_changes', 'import_batches',
                    'absences', 'absence_days', 'class_session_status', 'correspondence',
                    'staff_attendance', 'compensation_tracking', 'rule_cycle_policies'
                )
                UNION ALL SELECT 'teachers', COALESCE(MAX("id"), 0) FROM "teachers"
                UNION ALL SELECT 'students', COALESCE(MAX("id"), 0) FROM "students"
                UNION ALL SELECT 'users', COALESCE(MAX("id"), 0) FROM "users"
                UNION ALL SELECT 'teacher_profile_details', COALESCE(MAX("id"), 0) FROM "teacher_profile_details"
                UNION ALL SELECT 'teacher_qualifications', COALESCE(MAX("id"), 0) FROM "teacher_qualifications"
                UNION ALL SELECT 'teacher_aliases', COALESCE(MAX("id"), 0) FROM "teacher_aliases"
                UNION ALL SELECT 'teacher_cycle_affiliations', COALESCE(MAX("id"), 0) FROM "teacher_cycle_affiliations"
                UNION ALL SELECT 'teacher_teaching_assignments', COALESCE(MAX("id"), 0) FROM "teacher_teaching_assignments"
                UNION ALL SELECT 'student_files', COALESCE(MAX("id"), 0) FROM "student_files"
                UNION ALL SELECT 'student_movements', COALESCE(MAX("id"), 0) FROM "student_movements"
                UNION ALL SELECT 'student_profile_data', COALESCE(MAX("id"), 0) FROM "student_profile_data"
                UNION ALL SELECT 'student_risk_snapshot', COALESCE(MAX("id"), 0) FROM "student_risk_snapshot"
                UNION ALL SELECT 'grade_import_batches', COALESCE(MAX("id"), 0) FROM "grade_import_batches"
                UNION ALL SELECT 'grades', COALESCE(MAX("id"), 0) FROM "grades"
                UNION ALL SELECT 'grade_import_changes', COALESCE(MAX("id"), 0) FROM "grade_import_changes"
                UNION ALL SELECT 'import_batches', COALESCE(MAX("id"), 0) FROM "import_batches"
                UNION ALL SELECT 'absences', COALESCE(MAX("id"), 0) FROM "absences"
                UNION ALL SELECT 'absence_days', COALESCE(MAX("id"), 0) FROM "absence_days"
                UNION ALL SELECT 'class_session_status', COALESCE(MAX("id"), 0) FROM "class_session_status"
                UNION ALL SELECT 'correspondence', COALESCE(MAX("id"), 0) FROM "correspondence"
                UNION ALL SELECT 'staff_attendance', COALESCE(MAX("id"), 0) FROM "staff_attendance"
                UNION ALL SELECT 'compensation_tracking', COALESCE(MAX("id"), 0) FROM "compensation_tracking"
                UNION ALL SELECT 'rule_cycle_policies', COALESCE(MAX("id"), 0) FROM "rule_cycle_policies"
            )
            GROUP BY "table_name"
            HAVING MAX("val") > 0;
            """;

        private const string RestoreAutoincrementSequencesSql =
            """
            UPDATE main."sqlite_sequence"
            SET "seq" = MAX(
                "seq",
                (SELECT h."high_seq" FROM temp."_mig0026_seq_highs" h WHERE h."table_name" = "sqlite_sequence"."name")
            )
            WHERE EXISTS (
                SELECT 1 FROM temp."_mig0026_seq_highs" h WHERE h."table_name" = "sqlite_sequence"."name"
            );

            INSERT INTO main."sqlite_sequence" ("name", "seq")
            SELECT h."table_name", h."high_seq"
            FROM temp."_mig0026_seq_highs" h
            WHERE NOT EXISTS (
                SELECT 1 FROM main."sqlite_sequence" s WHERE s."name" = h."table_name"
            );

            DROP TABLE IF EXISTS temp."_mig0026_seq_highs";
            """;

        private const string ForeignKeyCheckSql =
            """
            DROP TABLE IF EXISTS temp."_mig0026_fk_check";
            CREATE TEMP TABLE "_mig0026_fk_check" (
                "violations" INTEGER CONSTRAINT "CK_mig0026_no_foreign_key_violations" CHECK ("violations" = 0)
            );
            INSERT INTO temp."_mig0026_fk_check" ("violations")
            SELECT COUNT(*) FROM pragma_foreign_key_check;
            DROP TABLE temp."_mig0026_fk_check";
            """;

        private const string PreRebuildHygieneSql =
            """
            -- 1. Normalize school_years.state and teacher_qualifications.kind.
            INSERT INTO "audit_log" ("utc_at", "actor_user_id", "action", "entity_type", "entity_id", "cycle_code", "before_json", "after_json", "reason")
            SELECT strftime('%Y-%m-%dT%H:%M:%fZ', 'now'),
                   NULL,
                   'Updated',
                   'SchoolYearRow',
                   CAST("id" AS TEXT),
                   NULL,
                   json_object('id', "id", 'school_year', "school_year", 'state', "state"),
                   json_object(
                       'id', "id",
                       'school_year', "school_year",
                       'state', CASE
                           WHEN LOWER(TRIM(IFNULL("state", ''))) IN ('preparing', 'active', 'closed', 'reopened') THEN LOWER(TRIM("state"))
                           ELSE 'preparing'
                       END
                   ),
                   'migration_0026: normalize school_years.state to canonical SchoolYearState'
            FROM "school_years"
            WHERE "state" IS NOT (
                CASE
                    WHEN LOWER(TRIM(IFNULL("state", ''))) IN ('preparing', 'active', 'closed', 'reopened') THEN LOWER(TRIM("state"))
                    ELSE 'preparing'
                END
            );

            UPDATE "school_years"
            SET "state" = CASE
                WHEN LOWER(TRIM(IFNULL("state", ''))) IN ('preparing', 'active', 'closed', 'reopened') THEN LOWER(TRIM("state"))
                ELSE 'preparing'
            END
            WHERE "state" IS NOT (
                CASE
                    WHEN LOWER(TRIM(IFNULL("state", ''))) IN ('preparing', 'active', 'closed', 'reopened') THEN LOWER(TRIM("state"))
                    ELSE 'preparing'
                END
            );

            INSERT INTO "audit_log" ("utc_at", "actor_user_id", "action", "entity_type", "entity_id", "cycle_code", "before_json", "after_json", "reason")
            SELECT strftime('%Y-%m-%dT%H:%M:%fZ', 'now'),
                   NULL,
                   'Updated',
                   'TeacherQualification',
                   CAST("id" AS TEXT),
                   NULL,
                   json_object('id', "id", 'teacher_profile_details_id', "teacher_profile_details_id", 'kind', "kind"),
                   json_object(
                       'id', "id",
                       'teacher_profile_details_id', "teacher_profile_details_id",
                       'kind', CASE
                           WHEN LOWER(TRIM(IFNULL("kind", ''))) IN ('academic', 'professional') THEN LOWER(TRIM("kind"))
                           ELSE 'academic'
                       END
                   ),
                   'migration_0026: normalize teacher_qualifications.kind before CHECK constraint'
            FROM "teacher_qualifications"
            WHERE "kind" IS NOT (
                CASE
                    WHEN LOWER(TRIM(IFNULL("kind", ''))) IN ('academic', 'professional') THEN LOWER(TRIM("kind"))
                    ELSE 'academic'
                END
            );

            UPDATE "teacher_qualifications"
            SET "kind" = CASE
                WHEN LOWER(TRIM(IFNULL("kind", ''))) IN ('academic', 'professional') THEN LOWER(TRIM("kind"))
                ELSE 'academic'
            END
            WHERE "kind" IS NOT (
                CASE
                    WHEN LOWER(TRIM(IFNULL("kind", ''))) IN ('academic', 'professional') THEN LOWER(TRIM("kind"))
                    ELSE 'academic'
                END
            );

            DROP TABLE IF EXISTS temp."_mig0026_cycle_aliases";
            CREATE TEMP TABLE temp."_mig0026_cycle_aliases" ("alias" TEXT PRIMARY KEY, "code" TEXT NOT NULL);
            INSERT INTO temp."_mig0026_cycle_aliases" VALUES
                ('qual', 'secondary_qualifiant'), ('qualifiant', 'secondary_qualifiant'),
                ('secondary_qualifiant', 'secondary_qualifiant'),
                ('coll', 'secondary_collegial'), ('collegial', 'secondary_collegial'),
                ('secondary_collegial', 'secondary_collegial'),
                ('primaire', 'primary'), ('primary', 'primary');

            -- 2a. Normalize short/case-variant non-empty cycle_code values across target tables.
            INSERT INTO "audit_log" ("utc_at", "actor_user_id", "action", "entity_type", "entity_id", "cycle_code", "before_json", "after_json", "reason")
            SELECT strftime('%Y-%m-%dT%H:%M:%fZ', 'now'), NULL, 'Updated', 'Absence', CAST("id" AS TEXT), "cycle_code",
                   json_object('id', "id", 'cycle_code', "cycle_code"),
                   json_object('id', "id", 'cycle_code', COALESCE((SELECT "code" FROM temp."_mig0026_cycle_aliases" WHERE "alias" = LOWER(TRIM("cycle_code"))), TRIM("cycle_code"))),
                   'migration_0026: normalize legacy cycle_code on absences'
            FROM "absences"
            WHERE "cycle_code" IS NOT NULL AND TRIM("cycle_code") <> ''
              AND "cycle_code" <> COALESCE((SELECT "code" FROM temp."_mig0026_cycle_aliases" WHERE "alias" = LOWER(TRIM("cycle_code"))), TRIM("cycle_code"));

            UPDATE "absences"
            SET "cycle_code" = COALESCE((SELECT "code" FROM temp."_mig0026_cycle_aliases" WHERE "alias" = LOWER(TRIM("cycle_code"))), TRIM("cycle_code"))
            WHERE "cycle_code" IS NOT NULL AND TRIM("cycle_code") <> ''
              AND "cycle_code" <> COALESCE((SELECT "code" FROM temp."_mig0026_cycle_aliases" WHERE "alias" = LOWER(TRIM("cycle_code"))), TRIM("cycle_code"));

            INSERT INTO "audit_log" ("utc_at", "actor_user_id", "action", "entity_type", "entity_id", "cycle_code", "before_json", "after_json", "reason")
            SELECT strftime('%Y-%m-%dT%H:%M:%fZ', 'now'), NULL, 'Updated', 'AbsenceDay', CAST("id" AS TEXT), "cycle_code",
                   json_object('id', "id", 'cycle_code', "cycle_code"),
                   json_object('id', "id", 'cycle_code', COALESCE((SELECT "code" FROM temp."_mig0026_cycle_aliases" WHERE "alias" = LOWER(TRIM("cycle_code"))), TRIM("cycle_code"))),
                   'migration_0026: normalize legacy cycle_code on absence_days'
            FROM "absence_days"
            WHERE "cycle_code" IS NOT NULL AND TRIM("cycle_code") <> ''
              AND "cycle_code" <> COALESCE((SELECT "code" FROM temp."_mig0026_cycle_aliases" WHERE "alias" = LOWER(TRIM("cycle_code"))), TRIM("cycle_code"));

            UPDATE "absence_days"
            SET "cycle_code" = COALESCE((SELECT "code" FROM temp."_mig0026_cycle_aliases" WHERE "alias" = LOWER(TRIM("cycle_code"))), TRIM("cycle_code"))
            WHERE "cycle_code" IS NOT NULL AND TRIM("cycle_code") <> ''
              AND "cycle_code" <> COALESCE((SELECT "code" FROM temp."_mig0026_cycle_aliases" WHERE "alias" = LOWER(TRIM("cycle_code"))), TRIM("cycle_code"));

            INSERT INTO "audit_log" ("utc_at", "actor_user_id", "action", "entity_type", "entity_id", "cycle_code", "before_json", "after_json", "reason")
            SELECT strftime('%Y-%m-%dT%H:%M:%fZ', 'now'), NULL, 'Updated', 'CorrespondenceLetter', CAST("id" AS TEXT), "cycle_code",
                   json_object('id', "id", 'cycle_code', "cycle_code"),
                   json_object('id', "id", 'cycle_code', COALESCE((SELECT "code" FROM temp."_mig0026_cycle_aliases" WHERE "alias" = LOWER(TRIM("cycle_code"))), TRIM("cycle_code"))),
                   'migration_0026: normalize legacy cycle_code on correspondence'
            FROM "correspondence"
            WHERE "cycle_code" IS NOT NULL AND TRIM("cycle_code") <> ''
              AND "cycle_code" <> COALESCE((SELECT "code" FROM temp."_mig0026_cycle_aliases" WHERE "alias" = LOWER(TRIM("cycle_code"))), TRIM("cycle_code"));

            UPDATE "correspondence"
            SET "cycle_code" = COALESCE((SELECT "code" FROM temp."_mig0026_cycle_aliases" WHERE "alias" = LOWER(TRIM("cycle_code"))), TRIM("cycle_code"))
            WHERE "cycle_code" IS NOT NULL AND TRIM("cycle_code") <> ''
              AND "cycle_code" <> COALESCE((SELECT "code" FROM temp."_mig0026_cycle_aliases" WHERE "alias" = LOWER(TRIM("cycle_code"))), TRIM("cycle_code"));

            INSERT INTO "audit_log" ("utc_at", "actor_user_id", "action", "entity_type", "entity_id", "cycle_code", "before_json", "after_json", "reason")
            SELECT strftime('%Y-%m-%dT%H:%M:%fZ', 'now'), NULL, 'Updated', 'CompensationSession', CAST("id" AS TEXT), "cycle_code",
                   json_object('id', "id", 'cycle_code', "cycle_code"),
                   json_object('id', "id", 'cycle_code', COALESCE((SELECT "code" FROM temp."_mig0026_cycle_aliases" WHERE "alias" = LOWER(TRIM("cycle_code"))), TRIM("cycle_code"))),
                   'migration_0026: normalize legacy cycle_code on compensation_tracking'
            FROM "compensation_tracking"
            WHERE "cycle_code" IS NOT NULL AND TRIM("cycle_code") <> ''
              AND "cycle_code" <> COALESCE((SELECT "code" FROM temp."_mig0026_cycle_aliases" WHERE "alias" = LOWER(TRIM("cycle_code"))), TRIM("cycle_code"));

            UPDATE "compensation_tracking"
            SET "cycle_code" = COALESCE((SELECT "code" FROM temp."_mig0026_cycle_aliases" WHERE "alias" = LOWER(TRIM("cycle_code"))), TRIM("cycle_code"))
            WHERE "cycle_code" IS NOT NULL AND TRIM("cycle_code") <> ''
              AND "cycle_code" <> COALESCE((SELECT "code" FROM temp."_mig0026_cycle_aliases" WHERE "alias" = LOWER(TRIM("cycle_code"))), TRIM("cycle_code"));

            INSERT INTO "audit_log" ("utc_at", "actor_user_id", "action", "entity_type", "entity_id", "cycle_code", "before_json", "after_json", "reason")
            SELECT strftime('%Y-%m-%dT%H:%M:%fZ', 'now'), NULL, 'Updated', 'ImportBatch', CAST("id" AS TEXT), "cycle_code",
                   json_object('id', "id", 'cycle_code', "cycle_code"),
                   json_object('id', "id", 'cycle_code', COALESCE((SELECT "code" FROM temp."_mig0026_cycle_aliases" WHERE "alias" = LOWER(TRIM("cycle_code"))), TRIM("cycle_code"))),
                   'migration_0026: normalize legacy cycle_code on import_batches'
            FROM "import_batches"
            WHERE "cycle_code" IS NOT NULL AND TRIM("cycle_code") <> ''
              AND "cycle_code" <> COALESCE((SELECT "code" FROM temp."_mig0026_cycle_aliases" WHERE "alias" = LOWER(TRIM("cycle_code"))), TRIM("cycle_code"));

            UPDATE "import_batches"
            SET "cycle_code" = COALESCE((SELECT "code" FROM temp."_mig0026_cycle_aliases" WHERE "alias" = LOWER(TRIM("cycle_code"))), TRIM("cycle_code"))
            WHERE "cycle_code" IS NOT NULL AND TRIM("cycle_code") <> ''
              AND "cycle_code" <> COALESCE((SELECT "code" FROM temp."_mig0026_cycle_aliases" WHERE "alias" = LOWER(TRIM("cycle_code"))), TRIM("cycle_code"));

            INSERT INTO "audit_log" ("utc_at", "actor_user_id", "action", "entity_type", "entity_id", "cycle_code", "before_json", "after_json", "reason")
            SELECT strftime('%Y-%m-%dT%H:%M:%fZ', 'now'), NULL, 'Updated', 'GradeImportBatch', CAST("id" AS TEXT), "cycle_code",
                   json_object('id', "id", 'cycle_code', "cycle_code"),
                   json_object('id', "id", 'cycle_code', COALESCE((SELECT "code" FROM temp."_mig0026_cycle_aliases" WHERE "alias" = LOWER(TRIM("cycle_code"))), TRIM("cycle_code"))),
                   'migration_0026: normalize legacy cycle_code on grade_import_batches'
            FROM "grade_import_batches"
            WHERE "cycle_code" IS NOT NULL AND TRIM("cycle_code") <> ''
              AND "cycle_code" <> COALESCE((SELECT "code" FROM temp."_mig0026_cycle_aliases" WHERE "alias" = LOWER(TRIM("cycle_code"))), TRIM("cycle_code"));

            UPDATE "grade_import_batches"
            SET "cycle_code" = COALESCE((SELECT "code" FROM temp."_mig0026_cycle_aliases" WHERE "alias" = LOWER(TRIM("cycle_code"))), TRIM("cycle_code"))
            WHERE "cycle_code" IS NOT NULL AND TRIM("cycle_code") <> ''
              AND "cycle_code" <> COALESCE((SELECT "code" FROM temp."_mig0026_cycle_aliases" WHERE "alias" = LOWER(TRIM("cycle_code"))), TRIM("cycle_code"));

            -- 2b. Backfill NULL/empty cycle_code on absences and absence_days from the same-year/code student owner
            --     (falling back to an unambiguous historical soft-deleted student), repairing stale student_id in one audit.
            --     Hard-delete doomed invalid/unresolvable rows before ranking student-code duplicates so a doomed row
            --     cannot evict a recoverable record or block student_code normalization under the active unique index.
            DROP TABLE IF EXISTS temp."_mig0026_abs_backfill";
            CREATE TEMP TABLE temp."_mig0026_abs_backfill" AS
            WITH canonical_students AS (
                SELECT s."id",
                       TRIM(s."code") AS "code",
                       s."school_year",
                       COALESCE(a."code", TRIM(s."cycle_code")) AS "cycle_code",
                       s."deleted_at"
                FROM "students" s
                LEFT JOIN temp."_mig0026_cycle_aliases" a ON a."alias" = LOWER(TRIM(s."cycle_code"))
                WHERE NULLIF(TRIM(s."cycle_code"), '') IS NOT NULL
                  AND (
                      COALESCE(a."code", TRIM(s."cycle_code")) IN ('primary', 'secondary_collegial', 'secondary_qualifiant')
                      OR EXISTS (SELECT 1 FROM "cycles" cy WHERE cy."code" = COALESCE(a."code", TRIM(s."cycle_code")))
                  )
            ),
            active_students AS (
                SELECT "code",
                       "school_year",
                       MIN("id") AS "student_id",
                       MIN("cycle_code") AS "cycle_code",
                       COUNT(DISTINCT "id") AS "student_count",
                       COUNT(DISTINCT "cycle_code") AS "cycle_count"
                FROM canonical_students
                WHERE "deleted_at" IS NULL
                GROUP BY "code", "school_year"
            ),
            historical_students AS (
                SELECT "code",
                       "school_year",
                       MIN("id") AS "student_id",
                       MIN("cycle_code") AS "cycle_code",
                       COUNT(DISTINCT "id") AS "student_count",
                       COUNT(DISTINCT "cycle_code") AS "cycle_count"
                FROM canonical_students
                WHERE "deleted_at" IS NOT NULL
                GROUP BY "code", "school_year"
            )
            SELECT a."id",
                   a."student_id" AS "old_student_id",
                   a."student_code" AS "old_student_code",
                   a."cycle_code" AS "old_cycle_code",
                   CASE
                       WHEN direct."id" IS NOT NULL THEN direct."id"
                       WHEN act."student_count" = 1 AND act."cycle_count" = 1 THEN act."student_id"
                       WHEN act."student_count" IS NULL
                        AND hist."student_count" = 1
                        AND hist."cycle_count" = 1 THEN hist."student_id"
                       ELSE a."student_id"
                   END AS "resolved_student_id",
                   CASE
                       WHEN direct."id" IS NOT NULL THEN direct."code"
                       WHEN act."student_count" = 1 AND act."cycle_count" = 1 THEN act."code"
                       WHEN act."student_count" IS NULL
                        AND hist."student_count" = 1
                        AND hist."cycle_count" = 1 THEN hist."code"
                       ELSE a."student_code"
                   END AS "resolved_student_code",
                   CASE
                       WHEN direct."id" IS NOT NULL THEN direct."cycle_code"
                       WHEN act."student_count" = 1 AND act."cycle_count" = 1 THEN act."cycle_code"
                       WHEN act."student_count" IS NULL
                        AND hist."student_count" = 1
                        AND hist."cycle_count" = 1 THEN hist."cycle_code"
                       ELSE NULL
                   END AS "resolved_cycle_code"
            FROM "absences" a
            LEFT JOIN canonical_students direct
                   ON direct."id" = a."student_id"
                  AND direct."school_year" = a."school_year"
                  AND (a."student_code" IS NULL OR TRIM(a."student_code") = '' OR direct."code" = TRIM(a."student_code"))
            LEFT JOIN active_students act
                   ON a."student_code" IS NOT NULL
                  AND TRIM(a."student_code") <> ''
                  AND act."code" = TRIM(a."student_code")
                  AND act."school_year" = a."school_year"
            LEFT JOIN historical_students hist
                   ON a."student_code" IS NOT NULL
                  AND TRIM(a."student_code") <> ''
                  AND hist."code" = TRIM(a."student_code")
                  AND hist."school_year" = a."school_year"
            WHERE a."cycle_code" IS NULL OR TRIM(a."cycle_code") = '';

            INSERT INTO "audit_log" ("utc_at", "actor_user_id", "action", "entity_type", "entity_id", "cycle_code", "before_json", "after_json", "reason")
            SELECT strftime('%Y-%m-%dT%H:%M:%fZ', 'now'), NULL, 'Deleted', 'Absence', CAST("id" AS TEXT), NULL,
                   json_object('id', "id", 'student_id', "student_id", 'student_code', "student_code", 'month', "month", 'school_year', "school_year", 'cycle_code', "cycle_code"),
                   NULL,
                   'migration_0026: hard-delete absence with unresolvable or invalid cycle_code'
            FROM "absences"
            WHERE (
                    "cycle_code" IS NOT NULL
                    AND TRIM("cycle_code") <> ''
                    AND "cycle_code" NOT IN ('primary', 'secondary_collegial', 'secondary_qualifiant')
                    AND NOT EXISTS (SELECT 1 FROM "cycles" c WHERE c."code" = "absences"."cycle_code")
                )
                OR "id" IN (SELECT "id" FROM temp."_mig0026_abs_backfill" WHERE "resolved_cycle_code" IS NULL);

            DELETE FROM "absences"
            WHERE (
                    "cycle_code" IS NOT NULL
                    AND TRIM("cycle_code") <> ''
                    AND "cycle_code" NOT IN ('primary', 'secondary_collegial', 'secondary_qualifiant')
                    AND NOT EXISTS (SELECT 1 FROM "cycles" c WHERE c."code" = "absences"."cycle_code")
                )
                OR "id" IN (SELECT "id" FROM temp."_mig0026_abs_backfill" WHERE "resolved_cycle_code" IS NULL);

            DROP TABLE IF EXISTS temp."_mig0026_abs_code_duplicates";
            CREATE TEMP TABLE temp."_mig0026_abs_code_duplicates" AS
            WITH projected AS (
                SELECT a."id",
                       a."deleted_at",
                       COALESCE(b."resolved_student_code", a."student_code") AS "final_student_code",
                       a."month",
                       a."school_year",
                       a."absence_type",
                       (b."id" IS NOT NULL) AS "requires_normalization",
                       CASE
                           WHEN b."id" IS NULL THEN 0
                           WHEN b."old_student_code" IS b."resolved_student_code" THEN 1
                           ELSE 2
                       END AS "survivor_priority",
                       b."id" AS "plan_id"
                FROM "absences" a
                LEFT JOIN temp."_mig0026_abs_backfill" b ON b."id" = a."id" AND b."resolved_cycle_code" IS NOT NULL
            ),
            ranked AS (
                SELECT *,
                       FIRST_VALUE("id") OVER (
                           PARTITION BY "final_student_code", "month", "school_year", "absence_type"
                           ORDER BY "survivor_priority", "id"
                       ) AS "survivor_id"
                FROM projected
                WHERE "deleted_at" IS NULL
            )
            SELECT *
            FROM ranked
            WHERE "requires_normalization" = 1 AND "id" <> "survivor_id";

            INSERT INTO "audit_log" ("utc_at", "actor_user_id", "action", "entity_type", "entity_id", "cycle_code", "before_json", "after_json", "reason")
            SELECT strftime('%Y-%m-%dT%H:%M:%fZ', 'now'), NULL, 'Deleted', 'Absence', CAST(d."id" AS TEXT), b."resolved_cycle_code",
                   json_object('id', d."id", 'student_id', b."old_student_id", 'student_code', b."old_student_code", 'cycle_code', b."old_cycle_code", 'survivor_id', d."survivor_id"),
                   json_object('id', d."id", 'student_id', b."resolved_student_id", 'student_code', b."resolved_student_code", 'cycle_code', b."resolved_cycle_code", 'deleted_at', strftime('%Y-%m-%dT%H:%M:%fZ', 'now')),
                   'migration_0026: soft-delete attendance duplicate after student-code normalization'
            FROM temp."_mig0026_abs_code_duplicates" d
            JOIN temp."_mig0026_abs_backfill" b ON b."id" = d."id";

            UPDATE "absences"
            SET "deleted_at" = strftime('%Y-%m-%dT%H:%M:%fZ', 'now')
            WHERE "id" IN (SELECT "id" FROM temp."_mig0026_abs_code_duplicates");

            INSERT INTO "audit_log" ("utc_at", "actor_user_id", "action", "entity_type", "entity_id", "cycle_code", "before_json", "after_json", "reason")
            SELECT strftime('%Y-%m-%dT%H:%M:%fZ', 'now'), NULL, 'Updated', 'Absence', CAST("id" AS TEXT), "resolved_cycle_code",
                   json_object('id', "id", 'student_id', "old_student_id", 'student_code', "old_student_code", 'cycle_code', "old_cycle_code"),
                   json_object('id', "id", 'student_id', "resolved_student_id", 'student_code', "resolved_student_code", 'cycle_code', "resolved_cycle_code"),
                   'migration_0026: backfill missing cycle_code on absences from student record'
            FROM temp."_mig0026_abs_backfill"
            WHERE "resolved_cycle_code" IS NOT NULL
              AND "id" NOT IN (SELECT "id" FROM temp."_mig0026_abs_code_duplicates");

            UPDATE "absences"
            SET "cycle_code" = b."resolved_cycle_code",
                "student_id" = b."resolved_student_id",
                "student_code" = b."resolved_student_code"
            FROM temp."_mig0026_abs_backfill" b
            WHERE "absences"."id" = b."id"
              AND b."resolved_cycle_code" IS NOT NULL;

            DROP TABLE IF EXISTS temp."_mig0026_abs_backfill";
            DROP TABLE IF EXISTS temp."_mig0026_abs_code_duplicates";

            DROP TABLE IF EXISTS temp."_mig0026_absday_backfill";
            CREATE TEMP TABLE temp."_mig0026_absday_backfill" AS
            WITH canonical_students AS (
                SELECT s."id",
                       TRIM(s."code") AS "code",
                       s."school_year",
                       COALESCE(a."code", TRIM(s."cycle_code")) AS "cycle_code",
                       s."deleted_at"
                FROM "students" s
                LEFT JOIN temp."_mig0026_cycle_aliases" a ON a."alias" = LOWER(TRIM(s."cycle_code"))
                WHERE NULLIF(TRIM(s."cycle_code"), '') IS NOT NULL
                  AND (
                      COALESCE(a."code", TRIM(s."cycle_code")) IN ('primary', 'secondary_collegial', 'secondary_qualifiant')
                      OR EXISTS (SELECT 1 FROM "cycles" cy WHERE cy."code" = COALESCE(a."code", TRIM(s."cycle_code")))
                  )
            ),
            active_students AS (
                SELECT "code",
                       "school_year",
                       MIN("id") AS "student_id",
                       MIN("cycle_code") AS "cycle_code",
                       COUNT(DISTINCT "id") AS "student_count",
                       COUNT(DISTINCT "cycle_code") AS "cycle_count"
                FROM canonical_students
                WHERE "deleted_at" IS NULL
                GROUP BY "code", "school_year"
            ),
            historical_students AS (
                SELECT "code",
                       "school_year",
                       MIN("id") AS "student_id",
                       MIN("cycle_code") AS "cycle_code",
                       COUNT(DISTINCT "id") AS "student_count",
                       COUNT(DISTINCT "cycle_code") AS "cycle_count"
                FROM canonical_students
                WHERE "deleted_at" IS NOT NULL
                GROUP BY "code", "school_year"
            )
            SELECT a."id",
                   a."student_id" AS "old_student_id",
                   a."student_code" AS "old_student_code",
                   a."cycle_code" AS "old_cycle_code",
                   CASE
                       WHEN direct."id" IS NOT NULL THEN direct."id"
                       WHEN act."student_count" = 1 AND act."cycle_count" = 1 THEN act."student_id"
                       WHEN act."student_count" IS NULL
                        AND hist."student_count" = 1
                        AND hist."cycle_count" = 1 THEN hist."student_id"
                       ELSE a."student_id"
                   END AS "resolved_student_id",
                   CASE
                       WHEN direct."id" IS NOT NULL THEN direct."code"
                       WHEN act."student_count" = 1 AND act."cycle_count" = 1 THEN act."code"
                       WHEN act."student_count" IS NULL
                        AND hist."student_count" = 1
                        AND hist."cycle_count" = 1 THEN hist."code"
                       ELSE a."student_code"
                   END AS "resolved_student_code",
                   CASE
                       WHEN direct."id" IS NOT NULL THEN direct."cycle_code"
                       WHEN act."student_count" = 1 AND act."cycle_count" = 1 THEN act."cycle_code"
                       WHEN act."student_count" IS NULL
                        AND hist."student_count" = 1
                        AND hist."cycle_count" = 1 THEN hist."cycle_code"
                       ELSE NULL
                   END AS "resolved_cycle_code"
            FROM "absence_days" a
            LEFT JOIN canonical_students direct
                   ON direct."id" = a."student_id"
                  AND direct."school_year" = a."school_year"
                  AND (a."student_code" IS NULL OR TRIM(a."student_code") = '' OR direct."code" = TRIM(a."student_code"))
            LEFT JOIN active_students act
                   ON a."student_code" IS NOT NULL
                  AND TRIM(a."student_code") <> ''
                  AND act."code" = TRIM(a."student_code")
                  AND act."school_year" = a."school_year"
            LEFT JOIN historical_students hist
                   ON a."student_code" IS NOT NULL
                  AND TRIM(a."student_code") <> ''
                  AND hist."code" = TRIM(a."student_code")
                  AND hist."school_year" = a."school_year"
            WHERE a."cycle_code" IS NULL OR TRIM(a."cycle_code") = '';

            INSERT INTO "audit_log" ("utc_at", "actor_user_id", "action", "entity_type", "entity_id", "cycle_code", "before_json", "after_json", "reason")
            SELECT strftime('%Y-%m-%dT%H:%M:%fZ', 'now'), NULL, 'Deleted', 'AbsenceDay', CAST("id" AS TEXT), NULL,
                   json_object('id', "id", 'student_id', "student_id", 'student_code', "student_code", 'absence_date', "absence_date", 'school_year', "school_year", 'cycle_code', "cycle_code"),
                   NULL,
                   'migration_0026: hard-delete absence_days row with unresolvable or invalid cycle_code'
            FROM "absence_days"
            WHERE (
                    "cycle_code" IS NOT NULL
                    AND TRIM("cycle_code") <> ''
                    AND "cycle_code" NOT IN ('primary', 'secondary_collegial', 'secondary_qualifiant')
                    AND NOT EXISTS (SELECT 1 FROM "cycles" c WHERE c."code" = "absence_days"."cycle_code")
                )
                OR "id" IN (SELECT "id" FROM temp."_mig0026_absday_backfill" WHERE "resolved_cycle_code" IS NULL);

            DELETE FROM "absence_days"
            WHERE (
                    "cycle_code" IS NOT NULL
                    AND TRIM("cycle_code") <> ''
                    AND "cycle_code" NOT IN ('primary', 'secondary_collegial', 'secondary_qualifiant')
                    AND NOT EXISTS (SELECT 1 FROM "cycles" c WHERE c."code" = "absence_days"."cycle_code")
                )
                OR "id" IN (SELECT "id" FROM temp."_mig0026_absday_backfill" WHERE "resolved_cycle_code" IS NULL);

            DROP TABLE IF EXISTS temp."_mig0026_absday_code_duplicates";
            CREATE TEMP TABLE temp."_mig0026_absday_code_duplicates" AS
            WITH projected AS (
                SELECT a."id",
                       a."deleted_at",
                       COALESCE(b."resolved_student_code", a."student_code") AS "final_student_code",
                       a."absence_date",
                       a."school_year",
                       (b."id" IS NOT NULL) AS "requires_normalization",
                       CASE
                           WHEN b."id" IS NULL THEN 0
                           WHEN b."old_student_code" IS b."resolved_student_code" THEN 1
                           ELSE 2
                       END AS "survivor_priority"
                FROM "absence_days" a
                LEFT JOIN temp."_mig0026_absday_backfill" b ON b."id" = a."id" AND b."resolved_cycle_code" IS NOT NULL
            ),
            ranked AS (
                SELECT *,
                       FIRST_VALUE("id") OVER (
                           PARTITION BY "final_student_code", "absence_date", "school_year"
                           ORDER BY "survivor_priority", "id"
                       ) AS "survivor_id"
                FROM projected
                WHERE "deleted_at" IS NULL
            )
            SELECT *
            FROM ranked
            WHERE "requires_normalization" = 1 AND "id" <> "survivor_id";

            INSERT INTO "audit_log" ("utc_at", "actor_user_id", "action", "entity_type", "entity_id", "cycle_code", "before_json", "after_json", "reason")
            SELECT strftime('%Y-%m-%dT%H:%M:%fZ', 'now'), NULL, 'Deleted', 'AbsenceDay', CAST(d."id" AS TEXT), b."resolved_cycle_code",
                   json_object('id', d."id", 'student_id', b."old_student_id", 'student_code', b."old_student_code", 'cycle_code', b."old_cycle_code", 'survivor_id', d."survivor_id"),
                   json_object('id', d."id", 'student_id', b."resolved_student_id", 'student_code', b."resolved_student_code", 'cycle_code', b."resolved_cycle_code", 'deleted_at', strftime('%Y-%m-%dT%H:%M:%fZ', 'now')),
                   'migration_0026: soft-delete attendance-day duplicate after student-code normalization'
            FROM temp."_mig0026_absday_code_duplicates" d
            JOIN temp."_mig0026_absday_backfill" b ON b."id" = d."id";

            UPDATE "absence_days"
            SET "deleted_at" = strftime('%Y-%m-%dT%H:%M:%fZ', 'now')
            WHERE "id" IN (SELECT "id" FROM temp."_mig0026_absday_code_duplicates");

            INSERT INTO "audit_log" ("utc_at", "actor_user_id", "action", "entity_type", "entity_id", "cycle_code", "before_json", "after_json", "reason")
            SELECT strftime('%Y-%m-%dT%H:%M:%fZ', 'now'), NULL, 'Updated', 'AbsenceDay', CAST("id" AS TEXT), "resolved_cycle_code",
                   json_object('id', "id", 'student_id', "old_student_id", 'student_code', "old_student_code", 'cycle_code', "old_cycle_code"),
                   json_object('id', "id", 'student_id', "resolved_student_id", 'student_code', "resolved_student_code", 'cycle_code', "resolved_cycle_code"),
                   'migration_0026: backfill missing cycle_code on absence_days from student record'
            FROM temp."_mig0026_absday_backfill"
            WHERE "resolved_cycle_code" IS NOT NULL
              AND "id" NOT IN (SELECT "id" FROM temp."_mig0026_absday_code_duplicates");

            UPDATE "absence_days"
            SET "cycle_code" = b."resolved_cycle_code",
                "student_id" = b."resolved_student_id",
                "student_code" = b."resolved_student_code"
            FROM temp."_mig0026_absday_backfill" b
            WHERE "absence_days"."id" = b."id"
              AND b."resolved_cycle_code" IS NOT NULL;

            DROP TABLE IF EXISTS temp."_mig0026_absday_backfill";
            DROP TABLE IF EXISTS temp."_mig0026_absday_code_duplicates";

            -- Resolve the final valid cycle before ranking, including historical unambiguous section fallback.
            DROP TABLE IF EXISTS temp."_mig0026_css_plan";
            CREATE TEMP TABLE "_mig0026_css_plan" AS
            WITH canonical_sections AS (
                SELECT TRIM(s."section_code") AS "section_code",
                       s."school_year",
                       COALESCE(a."code", TRIM(s."cycle_code")) AS "cycle_code",
                       s."deleted_at"
                FROM "sections" s
                LEFT JOIN temp."_mig0026_cycle_aliases" a ON a."alias" = LOWER(TRIM(s."cycle_code"))
                WHERE NULLIF(TRIM(s."cycle_code"), '') IS NOT NULL
            ),
            active_sections AS (
                SELECT "section_code",
                       "school_year",
                       COUNT(DISTINCT "cycle_code") AS "cycle_count",
                       MIN("cycle_code") AS "cycle_code"
                FROM canonical_sections
                WHERE "deleted_at" IS NULL
                GROUP BY "section_code", "school_year"
            ),
            historical_sections AS (
                SELECT "section_code",
                       "school_year",
                       COUNT(DISTINCT "cycle_code") AS "cycle_count",
                       MIN("cycle_code") AS "cycle_code"
                FROM canonical_sections
                WHERE "deleted_at" IS NOT NULL
                GROUP BY "section_code", "school_year"
            ),
            projected AS (
                SELECT c.*,
                       COALESCE(
                           a."code",
                           NULLIF(TRIM(c."cycle_code"), ''),
                           CASE
                               WHEN act."cycle_count" = 1 THEN act."cycle_code"
                               WHEN act."cycle_count" IS NULL AND hist."cycle_count" = 1 THEN hist."cycle_code"
                               ELSE NULL
                           END
                       ) AS "target_cycle",
                       COALESCE(
                           act."section_code",
                           hist."section_code",
                           TRIM(c."section")
                       ) AS "target_section"
                FROM "class_session_status" c
                LEFT JOIN temp."_mig0026_cycle_aliases" a ON a."alias" = LOWER(TRIM(c."cycle_code"))
                LEFT JOIN active_sections act ON act."section_code" = TRIM(c."section") AND act."school_year" = c."school_year"
                LEFT JOIN historical_sections hist ON hist."section_code" = TRIM(c."section") AND hist."school_year" = c."school_year"
            )
            SELECT *,
                   MIN("id") FILTER (WHERE "deleted_at" IS NULL) OVER (
                       PARTITION BY "target_section", "session_date", "slot", "school_year", "target_cycle"
                   ) AS "survivor_id"
            FROM projected
            WHERE "target_cycle" IS NOT NULL
              AND (
                  "target_cycle" IN ('primary', 'secondary_collegial', 'secondary_qualifiant')
                  OR EXISTS (SELECT 1 FROM "cycles" cy WHERE cy."code" = projected."target_cycle")
              );

            INSERT INTO "audit_log" ("utc_at", "actor_user_id", "action", "entity_type", "entity_id", "cycle_code", "before_json", "after_json", "reason")
            SELECT strftime('%Y-%m-%dT%H:%M:%fZ', 'now'), NULL, 'Deleted', 'ClassSessionStatus', CAST("id" AS TEXT), "target_cycle",
                   json_object('id', "id", 'section', "section", 'cycle_code', "cycle_code", 'survivor_id', "survivor_id"),
                   json_object('id', "id", 'section', "target_section", 'cycle_code', "target_cycle", 'deleted_at', strftime('%Y-%m-%dT%H:%M:%fZ', 'now')),
                   'migration_0026: soft-delete class-session duplicate under its final cycle'
            FROM temp."_mig0026_css_plan"
            WHERE "deleted_at" IS NULL AND "id" <> "survivor_id";

            UPDATE "class_session_status"
            SET "deleted_at" = strftime('%Y-%m-%dT%H:%M:%fZ', 'now')
            WHERE "id" IN (SELECT "id" FROM temp."_mig0026_css_plan" WHERE "deleted_at" IS NULL AND "id" <> "survivor_id");

            INSERT INTO "audit_log" ("utc_at", "actor_user_id", "action", "entity_type", "entity_id", "cycle_code", "before_json", "after_json", "reason")
            SELECT strftime('%Y-%m-%dT%H:%M:%fZ', 'now'), NULL, 'Updated', 'ClassSessionStatus', CAST("id" AS TEXT), "target_cycle",
                   json_object('id', "id", 'section', "section", 'cycle_code', "cycle_code"),
                   json_object('id', "id", 'section', "target_section", 'cycle_code', "target_cycle"),
                   'migration_0026: normalize or backfill the class-session section and cycle'
            FROM temp."_mig0026_css_plan"
            WHERE ("cycle_code" IS NOT "target_cycle" OR "section" IS NOT "target_section")
              AND ("deleted_at" IS NOT NULL OR "id" = "survivor_id");

            UPDATE "class_session_status"
            SET "cycle_code" = p."target_cycle",
                "section" = p."target_section"
            FROM temp."_mig0026_css_plan" p
            WHERE "class_session_status"."id" = p."id"
              AND (p."cycle_code" IS NOT p."target_cycle" OR p."section" IS NOT p."target_section");

            DROP TABLE temp."_mig0026_css_plan";

            DROP TABLE IF EXISTS temp."_mig0026_policy_plan";
            CREATE TEMP TABLE "_mig0026_policy_plan" AS
            WITH projected AS (
                SELECT p."id", p."rule_set_id", p."cycle_code", p."deleted_at",
                       COALESCE(a."code", TRIM(p."cycle_code")) AS "target_cycle"
                FROM "rule_cycle_policies" p
                LEFT JOIN temp."_mig0026_cycle_aliases" a ON a."alias" = LOWER(TRIM(p."cycle_code"))
            )
            SELECT *,
                   FIRST_VALUE("id") OVER (
                       PARTITION BY "rule_set_id", "target_cycle"
                       ORDER BY ("deleted_at" IS NULL) DESC, ("cycle_code" = "target_cycle") DESC, "id"
                   ) AS "survivor_id"
            FROM projected;

            INSERT INTO "audit_log" ("utc_at", "actor_user_id", "action", "entity_type", "entity_id", "cycle_code", "before_json", "after_json", "reason")
            SELECT strftime('%Y-%m-%dT%H:%M:%fZ', 'now'), NULL, 'Deleted', 'RuleCyclePolicy', CAST("id" AS TEXT), "target_cycle",
                   json_object('id', "id", 'cycle_code', "cycle_code", 'survivor_id', "survivor_id"),
                   json_object('id', "id", 'cycle_code', "target_cycle", 'deleted_at', strftime('%Y-%m-%dT%H:%M:%fZ', 'now')),
                   'migration_0026: soft-delete conflicting rule policy for the same final cycle'
            FROM temp."_mig0026_policy_plan"
            WHERE "deleted_at" IS NULL AND "id" <> "survivor_id";

            UPDATE "rule_cycle_policies"
            SET "deleted_at" = strftime('%Y-%m-%dT%H:%M:%fZ', 'now')
            WHERE "id" IN (SELECT "id" FROM temp."_mig0026_policy_plan" WHERE "deleted_at" IS NULL AND "id" <> "survivor_id");

            INSERT INTO "audit_log" ("utc_at", "actor_user_id", "action", "entity_type", "entity_id", "cycle_code", "before_json", "after_json", "reason")
            SELECT strftime('%Y-%m-%dT%H:%M:%fZ', 'now'), NULL, 'Updated', 'RuleCyclePolicy', CAST("id" AS TEXT), "target_cycle",
                   json_object('id', "id", 'cycle_code', "cycle_code"),
                   json_object('id', "id", 'cycle_code', "target_cycle"),
                   'migration_0026: normalize the rule policy cycle'
            FROM temp."_mig0026_policy_plan"
            WHERE "cycle_code" IS NOT "target_cycle"
              AND ("deleted_at" IS NOT NULL OR "id" = "survivor_id");

            UPDATE "rule_cycle_policies"
            SET "cycle_code" = p."target_cycle"
            FROM temp."_mig0026_policy_plan" p
            WHERE "rule_cycle_policies"."id" = p."id" AND p."cycle_code" IS NOT p."target_cycle";

            DROP TABLE temp."_mig0026_policy_plan";
            DROP TABLE temp."_mig0026_cycle_aliases";

            -- 2d. Seed missing canonical cycles rows if academic/operational rows already reference them prior to LookupSeeder.
            DROP TABLE IF EXISTS temp."_mig0026_needed_cycles";
            CREATE TEMP TABLE temp."_mig0026_needed_cycles" AS
            SELECT DISTINCT "cycle_code" AS "code"
            FROM (
                SELECT "cycle_code" FROM "absences"
                UNION ALL SELECT "cycle_code" FROM "absence_days"
                UNION ALL SELECT "cycle_code" FROM "class_session_status"
                UNION ALL SELECT "cycle_code" FROM "correspondence"
                UNION ALL SELECT "cycle_code" FROM "compensation_tracking"
                UNION ALL SELECT "cycle_code" FROM "import_batches"
                UNION ALL SELECT "cycle_code" FROM "rule_cycle_policies"
                UNION ALL SELECT "cycle_code" FROM "grade_import_batches"
                UNION ALL SELECT "cycle_code" FROM "students"
                UNION ALL SELECT "cycle_code" FROM "grades"
                UNION ALL SELECT "cycle_code" FROM "sections"
                UNION ALL SELECT "cycle_code" FROM "teacher_cycle_affiliations"
                UNION ALL SELECT "cycle_code" FROM "teacher_teaching_assignments"
                UNION ALL SELECT "cycle_code" FROM "user_cycle_access"
                UNION ALL SELECT "cycle_code" FROM "education_levels"
                UNION ALL SELECT "cycle_code" FROM "stream_master"
                UNION ALL SELECT "cycle_code" FROM "subject_aliases"
                UNION ALL SELECT "cycle_code" FROM "cycle_profiles"
                UNION ALL SELECT "cycle_code" FROM "cycle_profile_assignments"
                UNION ALL SELECT "cycle_code" FROM "timetable_data"
            ) refs
            WHERE "cycle_code" IN ('primary', 'secondary_collegial', 'secondary_qualifiant')
              AND NOT EXISTS (SELECT 1 FROM "cycles" c WHERE c."code" = refs."cycle_code");

            INSERT INTO "cycles" ("code", "label_ar", "label_fr", "sort_order", "is_active", "source", "seed_version", "created_at", "updated_at", "deleted_at")
            SELECT n."code",
                   CASE n."code"
                       WHEN 'primary' THEN 'الابتدائي'
                       WHEN 'secondary_collegial' THEN 'الثانوي الإعدادي'
                       WHEN 'secondary_qualifiant' THEN 'الثانوي التأهيلي'
                   END,
                   NULL,
                   CASE n."code"
                       WHEN 'primary' THEN 1
                       WHEN 'secondary_collegial' THEN 2
                       WHEN 'secondary_qualifiant' THEN 3
                   END,
                   1,
                   'official',
                   NULL,
                   strftime('%Y-%m-%dT%H:%M:%fZ', 'now'),
                   strftime('%Y-%m-%dT%H:%M:%fZ', 'now'),
                   NULL
            FROM temp."_mig0026_needed_cycles" n;

            DROP TABLE IF EXISTS temp."_mig0026_needed_cycles";

            -- 2e. Hard-delete unresolvable/invalid cycle rows on required-cycle operational tables.
            INSERT INTO "audit_log" ("utc_at", "actor_user_id", "action", "entity_type", "entity_id", "cycle_code", "before_json", "after_json", "reason")
            SELECT strftime('%Y-%m-%dT%H:%M:%fZ', 'now'), NULL, 'Deleted', 'Absence', CAST("id" AS TEXT), NULL,
                   json_object('id', "id", 'student_id', "student_id", 'student_code', "student_code", 'month', "month", 'school_year', "school_year", 'cycle_code', "cycle_code"),
                   NULL,
                   'migration_0026: hard-delete absence with unresolvable or invalid cycle_code'
            FROM "absences"
            WHERE "cycle_code" IS NULL OR TRIM("cycle_code") = '' OR NOT EXISTS (SELECT 1 FROM "cycles" c WHERE c."code" = "absences"."cycle_code");

            DELETE FROM "absences"
            WHERE "cycle_code" IS NULL OR TRIM("cycle_code") = '' OR NOT EXISTS (SELECT 1 FROM "cycles" c WHERE c."code" = "absences"."cycle_code");

            INSERT INTO "audit_log" ("utc_at", "actor_user_id", "action", "entity_type", "entity_id", "cycle_code", "before_json", "after_json", "reason")
            SELECT strftime('%Y-%m-%dT%H:%M:%fZ', 'now'), NULL, 'Deleted', 'AbsenceDay', CAST("id" AS TEXT), NULL,
                   json_object('id', "id", 'student_id', "student_id", 'student_code', "student_code", 'absence_date', "absence_date", 'school_year', "school_year", 'cycle_code', "cycle_code"),
                   NULL,
                   'migration_0026: hard-delete absence_days row with unresolvable or invalid cycle_code'
            FROM "absence_days"
            WHERE "cycle_code" IS NULL OR TRIM("cycle_code") = '' OR NOT EXISTS (SELECT 1 FROM "cycles" c WHERE c."code" = "absence_days"."cycle_code");

            DELETE FROM "absence_days"
            WHERE "cycle_code" IS NULL OR TRIM("cycle_code") = '' OR NOT EXISTS (SELECT 1 FROM "cycles" c WHERE c."code" = "absence_days"."cycle_code");

            INSERT INTO "audit_log" ("utc_at", "actor_user_id", "action", "entity_type", "entity_id", "cycle_code", "before_json", "after_json", "reason")
            SELECT strftime('%Y-%m-%dT%H:%M:%fZ', 'now'), NULL, 'Deleted', 'ClassSessionStatus', CAST("id" AS TEXT), NULL,
                   json_object('id', "id", 'section', "section", 'session_date', "session_date", 'slot', "slot", 'school_year', "school_year", 'cycle_code', "cycle_code"),
                   NULL,
                   'migration_0026: hard-delete class_session_status row with unresolvable, ambiguous, or invalid cycle_code'
            FROM "class_session_status"
            WHERE "cycle_code" IS NULL OR TRIM("cycle_code") = '' OR NOT EXISTS (SELECT 1 FROM "cycles" c WHERE c."code" = "class_session_status"."cycle_code");

            DELETE FROM "class_session_status"
            WHERE "cycle_code" IS NULL OR TRIM("cycle_code") = '' OR NOT EXISTS (SELECT 1 FROM "cycles" c WHERE c."code" = "class_session_status"."cycle_code");

            INSERT INTO "audit_log" ("utc_at", "actor_user_id", "action", "entity_type", "entity_id", "cycle_code", "before_json", "after_json", "reason")
            SELECT strftime('%Y-%m-%dT%H:%M:%fZ', 'now'), NULL, 'Updated', 'CorrespondenceLetter', CAST("id" AS TEXT), NULL,
                   json_object('id', "id", 'cycle_code', "cycle_code"),
                   json_object('id', "id", 'cycle_code', NULL),
                   'migration_0026: nullify invalid optional cycle_code on correspondence'
            FROM "correspondence"
            WHERE "cycle_code" IS NOT NULL AND (TRIM("cycle_code") = '' OR NOT EXISTS (SELECT 1 FROM "cycles" c WHERE c."code" = "correspondence"."cycle_code"));

            UPDATE "correspondence"
            SET "cycle_code" = NULL
            WHERE "cycle_code" IS NOT NULL AND (TRIM("cycle_code") = '' OR NOT EXISTS (SELECT 1 FROM "cycles" c WHERE c."code" = "correspondence"."cycle_code"));

            INSERT INTO "audit_log" ("utc_at", "actor_user_id", "action", "entity_type", "entity_id", "cycle_code", "before_json", "after_json", "reason")
            SELECT strftime('%Y-%m-%dT%H:%M:%fZ', 'now'), NULL, 'Updated', 'CompensationSession', CAST("id" AS TEXT), NULL,
                   json_object('id', "id", 'cycle_code', "cycle_code"),
                   json_object('id', "id", 'cycle_code', NULL),
                   'migration_0026: nullify invalid optional cycle_code on compensation_tracking'
            FROM "compensation_tracking"
            WHERE "cycle_code" IS NOT NULL AND (TRIM("cycle_code") = '' OR NOT EXISTS (SELECT 1 FROM "cycles" c WHERE c."code" = "compensation_tracking"."cycle_code"));

            UPDATE "compensation_tracking"
            SET "cycle_code" = NULL
            WHERE "cycle_code" IS NOT NULL AND (TRIM("cycle_code") = '' OR NOT EXISTS (SELECT 1 FROM "cycles" c WHERE c."code" = "compensation_tracking"."cycle_code"));

            INSERT INTO "audit_log" ("utc_at", "actor_user_id", "action", "entity_type", "entity_id", "cycle_code", "before_json", "after_json", "reason")
            SELECT strftime('%Y-%m-%dT%H:%M:%fZ', 'now'), NULL, 'Updated', 'ImportBatch', CAST("id" AS TEXT), NULL,
                   json_object('id', "id", 'cycle_code', "cycle_code"),
                   json_object('id', "id", 'cycle_code', NULL),
                   'migration_0026: nullify invalid optional cycle_code on import_batches'
            FROM "import_batches"
            WHERE "cycle_code" IS NOT NULL AND (TRIM("cycle_code") = '' OR NOT EXISTS (SELECT 1 FROM "cycles" c WHERE c."code" = "import_batches"."cycle_code"));

            UPDATE "import_batches"
            SET "cycle_code" = NULL
            WHERE "cycle_code" IS NOT NULL AND (TRIM("cycle_code") = '' OR NOT EXISTS (SELECT 1 FROM "cycles" c WHERE c."code" = "import_batches"."cycle_code"));

            -- 2h. Hard-delete invalid/orphaned rule_cycle_policies and grade_import_batches (clearing referrers first).
            INSERT INTO "audit_log" ("utc_at", "actor_user_id", "action", "entity_type", "entity_id", "cycle_code", "before_json", "after_json", "reason")
            SELECT strftime('%Y-%m-%dT%H:%M:%fZ', 'now'), NULL, 'Deleted', 'RuleCyclePolicy', CAST("id" AS TEXT), NULL,
                   json_object('id', "id", 'rule_set_id', "rule_set_id", 'cycle_code', "cycle_code"),
                   NULL,
                   'migration_0026: hard-delete rule_cycle_policies with missing cycle or rule_set'
            FROM "rule_cycle_policies"
            WHERE NOT EXISTS (SELECT 1 FROM "cycles" c WHERE c."code" = "rule_cycle_policies"."cycle_code")
               OR NOT EXISTS (SELECT 1 FROM "stage_rule_sets" rs WHERE rs."id" = "rule_cycle_policies"."rule_set_id");

            DELETE FROM "rule_cycle_policies"
            WHERE NOT EXISTS (SELECT 1 FROM "cycles" c WHERE c."code" = "rule_cycle_policies"."cycle_code")
               OR NOT EXISTS (SELECT 1 FROM "stage_rule_sets" rs WHERE rs."id" = "rule_cycle_policies"."rule_set_id");

            DROP TABLE IF EXISTS temp."_mig0026_doomed_gib";
            CREATE TEMP TABLE temp."_mig0026_doomed_gib" AS
            SELECT "id", "school_year", "cycle_code", "subject_code", "file_name"
            FROM "grade_import_batches" b
            WHERE NOT EXISTS (SELECT 1 FROM "cycles" c WHERE c."code" = b."cycle_code");

            INSERT INTO "audit_log" ("utc_at", "actor_user_id", "action", "entity_type", "entity_id", "cycle_code", "before_json", "after_json", "reason")
            SELECT strftime('%Y-%m-%dT%H:%M:%fZ', 'now'), NULL, 'Updated', 'GradeRecord', CAST("id" AS TEXT), "cycle_code",
                   json_object('id', "id", 'import_batch_id', "import_batch_id"),
                   json_object('id', "id", 'import_batch_id', NULL),
                   'migration_0026: nullify grades.import_batch_id before removing invalid grade_import_batches'
            FROM "grades"
            WHERE "import_batch_id" IS NOT NULL
              AND ("import_batch_id" IN (SELECT "id" FROM temp."_mig0026_doomed_gib")
                   OR NOT EXISTS (SELECT 1 FROM "grade_import_batches" b WHERE b."id" = "grades"."import_batch_id"));

            UPDATE "grades"
            SET "import_batch_id" = NULL
            WHERE "import_batch_id" IS NOT NULL
              AND ("import_batch_id" IN (SELECT "id" FROM temp."_mig0026_doomed_gib")
                   OR NOT EXISTS (SELECT 1 FROM "grade_import_batches" b WHERE b."id" = "grades"."import_batch_id"));

            INSERT INTO "audit_log" ("utc_at", "actor_user_id", "action", "entity_type", "entity_id", "cycle_code", "before_json", "after_json", "reason")
            SELECT strftime('%Y-%m-%dT%H:%M:%fZ', 'now'), NULL, 'Updated', 'ImportBatch', CAST("id" AS TEXT), "cycle_code",
                   json_object('id', "id", 'grade_batch_id', "grade_batch_id"),
                   json_object('id', "id", 'grade_batch_id', NULL),
                   'migration_0026: nullify orphaned or invalid import_batches.grade_batch_id'
            FROM "import_batches"
            WHERE "grade_batch_id" IS NOT NULL
              AND ("grade_batch_id" IN (SELECT "id" FROM temp."_mig0026_doomed_gib")
                   OR NOT EXISTS (SELECT 1 FROM "grade_import_batches" b WHERE b."id" = "import_batches"."grade_batch_id"));

            UPDATE "import_batches"
            SET "grade_batch_id" = NULL
            WHERE "grade_batch_id" IS NOT NULL
              AND ("grade_batch_id" IN (SELECT "id" FROM temp."_mig0026_doomed_gib")
                   OR NOT EXISTS (SELECT 1 FROM "grade_import_batches" b WHERE b."id" = "import_batches"."grade_batch_id"));

            -- 3. Hard-delete orphaned grade_import_changes and changes belonging to doomed grade_import_batches.
            INSERT INTO "audit_log" ("utc_at", "actor_user_id", "action", "entity_type", "entity_id", "cycle_code", "before_json", "after_json", "reason")
            SELECT strftime('%Y-%m-%dT%H:%M:%fZ', 'now'), NULL, 'Deleted', 'GradeImportChange', CAST("id" AS TEXT), NULL,
                   json_object('id', "id", 'batch_id', "batch_id", 'grade_id', "grade_id", 'action', "action"),
                   NULL,
                   'migration_0026: hard-delete orphaned or invalid-batch grade_import_changes'
            FROM "grade_import_changes"
            WHERE "batch_id" IN (SELECT "id" FROM temp."_mig0026_doomed_gib")
               OR NOT EXISTS (SELECT 1 FROM "grade_import_batches" b WHERE b."id" = "grade_import_changes"."batch_id")
               OR NOT EXISTS (SELECT 1 FROM "grades" g WHERE g."id" = "grade_import_changes"."grade_id");

            DELETE FROM "grade_import_changes"
            WHERE "batch_id" IN (SELECT "id" FROM temp."_mig0026_doomed_gib")
               OR NOT EXISTS (SELECT 1 FROM "grade_import_batches" b WHERE b."id" = "grade_import_changes"."batch_id")
               OR NOT EXISTS (SELECT 1 FROM "grades" g WHERE g."id" = "grade_import_changes"."grade_id");

            INSERT INTO "audit_log" ("utc_at", "actor_user_id", "action", "entity_type", "entity_id", "cycle_code", "before_json", "after_json", "reason")
            SELECT strftime('%Y-%m-%dT%H:%M:%fZ', 'now'), NULL, 'Deleted', 'GradeImportBatch', CAST("id" AS TEXT), NULL,
                   json_object('id', "id", 'school_year', "school_year", 'cycle_code', "cycle_code", 'subject_code', "subject_code", 'file_name', "file_name"),
                   NULL,
                   'migration_0026: hard-delete grade_import_batches with missing cycle'
            FROM temp."_mig0026_doomed_gib";

            DELETE FROM "grade_import_batches"
            WHERE "id" IN (SELECT "id" FROM temp."_mig0026_doomed_gib");

            DROP TABLE IF EXISTS temp."_mig0026_doomed_gib";

            -- Hard-delete orphaned login_attempts.
            INSERT INTO "audit_log" ("utc_at", "actor_user_id", "action", "entity_type", "entity_id", "cycle_code", "before_json", "after_json", "reason")
            SELECT strftime('%Y-%m-%dT%H:%M:%fZ', 'now'), NULL, 'Deleted', 'LoginAttemptRow', CAST("user_id" AS TEXT), NULL,
                   json_object('user_id', "user_id", 'attempts', "attempts", 'locked_until_ms', "locked_until_ms", 'updated_at_ms', "updated_at_ms"),
                   NULL,
                   'migration_0026: hard-delete orphaned login_attempts row without parent user'
            FROM "login_attempts"
            WHERE NOT EXISTS (SELECT 1 FROM "users" u WHERE u."id" = "login_attempts"."user_id");

            DELETE FROM "login_attempts"
            WHERE NOT EXISTS (SELECT 1 FROM "users" u WHERE u."id" = "login_attempts"."user_id");

            -- Nullify orphaned optional FKs checked by full composite pair.
            INSERT INTO "audit_log" ("utc_at", "actor_user_id", "action", "entity_type", "entity_id", "cycle_code", "before_json", "after_json", "reason")
            SELECT strftime('%Y-%m-%dT%H:%M:%fZ', 'now'), NULL, 'Updated', 'GradeRecord', CAST("id" AS TEXT), "cycle_code",
                   json_object('id', "id", 'student_id', "student_id", 'school_year', "school_year"),
                   json_object('id', "id", 'student_id', NULL, 'school_year', "school_year"),
                   'migration_0026: nullify orphaned grades.(student_id, school_year)'
            FROM "grades"
            WHERE "student_id" IS NOT NULL
              AND NOT EXISTS (SELECT 1 FROM "students" s WHERE s."id" = "grades"."student_id" AND s."school_year" = "grades"."school_year");

            UPDATE "grades"
            SET "student_id" = NULL
            WHERE "student_id" IS NOT NULL
              AND NOT EXISTS (SELECT 1 FROM "students" s WHERE s."id" = "grades"."student_id" AND s."school_year" = "grades"."school_year");

            INSERT INTO "audit_log" ("utc_at", "actor_user_id", "action", "entity_type", "entity_id", "cycle_code", "before_json", "after_json", "reason")
            SELECT strftime('%Y-%m-%dT%H:%M:%fZ', 'now'), NULL, 'Updated', 'GradeRecord', CAST("id" AS TEXT), "cycle_code",
                   json_object('id', "id", 'teacher_id', "teacher_id", 'school_year', "school_year"),
                   json_object('id', "id", 'teacher_id', NULL, 'school_year', "school_year"),
                   'migration_0026: nullify orphaned grades.(teacher_id, school_year)'
            FROM "grades"
            WHERE "teacher_id" IS NOT NULL
              AND NOT EXISTS (SELECT 1 FROM "teachers" t WHERE t."id" = "grades"."teacher_id" AND t."school_year" = "grades"."school_year");

            UPDATE "grades"
            SET "teacher_id" = NULL
            WHERE "teacher_id" IS NOT NULL
              AND NOT EXISTS (SELECT 1 FROM "teachers" t WHERE t."id" = "grades"."teacher_id" AND t."school_year" = "grades"."school_year");

            INSERT INTO "audit_log" ("utc_at", "actor_user_id", "action", "entity_type", "entity_id", "cycle_code", "before_json", "after_json", "reason")
            SELECT strftime('%Y-%m-%dT%H:%M:%fZ', 'now'), NULL, 'Updated', 'StaffAttendanceRecord', CAST("id" AS TEXT), NULL,
                   json_object('id', "id", 'teacher_id', "teacher_id", 'school_year', "school_year"),
                   json_object('id', "id", 'teacher_id', NULL, 'school_year', "school_year"),
                   'migration_0026: nullify orphaned staff_attendance.(teacher_id, school_year)'
            FROM "staff_attendance"
            WHERE "teacher_id" IS NOT NULL
              AND NOT EXISTS (SELECT 1 FROM "teachers" t WHERE t."id" = "staff_attendance"."teacher_id" AND t."school_year" = "staff_attendance"."school_year");

            UPDATE "staff_attendance"
            SET "teacher_id" = NULL
            WHERE "teacher_id" IS NOT NULL
              AND NOT EXISTS (SELECT 1 FROM "teachers" t WHERE t."id" = "staff_attendance"."teacher_id" AND t."school_year" = "staff_attendance"."school_year");

            INSERT INTO "audit_log" ("utc_at", "actor_user_id", "action", "entity_type", "entity_id", "cycle_code", "before_json", "after_json", "reason")
            SELECT strftime('%Y-%m-%dT%H:%M:%fZ', 'now'), NULL, 'Updated', 'CompensationSession', CAST("id" AS TEXT), "cycle_code",
                   json_object('id', "id", 'teacher_id', "teacher_id", 'school_year', "school_year"),
                   json_object('id', "id", 'teacher_id', NULL, 'school_year', "school_year"),
                   'migration_0026: nullify orphaned compensation_tracking.(teacher_id, school_year)'
            FROM "compensation_tracking"
            WHERE "teacher_id" IS NOT NULL
              AND NOT EXISTS (SELECT 1 FROM "teachers" t WHERE t."id" = "compensation_tracking"."teacher_id" AND t."school_year" = "compensation_tracking"."school_year");

            UPDATE "compensation_tracking"
            SET "teacher_id" = NULL
            WHERE "teacher_id" IS NOT NULL
              AND NOT EXISTS (SELECT 1 FROM "teachers" t WHERE t."id" = "compensation_tracking"."teacher_id" AND t."school_year" = "compensation_tracking"."school_year");

            -- 4. Reconcile cross-year child mismatches on non-nullable composite FKs across all 8 annual child tables.

            -- 4a. teacher_profile_details (evict dependent teacher_qualifications / teacher_service_history before deleting doomed rows)
            DROP TABLE IF EXISTS temp."_mig0026_tpd_plan";
            CREATE TEMP TABLE temp."_mig0026_tpd_plan" AS
            SELECT d."id",
                   d."teacher_id",
                   d."school_year" AS "old_school_year",
                   t."school_year" AS "target_school_year",
                   CASE
                       WHEN t."id" IS NULL THEN 'delete'
                       WHEN t."school_year" = d."school_year" THEN 'keep'
                       WHEN d."deleted_at" IS NOT NULL THEN 'align'
                       WHEN NOT EXISTS (
                           SELECT 1 FROM "teacher_profile_details" e
                           WHERE e."teacher_id" = d."teacher_id" AND e."school_year" = t."school_year" AND e."deleted_at" IS NULL
                       ) AND NOT EXISTS (
                           SELECT 1 FROM "teacher_profile_details" d2
                           WHERE d2."teacher_id" = d."teacher_id" AND d2."school_year" <> t."school_year" AND d2."deleted_at" IS NULL AND d2."id" < d."id"
                       ) THEN 'align'
                       ELSE 'delete'
                   END AS "action_kind"
            FROM "teacher_profile_details" d
            LEFT JOIN "teachers" t ON t."id" = d."teacher_id"
            WHERE t."id" IS NULL OR t."school_year" <> d."school_year";

            INSERT INTO "audit_log" ("utc_at", "actor_user_id", "action", "entity_type", "entity_id", "cycle_code", "before_json", "after_json", "reason")
            SELECT strftime('%Y-%m-%dT%H:%M:%fZ', 'now'), NULL, 'Deleted', 'TeacherQualification', CAST(q."id" AS TEXT), NULL,
                   json_object('id', q."id", 'teacher_profile_details_id', q."teacher_profile_details_id", 'kind', q."kind"),
                   NULL,
                   'migration_0026: hard-delete dependent teacher_qualifications before evicting conflicting teacher_profile_details'
            FROM "teacher_qualifications" q
            WHERE q."teacher_profile_details_id" IN (SELECT "id" FROM temp."_mig0026_tpd_plan" WHERE "action_kind" = 'delete');

            DELETE FROM "teacher_qualifications"
            WHERE "teacher_profile_details_id" IN (SELECT "id" FROM temp."_mig0026_tpd_plan" WHERE "action_kind" = 'delete');

            INSERT INTO "audit_log" ("utc_at", "actor_user_id", "action", "entity_type", "entity_id", "cycle_code", "before_json", "after_json", "reason")
            SELECT strftime('%Y-%m-%dT%H:%M:%fZ', 'now'), NULL, 'Deleted', 'TeacherPostingRecord', CAST(h."id" AS TEXT), NULL,
                   json_object('id', h."id", 'teacher_profile_details_id', h."teacher_profile_details_id", 'task', h."task"),
                   NULL,
                   'migration_0026: hard-delete dependent teacher_service_history before evicting conflicting teacher_profile_details'
            FROM "teacher_service_history" h
            WHERE h."teacher_profile_details_id" IN (SELECT "id" FROM temp."_mig0026_tpd_plan" WHERE "action_kind" = 'delete');

            DELETE FROM "teacher_service_history"
            WHERE "teacher_profile_details_id" IN (SELECT "id" FROM temp."_mig0026_tpd_plan" WHERE "action_kind" = 'delete');

            INSERT INTO "audit_log" ("utc_at", "actor_user_id", "action", "entity_type", "entity_id", "cycle_code", "before_json", "after_json", "reason")
            SELECT strftime('%Y-%m-%dT%H:%M:%fZ', 'now'), NULL, 'Deleted', 'TeacherProfileDetails', CAST("id" AS TEXT), NULL,
                   json_object('id', "id", 'teacher_id', "teacher_id", 'school_year', "old_school_year", 'parent_school_year', "target_school_year"),
                   NULL,
                   'migration_0026: hard-delete unalignable or orphaned teacher_profile_details'
            FROM temp."_mig0026_tpd_plan"
            WHERE "action_kind" = 'delete';

            DELETE FROM "teacher_profile_details"
            WHERE "id" IN (SELECT "id" FROM temp."_mig0026_tpd_plan" WHERE "action_kind" = 'delete');

            INSERT INTO "audit_log" ("utc_at", "actor_user_id", "action", "entity_type", "entity_id", "cycle_code", "before_json", "after_json", "reason")
            SELECT strftime('%Y-%m-%dT%H:%M:%fZ', 'now'), NULL, 'Updated', 'TeacherProfileDetails', CAST("id" AS TEXT), NULL,
                   json_object('id', "id", 'teacher_id', "teacher_id", 'school_year', "old_school_year"),
                   json_object('id', "id", 'teacher_id', "teacher_id", 'school_year', "target_school_year"),
                   'migration_0026: align teacher_profile_details.school_year to parent teacher'
            FROM temp."_mig0026_tpd_plan"
            WHERE "action_kind" = 'align';

            UPDATE "teacher_profile_details"
            SET "school_year" = (SELECT p."target_school_year" FROM temp."_mig0026_tpd_plan" p WHERE p."id" = "teacher_profile_details"."id")
            WHERE "id" IN (SELECT "id" FROM temp."_mig0026_tpd_plan" WHERE "action_kind" = 'align');

            DROP TABLE IF EXISTS temp."_mig0026_tpd_plan";

            -- 4b. teacher_aliases
            DROP TABLE IF EXISTS temp."_mig0026_ta_plan";
            CREATE TEMP TABLE temp."_mig0026_ta_plan" AS
            SELECT a."id",
                   a."teacher_id",
                   a."school_year" AS "old_school_year",
                   t."school_year" AS "target_school_year",
                   a."alias_normalized",
                   CASE
                       WHEN t."id" IS NULL THEN 'delete'
                       WHEN t."school_year" = a."school_year" THEN 'keep'
                       WHEN a."deleted_at" IS NOT NULL THEN 'align'
                       WHEN NOT EXISTS (
                           SELECT 1 FROM "teacher_aliases" e
                           WHERE e."teacher_id" = a."teacher_id" AND e."school_year" = t."school_year" AND e."alias_normalized" = a."alias_normalized" AND e."deleted_at" IS NULL
                       ) AND NOT EXISTS (
                           SELECT 1 FROM "teacher_aliases" a2
                           WHERE a2."teacher_id" = a."teacher_id" AND a2."school_year" <> t."school_year" AND a2."alias_normalized" = a."alias_normalized" AND a2."deleted_at" IS NULL AND a2."id" < a."id"
                       ) THEN 'align'
                       ELSE 'delete'
                   END AS "action_kind"
            FROM "teacher_aliases" a
            LEFT JOIN "teachers" t ON t."id" = a."teacher_id"
            WHERE t."id" IS NULL OR t."school_year" <> a."school_year";

            INSERT INTO "audit_log" ("utc_at", "actor_user_id", "action", "entity_type", "entity_id", "cycle_code", "before_json", "after_json", "reason")
            SELECT strftime('%Y-%m-%dT%H:%M:%fZ', 'now'), NULL, 'Deleted', 'TeacherAlias', CAST("id" AS TEXT), NULL,
                   json_object('id', "id", 'teacher_id', "teacher_id", 'school_year', "old_school_year", 'alias_normalized', "alias_normalized", 'parent_school_year', "target_school_year"),
                   NULL,
                   'migration_0026: hard-delete unalignable or orphaned teacher_aliases'
            FROM temp."_mig0026_ta_plan"
            WHERE "action_kind" = 'delete';

            DELETE FROM "teacher_aliases"
            WHERE "id" IN (SELECT "id" FROM temp."_mig0026_ta_plan" WHERE "action_kind" = 'delete');

            INSERT INTO "audit_log" ("utc_at", "actor_user_id", "action", "entity_type", "entity_id", "cycle_code", "before_json", "after_json", "reason")
            SELECT strftime('%Y-%m-%dT%H:%M:%fZ', 'now'), NULL, 'Updated', 'TeacherAlias', CAST("id" AS TEXT), NULL,
                   json_object('id', "id", 'teacher_id', "teacher_id", 'school_year', "old_school_year", 'alias_normalized', "alias_normalized"),
                   json_object('id', "id", 'teacher_id', "teacher_id", 'school_year', "target_school_year", 'alias_normalized', "alias_normalized"),
                   'migration_0026: align teacher_aliases.school_year to parent teacher'
            FROM temp."_mig0026_ta_plan"
            WHERE "action_kind" = 'align';

            UPDATE "teacher_aliases"
            SET "school_year" = (SELECT p."target_school_year" FROM temp."_mig0026_ta_plan" p WHERE p."id" = "teacher_aliases"."id")
            WHERE "id" IN (SELECT "id" FROM temp."_mig0026_ta_plan" WHERE "action_kind" = 'align');

            DROP TABLE IF EXISTS temp."_mig0026_ta_plan";

            -- 4c. teacher_cycle_affiliations
            DROP TABLE IF EXISTS temp."_mig0026_tca_plan";
            CREATE TEMP TABLE temp."_mig0026_tca_plan" AS
            SELECT a."id",
                   a."teacher_id",
                   a."school_year" AS "old_school_year",
                   t."school_year" AS "target_school_year",
                   a."cycle_code",
                   CASE
                       WHEN t."id" IS NULL THEN 'delete'
                       WHEN t."school_year" = a."school_year" THEN 'keep'
                       WHEN NOT EXISTS (
                           SELECT 1 FROM "teacher_cycle_affiliations" e
                           WHERE e."teacher_id" = a."teacher_id" AND e."school_year" = t."school_year" AND e."cycle_code" = a."cycle_code"
                       ) AND NOT EXISTS (
                           SELECT 1 FROM "teacher_cycle_affiliations" a2
                           WHERE a2."teacher_id" = a."teacher_id" AND a2."school_year" <> t."school_year" AND a2."cycle_code" = a."cycle_code" AND a2."id" < a."id"
                       ) THEN 'align'
                       ELSE 'delete'
                   END AS "action_kind"
            FROM "teacher_cycle_affiliations" a
            LEFT JOIN "teachers" t ON t."id" = a."teacher_id"
            WHERE t."id" IS NULL OR t."school_year" <> a."school_year";

            INSERT INTO "audit_log" ("utc_at", "actor_user_id", "action", "entity_type", "entity_id", "cycle_code", "before_json", "after_json", "reason")
            SELECT strftime('%Y-%m-%dT%H:%M:%fZ', 'now'), NULL, 'Deleted', 'TeacherCycleAffiliation', CAST("id" AS TEXT), "cycle_code",
                   json_object('id', "id", 'teacher_id', "teacher_id", 'school_year', "old_school_year", 'cycle_code', "cycle_code", 'parent_school_year', "target_school_year"),
                   NULL,
                   'migration_0026: hard-delete unalignable or orphaned teacher_cycle_affiliations'
            FROM temp."_mig0026_tca_plan"
            WHERE "action_kind" = 'delete';

            DELETE FROM "teacher_cycle_affiliations"
            WHERE "id" IN (SELECT "id" FROM temp."_mig0026_tca_plan" WHERE "action_kind" = 'delete');

            INSERT INTO "audit_log" ("utc_at", "actor_user_id", "action", "entity_type", "entity_id", "cycle_code", "before_json", "after_json", "reason")
            SELECT strftime('%Y-%m-%dT%H:%M:%fZ', 'now'), NULL, 'Updated', 'TeacherCycleAffiliation', CAST("id" AS TEXT), "cycle_code",
                   json_object('id', "id", 'teacher_id', "teacher_id", 'school_year', "old_school_year", 'cycle_code', "cycle_code"),
                   json_object('id', "id", 'teacher_id', "teacher_id", 'school_year', "target_school_year", 'cycle_code', "cycle_code"),
                   'migration_0026: align teacher_cycle_affiliations.school_year to parent teacher'
            FROM temp."_mig0026_tca_plan"
            WHERE "action_kind" = 'align';

            UPDATE "teacher_cycle_affiliations"
            SET "school_year" = (SELECT p."target_school_year" FROM temp."_mig0026_tca_plan" p WHERE p."id" = "teacher_cycle_affiliations"."id")
            WHERE "id" IN (SELECT "id" FROM temp."_mig0026_tca_plan" WHERE "action_kind" = 'align');

            DROP TABLE IF EXISTS temp."_mig0026_tca_plan";

            -- 4d. teacher_teaching_assignments
            DROP TABLE IF EXISTS temp."_mig0026_tta_plan";
            CREATE TEMP TABLE temp."_mig0026_tta_plan" AS
            SELECT a."id",
                   a."teacher_id",
                   a."school_year" AS "old_school_year",
                   t."school_year" AS "target_school_year",
                   a."cycle_code",
                   a."level_code",
                   a."section",
                   a."subject_code",
                   CASE
                       WHEN t."id" IS NULL THEN 'delete'
                       WHEN t."school_year" = a."school_year" THEN 'keep'
                       WHEN (a."section" IS NULL OR EXISTS (
                           SELECT 1 FROM "sections" s
                           WHERE s."section_code" = a."section" AND s."cycle_code" = a."cycle_code" AND s."school_year" = t."school_year"
                       ))
                       AND NOT EXISTS (
                           SELECT 1 FROM "teacher_teaching_assignments" e
                           WHERE e."teacher_id" = a."teacher_id"
                             AND e."school_year" = t."school_year"
                             AND e."cycle_code" = a."cycle_code"
                             AND IFNULL(e."level_code", char(0)) = IFNULL(a."level_code", char(0))
                             AND IFNULL(e."section", char(0)) = IFNULL(a."section", char(0))
                             AND IFNULL(e."subject_code", char(0)) = IFNULL(a."subject_code", char(0))
                       )
                       AND NOT EXISTS (
                           SELECT 1 FROM "teacher_teaching_assignments" a2
                           WHERE a2."teacher_id" = a."teacher_id"
                             AND a2."school_year" <> t."school_year"
                             AND a2."cycle_code" = a."cycle_code"
                             AND IFNULL(a2."level_code", char(0)) = IFNULL(a."level_code", char(0))
                             AND IFNULL(a2."section", char(0)) = IFNULL(a."section", char(0))
                             AND IFNULL(a2."subject_code", char(0)) = IFNULL(a."subject_code", char(0))
                             AND a2."id" < a."id"
                       ) THEN 'align'
                       ELSE 'delete'
                   END AS "action_kind"
            FROM "teacher_teaching_assignments" a
            LEFT JOIN "teachers" t ON t."id" = a."teacher_id"
            WHERE t."id" IS NULL OR t."school_year" <> a."school_year";

            INSERT INTO "audit_log" ("utc_at", "actor_user_id", "action", "entity_type", "entity_id", "cycle_code", "before_json", "after_json", "reason")
            SELECT strftime('%Y-%m-%dT%H:%M:%fZ', 'now'), NULL, 'Deleted', 'TeacherTeachingAssignment', CAST("id" AS TEXT), "cycle_code",
                   json_object('id', "id", 'teacher_id', "teacher_id", 'school_year', "old_school_year", 'cycle_code', "cycle_code", 'level_code', "level_code", 'section', "section", 'subject_code', "subject_code", 'parent_school_year', "target_school_year"),
                   NULL,
                   'migration_0026: hard-delete unalignable or orphaned teacher_teaching_assignments'
            FROM temp."_mig0026_tta_plan"
            WHERE "action_kind" = 'delete';

            DELETE FROM "teacher_teaching_assignments"
            WHERE "id" IN (SELECT "id" FROM temp."_mig0026_tta_plan" WHERE "action_kind" = 'delete');

            INSERT INTO "audit_log" ("utc_at", "actor_user_id", "action", "entity_type", "entity_id", "cycle_code", "before_json", "after_json", "reason")
            SELECT strftime('%Y-%m-%dT%H:%M:%fZ', 'now'), NULL, 'Updated', 'TeacherTeachingAssignment', CAST("id" AS TEXT), "cycle_code",
                   json_object('id', "id", 'teacher_id', "teacher_id", 'school_year', "old_school_year", 'cycle_code', "cycle_code", 'level_code', "level_code", 'section', "section", 'subject_code', "subject_code"),
                   json_object('id', "id", 'teacher_id', "teacher_id", 'school_year', "target_school_year", 'cycle_code', "cycle_code", 'level_code', "level_code", 'section', "section", 'subject_code', "subject_code"),
                   'migration_0026: align teacher_teaching_assignments.school_year to parent teacher'
            FROM temp."_mig0026_tta_plan"
            WHERE "action_kind" = 'align';

            UPDATE "teacher_teaching_assignments"
            SET "school_year" = (SELECT p."target_school_year" FROM temp."_mig0026_tta_plan" p WHERE p."id" = "teacher_teaching_assignments"."id")
            WHERE "id" IN (SELECT "id" FROM temp."_mig0026_tta_plan" WHERE "action_kind" = 'align');

            DROP TABLE IF EXISTS temp."_mig0026_tta_plan";

            -- 4e. student_files
            DROP TABLE IF EXISTS temp."_mig0026_sf_plan";
            CREATE TEMP TABLE temp."_mig0026_sf_plan" AS
            SELECT f."id",
                   f."student_id",
                   f."doc_key",
                   f."school_year" AS "old_school_year",
                   s."school_year" AS "target_school_year",
                   f."cycle_code",
                   CASE
                       WHEN s."id" IS NULL THEN 'delete'
                       WHEN s."school_year" = f."school_year" THEN 'keep'
                       WHEN f."deleted_at" IS NOT NULL THEN 'align'
                       WHEN NOT EXISTS (
                           SELECT 1 FROM "student_files" e
                           WHERE e."student_id" = f."student_id" AND e."doc_key" = f."doc_key" AND e."school_year" = s."school_year" AND e."deleted_at" IS NULL
                       ) AND NOT EXISTS (
                           SELECT 1 FROM "student_files" f2
                           WHERE f2."student_id" = f."student_id" AND f2."doc_key" = f."doc_key" AND f2."school_year" <> s."school_year" AND f2."deleted_at" IS NULL AND f2."id" < f."id"
                       ) THEN 'align'
                       ELSE 'delete'
                   END AS "action_kind"
            FROM "student_files" f
            LEFT JOIN "students" s ON s."id" = f."student_id"
            WHERE s."id" IS NULL OR s."school_year" <> f."school_year";

            INSERT INTO "audit_log" ("utc_at", "actor_user_id", "action", "entity_type", "entity_id", "cycle_code", "before_json", "after_json", "reason")
            SELECT strftime('%Y-%m-%dT%H:%M:%fZ', 'now'), NULL, 'Deleted', 'StudentFile', CAST("id" AS TEXT), "cycle_code",
                   json_object('id', "id", 'student_id', "student_id", 'doc_key', "doc_key", 'school_year', "old_school_year", 'parent_school_year', "target_school_year"),
                   NULL,
                   'migration_0026: hard-delete unalignable or orphaned student_files'
            FROM temp."_mig0026_sf_plan"
            WHERE "action_kind" = 'delete';

            DELETE FROM "student_files"
            WHERE "id" IN (SELECT "id" FROM temp."_mig0026_sf_plan" WHERE "action_kind" = 'delete');

            INSERT INTO "audit_log" ("utc_at", "actor_user_id", "action", "entity_type", "entity_id", "cycle_code", "before_json", "after_json", "reason")
            SELECT strftime('%Y-%m-%dT%H:%M:%fZ', 'now'), NULL, 'Updated', 'StudentFile', CAST("id" AS TEXT), "cycle_code",
                   json_object('id', "id", 'student_id', "student_id", 'doc_key', "doc_key", 'school_year', "old_school_year"),
                   json_object('id', "id", 'student_id', "student_id", 'doc_key', "doc_key", 'school_year', "target_school_year"),
                   'migration_0026: align student_files.school_year to parent student'
            FROM temp."_mig0026_sf_plan"
            WHERE "action_kind" = 'align';

            UPDATE "student_files"
            SET "school_year" = (SELECT p."target_school_year" FROM temp."_mig0026_sf_plan" p WHERE p."id" = "student_files"."id")
            WHERE "id" IN (SELECT "id" FROM temp."_mig0026_sf_plan" WHERE "action_kind" = 'align');

            DROP TABLE IF EXISTS temp."_mig0026_sf_plan";

            -- 4f. student_movements (no unique index; align whenever parent exists, delete if orphaned)
            INSERT INTO "audit_log" ("utc_at", "actor_user_id", "action", "entity_type", "entity_id", "cycle_code", "before_json", "after_json", "reason")
            SELECT strftime('%Y-%m-%dT%H:%M:%fZ', 'now'), NULL, 'Deleted', 'StudentMovement', CAST("id" AS TEXT), "cycle_code",
                   json_object('id', "id", 'student_id', "student_id", 'school_year', "school_year", 'movement_type', "movement_type"),
                   NULL,
                   'migration_0026: hard-delete orphaned student_movements'
            FROM "student_movements" m
            WHERE NOT EXISTS (SELECT 1 FROM "students" s WHERE s."id" = m."student_id");

            DELETE FROM "student_movements"
            WHERE NOT EXISTS (SELECT 1 FROM "students" s WHERE s."id" = "student_movements"."student_id");

            INSERT INTO "audit_log" ("utc_at", "actor_user_id", "action", "entity_type", "entity_id", "cycle_code", "before_json", "after_json", "reason")
            SELECT strftime('%Y-%m-%dT%H:%M:%fZ', 'now'), NULL, 'Updated', 'StudentMovement', CAST(m."id" AS TEXT), m."cycle_code",
                   json_object('id', m."id", 'student_id', m."student_id", 'school_year', m."school_year"),
                   json_object('id', m."id", 'student_id', m."student_id", 'school_year', s."school_year"),
                   'migration_0026: align student_movements.school_year to parent student'
            FROM "student_movements" m
            JOIN "students" s ON s."id" = m."student_id"
            WHERE m."school_year" IS DISTINCT FROM s."school_year";

            UPDATE "student_movements"
            SET "school_year" = (SELECT s."school_year" FROM "students" s WHERE s."id" = "student_movements"."student_id")
            WHERE EXISTS (
                SELECT 1 FROM "students" s
                WHERE s."id" = "student_movements"."student_id"
                  AND s."school_year" IS DISTINCT FROM "student_movements"."school_year"
            );

            -- A swap has distinct final keys but can collide mid-update. The rebuild recreates
            -- these indexes within the same transaction after all years have been aligned.
            DROP INDEX IF EXISTS main."IX_student_profile_data_student_code_tab_key_school_year";
            DROP INDEX IF EXISTS main."IX_student_risk_snapshot_student_code_school_year";

            -- 4g. student_profile_data (NEVER include redacted data_json in audit_log)
            DROP TABLE IF EXISTS temp."_mig0026_spd_plan";
            CREATE TEMP TABLE "_mig0026_spd_plan" AS
            WITH projected AS (
                SELECT p."id", p."student_id", p."student_code", p."tab_key", p."cycle_code", p."deleted_at",
                       p."school_year" AS "old_school_year", s."school_year" AS "target_school_year"
                FROM "student_profile_data" p
                LEFT JOIN "students" s ON s."id" = p."student_id"
            ),
            ranked AS (
                SELECT *,
                       FIRST_VALUE("id") OVER (
                           PARTITION BY "student_code", "tab_key", "target_school_year"
                           ORDER BY ("deleted_at" IS NULL) DESC, ("old_school_year" = "target_school_year") DESC, "id"
                       ) AS "survivor_id"
                FROM projected
            )
            SELECT *,
                   CASE
                       WHEN "target_school_year" IS NULL THEN 'delete'
                       WHEN "deleted_at" IS NULL AND "id" <> "survivor_id" THEN 'delete'
                       ELSE 'align'
                   END AS "action_kind"
            FROM ranked
            WHERE "old_school_year" IS NOT "target_school_year";

            INSERT INTO "audit_log" ("utc_at", "actor_user_id", "action", "entity_type", "entity_id", "cycle_code", "before_json", "after_json", "reason")
            SELECT strftime('%Y-%m-%dT%H:%M:%fZ', 'now'), NULL, 'Deleted', 'StudentProfileData', CAST("id" AS TEXT), "cycle_code",
                   json_object('id', "id", 'student_id', "student_id", 'student_code', "student_code", 'tab_key', "tab_key", 'school_year', "old_school_year", 'parent_school_year', "target_school_year"),
                   NULL,
                   'migration_0026: hard-delete unalignable or orphaned student_profile_data'
            FROM temp."_mig0026_spd_plan"
            WHERE "action_kind" = 'delete';

            DELETE FROM "student_profile_data"
            WHERE "id" IN (SELECT "id" FROM temp."_mig0026_spd_plan" WHERE "action_kind" = 'delete');

            INSERT INTO "audit_log" ("utc_at", "actor_user_id", "action", "entity_type", "entity_id", "cycle_code", "before_json", "after_json", "reason")
            SELECT strftime('%Y-%m-%dT%H:%M:%fZ', 'now'), NULL, 'Updated', 'StudentProfileData', CAST("id" AS TEXT), "cycle_code",
                   json_object('id', "id", 'student_id', "student_id", 'student_code', "student_code", 'tab_key', "tab_key", 'school_year', "old_school_year"),
                   json_object('id', "id", 'student_id', "student_id", 'student_code', "student_code", 'tab_key', "tab_key", 'school_year', "target_school_year"),
                   'migration_0026: align student_profile_data.school_year to parent student'
            FROM temp."_mig0026_spd_plan"
            WHERE "action_kind" = 'align';

            UPDATE "student_profile_data"
            SET "school_year" = (SELECT p."target_school_year" FROM temp."_mig0026_spd_plan" p WHERE p."id" = "student_profile_data"."id")
            WHERE "id" IN (SELECT "id" FROM temp."_mig0026_spd_plan" WHERE "action_kind" = 'align');

            DROP TABLE IF EXISTS temp."_mig0026_spd_plan";

            -- 4h. student_risk_snapshot
            DROP TABLE IF EXISTS temp."_mig0026_srs_plan";
            CREATE TEMP TABLE "_mig0026_srs_plan" AS
            WITH projected AS (
                SELECT p."id", p."student_id", p."student_code", p."deleted_at",
                       p."school_year" AS "old_school_year", s."school_year" AS "target_school_year"
                FROM "student_risk_snapshot" p
                LEFT JOIN "students" s ON s."id" = p."student_id"
            ),
            ranked AS (
                SELECT *,
                       FIRST_VALUE("id") OVER (
                           PARTITION BY "student_code", "target_school_year"
                           ORDER BY ("deleted_at" IS NULL) DESC, ("old_school_year" = "target_school_year") DESC, "id"
                       ) AS "survivor_id"
                FROM projected
            )
            SELECT *,
                   CASE
                       WHEN "target_school_year" IS NULL THEN 'delete'
                       WHEN "deleted_at" IS NULL AND "id" <> "survivor_id" THEN 'delete'
                       ELSE 'align'
                   END AS "action_kind"
            FROM ranked
            WHERE "old_school_year" IS NOT "target_school_year";

            INSERT INTO "audit_log" ("utc_at", "actor_user_id", "action", "entity_type", "entity_id", "cycle_code", "before_json", "after_json", "reason")
            SELECT strftime('%Y-%m-%dT%H:%M:%fZ', 'now'), NULL, 'Deleted', 'StudentRiskSnapshot', CAST("id" AS TEXT), NULL,
                   json_object('id', "id", 'student_id', "student_id", 'student_code', "student_code", 'school_year', "old_school_year", 'parent_school_year', "target_school_year"),
                   NULL,
                   'migration_0026: hard-delete unalignable or orphaned student_risk_snapshot'
            FROM temp."_mig0026_srs_plan"
            WHERE "action_kind" = 'delete';

            DELETE FROM "student_risk_snapshot"
            WHERE "id" IN (SELECT "id" FROM temp."_mig0026_srs_plan" WHERE "action_kind" = 'delete');

            INSERT INTO "audit_log" ("utc_at", "actor_user_id", "action", "entity_type", "entity_id", "cycle_code", "before_json", "after_json", "reason")
            SELECT strftime('%Y-%m-%dT%H:%M:%fZ', 'now'), NULL, 'Updated', 'StudentRiskSnapshot', CAST("id" AS TEXT), NULL,
                   json_object('id', "id", 'student_id', "student_id", 'student_code', "student_code", 'school_year', "old_school_year"),
                   json_object('id', "id", 'student_id', "student_id", 'student_code', "student_code", 'school_year', "target_school_year"),
                   'migration_0026: align student_risk_snapshot.school_year to parent student'
            FROM temp."_mig0026_srs_plan"
            WHERE "action_kind" = 'align';

            UPDATE "student_risk_snapshot"
            SET "school_year" = (SELECT p."target_school_year" FROM temp."_mig0026_srs_plan" p WHERE p."id" = "student_risk_snapshot"."id")
            WHERE "id" IN (SELECT "id" FROM temp."_mig0026_srs_plan" WHERE "action_kind" = 'align');

            DROP TABLE IF EXISTS temp."_mig0026_srs_plan";

            """;

        private const string ParentStagePrepSql =
            """
            CREATE TABLE "ef_temp_teachers" (
                "id" INTEGER NOT NULL CONSTRAINT "PK_teachers" PRIMARY KEY AUTOINCREMENT,
                "active" INTEGER NOT NULL DEFAULT 1,
                "address" TEXT NULL,
                "birth_date" TEXT NULL,
                "birth_place" TEXT NULL,
                "cadre" TEXT NULL,
                "cin" TEXT NULL,
                "created_at" TEXT NOT NULL,
                "deleted_at" TEXT NULL,
                "echelon" INTEGER NULL,
                "email" TEXT NULL,
                "full_name" TEXT NOT NULL,
                "full_name_fr" TEXT NULL,
                "function_title" TEXT NULL,
                "gender" TEXT NULL,
                "grade" TEXT NULL,
                "hire_date" TEXT NULL,
                "is_assigned" INTEGER NOT NULL DEFAULT 0,
                "is_surplus" INTEGER NOT NULL DEFAULT 0,
                "marital_status" TEXT NULL,
                "phone" TEXT NULL,
                "position" TEXT NULL,
                "ppr" TEXT NULL,
                "school_year" TEXT NOT NULL,
                "scope_type" TEXT NULL,
                "source" TEXT NULL,
                "source_function_code" TEXT NULL,
                "specialty_subject" TEXT NULL,
                "statut" TEXT NULL,
                "subject" TEXT NULL,
                "updated_at" TEXT NOT NULL,
                CONSTRAINT "AK_teachers_id_school_year" UNIQUE ("id", "school_year")
            );

            INSERT INTO "ef_temp_teachers" ("id", "active", "address", "birth_date", "birth_place", "cadre", "cin", "created_at", "deleted_at", "echelon", "email", "full_name", "full_name_fr", "function_title", "gender", "grade", "hire_date", "is_assigned", "is_surplus", "marital_status", "phone", "position", "ppr", "school_year", "scope_type", "source", "source_function_code", "specialty_subject", "statut", "subject", "updated_at")
            SELECT "id", "active", "address", "birth_date", "birth_place", "cadre", "cin", "created_at", "deleted_at", "echelon", "email", "full_name", "full_name_fr", "function_title", "gender", "grade", "hire_date", "is_assigned", "is_surplus", "marital_status", "phone", "position", "ppr", "school_year", "scope_type", "source", "source_function_code", "specialty_subject", "statut", "subject", "updated_at"
            FROM "teachers";

            CREATE TABLE "ef_temp_students" (
                "id" INTEGER NOT NULL CONSTRAINT "PK_students" PRIMARY KEY AUTOINCREMENT,
                "birth_date" TEXT NULL,
                "birth_place" TEXT NOT NULL,
                "code" TEXT NOT NULL,
                "created_at" TEXT NOT NULL,
                "cycle_code" TEXT NOT NULL,
                "deleted_at" TEXT NULL,
                "family_name" TEXT NULL,
                "full_name" TEXT NOT NULL,
                "gender" TEXT NULL,
                "level" TEXT NOT NULL,
                "normalized_full_name" TEXT NULL,
                "normalizer_version" INTEGER NULL,
                "registration_type" TEXT NOT NULL,
                "school_name" TEXT NOT NULL,
                "school_year" TEXT NOT NULL,
                "section" TEXT NULL,
                "status" TEXT NOT NULL,
                "updated_at" TEXT NOT NULL,
                CONSTRAINT "AK_students_id_school_year" UNIQUE ("id", "school_year"),
                CONSTRAINT "FK_students_cycles_cycle_code" FOREIGN KEY ("cycle_code") REFERENCES "cycles" ("code") ON DELETE RESTRICT,
                CONSTRAINT "FK_students_sections_section_cycle_code_school_year" FOREIGN KEY ("section", "cycle_code", "school_year") REFERENCES "sections" ("section_code", "cycle_code", "school_year") ON DELETE RESTRICT
            );

            INSERT INTO "ef_temp_students" ("id", "birth_date", "birth_place", "code", "created_at", "cycle_code", "deleted_at", "family_name", "full_name", "gender", "level", "normalized_full_name", "normalizer_version", "registration_type", "school_name", "school_year", "section", "status", "updated_at")
            SELECT "id", "birth_date", "birth_place", "code", "created_at", "cycle_code", "deleted_at", "family_name", "full_name", "gender", "level", "normalized_full_name", "normalizer_version", "registration_type", "school_name", "school_year", "section", "status", "updated_at"
            FROM "students";

            CREATE TABLE "ef_temp_users" (
                "id" INTEGER NOT NULL CONSTRAINT "PK_users" PRIMARY KEY AUTOINCREMENT,
                "created_at" TEXT NOT NULL,
                "disabled" INTEGER NOT NULL,
                "email" TEXT NULL,
                "last_login_at" TEXT NULL,
                "must_change_password" INTEGER NOT NULL,
                "name" TEXT COLLATE NOCASE NOT NULL,
                "password_hash" TEXT NULL,
                "role" TEXT NOT NULL
            );

            INSERT INTO "ef_temp_users" ("id", "created_at", "disabled", "email", "last_login_at", "must_change_password", "name", "password_hash", "role")
            SELECT "id", "created_at", "disabled", "email", "last_login_at", "must_change_password", "name", "password_hash", "role"
            FROM "users";

            """;

        private const string ParentSwapSql =
            """
            DROP TABLE "teachers";
            ALTER TABLE "ef_temp_teachers" RENAME TO "teachers";
            DROP TABLE "students";
            ALTER TABLE "ef_temp_students" RENAME TO "students";
            DROP TABLE "users";
            ALTER TABLE "ef_temp_users" RENAME TO "users";
            """;

        private const string ParentIndexesSql =
            """
            CREATE UNIQUE INDEX "IX_teachers_ppr_school_year" ON "teachers" ("ppr", "school_year") WHERE ppr IS NOT NULL AND ppr <> '' AND deleted_at IS NULL;
            CREATE INDEX "IX_teachers_school_year" ON "teachers" ("school_year");
            CREATE UNIQUE INDEX "IX_students_code_school_year" ON "students" ("code", "school_year") WHERE deleted_at IS NULL;
            CREATE INDEX "IX_students_cycle_code" ON "students" ("cycle_code");
            CREATE INDEX "IX_students_school_year_cycle_code_normalized_full_name" ON "students" ("school_year", "cycle_code", "normalized_full_name");
            CREATE INDEX "IX_students_school_year_cycle_code_section" ON "students" ("school_year", "cycle_code", "section");
            CREATE INDEX "IX_students_school_year_cycle_code_status" ON "students" ("school_year", "cycle_code", "status");
            CREATE INDEX "IX_students_section_cycle_code_school_year" ON "students" ("section", "cycle_code", "school_year");
            CREATE UNIQUE INDEX "IX_users_email" ON "users" ("email");
            CREATE UNIQUE INDEX "IX_users_name" ON "users" ("name");
            """;

        private const string ChildStagePrepSql =
            """
            CREATE TABLE "ef_temp_teacher_profile_details" (
                "id" INTEGER NOT NULL CONSTRAINT "PK_teacher_profile_details" PRIMARY KEY AUTOINCREMENT,
                "activity_note" TEXT NULL,
                "administrative_score" REAL NULL,
                "children_count" INTEGER NULL,
                "created_at" TEXT NOT NULL,
                "deleted_at" TEXT NULL,
                "inspection_score" REAL NULL,
                "inspection_year" TEXT NULL,
                "institution_appointment_date" TEXT NULL,
                "last_academic_qualification_institution" TEXT NULL,
                "last_academic_qualification_specialty" TEXT NULL,
                "last_academic_qualification_title" TEXT NULL,
                "last_academic_qualification_type" TEXT NULL,
                "last_academic_qualification_year" TEXT NULL,
                "last_professional_qualification_institution" TEXT NULL,
                "last_professional_qualification_specialty" TEXT NULL,
                "last_professional_qualification_title" TEXT NULL,
                "last_professional_qualification_year" TEXT NULL,
                "nationality" TEXT NULL,
                "notes" TEXT NULL,
                "reference_weekly_hours" INTEGER NULL,
                "salary_scale" TEXT NULL,
                "school_year" TEXT NOT NULL,
                "spouse_ppr" TEXT NULL,
                "spouse_works_in_ministry" INTEGER NULL,
                "support_note" TEXT NULL,
                "teacher_id" INTEGER NOT NULL,
                "updated_at" TEXT NOT NULL,
                "weekly_activity_hours" REAL NULL,
                "weekly_support_hours" REAL NULL,
                CONSTRAINT "FK_teacher_profile_details_teachers_teacher_id_school_year" FOREIGN KEY ("teacher_id", "school_year") REFERENCES "teachers" ("id", "school_year") ON DELETE RESTRICT
            );

            INSERT INTO "ef_temp_teacher_profile_details" ("id", "activity_note", "administrative_score", "children_count", "created_at", "deleted_at", "inspection_score", "inspection_year", "institution_appointment_date", "last_academic_qualification_institution", "last_academic_qualification_specialty", "last_academic_qualification_title", "last_academic_qualification_type", "last_academic_qualification_year", "last_professional_qualification_institution", "last_professional_qualification_specialty", "last_professional_qualification_title", "last_professional_qualification_year", "nationality", "notes", "reference_weekly_hours", "salary_scale", "school_year", "spouse_ppr", "spouse_works_in_ministry", "support_note", "teacher_id", "updated_at", "weekly_activity_hours", "weekly_support_hours")
            SELECT "id", "activity_note", "administrative_score", "children_count", "created_at", "deleted_at", "inspection_score", "inspection_year", "institution_appointment_date", "last_academic_qualification_institution", "last_academic_qualification_specialty", "last_academic_qualification_title", "last_academic_qualification_type", "last_academic_qualification_year", "last_professional_qualification_institution", "last_professional_qualification_specialty", "last_professional_qualification_title", "last_professional_qualification_year", "nationality", "notes", "reference_weekly_hours", "salary_scale", "school_year", "spouse_ppr", "spouse_works_in_ministry", "support_note", "teacher_id", "updated_at", "weekly_activity_hours", "weekly_support_hours"
            FROM "teacher_profile_details";

            CREATE TABLE "ef_temp_teacher_qualifications" (
                "id" INTEGER NOT NULL CONSTRAINT "PK_teacher_qualifications" PRIMARY KEY AUTOINCREMENT,
                "awarding_institution" TEXT NULL,
                "kind" TEXT NOT NULL,
                "sort_order" INTEGER NOT NULL DEFAULT 0,
                "specialty" TEXT NULL,
                "teacher_profile_details_id" INTEGER NOT NULL,
                "title" TEXT NULL,
                "year" TEXT NULL,
                CONSTRAINT "CK_teacher_qualifications_kind" CHECK (kind IN ('academic', 'professional')),
                CONSTRAINT "FK_teacher_qualifications_teacher_profile_details_teacher_profile_details_id" FOREIGN KEY ("teacher_profile_details_id") REFERENCES "teacher_profile_details" ("id") ON DELETE RESTRICT
            );

            INSERT INTO "ef_temp_teacher_qualifications" ("id", "awarding_institution", "kind", "sort_order", "specialty", "teacher_profile_details_id", "title", "year")
            SELECT "id", "awarding_institution", "kind", "sort_order", "specialty", "teacher_profile_details_id", "title", "year"
            FROM "teacher_qualifications";

            CREATE TABLE "ef_temp_teacher_aliases" (
                "id" INTEGER NOT NULL CONSTRAINT "PK_teacher_aliases" PRIMARY KEY AUTOINCREMENT,
                "alias_name" TEXT NOT NULL,
                "alias_normalized" TEXT NOT NULL,
                "created_at" TEXT NOT NULL,
                "deleted_at" TEXT NULL,
                "normalizer_version" INTEGER NOT NULL,
                "school_year" TEXT NOT NULL,
                "source" TEXT NULL,
                "teacher_id" INTEGER NOT NULL,
                "updated_at" TEXT NOT NULL,
                CONSTRAINT "FK_teacher_aliases_teachers_teacher_id_school_year" FOREIGN KEY ("teacher_id", "school_year") REFERENCES "teachers" ("id", "school_year") ON DELETE RESTRICT
            );

            INSERT INTO "ef_temp_teacher_aliases" ("id", "alias_name", "alias_normalized", "created_at", "deleted_at", "normalizer_version", "school_year", "source", "teacher_id", "updated_at")
            SELECT "id", "alias_name", "alias_normalized", "created_at", "deleted_at", "normalizer_version", "school_year", "source", "teacher_id", "updated_at"
            FROM "teacher_aliases";

            CREATE TABLE "ef_temp_teacher_cycle_affiliations" (
                "id" INTEGER NOT NULL CONSTRAINT "PK_teacher_cycle_affiliations" PRIMARY KEY AUTOINCREMENT,
                "cycle_code" TEXT NOT NULL,
                "is_active" INTEGER NOT NULL,
                "note" TEXT NULL,
                "reason" TEXT NULL,
                "school_year" TEXT NOT NULL,
                "source" TEXT NOT NULL,
                "teacher_id" INTEGER NOT NULL,
                CONSTRAINT "FK_teacher_cycle_affiliations_cycles_cycle_code" FOREIGN KEY ("cycle_code") REFERENCES "cycles" ("code") ON DELETE RESTRICT,
                CONSTRAINT "FK_teacher_cycle_affiliations_teachers_teacher_id_school_year" FOREIGN KEY ("teacher_id", "school_year") REFERENCES "teachers" ("id", "school_year") ON DELETE RESTRICT
            );

            INSERT INTO "ef_temp_teacher_cycle_affiliations" ("id", "cycle_code", "is_active", "note", "reason", "school_year", "source", "teacher_id")
            SELECT "id", "cycle_code", "is_active", "note", "reason", "school_year", "source", "teacher_id"
            FROM "teacher_cycle_affiliations";

            CREATE TABLE "ef_temp_teacher_teaching_assignments" (
                "id" INTEGER NOT NULL CONSTRAINT "PK_teacher_teaching_assignments" PRIMARY KEY AUTOINCREMENT,
                "confidence" TEXT NOT NULL DEFAULT 'review_required',
                "cycle_code" TEXT NOT NULL,
                "decided_at" TEXT NULL,
                "decided_by_user_id" INTEGER NULL,
                "decision_source" TEXT NOT NULL DEFAULT 'import_suggestion',
                "is_active" INTEGER NOT NULL,
                "level_code" TEXT NULL,
                "school_year" TEXT NOT NULL,
                "section" TEXT NULL,
                "source" TEXT NOT NULL,
                "source_file_name" TEXT NULL,
                "subject_code" TEXT NULL,
                "subject_label" TEXT NULL,
                "teacher_id" INTEGER NOT NULL,
                CONSTRAINT "CK_teacher_teaching_assignments_level_no_wildcard" CHECK (level_code <> '*'),
                CONSTRAINT "FK_teacher_teaching_assignments_cycles_cycle_code" FOREIGN KEY ("cycle_code") REFERENCES "cycles" ("code") ON DELETE RESTRICT,
                CONSTRAINT "FK_teacher_teaching_assignments_education_levels_level_code_cycle_code" FOREIGN KEY ("level_code", "cycle_code") REFERENCES "education_levels" ("level_code", "cycle_code") ON DELETE RESTRICT,
                CONSTRAINT "FK_teacher_teaching_assignments_education_subjects_subject_code" FOREIGN KEY ("subject_code") REFERENCES "education_subjects" ("subject_code") ON DELETE RESTRICT,
                CONSTRAINT "FK_teacher_teaching_assignments_sections_section_cycle_code_school_year" FOREIGN KEY ("section", "cycle_code", "school_year") REFERENCES "sections" ("section_code", "cycle_code", "school_year") ON DELETE RESTRICT,
                CONSTRAINT "FK_teacher_teaching_assignments_teachers_teacher_id_school_year" FOREIGN KEY ("teacher_id", "school_year") REFERENCES "teachers" ("id", "school_year") ON DELETE RESTRICT
            );

            INSERT INTO "ef_temp_teacher_teaching_assignments" ("id", "confidence", "cycle_code", "decided_at", "decided_by_user_id", "decision_source", "is_active", "level_code", "school_year", "section", "source", "source_file_name", "subject_code", "subject_label", "teacher_id")
            SELECT "id", "confidence", "cycle_code", "decided_at", "decided_by_user_id", "decision_source", "is_active", "level_code", "school_year", "section", "source", "source_file_name", "subject_code", "subject_label", "teacher_id"
            FROM "teacher_teaching_assignments";

            CREATE TABLE "ef_temp_student_files" (
                "id" INTEGER NOT NULL CONSTRAINT "PK_student_files" PRIMARY KEY AUTOINCREMENT,
                "created_at" TEXT NOT NULL,
                "cycle_code" TEXT NOT NULL,
                "deleted_at" TEXT NULL,
                "doc_key" TEXT NOT NULL,
                "is_present" INTEGER NOT NULL,
                "school_year" TEXT NOT NULL,
                "student_id" INTEGER NOT NULL,
                "updated_at" TEXT NOT NULL,
                CONSTRAINT "FK_student_files_students_student_id_school_year" FOREIGN KEY ("student_id", "school_year") REFERENCES "students" ("id", "school_year") ON DELETE RESTRICT
            );

            INSERT INTO "ef_temp_student_files" ("id", "created_at", "cycle_code", "deleted_at", "doc_key", "is_present", "school_year", "student_id", "updated_at")
            SELECT "id", "created_at", "cycle_code", "deleted_at", "doc_key", "is_present", "school_year", "student_id", "updated_at"
            FROM "student_files";

            CREATE TABLE "ef_temp_student_movements" (
                "id" INTEGER NOT NULL CONSTRAINT "PK_student_movements" PRIMARY KEY AUTOINCREMENT,
                "created_at" TEXT NOT NULL,
                "cycle_code" TEXT NOT NULL,
                "deleted_at" TEXT NULL,
                "from_section" TEXT NULL,
                "movement_date" TEXT NOT NULL,
                "movement_type" TEXT NOT NULL,
                "notes" TEXT NULL,
                "school_year" TEXT NOT NULL,
                "student_id" INTEGER NOT NULL,
                "to_section" TEXT NULL,
                "updated_at" TEXT NOT NULL,
                CONSTRAINT "FK_student_movements_students_student_id_school_year" FOREIGN KEY ("student_id", "school_year") REFERENCES "students" ("id", "school_year") ON DELETE RESTRICT
            );

            INSERT INTO "ef_temp_student_movements" ("id", "created_at", "cycle_code", "deleted_at", "from_section", "movement_date", "movement_type", "notes", "school_year", "student_id", "to_section", "updated_at")
            SELECT "id", "created_at", "cycle_code", "deleted_at", "from_section", "movement_date", "movement_type", "notes", "school_year", "student_id", "to_section", "updated_at"
            FROM "student_movements";

            CREATE TABLE "ef_temp_student_profile_data" (
                "id" INTEGER NOT NULL CONSTRAINT "PK_student_profile_data" PRIMARY KEY AUTOINCREMENT,
                "created_at" TEXT NOT NULL,
                "cycle_code" TEXT NOT NULL,
                "data_json" TEXT NOT NULL,
                "deleted_at" TEXT NULL,
                "school_year" TEXT NOT NULL,
                "student_code" TEXT NOT NULL,
                "student_id" INTEGER NOT NULL,
                "tab_key" TEXT NOT NULL,
                "updated_at" TEXT NOT NULL,
                "updated_by" TEXT NULL,
                CONSTRAINT "ck_profile_tab_key" CHECK (tab_key IN ('economic','social','health','followup','guidance')),
                CONSTRAINT "FK_student_profile_data_students_student_id_school_year" FOREIGN KEY ("student_id", "school_year") REFERENCES "students" ("id", "school_year") ON DELETE RESTRICT
            );

            INSERT INTO "ef_temp_student_profile_data" ("id", "created_at", "cycle_code", "data_json", "deleted_at", "school_year", "student_code", "student_id", "tab_key", "updated_at", "updated_by")
            SELECT "id", "created_at", "cycle_code", "data_json", "deleted_at", "school_year", "student_code", "student_id", "tab_key", "updated_at", "updated_by"
            FROM "student_profile_data";

            CREATE TABLE "ef_temp_student_risk_snapshot" (
                "id" INTEGER NOT NULL CONSTRAINT "PK_student_risk_snapshot" PRIMARY KEY AUTOINCREMENT,
                "created_at" TEXT NOT NULL,
                "deleted_at" TEXT NULL,
                "risk_level" TEXT NULL,
                "risk_score" INTEGER NULL,
                "school_year" TEXT NOT NULL,
                "student_code" TEXT NOT NULL,
                "student_id" INTEGER NOT NULL,
                "updated_at" TEXT NOT NULL,
                "updated_by" TEXT NULL,
                CONSTRAINT "FK_student_risk_snapshot_students_student_id_school_year" FOREIGN KEY ("student_id", "school_year") REFERENCES "students" ("id", "school_year") ON DELETE RESTRICT
            );

            INSERT INTO "ef_temp_student_risk_snapshot" ("id", "created_at", "deleted_at", "risk_level", "risk_score", "school_year", "student_code", "student_id", "updated_at", "updated_by")
            SELECT "id", "created_at", "deleted_at", "risk_level", "risk_score", "school_year", "student_code", "student_id", "updated_at", "updated_by"
            FROM "student_risk_snapshot";

            CREATE TABLE "ef_temp_grade_import_batches" (
                "id" INTEGER NOT NULL CONSTRAINT "PK_grade_import_batches" PRIMARY KEY AUTOINCREMENT,
                "actor_user_id" INTEGER NULL,
                "created_at" TEXT NOT NULL,
                "cycle_code" TEXT NOT NULL,
                "file_name" TEXT NOT NULL,
                "inserted" INTEGER NOT NULL,
                "school_year" TEXT NOT NULL,
                "section" TEXT NULL,
                "semester" TEXT NULL,
                "source_sha256" TEXT NULL,
                "subject_code" TEXT NOT NULL,
                "undone_at" TEXT NULL,
                "updated" INTEGER NOT NULL,
                CONSTRAINT "FK_grade_import_batches_cycles_cycle_code" FOREIGN KEY ("cycle_code") REFERENCES "cycles" ("code") ON DELETE RESTRICT,
                CONSTRAINT "FK_grade_import_batches_education_subjects_subject_code" FOREIGN KEY ("subject_code") REFERENCES "education_subjects" ("subject_code") ON DELETE RESTRICT
            );

            INSERT INTO "ef_temp_grade_import_batches" ("id", "actor_user_id", "created_at", "cycle_code", "file_name", "inserted", "school_year", "section", "semester", "source_sha256", "subject_code", "undone_at", "updated")
            SELECT "id", "actor_user_id", "created_at", "cycle_code", "file_name", "inserted", "school_year", "section", "semester", "source_sha256", "subject_code", "undone_at", "updated"
            FROM "grade_import_batches";

            CREATE TABLE "ef_temp_grades" (
                "id" INTEGER NOT NULL CONSTRAINT "PK_grades" PRIMARY KEY AUTOINCREMENT,
                "absence" TEXT NULL,
                "assessment" TEXT NULL,
                "created_at" TEXT NOT NULL,
                "cycle_code" TEXT NOT NULL,
                "deleted_at" TEXT NULL,
                "grade" REAL NULL,
                "import_batch_id" INTEGER NULL,
                "massar_student_id" INTEGER NULL,
                "school_year" TEXT NOT NULL,
                "section" TEXT NULL,
                "semester" TEXT NULL,
                "source_file_name" TEXT NULL,
                "source_sha256" TEXT NULL,
                "student_code" TEXT NOT NULL,
                "student_id" INTEGER NULL,
                "subject" TEXT NOT NULL,
                "subject_code" TEXT NULL,
                "teacher_id" INTEGER NULL,
                "teacher_name" TEXT NULL,
                "teacher_resolution" TEXT NULL,
                "updated_at" TEXT NOT NULL,
                CONSTRAINT "FK_grades_cycles_cycle_code" FOREIGN KEY ("cycle_code") REFERENCES "cycles" ("code") ON DELETE RESTRICT,
                CONSTRAINT "FK_grades_education_subjects_subject" FOREIGN KEY ("subject") REFERENCES "education_subjects" ("subject_code") ON DELETE RESTRICT,
                CONSTRAINT "FK_grades_education_subjects_subject_code" FOREIGN KEY ("subject_code") REFERENCES "education_subjects" ("subject_code") ON DELETE RESTRICT,
                CONSTRAINT "FK_grades_grade_import_batches_import_batch_id" FOREIGN KEY ("import_batch_id") REFERENCES "grade_import_batches" ("id") ON DELETE RESTRICT,
                CONSTRAINT "FK_grades_students_student_id_school_year" FOREIGN KEY ("student_id", "school_year") REFERENCES "students" ("id", "school_year") ON DELETE RESTRICT,
                CONSTRAINT "FK_grades_teachers_teacher_id_school_year" FOREIGN KEY ("teacher_id", "school_year") REFERENCES "teachers" ("id", "school_year") ON DELETE RESTRICT
            );

            INSERT INTO "ef_temp_grades" ("id", "absence", "assessment", "created_at", "cycle_code", "deleted_at", "grade", "import_batch_id", "massar_student_id", "school_year", "section", "semester", "source_file_name", "source_sha256", "student_code", "student_id", "subject", "subject_code", "teacher_id", "teacher_name", "teacher_resolution", "updated_at")
            SELECT "id", "absence", "assessment", "created_at", "cycle_code", "deleted_at", "grade", "import_batch_id", "massar_student_id", "school_year", "section", "semester", "source_file_name", "source_sha256", "student_code", "student_id", "subject", "subject_code", "teacher_id", "teacher_name", "teacher_resolution", "updated_at"
            FROM "grades";

            CREATE TABLE "ef_temp_grade_import_changes" (
                "id" INTEGER NOT NULL CONSTRAINT "PK_grade_import_changes" PRIMARY KEY AUTOINCREMENT,
                "action" TEXT NOT NULL,
                "batch_id" INTEGER NOT NULL,
                "grade_id" INTEGER NOT NULL,
                "new_absence" TEXT NULL,
                "new_grade" REAL NULL,
                "old_absence" TEXT NULL,
                "old_grade" REAL NULL,
                CONSTRAINT "CK_grade_import_changes_action" CHECK (action IN ('insert','update')),
                CONSTRAINT "FK_grade_import_changes_grade_import_batches_batch_id" FOREIGN KEY ("batch_id") REFERENCES "grade_import_batches" ("id") ON DELETE RESTRICT,
                CONSTRAINT "FK_grade_import_changes_grades_grade_id" FOREIGN KEY ("grade_id") REFERENCES "grades" ("id") ON DELETE RESTRICT
            );

            INSERT INTO "ef_temp_grade_import_changes" ("id", "action", "batch_id", "grade_id", "new_absence", "new_grade", "old_absence", "old_grade")
            SELECT "id", "action", "batch_id", "grade_id", "new_absence", "new_grade", "old_absence", "old_grade"
            FROM "grade_import_changes";

            CREATE TABLE "ef_temp_import_batches" (
                "id" INTEGER NOT NULL CONSTRAINT "PK_import_batches" PRIMARY KEY AUTOINCREMENT,
                "actor_user_id" INTEGER NOT NULL,
                "committed_count" INTEGER NOT NULL,
                "count_unit" TEXT NULL,
                "cycle_code" TEXT NULL,
                "error_code" TEXT NULL,
                "executor_instance_id" TEXT NOT NULL,
                "finished_at_utc" TEXT NULL,
                "grade_batch_id" INTEGER NULL,
                "kind" TEXT NULL,
                "raw_coverage" TEXT NOT NULL,
                "rejected_count" INTEGER NOT NULL,
                "school_year" TEXT NULL,
                "skipped_count" INTEGER NOT NULL,
                "source_file_name" TEXT NULL,
                "source_sha256" TEXT NULL,
                "started_at_utc" TEXT NOT NULL,
                "status" TEXT NOT NULL,
                CONSTRAINT "FK_import_batches_cycles_cycle_code" FOREIGN KEY ("cycle_code") REFERENCES "cycles" ("code") ON DELETE RESTRICT,
                CONSTRAINT "FK_import_batches_grade_import_batches_grade_batch_id" FOREIGN KEY ("grade_batch_id") REFERENCES "grade_import_batches" ("id") ON DELETE RESTRICT
            );

            INSERT INTO "ef_temp_import_batches" ("id", "actor_user_id", "committed_count", "count_unit", "cycle_code", "error_code", "executor_instance_id", "finished_at_utc", "grade_batch_id", "kind", "raw_coverage", "rejected_count", "school_year", "skipped_count", "source_file_name", "source_sha256", "started_at_utc", "status")
            SELECT "id", "actor_user_id", "committed_count", "count_unit", "cycle_code", "error_code", "executor_instance_id", "finished_at_utc", "grade_batch_id", "kind", "raw_coverage", "rejected_count", "school_year", "skipped_count", "source_file_name", "source_sha256", "started_at_utc", "status"
            FROM "import_batches";

            CREATE TABLE "ef_temp_absences" (
                "id" INTEGER NOT NULL CONSTRAINT "PK_absences" PRIMARY KEY AUTOINCREMENT,
                "absence_date" TEXT NULL,
                "absence_type" TEXT NOT NULL,
                "created_at" TEXT NOT NULL,
                "cycle_code" TEXT NOT NULL,
                "days" REAL NOT NULL,
                "deleted_at" TEXT NULL,
                "hours" REAL NOT NULL,
                "month" TEXT NOT NULL,
                "reason" TEXT NULL,
                "school_year" TEXT NOT NULL,
                "student_code" TEXT NOT NULL,
                "student_id" INTEGER NULL,
                CONSTRAINT "FK_absences_cycles_cycle_code" FOREIGN KEY ("cycle_code") REFERENCES "cycles" ("code") ON DELETE RESTRICT
            );

            INSERT INTO "ef_temp_absences" ("id", "absence_date", "absence_type", "created_at", "cycle_code", "days", "deleted_at", "hours", "month", "reason", "school_year", "student_code", "student_id")
            SELECT "id", "absence_date", "absence_type", "created_at", "cycle_code", "days", "deleted_at", "hours", "month", "reason", "school_year", "student_code", "student_id"
            FROM "absences";

            CREATE TABLE "ef_temp_absence_days" (
                "id" INTEGER NOT NULL CONSTRAINT "PK_absence_days" PRIMARY KEY AUTOINCREMENT,
                "absence_date" TEXT NOT NULL,
                "absence_type" TEXT NOT NULL,
                "created_at" TEXT NOT NULL,
                "cycle_code" TEXT NOT NULL,
                "deleted_at" TEXT NULL,
                "hours" REAL NOT NULL,
                "is_full_day" INTEGER NOT NULL,
                "reason" TEXT NULL,
                "school_year" TEXT NOT NULL,
                "slots" TEXT NOT NULL,
                "source" TEXT NOT NULL,
                "student_code" TEXT NOT NULL,
                "student_id" INTEGER NULL,
                CONSTRAINT "FK_absence_days_cycles_cycle_code" FOREIGN KEY ("cycle_code") REFERENCES "cycles" ("code") ON DELETE RESTRICT
            );

            INSERT INTO "ef_temp_absence_days" ("id", "absence_date", "absence_type", "created_at", "cycle_code", "deleted_at", "hours", "is_full_day", "reason", "school_year", "slots", "source", "student_code", "student_id")
            SELECT "id", "absence_date", "absence_type", "created_at", "cycle_code", "deleted_at", "hours", "is_full_day", "reason", "school_year", "slots", "source", "student_code", "student_id"
            FROM "absence_days";

            CREATE TABLE "ef_temp_class_session_status" (
                "id" INTEGER NOT NULL CONSTRAINT "PK_class_session_status" PRIMARY KEY AUTOINCREMENT,
                "created_at" TEXT NOT NULL,
                "cycle_code" TEXT NOT NULL,
                "deleted_at" TEXT NULL,
                "school_year" TEXT NOT NULL,
                "section" TEXT NOT NULL,
                "session_date" TEXT NOT NULL,
                "slot" TEXT NOT NULL,
                "status" TEXT NOT NULL,
                CONSTRAINT "FK_class_session_status_cycles_cycle_code" FOREIGN KEY ("cycle_code") REFERENCES "cycles" ("code") ON DELETE RESTRICT
            );

            INSERT INTO "ef_temp_class_session_status" ("id", "created_at", "cycle_code", "deleted_at", "school_year", "section", "session_date", "slot", "status")
            SELECT "id", "created_at", "cycle_code", "deleted_at", "school_year", "section", "session_date", "slot", "status"
            FROM "class_session_status";

            CREATE TABLE "ef_temp_correspondence" (
                "id" INTEGER NOT NULL CONSTRAINT "PK_correspondence" PRIMARY KEY AUTOINCREMENT,
                "created_at" TEXT NOT NULL,
                "cycle_code" TEXT NULL,
                "deleted_at" TEXT NULL,
                "letter_date" TEXT NULL,
                "letter_type" TEXT NOT NULL,
                "printed" INTEGER NOT NULL,
                "school_year" TEXT NOT NULL,
                "student_code" TEXT NULL,
                "student_id" INTEGER NULL,
                "total_hours" REAL NOT NULL,
                CONSTRAINT "FK_correspondence_cycles_cycle_code" FOREIGN KEY ("cycle_code") REFERENCES "cycles" ("code") ON DELETE RESTRICT
            );

            INSERT INTO "ef_temp_correspondence" ("id", "created_at", "cycle_code", "deleted_at", "letter_date", "letter_type", "printed", "school_year", "student_code", "student_id", "total_hours")
            SELECT "id", "created_at", "cycle_code", "deleted_at", "letter_date", "letter_type", "printed", "school_year", "student_code", "student_id", "total_hours"
            FROM "correspondence";

            CREATE TABLE "ef_temp_staff_attendance" (
                "id" INTEGER NOT NULL CONSTRAINT "PK_staff_attendance" PRIMARY KEY AUTOINCREMENT,
                "absence_period" TEXT NOT NULL,
                "arrival_time" TEXT NULL,
                "attendance_date" TEXT NOT NULL,
                "created_at" TEXT NOT NULL,
                "deleted_at" TEXT NULL,
                "late_duration" INTEGER NULL,
                "notes" TEXT NULL,
                "reason" TEXT NULL,
                "school_year" TEXT NOT NULL,
                "subject" TEXT NULL,
                "teacher_id" INTEGER NULL,
                "teacher_name" TEXT NULL,
                "type" TEXT NOT NULL,
                "updated_at" TEXT NOT NULL,
                CONSTRAINT "FK_staff_attendance_teachers_teacher_id_school_year" FOREIGN KEY ("teacher_id", "school_year") REFERENCES "teachers" ("id", "school_year") ON DELETE RESTRICT
            );

            INSERT INTO "ef_temp_staff_attendance" ("id", "absence_period", "arrival_time", "attendance_date", "created_at", "deleted_at", "late_duration", "notes", "reason", "school_year", "subject", "teacher_id", "teacher_name", "type", "updated_at")
            SELECT "id", "absence_period", "arrival_time", "attendance_date", "created_at", "deleted_at", "late_duration", "notes", "reason", "school_year", "subject", "teacher_id", "teacher_name", "type", "updated_at"
            FROM "staff_attendance";

            CREATE TABLE "ef_temp_compensation_tracking" (
                "id" INTEGER NOT NULL CONSTRAINT "PK_compensation_tracking" PRIMARY KEY AUTOINCREMENT,
                "absence_date" TEXT NOT NULL,
                "compensated" INTEGER NOT NULL DEFAULT 0,
                "compensated_date" TEXT NULL,
                "created_at" TEXT NOT NULL,
                "cycle_code" TEXT NULL,
                "deleted_at" TEXT NULL,
                "notes" TEXT NULL,
                "period_slot" TEXT NOT NULL,
                "period_time" TEXT NULL,
                "reason" TEXT NULL,
                "school_year" TEXT NOT NULL,
                "section" TEXT NOT NULL,
                "subject" TEXT NULL,
                "teacher_id" INTEGER NULL,
                "teacher_name" TEXT NOT NULL,
                "updated_at" TEXT NOT NULL,
                CONSTRAINT "FK_compensation_tracking_cycles_cycle_code" FOREIGN KEY ("cycle_code") REFERENCES "cycles" ("code") ON DELETE RESTRICT,
                CONSTRAINT "FK_compensation_tracking_teachers_teacher_id_school_year" FOREIGN KEY ("teacher_id", "school_year") REFERENCES "teachers" ("id", "school_year") ON DELETE RESTRICT
            );

            INSERT INTO "ef_temp_compensation_tracking" ("id", "absence_date", "compensated", "compensated_date", "created_at", "cycle_code", "deleted_at", "notes", "period_slot", "period_time", "reason", "school_year", "section", "subject", "teacher_id", "teacher_name", "updated_at")
            SELECT "id", "absence_date", "compensated", "compensated_date", "created_at", "cycle_code", "deleted_at", "notes", "period_slot", "period_time", "reason", "school_year", "section", "subject", "teacher_id", "teacher_name", "updated_at"
            FROM "compensation_tracking";

            CREATE TABLE "ef_temp_login_attempts" (
                "user_id" INTEGER NOT NULL CONSTRAINT "PK_login_attempts" PRIMARY KEY,
                "attempts" INTEGER NOT NULL,
                "locked_until_ms" INTEGER NOT NULL,
                "updated_at_ms" INTEGER NOT NULL,
                CONSTRAINT "FK_login_attempts_users_user_id" FOREIGN KEY ("user_id") REFERENCES "users" ("id") ON DELETE RESTRICT
            );

            INSERT INTO "ef_temp_login_attempts" ("user_id", "attempts", "locked_until_ms", "updated_at_ms")
            SELECT "user_id", "attempts", "locked_until_ms", "updated_at_ms"
            FROM "login_attempts";

            CREATE TABLE "ef_temp_rule_cycle_policies" (
                "id" INTEGER NOT NULL CONSTRAINT "PK_rule_cycle_policies" PRIMARY KEY AUTOINCREMENT,
                "algorithm" TEXT NOT NULL,
                "created_at" TEXT NOT NULL,
                "cycle_code" TEXT NOT NULL,
                "deleted_at" TEXT NULL,
                "effective_from" TEXT NOT NULL,
                "effective_to" TEXT NOT NULL,
                "grading_json" TEXT NOT NULL,
                "memo_ref" TEXT NOT NULL,
                "rule_set_id" INTEGER NOT NULL,
                "source_kind" TEXT NOT NULL,
                "source_note" TEXT NULL,
                "updated_at" TEXT NOT NULL,
                CONSTRAINT "FK_rule_cycle_policies_cycles_cycle_code" FOREIGN KEY ("cycle_code") REFERENCES "cycles" ("code") ON DELETE RESTRICT,
                CONSTRAINT "FK_rule_cycle_policies_stage_rule_sets_rule_set_id" FOREIGN KEY ("rule_set_id") REFERENCES "stage_rule_sets" ("id") ON DELETE RESTRICT
            );

            INSERT INTO "ef_temp_rule_cycle_policies" ("id", "algorithm", "created_at", "cycle_code", "deleted_at", "effective_from", "effective_to", "grading_json", "memo_ref", "rule_set_id", "source_kind", "source_note", "updated_at")
            SELECT "id", "algorithm", "created_at", "cycle_code", "deleted_at", "effective_from", "effective_to", "grading_json", "memo_ref", "rule_set_id", "source_kind", "source_note", "updated_at"
            FROM "rule_cycle_policies";

            """;

        private const string ChildSwapSql =
            """
            DROP TABLE "teacher_qualifications";
            ALTER TABLE "ef_temp_teacher_qualifications" RENAME TO "teacher_qualifications";
            DROP TABLE "teacher_profile_details";
            ALTER TABLE "ef_temp_teacher_profile_details" RENAME TO "teacher_profile_details";
            DROP TABLE "teacher_aliases";
            ALTER TABLE "ef_temp_teacher_aliases" RENAME TO "teacher_aliases";
            DROP TABLE "teacher_cycle_affiliations";
            ALTER TABLE "ef_temp_teacher_cycle_affiliations" RENAME TO "teacher_cycle_affiliations";
            DROP TABLE "teacher_teaching_assignments";
            ALTER TABLE "ef_temp_teacher_teaching_assignments" RENAME TO "teacher_teaching_assignments";
            DROP TABLE "student_files";
            ALTER TABLE "ef_temp_student_files" RENAME TO "student_files";
            DROP TABLE "student_movements";
            ALTER TABLE "ef_temp_student_movements" RENAME TO "student_movements";
            DROP TABLE "student_profile_data";
            ALTER TABLE "ef_temp_student_profile_data" RENAME TO "student_profile_data";
            DROP TABLE "student_risk_snapshot";
            ALTER TABLE "ef_temp_student_risk_snapshot" RENAME TO "student_risk_snapshot";
            DROP TABLE "grade_import_changes";
            ALTER TABLE "ef_temp_grade_import_changes" RENAME TO "grade_import_changes";
            DROP TABLE "import_batches";
            ALTER TABLE "ef_temp_import_batches" RENAME TO "import_batches";
            DROP TABLE "grades";
            ALTER TABLE "ef_temp_grades" RENAME TO "grades";
            DROP TABLE "grade_import_batches";
            ALTER TABLE "ef_temp_grade_import_batches" RENAME TO "grade_import_batches";
            DROP TABLE "absences";
            ALTER TABLE "ef_temp_absences" RENAME TO "absences";
            DROP TABLE "absence_days";
            ALTER TABLE "ef_temp_absence_days" RENAME TO "absence_days";
            DROP TABLE "class_session_status";
            ALTER TABLE "ef_temp_class_session_status" RENAME TO "class_session_status";
            DROP TABLE "correspondence";
            ALTER TABLE "ef_temp_correspondence" RENAME TO "correspondence";
            DROP TABLE "staff_attendance";
            ALTER TABLE "ef_temp_staff_attendance" RENAME TO "staff_attendance";
            DROP TABLE "compensation_tracking";
            ALTER TABLE "ef_temp_compensation_tracking" RENAME TO "compensation_tracking";
            DROP TABLE "login_attempts";
            ALTER TABLE "ef_temp_login_attempts" RENAME TO "login_attempts";
            DROP TABLE "rule_cycle_policies";
            ALTER TABLE "ef_temp_rule_cycle_policies" RENAME TO "rule_cycle_policies";
            """;

        private const string ChildIndexesSql =
            """
            CREATE UNIQUE INDEX "IX_teacher_profile_details_teacher_id_school_year" ON "teacher_profile_details" ("teacher_id", "school_year") WHERE deleted_at IS NULL;
            CREATE INDEX "IX_teacher_qualifications_teacher_profile_details_id_sort_order" ON "teacher_qualifications" ("teacher_profile_details_id", "sort_order");

            CREATE INDEX "IX_teacher_aliases_school_year_alias_normalized" ON "teacher_aliases" ("school_year", "alias_normalized");
            CREATE INDEX "IX_teacher_aliases_teacher_id_school_year" ON "teacher_aliases" ("teacher_id", "school_year");
            CREATE UNIQUE INDEX "IX_teacher_aliases_teacher_id_school_year_alias_normalized" ON "teacher_aliases" ("teacher_id", "school_year", "alias_normalized") WHERE deleted_at IS NULL;

            CREATE INDEX "IX_teacher_cycle_affiliations_cycle_code" ON "teacher_cycle_affiliations" ("cycle_code");
            CREATE UNIQUE INDEX "IX_teacher_cycle_affiliations_teacher_id_school_year_cycle_code" ON "teacher_cycle_affiliations" ("teacher_id", "school_year", "cycle_code");

            CREATE INDEX "IX_teacher_teaching_assignments_cycle_code" ON "teacher_teaching_assignments" ("cycle_code");
            CREATE INDEX "IX_teacher_teaching_assignments_cycle_code_school_year" ON "teacher_teaching_assignments" ("cycle_code", "school_year");
            CREATE INDEX "IX_teacher_teaching_assignments_cycle_code_school_year_confidence_is_active" ON "teacher_teaching_assignments" ("cycle_code", "school_year", "confidence", "is_active");
            CREATE INDEX "IX_teacher_teaching_assignments_level_code_cycle_code" ON "teacher_teaching_assignments" ("level_code", "cycle_code");
            CREATE INDEX "IX_teacher_teaching_assignments_section_cycle_code_school_year" ON "teacher_teaching_assignments" ("section", "cycle_code", "school_year");
            CREATE INDEX "IX_teacher_teaching_assignments_subject_code" ON "teacher_teaching_assignments" ("subject_code");
            CREATE INDEX "IX_teacher_teaching_assignments_teacher_id_school_year" ON "teacher_teaching_assignments" ("teacher_id", "school_year");
            CREATE UNIQUE INDEX "ix_teacher_teaching_assignments_unique_scope"
            ON "teacher_teaching_assignments" (
                "teacher_id",
                "school_year",
                "cycle_code",
                IFNULL("level_code", char(0)),
                IFNULL("section", char(0)),
                IFNULL("subject_code", char(0))
            );

            CREATE UNIQUE INDEX "IX_student_files_student_id_doc_key_school_year" ON "student_files" ("student_id", "doc_key", "school_year") WHERE deleted_at IS NULL;
            CREATE INDEX "IX_student_files_student_id_school_year" ON "student_files" ("student_id", "school_year");

            CREATE INDEX "IX_student_movements_school_year_cycle_code" ON "student_movements" ("school_year", "cycle_code");
            CREATE INDEX "IX_student_movements_student_id_school_year" ON "student_movements" ("student_id", "school_year");

            CREATE UNIQUE INDEX "IX_student_profile_data_student_code_tab_key_school_year" ON "student_profile_data" ("student_code", "tab_key", "school_year") WHERE deleted_at IS NULL;
            CREATE INDEX "IX_student_profile_data_student_id_school_year" ON "student_profile_data" ("student_id", "school_year");

            CREATE UNIQUE INDEX "IX_student_risk_snapshot_student_code_school_year" ON "student_risk_snapshot" ("student_code", "school_year") WHERE deleted_at IS NULL;
            CREATE INDEX "IX_student_risk_snapshot_student_id_school_year" ON "student_risk_snapshot" ("student_id", "school_year");

            CREATE INDEX "IX_grade_import_batches_created_at" ON "grade_import_batches" ("created_at");
            CREATE INDEX "IX_grade_import_batches_cycle_code" ON "grade_import_batches" ("cycle_code");
            CREATE INDEX "IX_grade_import_batches_school_year_cycle_code_subject_code_semester" ON "grade_import_batches" ("school_year", "cycle_code", "subject_code", "semester");
            CREATE INDEX "IX_grade_import_batches_subject_code" ON "grade_import_batches" ("subject_code");

            CREATE INDEX "IX_grade_import_changes_batch_id" ON "grade_import_changes" ("batch_id");
            CREATE INDEX "IX_grade_import_changes_grade_id" ON "grade_import_changes" ("grade_id");

            CREATE INDEX "IX_grades_cycle_code" ON "grades" ("cycle_code");
            CREATE UNIQUE INDEX "ix_grades_identity_active" ON "grades" ("school_year", "student_code", "subject_code", "assessment", "semester") WHERE subject_code IS NOT NULL AND assessment IS NOT NULL AND semester IS NOT NULL AND deleted_at IS NULL;
            CREATE UNIQUE INDEX "ix_grades_identity_null_semester_active" ON "grades" ("school_year", "student_code", "subject_code", "assessment") WHERE subject_code IS NOT NULL AND assessment IS NOT NULL AND semester IS NULL AND deleted_at IS NULL;
            CREATE INDEX "IX_grades_import_batch_id" ON "grades" ("import_batch_id");
            CREATE UNIQUE INDEX "ix_grades_legacy_active" ON "grades" ("school_year", "student_code", "subject", "semester") WHERE subject_code IS NULL AND semester IS NOT NULL AND deleted_at IS NULL;
            CREATE UNIQUE INDEX "ix_grades_legacy_null_semester_active" ON "grades" ("school_year", "student_code", "subject") WHERE subject_code IS NULL AND semester IS NULL AND deleted_at IS NULL;
            CREATE INDEX "IX_grades_school_year_cycle_code" ON "grades" ("school_year", "cycle_code");
            CREATE INDEX "IX_grades_school_year_cycle_code_subject_code_semester" ON "grades" ("school_year", "cycle_code", "subject_code", "semester");
            CREATE INDEX "IX_grades_school_year_teacher_id" ON "grades" ("school_year", "teacher_id");
            CREATE INDEX "IX_grades_student_id_school_year" ON "grades" ("student_id", "school_year");
            CREATE INDEX "IX_grades_subject" ON "grades" ("subject");
            CREATE INDEX "IX_grades_subject_code" ON "grades" ("subject_code");
            CREATE INDEX "IX_grades_teacher_id_school_year" ON "grades" ("teacher_id", "school_year");

            CREATE INDEX "IX_import_batches_cycle_code" ON "import_batches" ("cycle_code");
            CREATE INDEX "IX_import_batches_grade_batch_id" ON "import_batches" ("grade_batch_id");
            CREATE INDEX "ix_import_batches_school_year_cycle_code_started_at_utc" ON "import_batches" ("school_year", "cycle_code", "started_at_utc");

            CREATE INDEX "IX_absences_cycle_code" ON "absences" ("cycle_code");
            CREATE INDEX "IX_absences_school_year_cycle_code" ON "absences" ("school_year", "cycle_code");
            CREATE INDEX "IX_absences_school_year_student_code" ON "absences" ("school_year", "student_code");
            CREATE UNIQUE INDEX "IX_absences_student_code_month_school_year_absence_type" ON "absences" ("student_code", "month", "school_year", "absence_type") WHERE deleted_at IS NULL;

            CREATE INDEX "IX_absence_days_cycle_code" ON "absence_days" ("cycle_code");
            CREATE INDEX "IX_absence_days_school_year_cycle_code_absence_date" ON "absence_days" ("school_year", "cycle_code", "absence_date");
            CREATE UNIQUE INDEX "IX_absence_days_student_code_absence_date_school_year" ON "absence_days" ("student_code", "absence_date", "school_year") WHERE deleted_at IS NULL;

            CREATE INDEX "IX_class_session_status_cycle_code" ON "class_session_status" ("cycle_code");
            CREATE UNIQUE INDEX "IX_class_session_status_section_session_date_slot_school_year_cycle_code" ON "class_session_status" ("section", "session_date", "slot", "school_year", "cycle_code") WHERE deleted_at IS NULL;

            CREATE INDEX "IX_correspondence_cycle_code" ON "correspondence" ("cycle_code");
            CREATE INDEX "IX_correspondence_school_year_cycle_code" ON "correspondence" ("school_year", "cycle_code");
            CREATE INDEX "IX_correspondence_school_year_student_code" ON "correspondence" ("school_year", "student_code");

            CREATE INDEX "IX_staff_attendance_school_year_attendance_date" ON "staff_attendance" ("school_year", "attendance_date");
            CREATE INDEX "IX_staff_attendance_teacher_id_school_year" ON "staff_attendance" ("teacher_id", "school_year");

            CREATE UNIQUE INDEX "IX_compensation_tracking_absence_date_teacher_name_section_period_slot_school_year" ON "compensation_tracking" ("absence_date", "teacher_name", "section", "period_slot", "school_year") WHERE deleted_at IS NULL;
            CREATE INDEX "IX_compensation_tracking_cycle_code" ON "compensation_tracking" ("cycle_code");
            CREATE INDEX "IX_compensation_tracking_school_year_teacher_id" ON "compensation_tracking" ("school_year", "teacher_id");
            CREATE INDEX "IX_compensation_tracking_teacher_id_school_year" ON "compensation_tracking" ("teacher_id", "school_year");

            CREATE INDEX "IX_rule_cycle_policies_cycle_code" ON "rule_cycle_policies" ("cycle_code");
            CREATE UNIQUE INDEX "IX_rule_cycle_policies_rule_set_id_cycle_code" ON "rule_cycle_policies" ("rule_set_id", "cycle_code") WHERE deleted_at IS NULL;

            """;

        private const string DownStagePrepSql =
            """
            CREATE TABLE "ef_temp_teacher_profile_details" (
                "id" INTEGER NOT NULL CONSTRAINT "PK_teacher_profile_details" PRIMARY KEY AUTOINCREMENT,
                "activity_note" TEXT NULL,
                "administrative_score" REAL NULL,
                "children_count" INTEGER NULL,
                "created_at" TEXT NOT NULL,
                "deleted_at" TEXT NULL,
                "inspection_score" REAL NULL,
                "inspection_year" TEXT NULL,
                "institution_appointment_date" TEXT NULL,
                "last_academic_qualification_institution" TEXT NULL,
                "last_academic_qualification_specialty" TEXT NULL,
                "last_academic_qualification_title" TEXT NULL,
                "last_academic_qualification_type" TEXT NULL,
                "last_academic_qualification_year" TEXT NULL,
                "last_professional_qualification_institution" TEXT NULL,
                "last_professional_qualification_specialty" TEXT NULL,
                "last_professional_qualification_title" TEXT NULL,
                "last_professional_qualification_year" TEXT NULL,
                "nationality" TEXT NULL,
                "notes" TEXT NULL,
                "reference_weekly_hours" INTEGER NULL,
                "salary_scale" TEXT NULL,
                "school_year" TEXT NOT NULL,
                "spouse_ppr" TEXT NULL,
                "spouse_works_in_ministry" INTEGER NULL,
                "support_note" TEXT NULL,
                "teacher_id" INTEGER NOT NULL,
                "updated_at" TEXT NOT NULL,
                "weekly_activity_hours" REAL NULL,
                "weekly_support_hours" REAL NULL,
                CONSTRAINT "FK_teacher_profile_details_teachers_teacher_id" FOREIGN KEY ("teacher_id") REFERENCES "teachers" ("id") ON DELETE RESTRICT
            );
            INSERT INTO "ef_temp_teacher_profile_details" ("id", "activity_note", "administrative_score", "children_count", "created_at", "deleted_at", "inspection_score", "inspection_year", "institution_appointment_date", "last_academic_qualification_institution", "last_academic_qualification_specialty", "last_academic_qualification_title", "last_academic_qualification_type", "last_academic_qualification_year", "last_professional_qualification_institution", "last_professional_qualification_specialty", "last_professional_qualification_title", "last_professional_qualification_year", "nationality", "notes", "reference_weekly_hours", "salary_scale", "school_year", "spouse_ppr", "spouse_works_in_ministry", "support_note", "teacher_id", "updated_at", "weekly_activity_hours", "weekly_support_hours")
            SELECT "id", "activity_note", "administrative_score", "children_count", "created_at", "deleted_at", "inspection_score", "inspection_year", "institution_appointment_date", "last_academic_qualification_institution", "last_academic_qualification_specialty", "last_academic_qualification_title", "last_academic_qualification_type", "last_academic_qualification_year", "last_professional_qualification_institution", "last_professional_qualification_specialty", "last_professional_qualification_title", "last_professional_qualification_year", "nationality", "notes", "reference_weekly_hours", "salary_scale", "school_year", "spouse_ppr", "spouse_works_in_ministry", "support_note", "teacher_id", "updated_at", "weekly_activity_hours", "weekly_support_hours"
            FROM "teacher_profile_details";

            CREATE TABLE "ef_temp_teacher_qualifications" (
                "id" INTEGER NOT NULL CONSTRAINT "PK_teacher_qualifications" PRIMARY KEY AUTOINCREMENT,
                "awarding_institution" TEXT NULL,
                "kind" TEXT NOT NULL,
                "sort_order" INTEGER NOT NULL DEFAULT 0,
                "specialty" TEXT NULL,
                "teacher_profile_details_id" INTEGER NOT NULL,
                "title" TEXT NULL,
                "year" TEXT NULL,
                CONSTRAINT "FK_teacher_qualifications_teacher_profile_details_teacher_profile_details_id" FOREIGN KEY ("teacher_profile_details_id") REFERENCES "teacher_profile_details" ("id") ON DELETE RESTRICT
            );
            INSERT INTO "ef_temp_teacher_qualifications" ("id", "awarding_institution", "kind", "sort_order", "specialty", "teacher_profile_details_id", "title", "year")
            SELECT "id", "awarding_institution", "kind", "sort_order", "specialty", "teacher_profile_details_id", "title", "year"
            FROM "teacher_qualifications";

            CREATE TABLE "ef_temp_teacher_aliases" (
                "id" INTEGER NOT NULL CONSTRAINT "PK_teacher_aliases" PRIMARY KEY AUTOINCREMENT,
                "alias_name" TEXT NOT NULL,
                "alias_normalized" TEXT NOT NULL,
                "created_at" TEXT NOT NULL,
                "deleted_at" TEXT NULL,
                "normalizer_version" INTEGER NOT NULL,
                "school_year" TEXT NOT NULL,
                "source" TEXT NULL,
                "teacher_id" INTEGER NOT NULL,
                "updated_at" TEXT NOT NULL,
                CONSTRAINT "FK_teacher_aliases_teachers_teacher_id" FOREIGN KEY ("teacher_id") REFERENCES "teachers" ("id") ON DELETE RESTRICT
            );
            INSERT INTO "ef_temp_teacher_aliases" ("id", "alias_name", "alias_normalized", "created_at", "deleted_at", "normalizer_version", "school_year", "source", "teacher_id", "updated_at")
            SELECT "id", "alias_name", "alias_normalized", "created_at", "deleted_at", "normalizer_version", "school_year", "source", "teacher_id", "updated_at"
            FROM "teacher_aliases";

            CREATE TABLE "ef_temp_teacher_cycle_affiliations" (
                "id" INTEGER NOT NULL CONSTRAINT "PK_teacher_cycle_affiliations" PRIMARY KEY AUTOINCREMENT,
                "cycle_code" TEXT NOT NULL,
                "is_active" INTEGER NOT NULL,
                "note" TEXT NULL,
                "reason" TEXT NULL,
                "school_year" TEXT NOT NULL,
                "source" TEXT NOT NULL,
                "teacher_id" INTEGER NOT NULL,
                CONSTRAINT "FK_teacher_cycle_affiliations_cycles_cycle_code" FOREIGN KEY ("cycle_code") REFERENCES "cycles" ("code") ON DELETE RESTRICT,
                CONSTRAINT "FK_teacher_cycle_affiliations_teachers_teacher_id" FOREIGN KEY ("teacher_id") REFERENCES "teachers" ("id") ON DELETE RESTRICT
            );
            INSERT INTO "ef_temp_teacher_cycle_affiliations" ("id", "cycle_code", "is_active", "note", "reason", "school_year", "source", "teacher_id")
            SELECT "id", "cycle_code", "is_active", "note", "reason", "school_year", "source", "teacher_id"
            FROM "teacher_cycle_affiliations";

            CREATE TABLE "ef_temp_teacher_teaching_assignments" (
                "id" INTEGER NOT NULL CONSTRAINT "PK_teacher_teaching_assignments" PRIMARY KEY AUTOINCREMENT,
                "confidence" TEXT NOT NULL DEFAULT 'review_required',
                "cycle_code" TEXT NOT NULL,
                "decided_at" TEXT NULL,
                "decided_by_user_id" INTEGER NULL,
                "decision_source" TEXT NOT NULL DEFAULT 'import_suggestion',
                "is_active" INTEGER NOT NULL,
                "level_code" TEXT NULL,
                "school_year" TEXT NOT NULL,
                "section" TEXT NULL,
                "source" TEXT NOT NULL,
                "source_file_name" TEXT NULL,
                "subject_code" TEXT NULL,
                "subject_label" TEXT NULL,
                "teacher_id" INTEGER NOT NULL,
                CONSTRAINT "CK_teacher_teaching_assignments_level_no_wildcard" CHECK (level_code <> '*'),
                CONSTRAINT "FK_teacher_teaching_assignments_cycles_cycle_code" FOREIGN KEY ("cycle_code") REFERENCES "cycles" ("code") ON DELETE RESTRICT,
                CONSTRAINT "FK_teacher_teaching_assignments_education_levels_level_code_cycle_code" FOREIGN KEY ("level_code", "cycle_code") REFERENCES "education_levels" ("level_code", "cycle_code") ON DELETE RESTRICT,
                CONSTRAINT "FK_teacher_teaching_assignments_education_subjects_subject_code" FOREIGN KEY ("subject_code") REFERENCES "education_subjects" ("subject_code") ON DELETE RESTRICT,
                CONSTRAINT "FK_teacher_teaching_assignments_sections_section_cycle_code_school_year" FOREIGN KEY ("section", "cycle_code", "school_year") REFERENCES "sections" ("section_code", "cycle_code", "school_year") ON DELETE RESTRICT,
                CONSTRAINT "FK_teacher_teaching_assignments_teachers_teacher_id" FOREIGN KEY ("teacher_id") REFERENCES "teachers" ("id") ON DELETE RESTRICT
            );
            INSERT INTO "ef_temp_teacher_teaching_assignments" ("id", "confidence", "cycle_code", "decided_at", "decided_by_user_id", "decision_source", "is_active", "level_code", "school_year", "section", "source", "source_file_name", "subject_code", "subject_label", "teacher_id")
            SELECT "id", "confidence", "cycle_code", "decided_at", "decided_by_user_id", "decision_source", "is_active", "level_code", "school_year", "section", "source", "source_file_name", "subject_code", "subject_label", "teacher_id"
            FROM "teacher_teaching_assignments";

            CREATE TABLE "ef_temp_student_files" (
                "id" INTEGER NOT NULL CONSTRAINT "PK_student_files" PRIMARY KEY AUTOINCREMENT,
                "created_at" TEXT NOT NULL,
                "cycle_code" TEXT NOT NULL,
                "deleted_at" TEXT NULL,
                "doc_key" TEXT NOT NULL,
                "is_present" INTEGER NOT NULL,
                "school_year" TEXT NOT NULL,
                "student_id" INTEGER NOT NULL,
                "updated_at" TEXT NOT NULL,
                CONSTRAINT "FK_student_files_students_student_id" FOREIGN KEY ("student_id") REFERENCES "students" ("id") ON DELETE RESTRICT
            );
            INSERT INTO "ef_temp_student_files" ("id", "created_at", "cycle_code", "deleted_at", "doc_key", "is_present", "school_year", "student_id", "updated_at")
            SELECT "id", "created_at", "cycle_code", "deleted_at", "doc_key", "is_present", "school_year", "student_id", "updated_at"
            FROM "student_files";

            CREATE TABLE "ef_temp_student_movements" (
                "id" INTEGER NOT NULL CONSTRAINT "PK_student_movements" PRIMARY KEY AUTOINCREMENT,
                "created_at" TEXT NOT NULL,
                "cycle_code" TEXT NOT NULL,
                "deleted_at" TEXT NULL,
                "from_section" TEXT NULL,
                "movement_date" TEXT NOT NULL,
                "movement_type" TEXT NOT NULL,
                "notes" TEXT NULL,
                "school_year" TEXT NOT NULL,
                "student_id" INTEGER NOT NULL,
                "to_section" TEXT NULL,
                "updated_at" TEXT NOT NULL,
                CONSTRAINT "FK_student_movements_students_student_id" FOREIGN KEY ("student_id") REFERENCES "students" ("id") ON DELETE RESTRICT
            );
            INSERT INTO "ef_temp_student_movements" ("id", "created_at", "cycle_code", "deleted_at", "from_section", "movement_date", "movement_type", "notes", "school_year", "student_id", "to_section", "updated_at")
            SELECT "id", "created_at", "cycle_code", "deleted_at", "from_section", "movement_date", "movement_type", "notes", "school_year", "student_id", "to_section", "updated_at"
            FROM "student_movements";

            CREATE TABLE "ef_temp_student_profile_data" (
                "id" INTEGER NOT NULL CONSTRAINT "PK_student_profile_data" PRIMARY KEY AUTOINCREMENT,
                "created_at" TEXT NOT NULL,
                "cycle_code" TEXT NOT NULL,
                "data_json" TEXT NOT NULL,
                "deleted_at" TEXT NULL,
                "school_year" TEXT NOT NULL,
                "student_code" TEXT NOT NULL,
                "student_id" INTEGER NOT NULL,
                "tab_key" TEXT NOT NULL,
                "updated_at" TEXT NOT NULL,
                "updated_by" TEXT NULL,
                CONSTRAINT "ck_profile_tab_key" CHECK (tab_key IN ('economic','social','health','followup','guidance')),
                CONSTRAINT "FK_student_profile_data_students_student_id" FOREIGN KEY ("student_id") REFERENCES "students" ("id") ON DELETE RESTRICT
            );
            INSERT INTO "ef_temp_student_profile_data" ("id", "created_at", "cycle_code", "data_json", "deleted_at", "school_year", "student_code", "student_id", "tab_key", "updated_at", "updated_by")
            SELECT "id", "created_at", "cycle_code", "data_json", "deleted_at", "school_year", "student_code", "student_id", "tab_key", "updated_at", "updated_by"
            FROM "student_profile_data";

            CREATE TABLE "ef_temp_student_risk_snapshot" (
                "id" INTEGER NOT NULL CONSTRAINT "PK_student_risk_snapshot" PRIMARY KEY AUTOINCREMENT,
                "created_at" TEXT NOT NULL,
                "deleted_at" TEXT NULL,
                "risk_level" TEXT NULL,
                "risk_score" INTEGER NULL,
                "school_year" TEXT NOT NULL,
                "student_code" TEXT NOT NULL,
                "student_id" INTEGER NOT NULL,
                "updated_at" TEXT NOT NULL,
                "updated_by" TEXT NULL,
                CONSTRAINT "FK_student_risk_snapshot_students_student_id" FOREIGN KEY ("student_id") REFERENCES "students" ("id") ON DELETE RESTRICT
            );
            INSERT INTO "ef_temp_student_risk_snapshot" ("id", "created_at", "deleted_at", "risk_level", "risk_score", "school_year", "student_code", "student_id", "updated_at", "updated_by")
            SELECT "id", "created_at", "deleted_at", "risk_level", "risk_score", "school_year", "student_code", "student_id", "updated_at", "updated_by"
            FROM "student_risk_snapshot";

            CREATE TABLE "ef_temp_grade_import_batches" (
                "id" INTEGER NOT NULL CONSTRAINT "PK_grade_import_batches" PRIMARY KEY AUTOINCREMENT,
                "actor_user_id" INTEGER NULL,
                "created_at" TEXT NOT NULL,
                "cycle_code" TEXT NOT NULL,
                "file_name" TEXT NOT NULL,
                "inserted" INTEGER NOT NULL,
                "school_year" TEXT NOT NULL,
                "section" TEXT NULL,
                "semester" TEXT NULL,
                "source_sha256" TEXT NULL,
                "subject_code" TEXT NOT NULL,
                "undone_at" TEXT NULL,
                "updated" INTEGER NOT NULL
            );
            INSERT INTO "ef_temp_grade_import_batches" ("id", "actor_user_id", "created_at", "cycle_code", "file_name", "inserted", "school_year", "section", "semester", "source_sha256", "subject_code", "undone_at", "updated")
            SELECT "id", "actor_user_id", "created_at", "cycle_code", "file_name", "inserted", "school_year", "section", "semester", "source_sha256", "subject_code", "undone_at", "updated"
            FROM "grade_import_batches";

            CREATE TABLE "ef_temp_grades" (
                "id" INTEGER NOT NULL CONSTRAINT "PK_grades" PRIMARY KEY AUTOINCREMENT,
                "absence" TEXT NULL,
                "assessment" TEXT NULL,
                "created_at" TEXT NULL,
                "cycle_code" TEXT NOT NULL,
                "deleted_at" TEXT NULL,
                "grade" REAL NULL,
                "import_batch_id" INTEGER NULL,
                "massar_student_id" INTEGER NULL,
                "school_year" TEXT NOT NULL,
                "section" TEXT NULL,
                "semester" TEXT NULL,
                "source_file_name" TEXT NULL,
                "source_sha256" TEXT NULL,
                "student_code" TEXT NOT NULL,
                "student_id" INTEGER NULL,
                "subject" TEXT NOT NULL,
                "subject_code" TEXT NULL,
                "teacher_id" INTEGER NULL,
                "teacher_name" TEXT NULL,
                "teacher_resolution" TEXT NULL,
                "updated_at" TEXT NULL,
                CONSTRAINT "FK_grades_cycles_cycle_code" FOREIGN KEY ("cycle_code") REFERENCES "cycles" ("code") ON DELETE RESTRICT,
                CONSTRAINT "FK_grades_education_subjects_subject" FOREIGN KEY ("subject") REFERENCES "education_subjects" ("subject_code") ON DELETE RESTRICT,
                CONSTRAINT "FK_grades_grade_import_batches_import_batch_id" FOREIGN KEY ("import_batch_id") REFERENCES "grade_import_batches" ("id") ON DELETE RESTRICT
            );
            INSERT INTO "ef_temp_grades" ("id", "absence", "assessment", "created_at", "cycle_code", "deleted_at", "grade", "import_batch_id", "massar_student_id", "school_year", "section", "semester", "source_file_name", "source_sha256", "student_code", "student_id", "subject", "subject_code", "teacher_id", "teacher_name", "teacher_resolution", "updated_at")
            SELECT "id", "absence", "assessment", "created_at", "cycle_code", "deleted_at", "grade", "import_batch_id", "massar_student_id", "school_year", "section", "semester", "source_file_name", "source_sha256", "student_code", "student_id", "subject", "subject_code", "teacher_id", "teacher_name", "teacher_resolution", "updated_at"
            FROM "grades";

            CREATE TABLE "ef_temp_grade_import_changes" (
                "id" INTEGER NOT NULL CONSTRAINT "PK_grade_import_changes" PRIMARY KEY AUTOINCREMENT,
                "action" TEXT NOT NULL,
                "batch_id" INTEGER NOT NULL,
                "grade_id" INTEGER NOT NULL,
                "new_absence" TEXT NULL,
                "new_grade" REAL NULL,
                "old_absence" TEXT NULL,
                "old_grade" REAL NULL,
                CONSTRAINT "CK_grade_import_changes_action" CHECK (action IN ('insert','update')),
                CONSTRAINT "FK_grade_import_changes_grade_import_batches_batch_id" FOREIGN KEY ("batch_id") REFERENCES "grade_import_batches" ("id") ON DELETE RESTRICT
            );
            INSERT INTO "ef_temp_grade_import_changes" ("id", "action", "batch_id", "grade_id", "new_absence", "new_grade", "old_absence", "old_grade")
            SELECT "id", "action", "batch_id", "grade_id", "new_absence", "new_grade", "old_absence", "old_grade"
            FROM "grade_import_changes";

            CREATE TABLE "ef_temp_import_batches" (
                "id" INTEGER NOT NULL CONSTRAINT "PK_import_batches" PRIMARY KEY AUTOINCREMENT,
                "actor_user_id" INTEGER NOT NULL,
                "committed_count" INTEGER NOT NULL,
                "count_unit" TEXT NULL,
                "cycle_code" TEXT NULL,
                "error_code" TEXT NULL,
                "executor_instance_id" TEXT NOT NULL,
                "finished_at_utc" TEXT NULL,
                "grade_batch_id" INTEGER NULL,
                "kind" TEXT NULL,
                "raw_coverage" TEXT NOT NULL,
                "rejected_count" INTEGER NOT NULL,
                "school_year" TEXT NULL,
                "skipped_count" INTEGER NOT NULL,
                "source_file_name" TEXT NULL,
                "source_sha256" TEXT NULL,
                "started_at_utc" TEXT NOT NULL,
                "status" TEXT NOT NULL
            );
            INSERT INTO "ef_temp_import_batches" ("id", "actor_user_id", "committed_count", "count_unit", "cycle_code", "error_code", "executor_instance_id", "finished_at_utc", "grade_batch_id", "kind", "raw_coverage", "rejected_count", "school_year", "skipped_count", "source_file_name", "source_sha256", "started_at_utc", "status")
            SELECT "id", "actor_user_id", "committed_count", "count_unit", "cycle_code", "error_code", "executor_instance_id", "finished_at_utc", "grade_batch_id", "kind", "raw_coverage", "rejected_count", "school_year", "skipped_count", "source_file_name", "source_sha256", "started_at_utc", "status"
            FROM "import_batches";

            CREATE TABLE "ef_temp_absences" (
                "id" INTEGER NOT NULL CONSTRAINT "PK_absences" PRIMARY KEY AUTOINCREMENT,
                "absence_date" TEXT NULL,
                "absence_type" TEXT NOT NULL,
                "created_at" TEXT NOT NULL,
                "cycle_code" TEXT NULL,
                "days" REAL NOT NULL,
                "deleted_at" TEXT NULL,
                "hours" REAL NOT NULL,
                "month" TEXT NOT NULL,
                "reason" TEXT NULL,
                "school_year" TEXT NOT NULL,
                "student_code" TEXT NOT NULL,
                "student_id" INTEGER NULL
            );
            INSERT INTO "ef_temp_absences" ("id", "absence_date", "absence_type", "created_at", "cycle_code", "days", "deleted_at", "hours", "month", "reason", "school_year", "student_code", "student_id")
            SELECT "id", "absence_date", "absence_type", "created_at", "cycle_code", "days", "deleted_at", "hours", "month", "reason", "school_year", "student_code", "student_id"
            FROM "absences";

            CREATE TABLE "ef_temp_absence_days" (
                "id" INTEGER NOT NULL CONSTRAINT "PK_absence_days" PRIMARY KEY AUTOINCREMENT,
                "absence_date" TEXT NOT NULL,
                "absence_type" TEXT NOT NULL,
                "created_at" TEXT NOT NULL,
                "cycle_code" TEXT NULL,
                "deleted_at" TEXT NULL,
                "hours" REAL NOT NULL,
                "is_full_day" INTEGER NOT NULL,
                "reason" TEXT NULL,
                "school_year" TEXT NOT NULL,
                "slots" TEXT NOT NULL,
                "source" TEXT NOT NULL,
                "student_code" TEXT NOT NULL,
                "student_id" INTEGER NULL
            );
            INSERT INTO "ef_temp_absence_days" ("id", "absence_date", "absence_type", "created_at", "cycle_code", "deleted_at", "hours", "is_full_day", "reason", "school_year", "slots", "source", "student_code", "student_id")
            SELECT "id", "absence_date", "absence_type", "created_at", "cycle_code", "deleted_at", "hours", "is_full_day", "reason", "school_year", "slots", "source", "student_code", "student_id"
            FROM "absence_days";

            CREATE TABLE "ef_temp_class_session_status" (
                "id" INTEGER NOT NULL CONSTRAINT "PK_class_session_status" PRIMARY KEY AUTOINCREMENT,
                "created_at" TEXT NOT NULL,
                "cycle_code" TEXT NULL,
                "deleted_at" TEXT NULL,
                "school_year" TEXT NOT NULL,
                "section" TEXT NOT NULL,
                "session_date" TEXT NOT NULL,
                "slot" TEXT NOT NULL,
                "status" TEXT NOT NULL
            );
            INSERT INTO "ef_temp_class_session_status" ("id", "created_at", "cycle_code", "deleted_at", "school_year", "section", "session_date", "slot", "status")
            SELECT "id", "created_at", "cycle_code", "deleted_at", "school_year", "section", "session_date", "slot", "status"
            FROM "class_session_status";

            CREATE TABLE "ef_temp_correspondence" (
                "id" INTEGER NOT NULL CONSTRAINT "PK_correspondence" PRIMARY KEY AUTOINCREMENT,
                "created_at" TEXT NOT NULL,
                "cycle_code" TEXT NULL,
                "deleted_at" TEXT NULL,
                "letter_date" TEXT NULL,
                "letter_type" TEXT NOT NULL,
                "printed" INTEGER NOT NULL,
                "school_year" TEXT NOT NULL,
                "student_code" TEXT NULL,
                "student_id" INTEGER NULL,
                "total_hours" REAL NOT NULL
            );
            INSERT INTO "ef_temp_correspondence" ("id", "created_at", "cycle_code", "deleted_at", "letter_date", "letter_type", "printed", "school_year", "student_code", "student_id", "total_hours")
            SELECT "id", "created_at", "cycle_code", "deleted_at", "letter_date", "letter_type", "printed", "school_year", "student_code", "student_id", "total_hours"
            FROM "correspondence";

            CREATE TABLE "ef_temp_staff_attendance" (
                "id" INTEGER NOT NULL CONSTRAINT "PK_staff_attendance" PRIMARY KEY AUTOINCREMENT,
                "absence_period" TEXT NOT NULL,
                "arrival_time" TEXT NULL,
                "attendance_date" TEXT NOT NULL,
                "created_at" TEXT NOT NULL,
                "deleted_at" TEXT NULL,
                "late_duration" INTEGER NULL,
                "notes" TEXT NULL,
                "reason" TEXT NULL,
                "school_year" TEXT NOT NULL,
                "subject" TEXT NULL,
                "teacher_id" INTEGER NULL,
                "teacher_name" TEXT NULL,
                "type" TEXT NOT NULL,
                "updated_at" TEXT NOT NULL
            );
            INSERT INTO "ef_temp_staff_attendance" ("id", "absence_period", "arrival_time", "attendance_date", "created_at", "deleted_at", "late_duration", "notes", "reason", "school_year", "subject", "teacher_id", "teacher_name", "type", "updated_at")
            SELECT "id", "absence_period", "arrival_time", "attendance_date", "created_at", "deleted_at", "late_duration", "notes", "reason", "school_year", "subject", "teacher_id", "teacher_name", "type", "updated_at"
            FROM "staff_attendance";

            CREATE TABLE "ef_temp_compensation_tracking" (
                "id" INTEGER NOT NULL CONSTRAINT "PK_compensation_tracking" PRIMARY KEY AUTOINCREMENT,
                "absence_date" TEXT NOT NULL,
                "compensated" INTEGER NOT NULL DEFAULT 0,
                "compensated_date" TEXT NULL,
                "created_at" TEXT NOT NULL,
                "cycle_code" TEXT NULL,
                "deleted_at" TEXT NULL,
                "notes" TEXT NULL,
                "period_slot" TEXT NOT NULL,
                "period_time" TEXT NULL,
                "reason" TEXT NULL,
                "school_year" TEXT NOT NULL,
                "section" TEXT NOT NULL,
                "subject" TEXT NULL,
                "teacher_id" INTEGER NULL,
                "teacher_name" TEXT NOT NULL,
                "updated_at" TEXT NOT NULL
            );
            INSERT INTO "ef_temp_compensation_tracking" ("id", "absence_date", "compensated", "compensated_date", "created_at", "cycle_code", "deleted_at", "notes", "period_slot", "period_time", "reason", "school_year", "section", "subject", "teacher_id", "teacher_name", "updated_at")
            SELECT "id", "absence_date", "compensated", "compensated_date", "created_at", "cycle_code", "deleted_at", "notes", "period_slot", "period_time", "reason", "school_year", "section", "subject", "teacher_id", "teacher_name", "updated_at"
            FROM "compensation_tracking";

            CREATE TABLE "ef_temp_login_attempts" (
                "user_id" INTEGER NOT NULL CONSTRAINT "PK_login_attempts" PRIMARY KEY,
                "attempts" INTEGER NOT NULL,
                "locked_until_ms" INTEGER NOT NULL,
                "updated_at_ms" INTEGER NOT NULL
            );
            INSERT INTO "ef_temp_login_attempts" ("user_id", "attempts", "locked_until_ms", "updated_at_ms")
            SELECT "user_id", "attempts", "locked_until_ms", "updated_at_ms"
            FROM "login_attempts";

            CREATE TABLE "ef_temp_rule_cycle_policies" (
                "id" INTEGER NOT NULL CONSTRAINT "PK_rule_cycle_policies" PRIMARY KEY AUTOINCREMENT,
                "algorithm" TEXT NOT NULL,
                "created_at" TEXT NOT NULL,
                "cycle_code" TEXT NOT NULL,
                "deleted_at" TEXT NULL,
                "effective_from" TEXT NOT NULL,
                "effective_to" TEXT NOT NULL,
                "grading_json" TEXT NOT NULL,
                "memo_ref" TEXT NOT NULL,
                "rule_set_id" INTEGER NOT NULL,
                "source_kind" TEXT NOT NULL,
                "source_note" TEXT NULL,
                "updated_at" TEXT NOT NULL,
                CONSTRAINT "FK_rule_cycle_policies_stage_rule_sets_rule_set_id" FOREIGN KEY ("rule_set_id") REFERENCES "stage_rule_sets" ("id") ON DELETE RESTRICT
            );
            INSERT INTO "ef_temp_rule_cycle_policies" ("id", "algorithm", "created_at", "cycle_code", "deleted_at", "effective_from", "effective_to", "grading_json", "memo_ref", "rule_set_id", "source_kind", "source_note", "updated_at")
            SELECT "id", "algorithm", "created_at", "cycle_code", "deleted_at", "effective_from", "effective_to", "grading_json", "memo_ref", "rule_set_id", "source_kind", "source_note", "updated_at"
            FROM "rule_cycle_policies";

            CREATE TABLE "ef_temp_teachers" (
                "id" INTEGER NOT NULL CONSTRAINT "PK_teachers" PRIMARY KEY AUTOINCREMENT,
                "active" INTEGER NOT NULL DEFAULT 1,
                "address" TEXT NULL,
                "birth_date" TEXT NULL,
                "birth_place" TEXT NULL,
                "cadre" TEXT NULL,
                "cin" TEXT NULL,
                "created_at" TEXT NOT NULL,
                "deleted_at" TEXT NULL,
                "echelon" INTEGER NULL,
                "email" TEXT NULL,
                "full_name" TEXT NOT NULL,
                "full_name_fr" TEXT NULL,
                "function_title" TEXT NULL,
                "gender" TEXT NULL,
                "grade" TEXT NULL,
                "hire_date" TEXT NULL,
                "is_assigned" INTEGER NOT NULL DEFAULT 0,
                "is_surplus" INTEGER NOT NULL DEFAULT 0,
                "marital_status" TEXT NULL,
                "phone" TEXT NULL,
                "position" TEXT NULL,
                "ppr" TEXT NULL,
                "school_year" TEXT NOT NULL,
                "scope_type" TEXT NULL,
                "source" TEXT NULL,
                "source_function_code" TEXT NULL,
                "specialty_subject" TEXT NULL,
                "statut" TEXT NULL,
                "subject" TEXT NULL,
                "updated_at" TEXT NOT NULL
            );
            INSERT INTO "ef_temp_teachers" ("id", "active", "address", "birth_date", "birth_place", "cadre", "cin", "created_at", "deleted_at", "echelon", "email", "full_name", "full_name_fr", "function_title", "gender", "grade", "hire_date", "is_assigned", "is_surplus", "marital_status", "phone", "position", "ppr", "school_year", "scope_type", "source", "source_function_code", "specialty_subject", "statut", "subject", "updated_at")
            SELECT "id", "active", "address", "birth_date", "birth_place", "cadre", "cin", "created_at", "deleted_at", "echelon", "email", "full_name", "full_name_fr", "function_title", "gender", "grade", "hire_date", "is_assigned", "is_surplus", "marital_status", "phone", "position", "ppr", "school_year", "scope_type", "source", "source_function_code", "specialty_subject", "statut", "subject", "updated_at"
            FROM "teachers";

            CREATE TABLE "ef_temp_students" (
                "id" INTEGER NOT NULL CONSTRAINT "PK_students" PRIMARY KEY AUTOINCREMENT,
                "birth_date" TEXT NULL,
                "birth_place" TEXT NOT NULL,
                "code" TEXT NOT NULL,
                "created_at" TEXT NOT NULL,
                "cycle_code" TEXT NOT NULL,
                "deleted_at" TEXT NULL,
                "family_name" TEXT NULL,
                "full_name" TEXT NOT NULL,
                "gender" TEXT NULL,
                "level" TEXT NOT NULL,
                "normalized_full_name" TEXT NULL,
                "normalizer_version" INTEGER NULL,
                "registration_type" TEXT NOT NULL,
                "school_name" TEXT NOT NULL,
                "school_year" TEXT NOT NULL,
                "section" TEXT NULL,
                "status" TEXT NOT NULL,
                "updated_at" TEXT NOT NULL,
                CONSTRAINT "FK_students_cycles_cycle_code" FOREIGN KEY ("cycle_code") REFERENCES "cycles" ("code") ON DELETE RESTRICT,
                CONSTRAINT "FK_students_sections_section_cycle_code_school_year" FOREIGN KEY ("section", "cycle_code", "school_year") REFERENCES "sections" ("section_code", "cycle_code", "school_year") ON DELETE RESTRICT
            );
            INSERT INTO "ef_temp_students" ("id", "birth_date", "birth_place", "code", "created_at", "cycle_code", "deleted_at", "family_name", "full_name", "gender", "level", "normalized_full_name", "normalizer_version", "registration_type", "school_name", "school_year", "section", "status", "updated_at")
            SELECT "id", "birth_date", "birth_place", "code", "created_at", "cycle_code", "deleted_at", "family_name", "full_name", "gender", "level", "normalized_full_name", "normalizer_version", "registration_type", "school_name", "school_year", "section", "status", "updated_at"
            FROM "students";

            CREATE TABLE "ef_temp_users" (
                "id" INTEGER NOT NULL CONSTRAINT "PK_users" PRIMARY KEY AUTOINCREMENT,
                "created_at" TEXT NOT NULL,
                "disabled" INTEGER NOT NULL,
                "email" TEXT NULL,
                "last_login_at" TEXT NULL,
                "must_change_password" INTEGER NOT NULL,
                "name" TEXT NOT NULL,
                "password_hash" TEXT NULL,
                "role" TEXT NOT NULL
            );
            INSERT INTO "ef_temp_users" ("id", "created_at", "disabled", "email", "last_login_at", "must_change_password", "name", "password_hash", "role")
            SELECT "id", "created_at", "disabled", "email", "last_login_at", "must_change_password", "name", "password_hash", "role"
            FROM "users";
            """;

        private const string DownSwapSql =
            """
            DROP TABLE "teacher_qualifications";
            ALTER TABLE "ef_temp_teacher_qualifications" RENAME TO "teacher_qualifications";
            DROP TABLE "teacher_profile_details";
            ALTER TABLE "ef_temp_teacher_profile_details" RENAME TO "teacher_profile_details";
            DROP TABLE "teacher_aliases";
            ALTER TABLE "ef_temp_teacher_aliases" RENAME TO "teacher_aliases";
            DROP TABLE "teacher_cycle_affiliations";
            ALTER TABLE "ef_temp_teacher_cycle_affiliations" RENAME TO "teacher_cycle_affiliations";
            DROP TABLE "teacher_teaching_assignments";
            ALTER TABLE "ef_temp_teacher_teaching_assignments" RENAME TO "teacher_teaching_assignments";
            DROP TABLE "student_files";
            ALTER TABLE "ef_temp_student_files" RENAME TO "student_files";
            DROP TABLE "student_movements";
            ALTER TABLE "ef_temp_student_movements" RENAME TO "student_movements";
            DROP TABLE "student_profile_data";
            ALTER TABLE "ef_temp_student_profile_data" RENAME TO "student_profile_data";
            DROP TABLE "student_risk_snapshot";
            ALTER TABLE "ef_temp_student_risk_snapshot" RENAME TO "student_risk_snapshot";
            DROP TABLE "grade_import_changes";
            ALTER TABLE "ef_temp_grade_import_changes" RENAME TO "grade_import_changes";
            DROP TABLE "import_batches";
            ALTER TABLE "ef_temp_import_batches" RENAME TO "import_batches";
            DROP TABLE "grades";
            ALTER TABLE "ef_temp_grades" RENAME TO "grades";
            DROP TABLE "grade_import_batches";
            ALTER TABLE "ef_temp_grade_import_batches" RENAME TO "grade_import_batches";
            DROP TABLE "absences";
            ALTER TABLE "ef_temp_absences" RENAME TO "absences";
            DROP TABLE "absence_days";
            ALTER TABLE "ef_temp_absence_days" RENAME TO "absence_days";
            DROP TABLE "class_session_status";
            ALTER TABLE "ef_temp_class_session_status" RENAME TO "class_session_status";
            DROP TABLE "correspondence";
            ALTER TABLE "ef_temp_correspondence" RENAME TO "correspondence";
            DROP TABLE "staff_attendance";
            ALTER TABLE "ef_temp_staff_attendance" RENAME TO "staff_attendance";
            DROP TABLE "compensation_tracking";
            ALTER TABLE "ef_temp_compensation_tracking" RENAME TO "compensation_tracking";
            DROP TABLE "login_attempts";
            ALTER TABLE "ef_temp_login_attempts" RENAME TO "login_attempts";
            DROP TABLE "rule_cycle_policies";
            ALTER TABLE "ef_temp_rule_cycle_policies" RENAME TO "rule_cycle_policies";
            DROP TABLE "teachers";
            ALTER TABLE "ef_temp_teachers" RENAME TO "teachers";
            DROP TABLE "students";
            ALTER TABLE "ef_temp_students" RENAME TO "students";
            DROP TABLE "users";
            ALTER TABLE "ef_temp_users" RENAME TO "users";
            """;

        private const string DownIndexesSql =
            """
            CREATE UNIQUE INDEX "IX_teachers_ppr_school_year" ON "teachers" ("ppr", "school_year") WHERE ppr IS NOT NULL AND ppr <> '' AND deleted_at IS NULL;
            CREATE INDEX "IX_teachers_school_year" ON "teachers" ("school_year");
            CREATE UNIQUE INDEX "IX_students_code_school_year" ON "students" ("code", "school_year") WHERE deleted_at IS NULL;
            CREATE INDEX "IX_students_cycle_code" ON "students" ("cycle_code");
            CREATE INDEX "IX_students_school_year_cycle_code_normalized_full_name" ON "students" ("school_year", "cycle_code", "normalized_full_name");
            CREATE INDEX "IX_students_school_year_cycle_code_section" ON "students" ("school_year", "cycle_code", "section");
            CREATE INDEX "IX_students_school_year_cycle_code_status" ON "students" ("school_year", "cycle_code", "status");
            CREATE INDEX "IX_students_section_cycle_code_school_year" ON "students" ("section", "cycle_code", "school_year");
            CREATE UNIQUE INDEX "IX_users_email" ON "users" ("email");
            CREATE UNIQUE INDEX "IX_users_name" ON "users" ("name" COLLATE NOCASE);
            CREATE UNIQUE INDEX "IX_teacher_profile_details_teacher_id_school_year" ON "teacher_profile_details" ("teacher_id", "school_year") WHERE deleted_at IS NULL;
            CREATE INDEX "IX_teacher_qualifications_teacher_profile_details_id_sort_order" ON "teacher_qualifications" ("teacher_profile_details_id", "sort_order");
            CREATE INDEX "IX_teacher_aliases_school_year_alias_normalized" ON "teacher_aliases" ("school_year", "alias_normalized");
            CREATE INDEX "IX_teacher_aliases_teacher_id_school_year" ON "teacher_aliases" ("teacher_id", "school_year");
            CREATE UNIQUE INDEX "IX_teacher_aliases_teacher_id_school_year_alias_normalized" ON "teacher_aliases" ("teacher_id", "school_year", "alias_normalized") WHERE deleted_at IS NULL;
            CREATE INDEX "IX_teacher_cycle_affiliations_cycle_code" ON "teacher_cycle_affiliations" ("cycle_code");
            CREATE UNIQUE INDEX "IX_teacher_cycle_affiliations_teacher_id_school_year_cycle_code" ON "teacher_cycle_affiliations" ("teacher_id", "school_year", "cycle_code");
            CREATE INDEX "IX_teacher_teaching_assignments_cycle_code" ON "teacher_teaching_assignments" ("cycle_code");
            CREATE INDEX "IX_teacher_teaching_assignments_cycle_code_school_year" ON "teacher_teaching_assignments" ("cycle_code", "school_year");
            CREATE INDEX "IX_teacher_teaching_assignments_cycle_code_school_year_confidence_is_active" ON "teacher_teaching_assignments" ("cycle_code", "school_year", "confidence", "is_active");
            CREATE INDEX "IX_teacher_teaching_assignments_level_code_cycle_code" ON "teacher_teaching_assignments" ("level_code", "cycle_code");
            CREATE INDEX "IX_teacher_teaching_assignments_section_cycle_code_school_year" ON "teacher_teaching_assignments" ("section", "cycle_code", "school_year");
            CREATE INDEX "IX_teacher_teaching_assignments_subject_code" ON "teacher_teaching_assignments" ("subject_code");
            CREATE INDEX "IX_teacher_teaching_assignments_teacher_id_school_year" ON "teacher_teaching_assignments" ("teacher_id", "school_year");
            CREATE UNIQUE INDEX "ix_teacher_teaching_assignments_unique_scope"
            ON "teacher_teaching_assignments" (
                "teacher_id",
                "school_year",
                "cycle_code",
                IFNULL("level_code", char(0)),
                IFNULL("section", char(0)),
                IFNULL("subject_code", char(0))
            );
            CREATE UNIQUE INDEX "IX_student_files_student_id_doc_key_school_year" ON "student_files" ("student_id", "doc_key", "school_year") WHERE deleted_at IS NULL;
            CREATE INDEX "IX_student_movements_school_year_cycle_code" ON "student_movements" ("school_year", "cycle_code");
            CREATE INDEX "IX_student_movements_student_id" ON "student_movements" ("student_id");
            CREATE UNIQUE INDEX "IX_student_profile_data_student_code_tab_key_school_year" ON "student_profile_data" ("student_code", "tab_key", "school_year") WHERE deleted_at IS NULL;
            CREATE INDEX "IX_student_profile_data_student_id" ON "student_profile_data" ("student_id");
            CREATE UNIQUE INDEX "IX_student_risk_snapshot_student_code_school_year" ON "student_risk_snapshot" ("student_code", "school_year") WHERE deleted_at IS NULL;
            CREATE INDEX "IX_student_risk_snapshot_student_id" ON "student_risk_snapshot" ("student_id");
            CREATE INDEX "IX_grade_import_batches_created_at" ON "grade_import_batches" ("created_at");
            CREATE INDEX "IX_grade_import_batches_school_year_cycle_code_subject_code_semester" ON "grade_import_batches" ("school_year", "cycle_code", "subject_code", "semester");
            CREATE INDEX "IX_grade_import_changes_batch_id" ON "grade_import_changes" ("batch_id");
            CREATE INDEX "IX_grade_import_changes_grade_id" ON "grade_import_changes" ("grade_id");
            CREATE INDEX "IX_grades_cycle_code" ON "grades" ("cycle_code");
            CREATE UNIQUE INDEX "ix_grades_identity_active" ON "grades" ("school_year", "student_code", "subject_code", "assessment", "semester") WHERE subject_code IS NOT NULL AND assessment IS NOT NULL AND semester IS NOT NULL AND deleted_at IS NULL;
            CREATE UNIQUE INDEX "ix_grades_identity_null_semester_active" ON "grades" ("school_year", "student_code", "subject_code", "assessment") WHERE subject_code IS NOT NULL AND assessment IS NOT NULL AND semester IS NULL AND deleted_at IS NULL;
            CREATE INDEX "IX_grades_import_batch_id" ON "grades" ("import_batch_id");
            CREATE UNIQUE INDEX "ix_grades_legacy_active" ON "grades" ("school_year", "student_code", "subject", "semester") WHERE subject_code IS NULL AND semester IS NOT NULL AND deleted_at IS NULL;
            CREATE UNIQUE INDEX "ix_grades_legacy_null_semester_active" ON "grades" ("school_year", "student_code", "subject") WHERE subject_code IS NULL AND semester IS NULL AND deleted_at IS NULL;
            CREATE INDEX "IX_grades_school_year_cycle_code" ON "grades" ("school_year", "cycle_code");
            CREATE INDEX "IX_grades_school_year_cycle_code_subject_code_semester" ON "grades" ("school_year", "cycle_code", "subject_code", "semester");
            CREATE INDEX "IX_grades_school_year_teacher_id" ON "grades" ("school_year", "teacher_id");
            CREATE INDEX "IX_grades_subject" ON "grades" ("subject");
            CREATE INDEX "ix_import_batches_school_year_cycle_code_started_at_utc" ON "import_batches" ("school_year", "cycle_code", "started_at_utc");
            CREATE INDEX "IX_absences_school_year_cycle_code" ON "absences" ("school_year", "cycle_code");
            CREATE INDEX "IX_absences_school_year_student_code" ON "absences" ("school_year", "student_code");
            CREATE UNIQUE INDEX "IX_absences_student_code_month_school_year_absence_type" ON "absences" ("student_code", "month", "school_year", "absence_type") WHERE deleted_at IS NULL;
            CREATE INDEX "IX_absence_days_school_year_cycle_code_absence_date" ON "absence_days" ("school_year", "cycle_code", "absence_date");
            CREATE UNIQUE INDEX "IX_absence_days_student_code_absence_date_school_year" ON "absence_days" ("student_code", "absence_date", "school_year") WHERE deleted_at IS NULL;
            CREATE UNIQUE INDEX "IX_class_session_status_section_session_date_slot_school_year_cycle_code" ON "class_session_status" ("section", "session_date", "slot", "school_year", "cycle_code") WHERE deleted_at IS NULL;
            CREATE INDEX "IX_correspondence_school_year_cycle_code" ON "correspondence" ("school_year", "cycle_code");
            CREATE INDEX "IX_correspondence_school_year_student_code" ON "correspondence" ("school_year", "student_code");
            CREATE INDEX "IX_staff_attendance_school_year_attendance_date" ON "staff_attendance" ("school_year", "attendance_date");
            CREATE UNIQUE INDEX "IX_compensation_tracking_absence_date_teacher_name_section_period_slot_school_year" ON "compensation_tracking" ("absence_date", "teacher_name", "section", "period_slot", "school_year") WHERE deleted_at IS NULL;
            CREATE INDEX "IX_compensation_tracking_school_year_teacher_id" ON "compensation_tracking" ("school_year", "teacher_id");
            CREATE UNIQUE INDEX "IX_rule_cycle_policies_rule_set_id_cycle_code" ON "rule_cycle_policies" ("rule_set_id", "cycle_code") WHERE deleted_at IS NULL;
            """;

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(SchemaIntegrityMigrationHistory.RefuseSupersededMigrationsSql);

            // SQLite can change FK enforcement only outside the rebuild transaction.
            migrationBuilder.Sql("PRAGMA foreign_keys = 0;", suppressTransaction: true);
            migrationBuilder.Sql(CustomSchemaObjectsPreflightSql);
            migrationBuilder.Sql(BuildIndexDefinitionPreflightSql(DownIndexesSql, ParentIndexesSql, ChildIndexesSql));
            migrationBuilder.Sql(CustomSchemaObjectsPreflightCleanupSql);
            migrationBuilder.Sql(SchemaIntegrityMigrationPreflight.SubjectCatalogSql);
            migrationBuilder.Sql(CaptureAutoincrementSequencesSql);
            migrationBuilder.Sql(PreRebuildHygieneSql);
            migrationBuilder.Sql(ParentStagePrepSql);
            migrationBuilder.Sql(ParentSwapSql);
            migrationBuilder.Sql(ParentIndexesSql);
            migrationBuilder.Sql(ChildStagePrepSql);
            migrationBuilder.Sql(ChildSwapSql);
            migrationBuilder.Sql(ChildIndexesSql);
            migrationBuilder.Sql(RestoreAutoincrementSequencesSql);

            // Turning FK enforcement back on does not validate rows copied during the rebuild.
            migrationBuilder.Sql(ForeignKeyCheckSql);
            migrationBuilder.Sql("PRAGMA foreign_keys = 1;", suppressTransaction: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(SchemaIntegrityMigrationHistory.RefuseSupersededMigrationsSql);

            // SQLite can change FK enforcement only outside the downgrade transaction.
            migrationBuilder.Sql("PRAGMA foreign_keys = 0;", suppressTransaction: true);
            migrationBuilder.Sql(CustomSchemaObjectsPreflightSql);
            migrationBuilder.Sql(BuildIndexDefinitionPreflightSql(ParentIndexesSql, ChildIndexesSql));
            migrationBuilder.Sql(CustomSchemaObjectsPreflightCleanupSql);
            migrationBuilder.Sql(CaptureAutoincrementSequencesSql);
            migrationBuilder.Sql(DownStagePrepSql);
            migrationBuilder.Sql(DownSwapSql);
            migrationBuilder.Sql(DownIndexesSql);
            migrationBuilder.Sql(RestoreAutoincrementSequencesSql);
            migrationBuilder.Sql(ForeignKeyCheckSql);
            migrationBuilder.Sql("PRAGMA foreign_keys = 1;", suppressTransaction: true);
        }
    }
}
