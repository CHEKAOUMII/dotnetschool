namespace Pencil2.Infrastructure.Migrations;

/// <summary>
/// Shared SQL preflight checks executed before destructive hygiene or schema DDL in
/// migrations 0025 and 0026. All checks abort the active migration transaction with
/// stable per-table diagnostics without exposing student details or filenames.
/// </summary>
internal static class SchemaIntegrityMigrationPreflight
{
    /// <summary>
    /// Verifies that every existing <c>grade_import_batches.subject_code</c> and non-null
    /// <c>grades.subject_code</c> resolves to a row in <c>education_subjects</c> (including
    /// soft-deleted catalog rows, matching SQLite foreign-key enforcement). Shared by
    /// migrations 0025 and 0026 before any hygiene runs.
    /// </summary>
    internal const string SubjectCatalogSql =
        """
        DROP TRIGGER IF EXISTS temp."_mig_preflight_subject_catalog_guard";
        DROP TABLE IF EXISTS temp."_mig_preflight_subject_catalog";

        CREATE TEMP TABLE "_mig_preflight_subject_catalog" (
            "missing_batches" INTEGER NOT NULL,
            "missing_grades" INTEGER NOT NULL
        );

        CREATE TEMP TRIGGER "_mig_preflight_subject_catalog_guard"
        BEFORE INSERT ON "_mig_preflight_subject_catalog"
        BEGIN
            SELECT CASE
                WHEN NEW."missing_batches" > 0 AND NEW."missing_grades" > 0 THEN
                    RAISE(ABORT, 'migration_preflight: missing education_subjects catalog rows referenced by grade_import_batches and grades; reconcile subject_code against education_subjects before retrying.')
                WHEN NEW."missing_batches" > 0 THEN
                    RAISE(ABORT, 'migration_preflight: missing education_subjects catalog rows referenced by grade_import_batches; reconcile subject_code against education_subjects before retrying.')
                WHEN NEW."missing_grades" > 0 THEN
                    RAISE(ABORT, 'migration_preflight: missing education_subjects catalog rows referenced by grades; reconcile subject_code against education_subjects before retrying.')
            END;
        END;

        INSERT INTO temp."_mig_preflight_subject_catalog" ("missing_batches", "missing_grades")
        SELECT
            (SELECT COUNT(*)
             FROM main."grade_import_batches" b
             WHERE NOT EXISTS (
                 SELECT 1
                 FROM main."education_subjects" s
                 WHERE s."subject_code" = b."subject_code"
             )),
            (SELECT COUNT(*)
             FROM main."grades" g
             WHERE g."subject_code" IS NOT NULL
               AND NOT EXISTS (
                   SELECT 1
                    FROM main."education_subjects" s
                   WHERE s."subject_code" = g."subject_code"
               ));

        DROP TABLE IF EXISTS temp."_mig_preflight_subject_catalog";
        """;

    private const string Migration0025CustomObjectsPrefix =
        """
        DROP TRIGGER IF EXISTS temp."_mig0025_custom_objects_guard";
        DROP TABLE IF EXISTS temp."_mig0025_custom_objects";
        DROP TABLE IF EXISTS temp."_mig0025_expected_indexes";
        DROP TABLE IF EXISTS temp."_mig0025_actual_indexes";
        DROP TABLE IF EXISTS temp."_mig0025_dropped_indexes";

        CREATE TEMP TABLE "_mig0025_custom_objects" (
            "check_key" TEXT NOT NULL,
            "violation_count" INTEGER NOT NULL
        );

        CREATE TEMP TABLE "_mig0025_expected_indexes" (
            "table_name" TEXT NOT NULL,
            "index_name" TEXT NOT NULL,
            "normalized_sql" TEXT NOT NULL
        );

        CREATE TEMP TABLE "_mig0025_dropped_indexes" (
            "index_name" TEXT NOT NULL,
            "table_name" TEXT NOT NULL
        );

        CREATE TEMP TABLE "_mig0025_actual_indexes" AS
        SELECT LOWER("tbl_name") AS "table_name",
               LOWER("name") AS "index_name",
               REPLACE(REPLACE("sql", CHAR(13) || CHAR(10), CHAR(10)), CHAR(10), ' ') AS "normalized_sql"
        FROM main."sqlite_schema"
        WHERE "type" = 'index'
          AND "sql" IS NOT NULL
          AND LOWER("tbl_name") IN (
              'users',
              'teacher_teaching_assignments',
              'grades'
          );

        CREATE TEMP TRIGGER "_mig0025_custom_objects_guard"
        BEFORE INSERT ON "_mig0025_custom_objects"
        BEGIN
            SELECT CASE
                WHEN NEW."check_key" = 'users_index_unexpected' AND NEW."violation_count" > 0 THEN
                    RAISE(ABORT, 'migration_0025_preflight: unexpected custom index on table users; review and remove or migrate it deliberately before retrying.')
                WHEN NEW."check_key" = 'users_index_redefined' AND NEW."violation_count" > 0 THEN
                    RAISE(ABORT, 'migration_0025_preflight: repository-owned index on table users differs from the applicable source definition; restore it or migrate the redefinition deliberately.')
                WHEN NEW."check_key" = 'users_trigger' AND NEW."violation_count" > 0 THEN
                    RAISE(ABORT, 'migration_0025_preflight: unexpected custom trigger on table users; review and remove or migrate it deliberately before retrying.')
                WHEN NEW."check_key" = 'teacher_teaching_assignments_index_unexpected' AND NEW."violation_count" > 0 THEN
                    RAISE(ABORT, 'migration_0025_preflight: unexpected custom index on table teacher_teaching_assignments; review and remove or migrate it deliberately before retrying.')
                WHEN NEW."check_key" = 'teacher_teaching_assignments_index_redefined' AND NEW."violation_count" > 0 THEN
                    RAISE(ABORT, 'migration_0025_preflight: repository-owned index on table teacher_teaching_assignments differs from the applicable source definition; restore it or migrate the redefinition deliberately.')
                WHEN NEW."check_key" = 'teacher_teaching_assignments_trigger' AND NEW."violation_count" > 0 THEN
                    RAISE(ABORT, 'migration_0025_preflight: unexpected custom trigger on table teacher_teaching_assignments; review and remove or migrate it deliberately before retrying.')
                WHEN NEW."check_key" = 'grades_index_unexpected' AND NEW."violation_count" > 0 THEN
                    RAISE(ABORT, 'migration_0025_preflight: unexpected custom index on table grades; review and remove or migrate it deliberately before retrying.')
                WHEN NEW."check_key" = 'grades_index_redefined' AND NEW."violation_count" > 0 THEN
                    RAISE(ABORT, 'migration_0025_preflight: repository-owned index on table grades differs from the applicable source definition; restore it or migrate the redefinition deliberately.')
                WHEN NEW."check_key" = 'grades_trigger' AND NEW."violation_count" > 0 THEN
                    RAISE(ABORT, 'migration_0025_preflight: unexpected custom trigger on table grades; review and remove or migrate it deliberately before retrying.')
                 WHEN NEW."check_key" = 'temp_shadow' AND NEW."violation_count" > 0 THEN
                     RAISE(ABORT, 'migration_0025_preflight: a temporary table or view shadows a table needed by the migration.')
                WHEN NEW."check_key" = 'owner_IX_users_name' AND NEW."violation_count" > 0 THEN
                    RAISE(ABORT, 'migration_0025_preflight: index IX_users_name is attached to an unexpected table instead of users.')
                WHEN NEW."check_key" = 'owner_IX_tta_legacy_unique' AND NEW."violation_count" > 0 THEN
                    RAISE(ABORT, 'migration_0025_preflight: index IX_teacher_teaching_assignments_teacher_id_school_year_cycle_code_level_code_section_subject_code is attached to an unexpected table instead of teacher_teaching_assignments.')
                WHEN NEW."check_key" = 'owner_ix_tta_unique_scope' AND NEW."violation_count" > 0 THEN
                    RAISE(ABORT, 'migration_0025_preflight: index ix_teacher_teaching_assignments_unique_scope is attached to an unexpected table instead of teacher_teaching_assignments.')
                WHEN NEW."check_key" = 'owner_ix_grades_identity_active' AND NEW."violation_count" > 0 THEN
                    RAISE(ABORT, 'migration_0025_preflight: index ix_grades_identity_active is attached to an unexpected table instead of grades.')
                WHEN NEW."check_key" = 'owner_ix_grades_identity_null_semester_active' AND NEW."violation_count" > 0 THEN
                    RAISE(ABORT, 'migration_0025_preflight: index ix_grades_identity_null_semester_active is attached to an unexpected table instead of grades.')
                WHEN NEW."check_key" = 'owner_ix_grades_legacy_active' AND NEW."violation_count" > 0 THEN
                    RAISE(ABORT, 'migration_0025_preflight: index ix_grades_legacy_active is attached to an unexpected table instead of grades.')
                WHEN NEW."check_key" = 'owner_ix_grades_legacy_null_semester_active' AND NEW."violation_count" > 0 THEN
                    RAISE(ABORT, 'migration_0025_preflight: index ix_grades_legacy_null_semester_active is attached to an unexpected table instead of grades.')
            END;
        END;

         INSERT INTO temp."_mig0025_custom_objects" ("check_key", "violation_count")
         SELECT 'temp_shadow', COUNT(*)
         FROM temp."sqlite_schema"
         WHERE "type" IN ('table', 'view')
           AND LOWER("name") IN ('users', 'grades', 'teacher_teaching_assignments', 'audit_log');

        """;

    private const string Migration0025UpExpectedIndexes =
        """
        INSERT INTO temp."_mig0025_expected_indexes" ("table_name", "index_name", "normalized_sql")
        VALUES
            ('grades', 'ix_grades_cycle_code', 'CREATE INDEX "IX_grades_cycle_code" ON "grades" ("cycle_code")'),
            ('grades', 'ix_grades_import_batch_id', 'CREATE INDEX "IX_grades_import_batch_id" ON "grades" ("import_batch_id")'),
            ('grades', 'ix_grades_school_year_cycle_code', 'CREATE INDEX "IX_grades_school_year_cycle_code" ON "grades" ("school_year", "cycle_code")'),
            ('grades', 'ix_grades_school_year_cycle_code_subject_code_semester', 'CREATE INDEX "IX_grades_school_year_cycle_code_subject_code_semester" ON "grades" ("school_year", "cycle_code", "subject_code", "semester")'),
            ('grades', 'ix_grades_school_year_teacher_id', 'CREATE INDEX "IX_grades_school_year_teacher_id" ON "grades" ("school_year", "teacher_id")'),
            ('grades', 'ix_grades_subject', 'CREATE INDEX "IX_grades_subject" ON "grades" ("subject")'),
            ('grades', 'ix_grades_identity_active', 'CREATE UNIQUE INDEX "ix_grades_identity_active" ON "grades" ("school_year", "student_code", "subject_code", "assessment", "semester") WHERE subject_code IS NOT NULL AND assessment IS NOT NULL AND deleted_at IS NULL'),
            ('grades', 'ix_grades_legacy_active', 'CREATE UNIQUE INDEX "ix_grades_legacy_active" ON "grades" ("school_year", "student_code", "subject", "semester") WHERE subject_code IS NULL AND deleted_at IS NULL'),
            ('teacher_teaching_assignments', 'ix_teacher_teaching_assignments_cycle_code', 'CREATE INDEX "IX_teacher_teaching_assignments_cycle_code" ON "teacher_teaching_assignments" ("cycle_code")'),
            ('teacher_teaching_assignments', 'ix_teacher_teaching_assignments_cycle_code_school_year', 'CREATE INDEX "IX_teacher_teaching_assignments_cycle_code_school_year" ON "teacher_teaching_assignments" ("cycle_code", "school_year")'),
            ('teacher_teaching_assignments', 'ix_teacher_teaching_assignments_cycle_code_school_year_confidence_is_active', 'CREATE INDEX "IX_teacher_teaching_assignments_cycle_code_school_year_confidence_is_active" ON "teacher_teaching_assignments" ("cycle_code", "school_year", "confidence", "is_active")'),
            ('teacher_teaching_assignments', 'ix_teacher_teaching_assignments_level_code_cycle_code', 'CREATE INDEX "IX_teacher_teaching_assignments_level_code_cycle_code" ON "teacher_teaching_assignments" ("level_code", "cycle_code")'),
            ('teacher_teaching_assignments', 'ix_teacher_teaching_assignments_section_cycle_code_school_year', 'CREATE INDEX "IX_teacher_teaching_assignments_section_cycle_code_school_year" ON "teacher_teaching_assignments" ("section", "cycle_code", "school_year")'),
            ('teacher_teaching_assignments', 'ix_teacher_teaching_assignments_subject_code', 'CREATE INDEX "IX_teacher_teaching_assignments_subject_code" ON "teacher_teaching_assignments" ("subject_code")'),
            ('teacher_teaching_assignments', 'ix_teacher_teaching_assignments_teacher_id_school_year', 'CREATE INDEX "IX_teacher_teaching_assignments_teacher_id_school_year" ON "teacher_teaching_assignments" ("teacher_id", "school_year")'),
            ('teacher_teaching_assignments', 'ix_teacher_teaching_assignments_teacher_id_school_year_cycle_code_level_code_section_subject_code', 'CREATE UNIQUE INDEX "IX_teacher_teaching_assignments_teacher_id_school_year_cycle_code_level_code_section_subject_code" ON "teacher_teaching_assignments" ("teacher_id", "school_year", "cycle_code", "level_code", "section", "subject_code")'),
            ('users', 'ix_users_email', 'CREATE UNIQUE INDEX "IX_users_email" ON "users" ("email")'),
            ('users', 'ix_users_name', 'CREATE INDEX "IX_users_name" ON "users" ("name")');

        INSERT INTO temp."_mig0025_dropped_indexes" ("index_name", "table_name")
        VALUES
            ('ix_users_name', 'users'),
            ('ix_teacher_teaching_assignments_teacher_id_school_year_cycle_code_level_code_section_subject_code', 'teacher_teaching_assignments'),
            ('ix_teacher_teaching_assignments_unique_scope', 'teacher_teaching_assignments'),
            ('ix_grades_identity_active', 'grades'),
            ('ix_grades_identity_null_semester_active', 'grades'),
            ('ix_grades_legacy_active', 'grades'),
            ('ix_grades_legacy_null_semester_active', 'grades');
        """;

    private const string Migration0025DownExpectedIndexes =
        """
        INSERT INTO temp."_mig0025_expected_indexes" ("table_name", "index_name", "normalized_sql")
        VALUES
            ('grades', 'ix_grades_cycle_code', 'CREATE INDEX "IX_grades_cycle_code" ON "grades" ("cycle_code")'),
            ('grades', 'ix_grades_import_batch_id', 'CREATE INDEX "IX_grades_import_batch_id" ON "grades" ("import_batch_id")'),
            ('grades', 'ix_grades_school_year_cycle_code', 'CREATE INDEX "IX_grades_school_year_cycle_code" ON "grades" ("school_year", "cycle_code")'),
            ('grades', 'ix_grades_school_year_cycle_code_subject_code_semester', 'CREATE INDEX "IX_grades_school_year_cycle_code_subject_code_semester" ON "grades" ("school_year", "cycle_code", "subject_code", "semester")'),
            ('grades', 'ix_grades_school_year_teacher_id', 'CREATE INDEX "IX_grades_school_year_teacher_id" ON "grades" ("school_year", "teacher_id")'),
            ('grades', 'ix_grades_subject', 'CREATE INDEX "IX_grades_subject" ON "grades" ("subject")'),
            ('grades', 'ix_grades_identity_active', 'CREATE UNIQUE INDEX "ix_grades_identity_active" ON "grades" ("school_year", "student_code", "subject_code", "assessment", "semester") WHERE subject_code IS NOT NULL AND assessment IS NOT NULL AND semester IS NOT NULL AND deleted_at IS NULL'),
            ('grades', 'ix_grades_identity_null_semester_active', 'CREATE UNIQUE INDEX "ix_grades_identity_null_semester_active" ON "grades" ("school_year", "student_code", "subject_code", "assessment") WHERE subject_code IS NOT NULL AND assessment IS NOT NULL AND semester IS NULL AND deleted_at IS NULL'),
            ('grades', 'ix_grades_legacy_active', 'CREATE UNIQUE INDEX "ix_grades_legacy_active" ON "grades" ("school_year", "student_code", "subject", "semester") WHERE subject_code IS NULL AND semester IS NOT NULL AND deleted_at IS NULL'),
            ('grades', 'ix_grades_legacy_null_semester_active', 'CREATE UNIQUE INDEX "ix_grades_legacy_null_semester_active" ON "grades" ("school_year", "student_code", "subject") WHERE subject_code IS NULL AND semester IS NULL AND deleted_at IS NULL'),
            ('teacher_teaching_assignments', 'ix_teacher_teaching_assignments_cycle_code', 'CREATE INDEX "IX_teacher_teaching_assignments_cycle_code" ON "teacher_teaching_assignments" ("cycle_code")'),
            ('teacher_teaching_assignments', 'ix_teacher_teaching_assignments_cycle_code_school_year', 'CREATE INDEX "IX_teacher_teaching_assignments_cycle_code_school_year" ON "teacher_teaching_assignments" ("cycle_code", "school_year")'),
            ('teacher_teaching_assignments', 'ix_teacher_teaching_assignments_cycle_code_school_year_confidence_is_active', 'CREATE INDEX "IX_teacher_teaching_assignments_cycle_code_school_year_confidence_is_active" ON "teacher_teaching_assignments" ("cycle_code", "school_year", "confidence", "is_active")'),
            ('teacher_teaching_assignments', 'ix_teacher_teaching_assignments_level_code_cycle_code', 'CREATE INDEX "IX_teacher_teaching_assignments_level_code_cycle_code" ON "teacher_teaching_assignments" ("level_code", "cycle_code")'),
            ('teacher_teaching_assignments', 'ix_teacher_teaching_assignments_section_cycle_code_school_year', 'CREATE INDEX "IX_teacher_teaching_assignments_section_cycle_code_school_year" ON "teacher_teaching_assignments" ("section", "cycle_code", "school_year")'),
            ('teacher_teaching_assignments', 'ix_teacher_teaching_assignments_subject_code', 'CREATE INDEX "IX_teacher_teaching_assignments_subject_code" ON "teacher_teaching_assignments" ("subject_code")'),
            ('teacher_teaching_assignments', 'ix_teacher_teaching_assignments_teacher_id_school_year', 'CREATE INDEX "IX_teacher_teaching_assignments_teacher_id_school_year" ON "teacher_teaching_assignments" ("teacher_id", "school_year")'),
            ('teacher_teaching_assignments', 'ix_teacher_teaching_assignments_unique_scope', 'CREATE UNIQUE INDEX "ix_teacher_teaching_assignments_unique_scope" ON "teacher_teaching_assignments" (     "teacher_id",     "school_year",     "cycle_code",     IFNULL("level_code", char(0)),     IFNULL("section", char(0)),     IFNULL("subject_code", char(0)) )'),
            ('users', 'ix_users_email', 'CREATE UNIQUE INDEX "IX_users_email" ON "users" ("email")'),
            ('users', 'ix_users_name', 'CREATE UNIQUE INDEX "IX_users_name" ON "users" ("name" COLLATE NOCASE)');

        INSERT INTO temp."_mig0025_dropped_indexes" ("index_name", "table_name")
        VALUES
            ('ix_users_name', 'users'),
            ('ix_teacher_teaching_assignments_unique_scope', 'teacher_teaching_assignments'),
            ('ix_grades_identity_active', 'grades'),
            ('ix_grades_identity_null_semester_active', 'grades'),
            ('ix_grades_legacy_active', 'grades'),
            ('ix_grades_legacy_null_semester_active', 'grades');
        """;

    private const string Migration0025CustomObjectsSuffix =
        """

        INSERT INTO temp."_mig0025_custom_objects" ("check_key", "violation_count")
        SELECT 'users_index_unexpected', COUNT(*)
        FROM temp."_mig0025_actual_indexes" a
        WHERE a."table_name" = 'users'
          AND NOT EXISTS (
              SELECT 1
              FROM temp."_mig0025_expected_indexes" e
              WHERE e."table_name" = a."table_name"
                AND e."index_name" = a."index_name"
          );

        INSERT INTO temp."_mig0025_custom_objects" ("check_key", "violation_count")
        SELECT 'users_index_redefined', COUNT(*)
        FROM temp."_mig0025_actual_indexes" a
        JOIN temp."_mig0025_expected_indexes" e
          ON e."table_name" = a."table_name"
         AND e."index_name" = a."index_name"
        WHERE a."table_name" = 'users'
          AND a."normalized_sql" <> e."normalized_sql";

        INSERT INTO temp."_mig0025_custom_objects" ("check_key", "violation_count")
        SELECT 'users_trigger', COUNT(*)
        FROM (
            SELECT "tbl_name" FROM main."sqlite_schema"
            WHERE "type" = 'trigger'
            UNION ALL
            SELECT "tbl_name" FROM temp."sqlite_temp_schema"
            WHERE "type" = 'trigger'
        ) triggers
        WHERE LOWER(triggers."tbl_name") = 'users';

        INSERT INTO temp."_mig0025_custom_objects" ("check_key", "violation_count")
        SELECT 'teacher_teaching_assignments_index_unexpected', COUNT(*)
        FROM temp."_mig0025_actual_indexes" a
        WHERE a."table_name" = 'teacher_teaching_assignments'
          AND NOT EXISTS (
              SELECT 1
              FROM temp."_mig0025_expected_indexes" e
              WHERE e."table_name" = a."table_name"
                AND e."index_name" = a."index_name"
          );

        INSERT INTO temp."_mig0025_custom_objects" ("check_key", "violation_count")
        SELECT 'teacher_teaching_assignments_index_redefined', COUNT(*)
        FROM temp."_mig0025_actual_indexes" a
        JOIN temp."_mig0025_expected_indexes" e
          ON e."table_name" = a."table_name"
         AND e."index_name" = a."index_name"
        WHERE a."table_name" = 'teacher_teaching_assignments'
          AND a."normalized_sql" <> e."normalized_sql";

        INSERT INTO temp."_mig0025_custom_objects" ("check_key", "violation_count")
        SELECT 'teacher_teaching_assignments_trigger', COUNT(*)
        FROM (
            SELECT "tbl_name" FROM main."sqlite_schema"
            WHERE "type" = 'trigger'
            UNION ALL
            SELECT "tbl_name" FROM temp."sqlite_temp_schema"
            WHERE "type" = 'trigger'
        ) triggers
        WHERE LOWER(triggers."tbl_name") = 'teacher_teaching_assignments';

        INSERT INTO temp."_mig0025_custom_objects" ("check_key", "violation_count")
        SELECT 'grades_index_unexpected', COUNT(*)
        FROM temp."_mig0025_actual_indexes" a
        WHERE a."table_name" = 'grades'
          AND NOT EXISTS (
              SELECT 1
              FROM temp."_mig0025_expected_indexes" e
              WHERE e."table_name" = a."table_name"
                AND e."index_name" = a."index_name"
          );

        INSERT INTO temp."_mig0025_custom_objects" ("check_key", "violation_count")
        SELECT 'grades_index_redefined', COUNT(*)
        FROM temp."_mig0025_actual_indexes" a
        JOIN temp."_mig0025_expected_indexes" e
          ON e."table_name" = a."table_name"
         AND e."index_name" = a."index_name"
        WHERE a."table_name" = 'grades'
          AND a."normalized_sql" <> e."normalized_sql";

        INSERT INTO temp."_mig0025_custom_objects" ("check_key", "violation_count")
        SELECT 'grades_trigger', COUNT(*)
        FROM (
            SELECT "tbl_name" FROM main."sqlite_schema"
            WHERE "type" = 'trigger'
            UNION ALL
            SELECT "tbl_name" FROM temp."sqlite_temp_schema"
            WHERE "type" = 'trigger'
        ) triggers
        WHERE LOWER(triggers."tbl_name") = 'grades';

        INSERT INTO temp."_mig0025_custom_objects" ("check_key", "violation_count")
        SELECT 'owner_IX_users_name', COUNT(*)
        FROM main."sqlite_schema" s
        JOIN temp."_mig0025_dropped_indexes" d
          ON d."index_name" = 'ix_users_name'
        WHERE s."type" = 'index'
          AND LOWER(s."name") = d."index_name"
          AND LOWER(s."tbl_name") <> d."table_name";

        INSERT INTO temp."_mig0025_custom_objects" ("check_key", "violation_count")
        SELECT 'owner_IX_tta_legacy_unique', COUNT(*)
        FROM main."sqlite_schema" s
        JOIN temp."_mig0025_dropped_indexes" d
          ON d."index_name" = 'ix_teacher_teaching_assignments_teacher_id_school_year_cycle_code_level_code_section_subject_code'
        WHERE s."type" = 'index'
          AND LOWER(s."name") = d."index_name"
          AND LOWER(s."tbl_name") <> d."table_name";

        INSERT INTO temp."_mig0025_custom_objects" ("check_key", "violation_count")
        SELECT 'owner_ix_tta_unique_scope', COUNT(*)
        FROM main."sqlite_schema" s
        JOIN temp."_mig0025_dropped_indexes" d
          ON d."index_name" = 'ix_teacher_teaching_assignments_unique_scope'
        WHERE s."type" = 'index'
          AND LOWER(s."name") = d."index_name"
          AND LOWER(s."tbl_name") <> d."table_name";

        INSERT INTO temp."_mig0025_custom_objects" ("check_key", "violation_count")
        SELECT 'owner_ix_grades_identity_active', COUNT(*)
        FROM main."sqlite_schema" s
        JOIN temp."_mig0025_dropped_indexes" d
          ON d."index_name" = 'ix_grades_identity_active'
        WHERE s."type" = 'index'
          AND LOWER(s."name") = d."index_name"
          AND LOWER(s."tbl_name") <> d."table_name";

        INSERT INTO temp."_mig0025_custom_objects" ("check_key", "violation_count")
        SELECT 'owner_ix_grades_identity_null_semester_active', COUNT(*)
        FROM main."sqlite_schema" s
        JOIN temp."_mig0025_dropped_indexes" d
          ON d."index_name" = 'ix_grades_identity_null_semester_active'
        WHERE s."type" = 'index'
          AND LOWER(s."name") = d."index_name"
          AND LOWER(s."tbl_name") <> d."table_name";

        INSERT INTO temp."_mig0025_custom_objects" ("check_key", "violation_count")
        SELECT 'owner_ix_grades_legacy_active', COUNT(*)
        FROM main."sqlite_schema" s
        JOIN temp."_mig0025_dropped_indexes" d
          ON d."index_name" = 'ix_grades_legacy_active'
        WHERE s."type" = 'index'
          AND LOWER(s."name") = d."index_name"
          AND LOWER(s."tbl_name") <> d."table_name";

        INSERT INTO temp."_mig0025_custom_objects" ("check_key", "violation_count")
        SELECT 'owner_ix_grades_legacy_null_semester_active', COUNT(*)
        FROM main."sqlite_schema" s
        JOIN temp."_mig0025_dropped_indexes" d
          ON d."index_name" = 'ix_grades_legacy_null_semester_active'
        WHERE s."type" = 'index'
          AND LOWER(s."name") = d."index_name"
          AND LOWER(s."tbl_name") <> d."table_name";

        DROP TABLE IF EXISTS temp."_mig0025_actual_indexes";
        DROP TABLE IF EXISTS temp."_mig0025_expected_indexes";
        DROP TABLE IF EXISTS temp."_mig0025_dropped_indexes";
        DROP TABLE IF EXISTS temp."_mig0025_custom_objects";
        """;

    internal const string Migration0025UpCustomObjectsSql =
        Migration0025CustomObjectsPrefix
        + Migration0025UpExpectedIndexes
        + Migration0025CustomObjectsSuffix;

    internal const string Migration0025DownCustomObjectsSql =
        Migration0025CustomObjectsPrefix
        + Migration0025DownExpectedIndexes
        + Migration0025CustomObjectsSuffix;
}
