using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pencil2.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class _0010_GradeAssessments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "absence",
                table: "grades",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "assessment",
                table: "grades",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "import_batch_id",
                table: "grades",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "massar_student_id",
                table: "grades",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "source_file_name",
                table: "grades",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "source_sha256",
                table: "grades",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "subject_code",
                table: "grades",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "grade_import_batches",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    school_year = table.Column<string>(type: "TEXT", nullable: false),
                    cycle_code = table.Column<string>(type: "TEXT", nullable: false),
                    section = table.Column<string>(type: "TEXT", nullable: true),
                    subject_code = table.Column<string>(type: "TEXT", nullable: false),
                    semester = table.Column<string>(type: "TEXT", nullable: true),
                    file_name = table.Column<string>(type: "TEXT", nullable: false),
                    source_sha256 = table.Column<string>(type: "TEXT", nullable: true),
                    actor_user_id = table.Column<long>(type: "INTEGER", nullable: true),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    inserted = table.Column<int>(type: "INTEGER", nullable: false),
                    updated = table.Column<int>(type: "INTEGER", nullable: false),
                    undone_at = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_grade_import_batches", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "grade_import_changes",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    batch_id = table.Column<int>(type: "INTEGER", nullable: false),
                    grade_id = table.Column<int>(type: "INTEGER", nullable: false),
                    action = table.Column<string>(type: "TEXT", nullable: false),
                    old_grade = table.Column<double>(type: "REAL", nullable: true),
                    old_absence = table.Column<string>(type: "TEXT", nullable: true),
                    new_grade = table.Column<double>(type: "REAL", nullable: true),
                    new_absence = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_grade_import_changes", x => x.id);
                    table.CheckConstraint("CK_grade_import_changes_action", "action IN ('insert','update')");
                    table.ForeignKey(
                        name: "FK_grade_import_changes_grade_import_batches_batch_id",
                        column: x => x.batch_id,
                        principalTable: "grade_import_batches",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_grades_import_batch_id",
                table: "grades",
                column: "import_batch_id");

            migrationBuilder.CreateIndex(
                name: "IX_grades_school_year_cycle_code_subject_code_semester",
                table: "grades",
                columns: new[] { "school_year", "cycle_code", "subject_code", "semester" });

            migrationBuilder.CreateIndex(
                name: "IX_grades_school_year_student_code_subject_code_assessment_semester",
                table: "grades",
                columns: new[] { "school_year", "student_code", "subject_code", "assessment", "semester" },
                unique: true,
                filter: "subject_code IS NOT NULL AND assessment IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_grade_import_batches_created_at",
                table: "grade_import_batches",
                column: "created_at");

            migrationBuilder.CreateIndex(
                name: "IX_grade_import_batches_school_year_cycle_code_subject_code_semester",
                table: "grade_import_batches",
                columns: new[] { "school_year", "cycle_code", "subject_code", "semester" });

            migrationBuilder.CreateIndex(
                name: "IX_grade_import_changes_batch_id",
                table: "grade_import_changes",
                column: "batch_id");

            migrationBuilder.CreateIndex(
                name: "IX_grade_import_changes_grade_id",
                table: "grade_import_changes",
                column: "grade_id");

            migrationBuilder.AddForeignKey(
                name: "FK_grades_grade_import_batches_import_batch_id",
                table: "grades",
                column: "import_batch_id",
                principalTable: "grade_import_batches",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_grades_grade_import_batches_import_batch_id",
                table: "grades");

            migrationBuilder.DropTable(
                name: "grade_import_changes");

            migrationBuilder.DropTable(
                name: "grade_import_batches");

            migrationBuilder.DropIndex(
                name: "IX_grades_import_batch_id",
                table: "grades");

            migrationBuilder.DropIndex(
                name: "IX_grades_school_year_cycle_code_subject_code_semester",
                table: "grades");

            migrationBuilder.DropIndex(
                name: "IX_grades_school_year_student_code_subject_code_assessment_semester",
                table: "grades");

            migrationBuilder.DropColumn(
                name: "absence",
                table: "grades");

            migrationBuilder.DropColumn(
                name: "assessment",
                table: "grades");

            migrationBuilder.DropColumn(
                name: "import_batch_id",
                table: "grades");

            migrationBuilder.DropColumn(
                name: "massar_student_id",
                table: "grades");

            migrationBuilder.DropColumn(
                name: "source_file_name",
                table: "grades");

            migrationBuilder.DropColumn(
                name: "source_sha256",
                table: "grades");

            migrationBuilder.DropColumn(
                name: "subject_code",
                table: "grades");
        }
    }
}
