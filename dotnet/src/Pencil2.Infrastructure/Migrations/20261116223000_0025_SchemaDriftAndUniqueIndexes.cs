using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pencil2.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class _0025_SchemaDriftAndUniqueIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(SchemaIntegrityMigrationHistory.RefuseSupersededMigrationsSql);

            // 0. Preflight before any hygiene or index replacement: refuse missing subject catalog
            //    references and unexpected custom indexes, triggers, or misowned dropped indexes.
            migrationBuilder.Sql(SchemaIntegrityMigrationPreflight.SubjectCatalogSql);
            migrationBuilder.Sql(SchemaIntegrityMigrationPreflight.Migration0025UpCustomObjectsSql);

            // 1. Backfill null grades.created_at / updated_at to the 0017 baseline sentinel.
            migrationBuilder.Sql(
                """
                INSERT INTO "audit_log" ("utc_at", "actor_user_id", "action", "entity_type", "entity_id", "cycle_code", "before_json", "after_json", "reason")
                SELECT strftime('%Y-%m-%dT%H:%M:%fZ', 'now'),
                       NULL,
                       'Updated',
                       'GradeRecord',
                       CAST("id" AS TEXT),
                       "cycle_code",
                       json_object('id', "id", 'created_at', "created_at", 'updated_at', "updated_at"),
                       json_object(
                           'id', "id",
                           'created_at', COALESCE("created_at", '2026-10-31T00:00:00.000Z'),
                           'updated_at', COALESCE("updated_at", '2026-10-31T00:00:00.000Z')
                       ),
                       'migration_0025: backfill null grade timestamps to 0017 baseline sentinel'
                FROM "grades"
                WHERE "created_at" IS NULL OR "updated_at" IS NULL;

                UPDATE "grades"
                SET "created_at" = COALESCE("created_at", '2026-10-31T00:00:00.000Z'),
                    "updated_at" = COALESCE("updated_at", '2026-10-31T00:00:00.000Z')
                WHERE "created_at" IS NULL OR "updated_at" IS NULL;
                """);

            // 2. Deduplicate users.name case-insensitively (COLLATE NOCASE): prefer enabled
            //    credentialed admin, then other enabled credentialed, then enabled, then lowest id;
            //    rename & disable evicted duplicates with redacted audit_log provenance and verify
            //    name allocation and admin survival.
            migrationBuilder.Sql(
                """
                DROP TRIGGER IF EXISTS temp."_mig0025_user_guard_tr";
                DROP TABLE IF EXISTS temp."_mig0025_user_guard";
                DROP TABLE IF EXISTS temp."_mig0025_user_dups";
                DROP TABLE IF EXISTS temp."_mig0025_user_evicted";
                DROP TABLE IF EXISTS temp."_mig0025_user_admin_pre";
                DROP TABLE IF EXISTS temp."_mig0025_user_hash_eligibility";

                CREATE TEMP TABLE "_mig0025_user_hash_eligibility" AS
                WITH hash_parts AS (
                    SELECT "id",
                           "password_hash",
                           LENGTH("password_hash") - LENGTH(REPLACE("password_hash", '$', '')) AS "separator_count",
                           SUBSTR("password_hash", 8) AS "pbkdf2_rest",
                           SUBSTR("password_hash", 8) AS "scrypt_rest"
                    FROM "users"
                ),
                split_hashes AS (
                    SELECT "id",
                           "password_hash",
                           "separator_count",
                           "pbkdf2_rest",
                           "scrypt_rest",
                           INSTR("pbkdf2_rest", '$') AS "pbkdf2_iterations_end",
                           SUBSTR(
                               "pbkdf2_rest",
                               INSTR("pbkdf2_rest", '$') + 1
                           ) AS "pbkdf2_after_iterations",
                           INSTR("scrypt_rest", '$') AS "scrypt_salt_end"
                    FROM hash_parts
                ),
                eligibility AS (
                    SELECT "id",
                           "password_hash",
                           "separator_count",
                           SUBSTR("pbkdf2_rest", 1, "pbkdf2_iterations_end" - 1) AS "pbkdf2_iterations",
                           SUBSTR(
                               "pbkdf2_after_iterations",
                               1,
                               INSTR("pbkdf2_after_iterations", '$') - 1
                           ) AS "pbkdf2_salt",
                           SUBSTR(
                               "pbkdf2_after_iterations",
                               INSTR("pbkdf2_after_iterations", '$') + 1
                           ) AS "pbkdf2_digest",
                           SUBSTR("scrypt_rest", 1, "scrypt_salt_end" - 1) AS "scrypt_salt",
                           SUBSTR("scrypt_rest", "scrypt_salt_end" + 1) AS "scrypt_digest"
                    FROM split_hashes
                )
                SELECT "id",
                       CASE
                           WHEN INSTR("password_hash", CHAR(0)) <> 0 THEN 0
                           WHEN "separator_count" = 3
                            AND SUBSTR("password_hash", 1, 7) = 'pbkdf2$'
                            AND "pbkdf2_iterations" <> ''
                            AND "pbkdf2_iterations" NOT GLOB '*[^0-9]*'
                            AND CAST("pbkdf2_iterations" AS INTEGER) BETWEEN 1 AND 2000000
                            AND LENGTH("pbkdf2_salt") % 2 = 0
                            AND "pbkdf2_salt" NOT GLOB '*[^0-9A-Fa-f]*'
                            AND LENGTH("pbkdf2_digest") = 64
                            AND "pbkdf2_digest" NOT GLOB '*[^0-9A-Fa-f]*'
                           THEN 1
                           WHEN "separator_count" = 2
                            AND SUBSTR("password_hash", 1, 7) = 'scrypt$'
                            AND LENGTH("scrypt_salt") > 0
                            AND LENGTH("scrypt_digest") = 128
                            AND "scrypt_digest" NOT GLOB '*[^0-9A-Fa-f]*'
                           THEN 1
                           ELSE 0
                       END AS "supported"
                FROM eligibility;

                CREATE TEMP TABLE "_mig0025_user_admin_pre" AS
                SELECT COUNT(*) AS "admin_count"
                FROM "users" u
                JOIN temp."_mig0025_user_hash_eligibility" h ON h."id" = u."id"
                WHERE u."disabled" = 0
                  AND h."supported" = 1
                  AND LOWER(TRIM(IFNULL(u."role", ''))) = 'admin';

                CREATE TEMP TABLE "_mig0025_user_evicted" AS
                WITH grouped AS (
                    SELECT "id",
                           "name",
                           "email",
                           "role",
                           "disabled",
                           FIRST_VALUE("id") OVER (
                               PARTITION BY "name" COLLATE NOCASE
                               ORDER BY
                                   CASE
                                       WHEN "disabled" = 0
                                        AND (SELECT h."supported"
                                             FROM temp."_mig0025_user_hash_eligibility" h
                                             WHERE h."id" = "users"."id") = 1
                                        AND LOWER(TRIM(IFNULL("role", ''))) = 'admin' THEN 0
                                       WHEN "disabled" = 0
                                        AND (SELECT h."supported"
                                             FROM temp."_mig0025_user_hash_eligibility" h
                                             WHERE h."id" = "users"."id") = 1 THEN 1
                                       WHEN "disabled" = 0 THEN 2
                                       ELSE 3
                                   END ASC,
                                   "id" ASC
                           ) AS "survivor_id"
                    FROM "users"
                )
                SELECT "id", "name", "email", "role", "disabled", "survivor_id"
                FROM grouped
                WHERE "id" <> "survivor_id";

                CREATE TEMP TABLE "_mig0025_user_dups" AS
                WITH RECURSIVE
                resolved("id", "orig_name", "email", "role", "disabled", "survivor_id", "attempt", "candidate") AS (
                    SELECT "id", "name", "email", "role", "disabled", "survivor_id", 0, "name" || '_dup_' || "id"
                    FROM temp."_mig0025_user_evicted"
                    UNION ALL
                    SELECT "id",
                           "orig_name",
                           "email",
                           "role",
                           "disabled",
                           "survivor_id",
                           "attempt" + 1,
                           "orig_name" || '_dup_' || "id" || '_' || ("attempt" + 1)
                    FROM resolved
                    WHERE EXISTS (
                        SELECT 1
                        FROM "users" u2
                        WHERE u2."id" <> resolved."id"
                          AND u2."name" COLLATE NOCASE = resolved."candidate"
                    )
                      AND "attempt" < 100
                )
                SELECT "id",
                       "orig_name",
                       "email",
                       "role",
                       "disabled",
                       "survivor_id",
                       "candidate" AS "new_name"
                FROM resolved
                WHERE NOT EXISTS (
                    SELECT 1
                    FROM "users" u2
                    WHERE u2."id" <> resolved."id"
                      AND u2."name" COLLATE NOCASE = resolved."candidate"
                )
                GROUP BY "id";

                CREATE TEMP TABLE "_mig0025_user_guard" (
                    "check_kind" TEXT NOT NULL,
                    "failed" INTEGER NOT NULL
                );

                CREATE TEMP TRIGGER "_mig0025_user_guard_tr"
                BEFORE INSERT ON "_mig0025_user_guard"
                BEGIN
                    SELECT CASE
                        WHEN NEW."check_kind" = 'name_allocation' AND NEW."failed" <> 0 THEN
                            RAISE(ABORT, 'migration_0025: failed to allocate unique replacement username under COLLATE NOCASE during users deduplication.')
                        WHEN NEW."check_kind" = 'admin_survival' AND NEW."failed" <> 0 THEN
                            RAISE(ABORT, 'migration_0025: users deduplication failed admin survival check; at least one enabled credentialed admin must remain.')
                    END;
                END;

                INSERT INTO temp."_mig0025_user_guard" ("check_kind", "failed")
                SELECT 'name_allocation',
                       CASE
                           WHEN (SELECT COUNT(*) FROM temp."_mig0025_user_dups") <> (SELECT COUNT(*) FROM temp."_mig0025_user_evicted") THEN 1
                           WHEN EXISTS (
                               SELECT 1
                               FROM temp."_mig0025_user_dups" d1
                               JOIN temp."_mig0025_user_dups" d2
                                 ON d1."id" <> d2."id"
                                AND d1."new_name" COLLATE NOCASE = d2."new_name"
                           ) THEN 1
                           ELSE 0
                       END;

                INSERT INTO "audit_log" ("utc_at", "actor_user_id", "action", "entity_type", "entity_id", "cycle_code", "before_json", "after_json", "reason")
                SELECT strftime('%Y-%m-%dT%H:%M:%fZ', 'now'),
                       NULL,
                       'Updated',
                       'UserAccount',
                       CAST("id" AS TEXT),
                       NULL,
                       json_object('id', "id", 'name', "orig_name", 'email', "email", 'role', "role", 'disabled', "disabled", 'survivor_id', "survivor_id"),
                       json_object('id', "id", 'name', "new_name", 'email', "email", 'role', "role", 'disabled', 1, 'survivor_id', "survivor_id"),
                       'migration_0025: rename and disable case-variant duplicate user account'
                FROM temp."_mig0025_user_dups";

                UPDATE "users"
                SET "name" = (SELECT d."new_name" FROM temp."_mig0025_user_dups" d WHERE d."id" = "users"."id"),
                    "disabled" = 1
                WHERE EXISTS (SELECT 1 FROM temp."_mig0025_user_dups" d WHERE d."id" = "users"."id");

                INSERT INTO temp."_mig0025_user_guard" ("check_kind", "failed")
                SELECT 'admin_survival',
                       CASE
                           WHEN (SELECT "admin_count" FROM temp."_mig0025_user_admin_pre") > 0
                            AND NOT EXISTS (
                                SELECT 1
                                FROM "users" u
                                JOIN temp."_mig0025_user_hash_eligibility" h ON h."id" = u."id"
                                WHERE u."disabled" = 0
                                  AND h."supported" = 1
                                  AND LOWER(TRIM(IFNULL(u."role", ''))) = 'admin'
                            ) THEN 1
                           ELSE 0
                       END;

                DROP TABLE IF EXISTS temp."_mig0025_user_guard";
                DROP TABLE IF EXISTS temp."_mig0025_user_dups";
                DROP TABLE IF EXISTS temp."_mig0025_user_evicted";
                DROP TABLE IF EXISTS temp."_mig0025_user_admin_pre";
                DROP TABLE IF EXISTS temp."_mig0025_user_hash_eligibility";
                """);

            // 3. Deduplicate teacher_teaching_assignments null-scope rows: retain (is_active DESC, decided_at DESC, id ASC),
            //    hard-delete evicted rows (table has no updated_at or deleted_at).
            migrationBuilder.Sql(
                """
                DROP TABLE IF EXISTS temp."_mig0025_tta_dups";
                CREATE TEMP TABLE temp."_mig0025_tta_dups" AS
                WITH ranked AS (
                    SELECT "id",
                           "teacher_id",
                           "school_year",
                           "cycle_code",
                           "level_code",
                           "section",
                           "subject_code",
                           "source",
                           "is_active",
                           "decided_at",
                           FIRST_VALUE("id") OVER (
                               PARTITION BY "teacher_id", "school_year", "cycle_code", IFNULL("level_code", char(0)), IFNULL("section", char(0)), IFNULL("subject_code", char(0))
                               ORDER BY "is_active" DESC, "decided_at" DESC, "id" ASC
                           ) AS "survivor_id",
                           ROW_NUMBER() OVER (
                               PARTITION BY "teacher_id", "school_year", "cycle_code", IFNULL("level_code", char(0)), IFNULL("section", char(0)), IFNULL("subject_code", char(0))
                               ORDER BY "is_active" DESC, "decided_at" DESC, "id" ASC
                           ) AS "rn"
                    FROM "teacher_teaching_assignments"
                )
                SELECT "id", "teacher_id", "school_year", "cycle_code", "level_code", "section", "subject_code", "source", "is_active", "decided_at", "survivor_id"
                FROM ranked
                WHERE "rn" > 1;

                INSERT INTO "audit_log" ("utc_at", "actor_user_id", "action", "entity_type", "entity_id", "cycle_code", "before_json", "after_json", "reason")
                SELECT strftime('%Y-%m-%dT%H:%M:%fZ', 'now'),
                       NULL,
                       'Deleted',
                       'TeacherTeachingAssignment',
                       CAST("id" AS TEXT),
                       "cycle_code",
                       json_object(
                           'id', "id",
                           'teacher_id', "teacher_id",
                           'school_year', "school_year",
                           'cycle_code', "cycle_code",
                           'level_code', "level_code",
                           'section', "section",
                           'subject_code', "subject_code",
                           'source', "source",
                           'is_active', "is_active",
                           'decided_at', "decided_at",
                           'survivor_id', "survivor_id"
                       ),
                       NULL,
                       'migration_0025: hard-delete duplicate teacher_teaching_assignments row under null-safe scope'
                FROM temp."_mig0025_tta_dups";

                DELETE FROM "teacher_teaching_assignments"
                WHERE "id" IN (SELECT "id" FROM temp."_mig0025_tta_dups");

                DROP TABLE IF EXISTS temp."_mig0025_tta_dups";
                """);

            // 4. Deduplicate active grades rows where semester IS NULL across both identity and legacy keys:
            //    retain (updated_at DESC, id ASC) and soft-delete evicted rows without changing undo targets.
            migrationBuilder.Sql(
                """
                DROP TABLE IF EXISTS temp."_mig0025_grade_dups";
                CREATE TEMP TABLE temp."_mig0025_grade_dups" AS
                WITH identity_ranked AS (
                    SELECT "id",
                           "school_year",
                           "cycle_code",
                           "student_code",
                           "subject",
                           "subject_code",
                           "assessment",
                           "semester",
                           "grade",
                           "absence",
                           "updated_at",
                           FIRST_VALUE("id") OVER (
                               PARTITION BY "school_year", "student_code", "subject_code", "assessment"
                               ORDER BY "updated_at" DESC, "id" ASC
                           ) AS "survivor_id",
                           ROW_NUMBER() OVER (
                               PARTITION BY "school_year", "student_code", "subject_code", "assessment"
                               ORDER BY "updated_at" DESC, "id" ASC
                           ) AS "rn"
                    FROM "grades"
                    WHERE "subject_code" IS NOT NULL
                      AND "assessment" IS NOT NULL
                      AND "semester" IS NULL
                      AND "deleted_at" IS NULL
                ),
                legacy_ranked AS (
                    SELECT "id",
                           "school_year",
                           "cycle_code",
                           "student_code",
                           "subject",
                           "subject_code",
                           "assessment",
                           "semester",
                           "grade",
                           "absence",
                           "updated_at",
                           FIRST_VALUE("id") OVER (
                               PARTITION BY "school_year", "student_code", "subject"
                               ORDER BY "updated_at" DESC, "id" ASC
                           ) AS "survivor_id",
                           ROW_NUMBER() OVER (
                               PARTITION BY "school_year", "student_code", "subject"
                               ORDER BY "updated_at" DESC, "id" ASC
                           ) AS "rn"
                    FROM "grades"
                    WHERE "subject_code" IS NULL
                      AND "semester" IS NULL
                      AND "deleted_at" IS NULL
                )
                SELECT "id", "school_year", "cycle_code", "student_code", "subject", "subject_code", "assessment", "semester", "grade", "absence", "updated_at", "survivor_id", 'identity' AS "bucket"
                FROM identity_ranked
                WHERE "rn" > 1
                UNION ALL
                SELECT "id", "school_year", "cycle_code", "student_code", "subject", "subject_code", "assessment", "semester", "grade", "absence", "updated_at", "survivor_id", 'legacy' AS "bucket"
                FROM legacy_ranked
                WHERE "rn" > 1;

                INSERT INTO "audit_log" ("utc_at", "actor_user_id", "action", "entity_type", "entity_id", "cycle_code", "before_json", "after_json", "reason")
                SELECT strftime('%Y-%m-%dT%H:%M:%fZ', 'now'),
                       NULL,
                       'Deleted',
                       'GradeRecord',
                       CAST("id" AS TEXT),
                       "cycle_code",
                       json_object(
                           'id', "id",
                           'school_year', "school_year",
                           'student_code', "student_code",
                           'subject', "subject",
                           'subject_code', "subject_code",
                           'assessment', "assessment",
                           'semester', "semester",
                           'grade', "grade",
                           'absence', "absence",
                           'bucket', "bucket",
                           'survivor_id', "survivor_id"
                       ),
                       json_object('id', "id", 'deleted_at', strftime('%Y-%m-%dT%H:%M:%fZ', 'now'), 'survivor_id', "survivor_id"),
                       'migration_0025: soft-delete duplicate active grade row with null semester'
                FROM temp."_mig0025_grade_dups";

                UPDATE "grades"
                SET "deleted_at" = strftime('%Y-%m-%dT%H:%M:%fZ', 'now'),
                    "updated_at" = strftime('%Y-%m-%dT%H:%M:%fZ', 'now')
                WHERE "id" IN (SELECT "id" FROM temp."_mig0025_grade_dups");

                DROP TABLE IF EXISTS temp."_mig0025_grade_dups";
                """);

            // 5. Replace non-null-safe and case-sensitive unique indexes transactionally.
            migrationBuilder.Sql(
                """
                DROP INDEX IF EXISTS main."IX_users_name";
                CREATE UNIQUE INDEX "IX_users_name" ON "users" ("name" COLLATE NOCASE);

                DROP INDEX IF EXISTS main."IX_teacher_teaching_assignments_teacher_id_school_year_cycle_code_level_code_section_subject_code";
                DROP INDEX IF EXISTS main."ix_teacher_teaching_assignments_unique_scope";
                CREATE UNIQUE INDEX "ix_teacher_teaching_assignments_unique_scope"
                ON "teacher_teaching_assignments" (
                    "teacher_id",
                    "school_year",
                    "cycle_code",
                    IFNULL("level_code", char(0)),
                    IFNULL("section", char(0)),
                    IFNULL("subject_code", char(0))
                );

                DROP INDEX IF EXISTS main."ix_grades_identity_active";
                DROP INDEX IF EXISTS main."ix_grades_identity_null_semester_active";
                DROP INDEX IF EXISTS main."ix_grades_legacy_active";
                DROP INDEX IF EXISTS main."ix_grades_legacy_null_semester_active";

                CREATE UNIQUE INDEX "ix_grades_identity_active"
                ON "grades" ("school_year", "student_code", "subject_code", "assessment", "semester")
                WHERE subject_code IS NOT NULL AND assessment IS NOT NULL AND semester IS NOT NULL AND deleted_at IS NULL;

                CREATE UNIQUE INDEX "ix_grades_identity_null_semester_active"
                ON "grades" ("school_year", "student_code", "subject_code", "assessment")
                WHERE subject_code IS NOT NULL AND assessment IS NOT NULL AND semester IS NULL AND deleted_at IS NULL;

                CREATE UNIQUE INDEX "ix_grades_legacy_active"
                ON "grades" ("school_year", "student_code", "subject", "semester")
                WHERE subject_code IS NULL AND semester IS NOT NULL AND deleted_at IS NULL;

                CREATE UNIQUE INDEX "ix_grades_legacy_null_semester_active"
                ON "grades" ("school_year", "student_code", "subject")
                WHERE subject_code IS NULL AND semester IS NULL AND deleted_at IS NULL;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(SchemaIntegrityMigrationHistory.RefuseSupersededMigrationsSql);

            migrationBuilder.Sql(SchemaIntegrityMigrationPreflight.Migration0025DownCustomObjectsSql);
            migrationBuilder.Sql(
                """
                DROP INDEX IF EXISTS main."ix_grades_legacy_null_semester_active";
                DROP INDEX IF EXISTS main."ix_grades_legacy_active";
                DROP INDEX IF EXISTS main."ix_grades_identity_null_semester_active";
                DROP INDEX IF EXISTS main."ix_grades_identity_active";
                DROP INDEX IF EXISTS main."ix_teacher_teaching_assignments_unique_scope";
                DROP INDEX IF EXISTS main."IX_users_name";

                CREATE INDEX "IX_users_name" ON "users" ("name");

                CREATE UNIQUE INDEX "IX_teacher_teaching_assignments_teacher_id_school_year_cycle_code_level_code_section_subject_code"
                ON "teacher_teaching_assignments" ("teacher_id", "school_year", "cycle_code", "level_code", "section", "subject_code");

                CREATE UNIQUE INDEX "ix_grades_identity_active"
                ON "grades" ("school_year", "student_code", "subject_code", "assessment", "semester")
                WHERE subject_code IS NOT NULL AND assessment IS NOT NULL AND deleted_at IS NULL;

                CREATE UNIQUE INDEX "ix_grades_legacy_active"
                ON "grades" ("school_year", "student_code", "subject", "semester")
                WHERE subject_code IS NULL AND deleted_at IS NULL;
                """);
        }
    }
}
