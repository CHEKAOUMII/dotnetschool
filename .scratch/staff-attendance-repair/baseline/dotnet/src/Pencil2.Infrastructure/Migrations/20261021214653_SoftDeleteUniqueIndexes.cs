using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pencil2.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class SoftDeleteUniqueIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_unresolved_reference_entity_type_entity_row_id_column_name",
                table: "unresolved_reference");

            migrationBuilder.DropIndex(
                name: "IX_teacher_aliases_teacher_id_school_year_alias_normalized",
                table: "teacher_aliases");

            migrationBuilder.DropIndex(
                name: "IX_subject_aliases_cycle_code_normalized_alias",
                table: "subject_aliases");

            migrationBuilder.DropIndex(
                name: "IX_stage_rule_sets_school_year_revision",
                table: "stage_rule_sets");

            migrationBuilder.DropIndex(
                name: "IX_section_aliases_cycle_code_normalized_alias",
                table: "section_aliases");

            migrationBuilder.DropIndex(
                name: "IX_level_aliases_cycle_code_normalized_alias",
                table: "level_aliases");

            migrationBuilder.DropIndex(
                name: "IX_cycle_profile_assignments_school_year_cycle_code",
                table: "cycle_profile_assignments");

            migrationBuilder.CreateIndex(
                name: "IX_unresolved_reference_entity_type_entity_row_id_column_name",
                table: "unresolved_reference",
                columns: new[] { "entity_type", "entity_row_id", "column_name" },
                unique: true,
                filter: "deleted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_teacher_aliases_teacher_id_school_year_alias_normalized",
                table: "teacher_aliases",
                columns: new[] { "teacher_id", "school_year", "alias_normalized" },
                unique: true,
                filter: "deleted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_subject_aliases_cycle_code_normalized_alias",
                table: "subject_aliases",
                columns: new[] { "cycle_code", "normalized_alias" },
                unique: true,
                filter: "deleted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_stage_rule_sets_school_year_revision",
                table: "stage_rule_sets",
                columns: new[] { "school_year", "revision" },
                unique: true,
                filter: "deleted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_section_aliases_cycle_code_normalized_alias",
                table: "section_aliases",
                columns: new[] { "cycle_code", "normalized_alias" },
                unique: true,
                filter: "deleted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_level_aliases_cycle_code_normalized_alias",
                table: "level_aliases",
                columns: new[] { "cycle_code", "normalized_alias" },
                unique: true,
                filter: "deleted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_cycle_profile_assignments_school_year_cycle_code",
                table: "cycle_profile_assignments",
                columns: new[] { "school_year", "cycle_code" },
                unique: true,
                filter: "deleted_at IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_unresolved_reference_entity_type_entity_row_id_column_name",
                table: "unresolved_reference");

            migrationBuilder.DropIndex(
                name: "IX_teacher_aliases_teacher_id_school_year_alias_normalized",
                table: "teacher_aliases");

            migrationBuilder.DropIndex(
                name: "IX_subject_aliases_cycle_code_normalized_alias",
                table: "subject_aliases");

            migrationBuilder.DropIndex(
                name: "IX_stage_rule_sets_school_year_revision",
                table: "stage_rule_sets");

            migrationBuilder.DropIndex(
                name: "IX_section_aliases_cycle_code_normalized_alias",
                table: "section_aliases");

            migrationBuilder.DropIndex(
                name: "IX_level_aliases_cycle_code_normalized_alias",
                table: "level_aliases");

            migrationBuilder.DropIndex(
                name: "IX_cycle_profile_assignments_school_year_cycle_code",
                table: "cycle_profile_assignments");

            migrationBuilder.CreateIndex(
                name: "IX_unresolved_reference_entity_type_entity_row_id_column_name",
                table: "unresolved_reference",
                columns: new[] { "entity_type", "entity_row_id", "column_name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_teacher_aliases_teacher_id_school_year_alias_normalized",
                table: "teacher_aliases",
                columns: new[] { "teacher_id", "school_year", "alias_normalized" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_subject_aliases_cycle_code_normalized_alias",
                table: "subject_aliases",
                columns: new[] { "cycle_code", "normalized_alias" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_stage_rule_sets_school_year_revision",
                table: "stage_rule_sets",
                columns: new[] { "school_year", "revision" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_section_aliases_cycle_code_normalized_alias",
                table: "section_aliases",
                columns: new[] { "cycle_code", "normalized_alias" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_level_aliases_cycle_code_normalized_alias",
                table: "level_aliases",
                columns: new[] { "cycle_code", "normalized_alias" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_cycle_profile_assignments_school_year_cycle_code",
                table: "cycle_profile_assignments",
                columns: new[] { "school_year", "cycle_code" },
                unique: true);
        }
    }
}
