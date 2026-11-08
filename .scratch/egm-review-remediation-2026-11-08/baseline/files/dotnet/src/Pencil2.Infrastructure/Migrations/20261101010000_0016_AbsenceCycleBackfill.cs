using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pencil2.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class _0016_AbsenceCycleBackfill : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                "UPDATE absences SET cycle_code = (SELECT s.cycle_code FROM students s WHERE s.code = absences.student_code AND s.school_year = absences.school_year AND s.deleted_at IS NULL LIMIT 1) WHERE cycle_code IS NULL;");
            migrationBuilder.Sql(
                "UPDATE absence_days SET cycle_code = (SELECT s.cycle_code FROM students s WHERE s.code = absence_days.student_code AND s.school_year = absence_days.school_year AND s.deleted_at IS NULL LIMIT 1) WHERE cycle_code IS NULL;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
        }
    }
}
