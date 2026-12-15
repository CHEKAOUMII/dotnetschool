using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pencil2.Infrastructure.PostgreSql.Migrations
{
    /// <inheritdoc />
    public partial class _0004_AcademicIntegrityChecks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "ux_stage_rule_sets_active_year",
                table: "stage_rule_sets",
                column: "school_year",
                unique: true,
                filter: "status = 'active' AND deleted_at IS NULL");

            migrationBuilder.AddCheckConstraint(
                name: "ck_grades_assessment_key",
                table: "grades",
                sql: "subject_code IS NULL OR (subject_code ~ '[^[:space:]]' AND assessment IS NOT NULL AND assessment ~ '[^[:space:]]')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_absences_values",
                table: "absences",
                sql: "hours >= 0 AND hours < 'Infinity'::double precision AND absence_type IN ('justified', 'unjustified') AND days >= 0 AND days < 'Infinity'::double precision");

            migrationBuilder.AddCheckConstraint(
                name: "ck_absence_days_values",
                table: "absence_days",
                sql: "hours >= 0 AND hours < 'Infinity'::double precision AND absence_type IN ('justified', 'unjustified')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ux_stage_rule_sets_active_year",
                table: "stage_rule_sets");

            migrationBuilder.DropCheckConstraint(
                name: "ck_grades_assessment_key",
                table: "grades");

            migrationBuilder.DropCheckConstraint(
                name: "ck_absences_values",
                table: "absences");

            migrationBuilder.DropCheckConstraint(
                name: "ck_absence_days_values",
                table: "absence_days");
        }
    }
}
