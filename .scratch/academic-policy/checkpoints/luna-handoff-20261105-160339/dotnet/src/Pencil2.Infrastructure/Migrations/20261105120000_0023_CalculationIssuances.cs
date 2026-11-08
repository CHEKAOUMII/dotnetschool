using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pencil2.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class _0023_CalculationIssuances : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "calculation_issuances",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    issuance_key = table.Column<string>(type: "TEXT", nullable: false),
                    document_school_year = table.Column<string>(type: "TEXT", nullable: false),
                    data_school_year = table.Column<string>(type: "TEXT", nullable: false),
                    cycle_code = table.Column<string>(type: "TEXT", nullable: false),
                    student_code = table.Column<string>(type: "TEXT", nullable: false),
                    student_id = table.Column<int>(type: "INTEGER", nullable: true),
                    student_name = table.Column<string>(type: "TEXT", nullable: true),
                    rule_set_id = table.Column<int>(type: "INTEGER", nullable: true),
                    rule_revision = table.Column<int>(type: "INTEGER", nullable: true),
                    algorithm = table.Column<string>(type: "TEXT", nullable: true),
                    reference_date = table.Column<string>(type: "TEXT", nullable: true),
                    reference_date_source = table.Column<string>(type: "TEXT", nullable: true),
                    reference_date_label = table.Column<string>(type: "TEXT", nullable: true),
                    status = table.Column<string>(type: "TEXT", nullable: false),
                    is_blank = table.Column<bool>(type: "INTEGER", nullable: false),
                    is_legacy = table.Column<bool>(type: "INTEGER", nullable: false),
                    is_provisional = table.Column<bool>(type: "INTEGER", nullable: false),
                    general_average = table.Column<double>(type: "REAL", nullable: true),
                    term1_average = table.Column<double>(type: "REAL", nullable: true),
                    term2_average = table.Column<double>(type: "REAL", nullable: true),
                    passing_text = table.Column<string>(type: "TEXT", nullable: true),
                    mention = table.Column<string>(type: "TEXT", nullable: true),
                    grading_snapshot_json = table.Column<string>(type: "TEXT", nullable: false),
                    grading_snapshot_hash = table.Column<string>(type: "TEXT", nullable: false),
                    destination = table.Column<string>(type: "TEXT", nullable: true),
                    actor_user_id = table.Column<string>(type: "TEXT", nullable: false),
                    actor_name = table.Column<string>(type: "TEXT", nullable: true),
                    prepared_at = table.Column<string>(type: "TEXT", nullable: false),
                    submitted_at = table.Column<string>(type: "TEXT", nullable: true),
                    failure_reason = table.Column<string>(type: "TEXT", nullable: true),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    deleted_at = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_calculation_issuances", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_calculation_issuances_issuance_key",
                table: "calculation_issuances",
                column: "issuance_key",
                unique: true,
                filter: "deleted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_calculation_issuances_student_code_document_school_year",
                table: "calculation_issuances",
                columns: new[] { "student_code", "document_school_year" },
                filter: "deleted_at IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "calculation_issuances");
        }
    }
}
