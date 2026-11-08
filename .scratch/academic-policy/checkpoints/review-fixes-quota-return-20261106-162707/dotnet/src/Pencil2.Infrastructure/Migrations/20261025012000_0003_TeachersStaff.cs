using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations.Builders;

namespace Pencil2.Infrastructure.Migrations;

public partial class _0003_TeachersStaff : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable("teachers", (ColumnsBuilder table) => new
        {
            id = table.Column<int>("INTEGER").Annotation("Sqlite:Autoincrement", true),
            school_year = table.Column<string>("TEXT"),
            full_name = table.Column<string>("TEXT"),
            ppr = table.Column<string>("TEXT", null, null, rowVersion: false, null, nullable: true),
            subject = table.Column<string>("TEXT", null, null, rowVersion: false, null, nullable: true),
            source_function_code = table.Column<string>("TEXT", null, null, rowVersion: false, null, nullable: true),
            phone = table.Column<string>("TEXT", null, null, rowVersion: false, null, nullable: true),
            email = table.Column<string>("TEXT", null, null, rowVersion: false, null, nullable: true),
            full_name_fr = table.Column<string>("TEXT", null, null, rowVersion: false, null, nullable: true),
            cin = table.Column<string>("TEXT", null, null, rowVersion: false, null, nullable: true),
            gender = table.Column<string>("TEXT", null, null, rowVersion: false, null, nullable: true),
            cadre = table.Column<string>("TEXT", null, null, rowVersion: false, null, nullable: true),
            grade = table.Column<string>("TEXT", null, null, rowVersion: false, null, nullable: true),
            echelon = table.Column<int>("INTEGER", null, null, rowVersion: false, null, nullable: true),
            function_title = table.Column<string>("TEXT", null, null, rowVersion: false, null, nullable: true),
            specialty_subject = table.Column<string>("TEXT", null, null, rowVersion: false, null, nullable: true),
            birth_date = table.Column<string>("TEXT", null, null, rowVersion: false, null, nullable: true),
            birth_place = table.Column<string>("TEXT", null, null, rowVersion: false, null, nullable: true),
            hire_date = table.Column<string>("TEXT", null, null, rowVersion: false, null, nullable: true),
            marital_status = table.Column<string>("TEXT", null, null, rowVersion: false, null, nullable: true),
            address = table.Column<string>("TEXT", null, null, rowVersion: false, null, nullable: true),
            source = table.Column<string>("TEXT", null, null, rowVersion: false, null, nullable: true),
            is_surplus = table.Column<bool>("INTEGER", null, null, rowVersion: false, null, nullable: false, false),
            position = table.Column<string>("TEXT", null, null, rowVersion: false, null, nullable: true),
            statut = table.Column<string>("TEXT", null, null, rowVersion: false, null, nullable: true),
            scope_type = table.Column<string>("TEXT", null, null, rowVersion: false, null, nullable: true),
            is_assigned = table.Column<bool>("INTEGER", null, null, rowVersion: false, null, nullable: false, false),
            active = table.Column<bool>("INTEGER", null, null, rowVersion: false, null, nullable: false, true),
            created_at = table.Column<string>("TEXT"),
            updated_at = table.Column<string>("TEXT"),
            deleted_at = table.Column<string>("TEXT", null, null, rowVersion: false, null, nullable: true)
        }, null, table =>
        {
            table.PrimaryKey("PK_teachers", x => x.id);
        });
        migrationBuilder.Sql("INSERT INTO \"teachers\" (\"id\", \"school_year\", \"full_name\", \"created_at\", \"updated_at\")\r\nSELECT orphan.teacher_id,\r\n       MAX(orphan.school_year),\r\n       'أستاذ مستورد #' || orphan.teacher_id,\r\n       strftime('%Y-%m-%dT%H:%M:%fZ', 'now'),\r\n       strftime('%Y-%m-%dT%H:%M:%fZ', 'now')\r\nFROM (\r\n    SELECT teacher_id, school_year FROM teacher_aliases\r\n    UNION ALL\r\n    SELECT teacher_id, school_year FROM teacher_cycle_affiliations\r\n    UNION ALL\r\n    SELECT teacher_id, school_year FROM teacher_teaching_assignments\r\n) AS orphan\r\nWHERE NOT EXISTS (SELECT 1 FROM teachers WHERE teachers.id = orphan.teacher_id)\r\nGROUP BY orphan.teacher_id;");
        migrationBuilder.CreateIndex("IX_teachers_ppr_school_year", "teachers", new string[2] { "ppr", "school_year" }, null, unique: true, "ppr IS NOT NULL AND ppr <> '' AND deleted_at IS NULL");
        migrationBuilder.CreateIndex("IX_teachers_school_year", "teachers", "school_year");
        migrationBuilder.AddForeignKey("FK_teacher_aliases_teachers_teacher_id", "teacher_aliases", "teacher_id", "teachers", null, null, "id", ReferentialAction.NoAction, ReferentialAction.Restrict);
        migrationBuilder.AddForeignKey("FK_teacher_cycle_affiliations_teachers_teacher_id", "teacher_cycle_affiliations", "teacher_id", "teachers", null, null, "id", ReferentialAction.NoAction, ReferentialAction.Restrict);
        migrationBuilder.AddForeignKey("FK_teacher_teaching_assignments_teachers_teacher_id", "teacher_teaching_assignments", "teacher_id", "teachers", null, null, "id", ReferentialAction.NoAction, ReferentialAction.Restrict);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey("FK_teacher_aliases_teachers_teacher_id", "teacher_aliases");
        migrationBuilder.DropForeignKey("FK_teacher_cycle_affiliations_teachers_teacher_id", "teacher_cycle_affiliations");
        migrationBuilder.DropForeignKey("FK_teacher_teaching_assignments_teachers_teacher_id", "teacher_teaching_assignments");
        migrationBuilder.DropTable("teachers");
    }

}