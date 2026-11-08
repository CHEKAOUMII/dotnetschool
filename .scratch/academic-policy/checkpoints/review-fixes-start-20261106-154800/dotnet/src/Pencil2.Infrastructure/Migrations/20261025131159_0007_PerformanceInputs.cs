using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pencil2.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class _0007_PerformanceInputs : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "teacher_id",
                table: "grades",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "teacher_name",
                table: "grades",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "support_sessions",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    teacher_id = table.Column<int>(type: "INTEGER", nullable: true),
                    teacher_name = table.Column<string>(type: "TEXT", nullable: true),
                    subject = table.Column<string>(type: "TEXT", nullable: false),
                    section = table.Column<string>(type: "TEXT", nullable: false),
                    room = table.Column<string>(type: "TEXT", nullable: true),
                    session_date = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    time_from = table.Column<string>(type: "TEXT", nullable: false),
                    time_to = table.Column<string>(type: "TEXT", nullable: false),
                    duration_hours = table.Column<double>(type: "REAL", nullable: true),
                    attendance_status = table.Column<string>(type: "TEXT", nullable: false),
                    school_year = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_support_sessions", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_grades_school_year_teacher_id",
                table: "grades",
                columns: new[] { "school_year", "teacher_id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "support_sessions");

            migrationBuilder.DropIndex(
                name: "IX_grades_school_year_teacher_id",
                table: "grades");

            migrationBuilder.DropColumn(
                name: "teacher_id",
                table: "grades");

            migrationBuilder.DropColumn(
                name: "teacher_name",
                table: "grades");
        }
    }
}
