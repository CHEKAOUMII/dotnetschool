using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pencil2.Infrastructure.Migrations
{
    /// <summary>
    /// Backfills a configured cycle. The legacy table stores one timetable per
    /// school year and has no cycle information, so: use the sole active cycle
    /// when there is one, otherwise the active secondary cycle (qualifiant first,
    /// then collegial), otherwise the active primary cycle, and finally the
    /// legacy Electron default (secondary_qualifiant). Preferring an active row
    /// keeps the backfill from pointing at a cycle this institution disabled.
    /// </summary>
    public partial class _0011_TimetableDataCycle : Migration
    {
        private const string BackfillCycleCodeSql =
            """
            UPDATE timetable_data
            SET cycle_code = CASE
                WHEN (
                    SELECT COUNT(*)
                    FROM cycles
                    WHERE is_active = 1 AND deleted_at IS NULL
                ) = 1 THEN (
                    SELECT CASE lower(trim(code))
                        WHEN 'qualifiant' THEN 'secondary_qualifiant'
                        WHEN 'secondary_qualifiant' THEN 'secondary_qualifiant'
                        WHEN 'collegial' THEN 'secondary_collegial'
                        WHEN 'secondary_collegial' THEN 'secondary_collegial'
                        WHEN 'primary' THEN 'primary'
                        WHEN 'primaire' THEN 'primary'
                        ELSE code
                    END
                    FROM cycles
                    WHERE is_active = 1 AND deleted_at IS NULL
                    LIMIT 1
                )
                WHEN EXISTS (
                    SELECT 1 FROM cycles
                    WHERE is_active = 1 AND deleted_at IS NULL
                      AND lower(trim(code)) IN ('qualifiant', 'secondary_qualifiant')
                ) THEN 'secondary_qualifiant'
                WHEN EXISTS (
                    SELECT 1 FROM cycles
                    WHERE is_active = 1 AND deleted_at IS NULL
                      AND lower(trim(code)) IN ('collegial', 'secondary_collegial')
                ) THEN 'secondary_collegial'
                WHEN EXISTS (
                    SELECT 1 FROM cycles
                    WHERE is_active = 1 AND deleted_at IS NULL
                      AND lower(trim(code)) IN ('primary', 'primaire')
                ) THEN 'primary'
                ELSE 'secondary_qualifiant'
            END;
            """;

        // Down must collapse to the old UNIQUE(school_year). Keep the qualifiant
        // row when present (the legacy default), otherwise the lowest id.
        private const string CollapseCycleRowsSql =
            """
            DELETE FROM timetable_data
            WHERE id NOT IN (
                SELECT id FROM (
                    SELECT id,
                           ROW_NUMBER() OVER (
                               PARTITION BY school_year
                               ORDER BY CASE lower(trim(cycle_code))
                                   WHEN 'secondary_qualifiant' THEN 0
                                   WHEN 'qualifiant' THEN 0
                                   ELSE 1
                               END,
                               id
                           ) AS row_number
                    FROM timetable_data
                )
                WHERE row_number = 1
            );
            """;

        protected override void Up(MigrationBuilder migrationBuilder)
        {
            AddCycleCodeColumn(migrationBuilder);
            BackfillExistingRows(migrationBuilder);
            RequireCycleCode(migrationBuilder);
            ReplaceSchoolYearIndex(migrationBuilder);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(CollapseCycleRowsSql);
            migrationBuilder.DropIndex(
                name: "IX_timetable_data_school_year_cycle_code",
                table: "timetable_data");

            migrationBuilder.DropColumn(
                name: "cycle_code",
                table: "timetable_data");

            migrationBuilder.CreateIndex(
                name: "IX_timetable_data_school_year",
                table: "timetable_data",
                column: "school_year",
                unique: true);
        }

        private static void AddCycleCodeColumn(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "cycle_code",
                table: "timetable_data",
                type: "TEXT",
                nullable: true);
        }

        private static void BackfillExistingRows(MigrationBuilder migrationBuilder) =>
            migrationBuilder.Sql(BackfillCycleCodeSql);

        private static void RequireCycleCode(MigrationBuilder migrationBuilder) =>
            migrationBuilder.AlterColumn<string>(
                name: "cycle_code",
                table: "timetable_data",
                type: "TEXT",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "TEXT",
                oldNullable: true);

        private static void ReplaceSchoolYearIndex(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_timetable_data_school_year",
                table: "timetable_data");

            migrationBuilder.CreateIndex(
                name: "IX_timetable_data_school_year_cycle_code",
                table: "timetable_data",
                columns: new[] { "school_year", "cycle_code" },
                unique: true);
        }
    }
}
