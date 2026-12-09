using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pencil2.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class _0030_NormalizeTeacherPprCase : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Preserve every raw PPR in a conflicting group so the administrator can
            // resolve the identities. Preview and commit reject those groups.
            migrationBuilder.Sql(
                """
                WITH RECURSIVE latin_digits(id, school_year, ppr, digit) AS (
                    SELECT id, school_year, ppr, 0
                    FROM teachers
                    WHERE deleted_at IS NULL AND ppr IS NOT NULL
                    UNION ALL
                    SELECT id, school_year,
                        REPLACE(REPLACE(ppr, char(1632 + digit), digit), char(1776 + digit), digit),
                        digit + 1
                    FROM latin_digits
                    WHERE digit < 10
                ),
                canonical AS (
                    SELECT id, school_year,
                        NULLIF(UPPER(TRIM(ppr, char(9, 10, 11, 12, 13, 32, 133, 160, 5760,
                            8192, 8193, 8194, 8195, 8196, 8197, 8198, 8199, 8200, 8201, 8202,
                            8232, 8233, 8239, 8287, 12288))), '') AS ppr
                    FROM latin_digits
                    WHERE digit = 10
                ),
                candidates AS MATERIALIZED (
                    SELECT id, ppr, COUNT(*) OVER (PARTITION BY school_year, ppr) AS matches
                    FROM canonical
                )
                UPDATE teachers
                SET ppr = candidates.ppr
                FROM candidates
                WHERE teachers.id = candidates.id
                  AND teachers.ppr IS NOT candidates.ppr
                  AND (candidates.ppr IS NULL OR candidates.matches = 1);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
        }
    }
}
