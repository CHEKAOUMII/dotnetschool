using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pencil2.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class _0008_AssignmentReview : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "confidence",
                table: "teacher_teaching_assignments",
                type: "TEXT",
                nullable: false,
                defaultValue: "review_required");

            migrationBuilder.AddColumn<string>(
                name: "decided_at",
                table: "teacher_teaching_assignments",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "decided_by_user_id",
                table: "teacher_teaching_assignments",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "decision_source",
                table: "teacher_teaching_assignments",
                type: "TEXT",
                nullable: false,
                defaultValue: "import_suggestion");

            migrationBuilder.AddColumn<string>(
                name: "source_file_name",
                table: "teacher_teaching_assignments",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_teacher_teaching_assignments_cycle_code_school_year_confidence_is_active",
                table: "teacher_teaching_assignments",
                columns: new[] { "cycle_code", "school_year", "confidence", "is_active" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_teacher_teaching_assignments_cycle_code_school_year_confidence_is_active",
                table: "teacher_teaching_assignments");

            migrationBuilder.DropColumn(
                name: "confidence",
                table: "teacher_teaching_assignments");

            migrationBuilder.DropColumn(
                name: "decided_at",
                table: "teacher_teaching_assignments");

            migrationBuilder.DropColumn(
                name: "decided_by_user_id",
                table: "teacher_teaching_assignments");

            migrationBuilder.DropColumn(
                name: "decision_source",
                table: "teacher_teaching_assignments");

            migrationBuilder.DropColumn(
                name: "source_file_name",
                table: "teacher_teaching_assignments");
        }
    }
}
