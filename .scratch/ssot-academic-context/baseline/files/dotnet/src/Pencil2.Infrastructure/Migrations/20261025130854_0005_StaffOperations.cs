using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pencil2.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class _0005_StaffOperations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "compensation_tracking",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    absence_date = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    teacher_id = table.Column<int>(type: "INTEGER", nullable: true),
                    teacher_name = table.Column<string>(type: "TEXT", nullable: false),
                    section = table.Column<string>(type: "TEXT", nullable: false),
                    period_slot = table.Column<string>(type: "TEXT", nullable: false),
                    period_time = table.Column<string>(type: "TEXT", nullable: true),
                    subject = table.Column<string>(type: "TEXT", nullable: true),
                    compensated = table.Column<bool>(type: "INTEGER", nullable: false, defaultValue: false),
                    compensated_date = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    reason = table.Column<string>(type: "TEXT", nullable: true),
                    notes = table.Column<string>(type: "TEXT", nullable: true),
                    school_year = table.Column<string>(type: "TEXT", nullable: false),
                    cycle_code = table.Column<string>(type: "TEXT", nullable: true),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    deleted_at = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_compensation_tracking", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "staff_attendance",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    teacher_id = table.Column<int>(type: "INTEGER", nullable: true),
                    teacher_name = table.Column<string>(type: "TEXT", nullable: true),
                    subject = table.Column<string>(type: "TEXT", nullable: true),
                    attendance_date = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    type = table.Column<string>(type: "TEXT", nullable: false),
                    absence_period = table.Column<string>(type: "TEXT", nullable: false),
                    arrival_time = table.Column<string>(type: "TEXT", nullable: true),
                    late_duration = table.Column<int>(type: "INTEGER", nullable: true),
                    reason = table.Column<string>(type: "TEXT", nullable: true),
                    notes = table.Column<string>(type: "TEXT", nullable: true),
                    school_year = table.Column<string>(type: "TEXT", nullable: false),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    deleted_at = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_staff_attendance", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "system_tags",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    tag_date = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    entity_type = table.Column<string>(type: "TEXT", nullable: false),
                    entity_id = table.Column<int>(type: "INTEGER", nullable: true),
                    entity_name = table.Column<string>(type: "TEXT", nullable: false),
                    tag_key = table.Column<string>(type: "TEXT", nullable: false),
                    tag_label = table.Column<string>(type: "TEXT", nullable: false),
                    details = table.Column<string>(type: "TEXT", nullable: true),
                    school_year = table.Column<string>(type: "TEXT", nullable: false),
                    note_group = table.Column<string>(type: "TEXT", nullable: true),
                    note_text = table.Column<string>(type: "TEXT", nullable: true),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    deleted_at = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_system_tags", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_compensation_tracking_absence_date_teacher_name_section_period_slot_school_year",
                table: "compensation_tracking",
                columns: new[] { "absence_date", "teacher_name", "section", "period_slot", "school_year" },
                unique: true,
                filter: "deleted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_compensation_tracking_school_year_teacher_id",
                table: "compensation_tracking",
                columns: new[] { "school_year", "teacher_id" });

            migrationBuilder.CreateIndex(
                name: "IX_staff_attendance_school_year_attendance_date",
                table: "staff_attendance",
                columns: new[] { "school_year", "attendance_date" });

            migrationBuilder.CreateIndex(
                name: "IX_system_tags_note_group",
                table: "system_tags",
                column: "note_group");

            migrationBuilder.CreateIndex(
                name: "IX_system_tags_school_year_tag_date",
                table: "system_tags",
                columns: new[] { "school_year", "tag_date" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "compensation_tracking");

            migrationBuilder.DropTable(
                name: "staff_attendance");

            migrationBuilder.DropTable(
                name: "system_tags");
        }
    }
}
