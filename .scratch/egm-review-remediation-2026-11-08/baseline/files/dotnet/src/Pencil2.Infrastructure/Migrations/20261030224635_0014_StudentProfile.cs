using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pencil2.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class _0014_StudentProfile : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "student_profile_data",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    student_id = table.Column<int>(type: "INTEGER", nullable: false),
                    student_code = table.Column<string>(type: "TEXT", nullable: false),
                    tab_key = table.Column<string>(type: "TEXT", nullable: false),
                    data_json = table.Column<string>(type: "TEXT", nullable: false),
                    school_year = table.Column<string>(type: "TEXT", nullable: false),
                    cycle_code = table.Column<string>(type: "TEXT", nullable: false),
                    updated_by = table.Column<string>(type: "TEXT", nullable: true),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    deleted_at = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_student_profile_data", x => x.id);
                    table.CheckConstraint("ck_profile_tab_key", "tab_key IN ('economic','social','health','followup','guidance')");
                    table.ForeignKey(
                        name: "FK_student_profile_data_students_student_id",
                        column: x => x.student_id,
                        principalTable: "students",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "student_risk_snapshot",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    student_id = table.Column<int>(type: "INTEGER", nullable: false),
                    student_code = table.Column<string>(type: "TEXT", nullable: false),
                    school_year = table.Column<string>(type: "TEXT", nullable: false),
                    risk_score = table.Column<long>(type: "INTEGER", nullable: true),
                    risk_level = table.Column<string>(type: "TEXT", nullable: true),
                    updated_by = table.Column<string>(type: "TEXT", nullable: true),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    deleted_at = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_student_risk_snapshot", x => x.id);
                    table.ForeignKey(
                        name: "FK_student_risk_snapshot_students_student_id",
                        column: x => x.student_id,
                        principalTable: "students",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_student_profile_data_student_code_tab_key_school_year",
                table: "student_profile_data",
                columns: new[] { "student_code", "tab_key", "school_year" },
                unique: true,
                filter: "deleted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_student_profile_data_student_id",
                table: "student_profile_data",
                column: "student_id");

            migrationBuilder.CreateIndex(
                name: "IX_student_risk_snapshot_student_code_school_year",
                table: "student_risk_snapshot",
                columns: new[] { "student_code", "school_year" },
                unique: true,
                filter: "deleted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_student_risk_snapshot_student_id",
                table: "student_risk_snapshot",
                column: "student_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "student_profile_data");

            migrationBuilder.DropTable(
                name: "student_risk_snapshot");
        }
    }
}
