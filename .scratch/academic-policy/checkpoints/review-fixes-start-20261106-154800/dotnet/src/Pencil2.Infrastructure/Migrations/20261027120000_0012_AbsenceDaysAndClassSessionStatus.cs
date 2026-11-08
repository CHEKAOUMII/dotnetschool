using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pencil2.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class _0012_AbsenceDaysAndClassSessionStatus : Migration
    {
        public const string BackfillAbsenceDaysSql =
            """
            INSERT INTO absence_days (
                student_id,
                student_code,
                absence_date,
                is_full_day,
                slots,
                hours,
                absence_type,
                reason,
                source,
                school_year,
                cycle_code,
                created_at,
                deleted_at
            )
            WITH ranked AS (
                SELECT
                    id,
                    student_id,
                    student_code,
                    absence_date,
                    days,
                    hours,
                    absence_type,
                    reason,
                    school_year,
                    cycle_code,
                    created_at,
                    ROW_NUMBER() OVER (
                        PARTITION BY student_code, absence_date, school_year
                        ORDER BY id ASC
                    ) AS rn
                FROM absences
                WHERE absence_date IS NOT NULL AND deleted_at IS NULL
            ),
            aggregated AS (
                SELECT
                    student_code,
                    absence_date,
                    school_year,
                    CASE WHEN SUM(hours) > 11.0 THEN 11.0 ELSE SUM(hours) END AS hours,
                    CASE WHEN MAX(CASE WHEN days >= 1.0 THEN 1 ELSE 0 END) = 1 THEN 1 ELSE 0 END AS is_full_day,
                    CASE WHEN MAX(CASE WHEN LOWER(absence_type) = 'unjustified' THEN 1 ELSE 0 END) = 1 THEN 'unjustified' ELSE 'justified' END AS absence_type
                FROM absences
                WHERE absence_date IS NOT NULL AND deleted_at IS NULL
                GROUP BY student_code, absence_date, school_year
            )
            SELECT
                r.student_id,
                r.student_code,
                r.absence_date,
                a.is_full_day,
                '',
                a.hours,
                a.absence_type,
                r.reason,
                'manual',
                r.school_year,
                r.cycle_code,
                r.created_at,
                NULL
            FROM ranked r
            INNER JOIN aggregated a
                ON r.student_code = a.student_code
                AND r.absence_date = a.absence_date
                AND r.school_year = a.school_year
            WHERE r.rn = 1
              AND NOT EXISTS (
                  SELECT 1
                  FROM absence_days ad
                  WHERE ad.student_code = r.student_code
                    AND ad.absence_date = r.absence_date
                    AND ad.school_year = r.school_year
                    AND ad.deleted_at IS NULL
              );
            """;

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "absence_days",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    student_id = table.Column<long>(type: "INTEGER", nullable: true),
                    student_code = table.Column<string>(type: "TEXT", nullable: false),
                    absence_date = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    is_full_day = table.Column<bool>(type: "INTEGER", nullable: false),
                    slots = table.Column<string>(type: "TEXT", nullable: false),
                    hours = table.Column<double>(type: "REAL", nullable: false),
                    absence_type = table.Column<string>(type: "TEXT", nullable: false),
                    reason = table.Column<string>(type: "TEXT", nullable: true),
                    source = table.Column<string>(type: "TEXT", nullable: false),
                    school_year = table.Column<string>(type: "TEXT", nullable: false),
                    cycle_code = table.Column<string>(type: "TEXT", nullable: true),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    deleted_at = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_absence_days", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "class_session_status",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    section = table.Column<string>(type: "TEXT", nullable: false),
                    session_date = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    slot = table.Column<string>(type: "TEXT", nullable: false),
                    status = table.Column<string>(type: "TEXT", nullable: false),
                    school_year = table.Column<string>(type: "TEXT", nullable: false),
                    cycle_code = table.Column<string>(type: "TEXT", nullable: true),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    deleted_at = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_class_session_status", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_absence_days_school_year_cycle_code_absence_date",
                table: "absence_days",
                columns: new[] { "school_year", "cycle_code", "absence_date" });

            migrationBuilder.CreateIndex(
                name: "IX_absence_days_student_code_absence_date_school_year",
                table: "absence_days",
                columns: new[] { "student_code", "absence_date", "school_year" },
                unique: true,
                filter: "deleted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_class_session_status_section_session_date_slot_school_year_cycle_code",
                table: "class_session_status",
                columns: new[] { "section", "session_date", "slot", "school_year", "cycle_code" },
                unique: true,
                filter: "deleted_at IS NULL");

            migrationBuilder.Sql(BackfillAbsenceDaysSql);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "absence_days");

            migrationBuilder.DropTable(
                name: "class_session_status");
        }
    }
}
