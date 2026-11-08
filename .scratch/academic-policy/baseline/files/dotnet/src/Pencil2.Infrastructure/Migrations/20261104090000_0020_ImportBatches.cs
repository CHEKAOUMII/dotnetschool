using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pencil2.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class _0020_ImportBatches : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "import_batches",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    actor_user_id = table.Column<long>(type: "INTEGER", nullable: false),
                    kind = table.Column<string>(type: "TEXT", nullable: true),
                    school_year = table.Column<string>(type: "TEXT", nullable: true),
                    cycle_code = table.Column<string>(type: "TEXT", nullable: true),
                    source_file_name = table.Column<string>(type: "TEXT", nullable: true),
                    source_sha256 = table.Column<string>(type: "TEXT", nullable: true),
                    executor_instance_id = table.Column<string>(type: "TEXT", nullable: false),
                    started_at_utc = table.Column<string>(type: "TEXT", nullable: false),
                    finished_at_utc = table.Column<string>(type: "TEXT", nullable: true),
                    status = table.Column<string>(type: "TEXT", nullable: false),
                    committed_count = table.Column<int>(type: "INTEGER", nullable: false),
                    skipped_count = table.Column<int>(type: "INTEGER", nullable: false),
                    rejected_count = table.Column<int>(type: "INTEGER", nullable: false),
                    count_unit = table.Column<string>(type: "TEXT", nullable: true),
                    error_code = table.Column<string>(type: "TEXT", nullable: true),
                    grade_batch_id = table.Column<int>(type: "INTEGER", nullable: true),
                    raw_coverage = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_import_batches", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_import_batches_school_year_cycle_code_started_at_utc",
                table: "import_batches",
                columns: new[] { "school_year", "cycle_code", "started_at_utc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "import_batches");
        }
    }
}
