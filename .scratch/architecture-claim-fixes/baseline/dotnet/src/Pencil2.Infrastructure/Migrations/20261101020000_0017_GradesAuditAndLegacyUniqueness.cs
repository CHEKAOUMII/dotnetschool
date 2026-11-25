using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pencil2.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class _0017_GradesAuditAndLegacyUniqueness : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "created_at",
                table: "grades",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "updated_at",
                table: "grades",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "deleted_at",
                table: "grades",
                type: "TEXT",
                nullable: true);

            migrationBuilder.Sql(
                "UPDATE grades SET created_at = '2026-10-31T00:00:00.000Z', updated_at = '2026-10-31T00:00:00.000Z' WHERE created_at IS NULL;");

            migrationBuilder.DropIndex(
                name: "IX_grades_school_year_student_code_subject_code_assessment_semester",
                table: "grades");

            migrationBuilder.CreateIndex(
                name: "ix_grades_identity_active",
                table: "grades",
                columns: new[] { "school_year", "student_code", "subject_code", "assessment", "semester" },
                unique: true,
                filter: "subject_code IS NOT NULL AND assessment IS NOT NULL AND deleted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_grades_legacy_active",
                table: "grades",
                columns: new[] { "school_year", "student_code", "subject", "semester" },
                unique: true,
                filter: "subject_code IS NULL AND deleted_at IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_grades_legacy_active",
                table: "grades");

            migrationBuilder.DropIndex(
                name: "ix_grades_identity_active",
                table: "grades");

            migrationBuilder.CreateIndex(
                name: "IX_grades_school_year_student_code_subject_code_assessment_semester",
                table: "grades",
                columns: new[] { "school_year", "student_code", "subject_code", "assessment", "semester" },
                unique: true,
                filter: "subject_code IS NOT NULL AND assessment IS NOT NULL");

            migrationBuilder.DropColumn(
                name: "deleted_at",
                table: "grades");

            migrationBuilder.DropColumn(
                name: "updated_at",
                table: "grades");

            migrationBuilder.DropColumn(
                name: "created_at",
                table: "grades");
        }
    }
}
