using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pencil2.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class _0035_SubjectWeightLevelScope : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                INSERT INTO education_levels (level_code, cycle_code, label_ar, sort_order, is_active, is_wildcard, created_at, updated_at)
                SELECT DISTINCT '*', swr.cycle_code, '*', 9999, 1, 1, CURRENT_TIMESTAMP, CURRENT_TIMESTAMP
                FROM subject_weight_rules swr
                WHERE NOT EXISTS (
                    SELECT 1 FROM education_levels el
                    WHERE el.level_code = '*' AND el.cycle_code = swr.cycle_code
                );
                """);

            migrationBuilder.DropIndex(
                name: "IX_subject_weight_rules_rule_set_id_cycle_code_subject_code_source",
                table: "subject_weight_rules");

            migrationBuilder.AddColumn<string>(
                name: "level_code",
                table: "subject_weight_rules",
                type: "TEXT",
                nullable: false,
                defaultValue: "*");

            migrationBuilder.CreateIndex(
                name: "IX_subject_weight_rules_level_code_cycle_code",
                table: "subject_weight_rules",
                columns: new[] { "level_code", "cycle_code" });

            migrationBuilder.CreateIndex(
                name: "IX_subject_weight_rules_rule_set_id_cycle_code_level_code_subject_code_source",
                table: "subject_weight_rules",
                columns: new[] { "rule_set_id", "cycle_code", "level_code", "subject_code", "source" },
                unique: true,
                filter: "deleted_at IS NULL");

            migrationBuilder.AddForeignKey(
                name: "FK_subject_weight_rules_education_levels_level_code_cycle_code",
                table: "subject_weight_rules",
                columns: new[] { "level_code", "cycle_code" },
                principalTable: "education_levels",
                principalColumns: new[] { "level_code", "cycle_code" },
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_subject_weight_rules_education_levels_level_code_cycle_code",
                table: "subject_weight_rules");

            migrationBuilder.DropIndex(
                name: "IX_subject_weight_rules_level_code_cycle_code",
                table: "subject_weight_rules");

            migrationBuilder.DropIndex(
                name: "IX_subject_weight_rules_rule_set_id_cycle_code_level_code_subject_code_source",
                table: "subject_weight_rules");

            migrationBuilder.DropColumn(
                name: "level_code",
                table: "subject_weight_rules");

            migrationBuilder.CreateIndex(
                name: "IX_subject_weight_rules_rule_set_id_cycle_code_subject_code_source",
                table: "subject_weight_rules",
                columns: new[] { "rule_set_id", "cycle_code", "subject_code", "source" },
                unique: true,
                filter: "deleted_at IS NULL");
        }
    }
}
