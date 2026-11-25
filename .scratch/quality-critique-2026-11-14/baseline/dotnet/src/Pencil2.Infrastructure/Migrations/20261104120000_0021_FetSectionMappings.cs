using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pencil2.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class _0021_FetSectionMappings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "fet_section_mappings",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    school_year = table.Column<string>(type: "TEXT", nullable: false),
                    cycle_code = table.Column<string>(type: "TEXT", nullable: false),
                    source_name = table.Column<string>(type: "TEXT", nullable: false),
                    section_code = table.Column<string>(type: "TEXT", nullable: false),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    deleted_at = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_fet_section_mappings", x => x.id);
                    table.ForeignKey(
                        name: "FK_fet_section_mappings_sections_section_code_cycle_code_school_year",
                        columns: x => new { x.section_code, x.cycle_code, x.school_year },
                        principalTable: "sections",
                        principalColumns: new[] { "section_code", "cycle_code", "school_year" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_fet_section_mappings_school_year_cycle_code_source_name",
                table: "fet_section_mappings",
                columns: new[] { "school_year", "cycle_code", "source_name" },
                unique: true,
                filter: "deleted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_fet_section_mappings_section_code_cycle_code_school_year",
                table: "fet_section_mappings",
                columns: new[] { "section_code", "cycle_code", "school_year" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "fet_section_mappings");
        }
    }
}
