using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pencil2.Infrastructure.PostgreSql.Migrations
{
    /// <inheritdoc />
    public partial class _0003_TeachingAssignmentUniqueness : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "ix_teacher_teaching_assignments_unique_scope",
                table: "teacher_teaching_assignments",
                columns: new[] { "teacher_id", "school_year", "cycle_code", "level_code", "section", "subject_code" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_teacher_teaching_assignments_unique_scope",
                table: "teacher_teaching_assignments");
        }
    }
}
