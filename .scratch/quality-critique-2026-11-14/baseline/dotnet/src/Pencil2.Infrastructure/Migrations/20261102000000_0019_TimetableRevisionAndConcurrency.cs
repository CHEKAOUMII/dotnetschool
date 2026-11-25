using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pencil2.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class _0019_TimetableRevisionAndConcurrency : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "revision",
                table: "timetable_data",
                type: "INTEGER",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<string>(
                name: "generation_id",
                table: "timetable_data",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "policy_json",
                table: "timetable_data",
                type: "TEXT",
                nullable: true);

            migrationBuilder.Sql(
                """
                UPDATE timetable_data
                SET revision = 1
                WHERE revision IS NULL OR revision = 0;

                UPDATE timetable_data
                SET generation_id = lower(hex(randomblob(4))) || '-' || lower(hex(randomblob(2))) || '-4' || substr(lower(hex(randomblob(2))),2) || '-a' || substr(lower(hex(randomblob(2))),2) || '-' || lower(hex(randomblob(6)))
                WHERE generation_id IS NULL OR generation_id = '';
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "policy_json",
                table: "timetable_data");

            migrationBuilder.DropColumn(
                name: "generation_id",
                table: "timetable_data");

            migrationBuilder.DropColumn(
                name: "revision",
                table: "timetable_data");
        }
    }
}
