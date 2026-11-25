using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pencil2.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class _0024_TeacherProfileDetails : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "teacher_profile_details",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    teacher_id = table.Column<int>(type: "INTEGER", nullable: false),
                    school_year = table.Column<string>(type: "TEXT", nullable: false),
                    nationality = table.Column<string>(type: "TEXT", nullable: true),
                    salary_scale = table.Column<string>(type: "TEXT", nullable: true),
                    institution_appointment_date = table.Column<string>(type: "TEXT", nullable: true),
                    last_academic_qualification_type = table.Column<string>(type: "TEXT", nullable: true),
                    last_academic_qualification_title = table.Column<string>(type: "TEXT", nullable: true),
                    last_academic_qualification_specialty = table.Column<string>(type: "TEXT", nullable: true),
                    last_academic_qualification_institution = table.Column<string>(type: "TEXT", nullable: true),
                    last_academic_qualification_year = table.Column<string>(type: "TEXT", nullable: true),
                    last_professional_qualification_title = table.Column<string>(type: "TEXT", nullable: true),
                    last_professional_qualification_specialty = table.Column<string>(type: "TEXT", nullable: true),
                    last_professional_qualification_institution = table.Column<string>(type: "TEXT", nullable: true),
                    last_professional_qualification_year = table.Column<string>(type: "TEXT", nullable: true),
                    inspection_score = table.Column<double>(type: "REAL", nullable: true),
                    inspection_year = table.Column<string>(type: "TEXT", nullable: true),
                    administrative_score = table.Column<double>(type: "REAL", nullable: true),
                    children_count = table.Column<int>(type: "INTEGER", nullable: true),
                    spouse_works_in_ministry = table.Column<bool>(type: "INTEGER", nullable: true),
                    spouse_ppr = table.Column<string>(type: "TEXT", nullable: true),
                    weekly_support_hours = table.Column<double>(type: "REAL", nullable: true),
                    weekly_activity_hours = table.Column<double>(type: "REAL", nullable: true),
                    support_note = table.Column<string>(type: "TEXT", nullable: true),
                    activity_note = table.Column<string>(type: "TEXT", nullable: true),
                    reference_weekly_hours = table.Column<int>(type: "INTEGER", nullable: true),
                    notes = table.Column<string>(type: "TEXT", nullable: true),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    deleted_at = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_teacher_profile_details", x => x.id);
                    table.ForeignKey(
                        name: "FK_teacher_profile_details_teachers_teacher_id",
                        column: x => x.teacher_id,
                        principalTable: "teachers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "teacher_qualifications",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    teacher_profile_details_id = table.Column<int>(type: "INTEGER", nullable: false),
                    kind = table.Column<string>(type: "TEXT", nullable: false),
                    title = table.Column<string>(type: "TEXT", nullable: true),
                    specialty = table.Column<string>(type: "TEXT", nullable: true),
                    awarding_institution = table.Column<string>(type: "TEXT", nullable: true),
                    year = table.Column<string>(type: "TEXT", nullable: true),
                    sort_order = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 0)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_teacher_qualifications", x => x.id);
                    table.ForeignKey(
                        name: "FK_teacher_qualifications_teacher_profile_details_teacher_profile_details_id",
                        column: x => x.teacher_profile_details_id,
                        principalTable: "teacher_profile_details",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "teacher_service_history",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    teacher_profile_details_id = table.Column<int>(type: "INTEGER", nullable: false),
                    task = table.Column<string>(type: "TEXT", nullable: true),
                    institution = table.Column<string>(type: "TEXT", nullable: true),
                    locality = table.Column<string>(type: "TEXT", nullable: true),
                    directorate = table.Column<string>(type: "TEXT", nullable: true),
                    from_date = table.Column<string>(type: "TEXT", nullable: true),
                    to_date = table.Column<string>(type: "TEXT", nullable: true),
                    sort_order = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 0)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_teacher_service_history", x => x.id);
                    table.ForeignKey(
                        name: "FK_teacher_service_history_teacher_profile_details_teacher_profile_details_id",
                        column: x => x.teacher_profile_details_id,
                        principalTable: "teacher_profile_details",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_teacher_profile_details_teacher_id_school_year",
                table: "teacher_profile_details",
                columns: new[] { "teacher_id", "school_year" },
                unique: true,
                filter: "deleted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_teacher_qualifications_teacher_profile_details_id_sort_order",
                table: "teacher_qualifications",
                columns: new[] { "teacher_profile_details_id", "sort_order" });

            migrationBuilder.CreateIndex(
                name: "IX_teacher_service_history_teacher_profile_details_id_sort_order",
                table: "teacher_service_history",
                columns: new[] { "teacher_profile_details_id", "sort_order" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "teacher_qualifications");

            migrationBuilder.DropTable(
                name: "teacher_service_history");

            migrationBuilder.DropTable(
                name: "teacher_profile_details");
        }
    }
}
