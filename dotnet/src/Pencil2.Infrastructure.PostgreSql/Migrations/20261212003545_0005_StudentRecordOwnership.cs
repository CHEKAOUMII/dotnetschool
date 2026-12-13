using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pencil2.Infrastructure.PostgreSql.Migrations
{
    /// <inheritdoc />
    public partial class _0005_StudentRecordOwnership : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "ux_students_annual_owner",
                table: "students",
                columns: new[] { "id", "school_year", "cycle_code", "code" },
                unique: true);

            // PostgreSQL supports bigint -> integer references. Keep nullable
            // legacy IDs and let MATCH SIMPLE leave unresolved rows alone.
            // Never infer an owner or rewrite a contradictory historical record.
            migrationBuilder.Sql("""
                ALTER TABLE public.grades ADD CONSTRAINT fk_grades_annual_owner
                    FOREIGN KEY (student_id, school_year, cycle_code, student_code)
                    REFERENCES public.students (id, school_year, cycle_code, code)
                    ON UPDATE CASCADE ON DELETE RESTRICT;
                ALTER TABLE public.absences ADD CONSTRAINT fk_absences_annual_owner
                    FOREIGN KEY (student_id, school_year, cycle_code, student_code)
                    REFERENCES public.students (id, school_year, cycle_code, code)
                    ON UPDATE CASCADE ON DELETE RESTRICT;
                ALTER TABLE public.absence_days ADD CONSTRAINT fk_absence_days_annual_owner
                    FOREIGN KEY (student_id, school_year, cycle_code, student_code)
                    REFERENCES public.students (id, school_year, cycle_code, code)
                    ON UPDATE CASCADE ON DELETE RESTRICT;

                -- A cascaded code correction bypasses the EF timestamp interceptor.
                -- Invalidate stale grade edits even if the previous stamp is in the future.
                CREATE FUNCTION public.pencil2_grade_code_revision() RETURNS trigger
                LANGUAGE plpgsql AS $revision$
                BEGIN
                    NEW.updated_at := to_char(
                        GREATEST(clock_timestamp(), OLD.updated_at::timestamptz + interval '1 millisecond')
                        AT TIME ZONE 'UTC', 'YYYY-MM-DD"T"HH24:MI:SS.MS"Z"');
                    RETURN NEW;
                END
                $revision$;
                CREATE TRIGGER grade_code_revision BEFORE UPDATE OF student_code ON public.grades
                    FOR EACH ROW WHEN (OLD.student_code IS DISTINCT FROM NEW.student_code
                                      AND OLD.updated_at = NEW.updated_at)
                    EXECUTE FUNCTION public.pencil2_grade_code_revision();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER grade_code_revision ON public.grades;
                DROP FUNCTION public.pencil2_grade_code_revision();
                ALTER TABLE public.absence_days DROP CONSTRAINT fk_absence_days_annual_owner;
                ALTER TABLE public.absences DROP CONSTRAINT fk_absences_annual_owner;
                ALTER TABLE public.grades DROP CONSTRAINT fk_grades_annual_owner;
                """);

            migrationBuilder.DropIndex(
                name: "ux_students_annual_owner",
                table: "students");
        }
    }
}
