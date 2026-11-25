using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pencil2.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class _0027_ResultsManagementPages : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(SchemaIntegrityMigrationHistory.RefuseSupersededMigrationsSql);

            migrationBuilder.CreateTable(
                name: "class_council_decisions",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    school_year = table.Column<string>(type: "TEXT", nullable: false),
                    cycle_code = table.Column<string>(type: "TEXT", nullable: false),
                    term_code = table.Column<string>(type: "TEXT", nullable: false),
                    student_id = table.Column<int>(type: "INTEGER", nullable: true),
                    student_code = table.Column<string>(type: "TEXT", nullable: false),
                    student_name = table.Column<string>(type: "TEXT", nullable: false),
                    section_code = table.Column<string>(type: "TEXT", nullable: false),
                    level_code = table.Column<string>(type: "TEXT", nullable: true),
                    revision = table.Column<int>(type: "INTEGER", nullable: false),
                    supersedes_decision_id = table.Column<int>(type: "INTEGER", nullable: true),
                    is_current = table.Column<bool>(type: "INTEGER", nullable: false),
                    status = table.Column<string>(type: "TEXT", nullable: false),
                    rule_set_id = table.Column<int>(type: "INTEGER", nullable: true),
                    rule_revision = table.Column<int>(type: "INTEGER", nullable: true),
                    algorithm = table.Column<string>(type: "TEXT", nullable: true),
                    reference_date = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    reference_date_source = table.Column<string>(type: "TEXT", nullable: true),
                    reference_date_label = table.Column<string>(type: "TEXT", nullable: true),
                    term1_average = table.Column<double>(type: "REAL", nullable: true),
                    term2_average = table.Column<double>(type: "REAL", nullable: true),
                    general_average = table.Column<double>(type: "REAL", nullable: true),
                    class_rank = table.Column<int>(type: "INTEGER", nullable: true),
                    class_cohort_size = table.Column<int>(type: "INTEGER", nullable: false),
                    is_class_tie = table.Column<bool>(type: "INTEGER", nullable: false),
                    level_rank = table.Column<int>(type: "INTEGER", nullable: true),
                    level_cohort_size = table.Column<int>(type: "INTEGER", nullable: false),
                    is_level_tie = table.Column<bool>(type: "INTEGER", nullable: false),
                    mention = table.Column<string>(type: "TEXT", nullable: true),
                    comment = table.Column<string>(type: "TEXT", nullable: true),
                    passing_text = table.Column<string>(type: "TEXT", nullable: true),
                    is_provisional = table.Column<bool>(type: "INTEGER", nullable: false),
                    missing_data_summary = table.Column<string>(type: "TEXT", nullable: true),
                    suggested_decision_code = table.Column<string>(type: "TEXT", nullable: true),
                    suggested_decision_label = table.Column<string>(type: "TEXT", nullable: true),
                    decision_code = table.Column<string>(type: "TEXT", nullable: true),
                    decision_label = table.Column<string>(type: "TEXT", nullable: false),
                    is_override = table.Column<bool>(type: "INTEGER", nullable: false),
                    override_reason = table.Column<string>(type: "TEXT", nullable: true),
                    council_note = table.Column<string>(type: "TEXT", nullable: true),
                    input_snapshot_hash = table.Column<string>(type: "TEXT", nullable: false),
                    snapshot_json = table.Column<string>(type: "TEXT", nullable: false),
                    snapshot_hash = table.Column<string>(type: "TEXT", nullable: false),
                    reviewed_by_user_id = table.Column<string>(type: "TEXT", nullable: true),
                    reviewed_by_name = table.Column<string>(type: "TEXT", nullable: true),
                    reviewed_at = table.Column<string>(type: "TEXT", nullable: true),
                    approved_by_user_id = table.Column<string>(type: "TEXT", nullable: true),
                    approved_by_name = table.Column<string>(type: "TEXT", nullable: true),
                    approved_at = table.Column<string>(type: "TEXT", nullable: true),
                    revision_reason = table.Column<string>(type: "TEXT", nullable: true),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    deleted_at = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_class_council_decisions", x => x.id);
                    table.CheckConstraint("ck_class_council_decisions_cycle_not_wildcard", "cycle_code <> '*'");
                    table.CheckConstraint("ck_class_council_decisions_revision", "revision >= 1");
                    table.CheckConstraint("ck_class_council_decisions_status", "status IN ('draft', 'approved', 'superseded')");
                    table.CheckConstraint("ck_class_council_decisions_term_code", "term_code IN ('1', '2')");
                    table.ForeignKey(
                        name: "FK_class_council_decisions_class_council_decisions_supersedes_decision_id",
                        column: x => x.supersedes_decision_id,
                        principalTable: "class_council_decisions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_class_council_decisions_cycles_cycle_code",
                        column: x => x.cycle_code,
                        principalTable: "cycles",
                        principalColumn: "code",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_class_council_decisions_students_student_id_school_year",
                        columns: x => new { x.student_id, x.school_year },
                        principalTable: "students",
                        principalColumns: new[] { "id", "school_year" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "exam_paper_receipts",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    school_year = table.Column<string>(type: "TEXT", nullable: false),
                    cycle_code = table.Column<string>(type: "TEXT", nullable: false),
                    semester = table.Column<string>(type: "TEXT", nullable: false),
                    section = table.Column<string>(type: "TEXT", nullable: false),
                    level_code = table.Column<string>(type: "TEXT", nullable: true),
                    subject_code = table.Column<string>(type: "TEXT", nullable: false),
                    subject_label = table.Column<string>(type: "TEXT", nullable: false),
                    assignment_id = table.Column<int>(type: "INTEGER", nullable: false),
                    teacher_id = table.Column<int>(type: "INTEGER", nullable: false),
                    teacher_name_snapshot = table.Column<string>(type: "TEXT", nullable: false),
                    exam_number = table.Column<int>(type: "INTEGER", nullable: false),
                    expected_exam_count_at_record = table.Column<int>(type: "INTEGER", nullable: false),
                    status = table.Column<string>(type: "TEXT", nullable: false),
                    received_at = table.Column<string>(type: "TEXT", nullable: false),
                    recorded_by_user_id = table.Column<long>(type: "INTEGER", nullable: false),
                    recorded_by_user_name = table.Column<string>(type: "TEXT", nullable: false),
                    corrected_at = table.Column<string>(type: "TEXT", nullable: true),
                    corrected_by_user_id = table.Column<long>(type: "INTEGER", nullable: true),
                    corrected_by_user_name = table.Column<string>(type: "TEXT", nullable: true),
                    correction_reason = table.Column<string>(type: "TEXT", nullable: true),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    deleted_at = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_exam_paper_receipts", x => x.id);
                    table.CheckConstraint("CK_exam_paper_receipts_exam_number", "exam_number >= 1 AND exam_number <= 12");
                    table.CheckConstraint("CK_exam_paper_receipts_semester", "semester IN ('1','2')");
                    table.CheckConstraint("CK_exam_paper_receipts_status", "status IN ('received','reverted_to_pending')");
                    table.ForeignKey(
                        name: "FK_exam_paper_receipts_cycles_cycle_code",
                        column: x => x.cycle_code,
                        principalTable: "cycles",
                        principalColumn: "code",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_exam_paper_receipts_education_subjects_subject_code",
                        column: x => x.subject_code,
                        principalTable: "education_subjects",
                        principalColumn: "subject_code",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_exam_paper_receipts_sections_section_cycle_code_school_year",
                        columns: x => new { x.section, x.cycle_code, x.school_year },
                        principalTable: "sections",
                        principalColumns: new[] { "section_code", "cycle_code", "school_year" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_exam_paper_receipts_teacher_teaching_assignments_assignment_id",
                        column: x => x.assignment_id,
                        principalTable: "teacher_teaching_assignments",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_exam_paper_receipts_teachers_teacher_id_school_year",
                        columns: x => new { x.teacher_id, x.school_year },
                        principalTable: "teachers",
                        principalColumns: new[] { "id", "school_year" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "student_orientation",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    student_id = table.Column<int>(type: "INTEGER", nullable: false),
                    student_code = table.Column<string>(type: "TEXT", nullable: false),
                    full_name = table.Column<string>(type: "TEXT", nullable: true),
                    gender = table.Column<string>(type: "TEXT", nullable: true),
                    section = table.Column<string>(type: "TEXT", nullable: true),
                    level = table.Column<string>(type: "TEXT", nullable: true),
                    origin_stream = table.Column<string>(type: "TEXT", nullable: false),
                    choice_1 = table.Column<string>(type: "TEXT", nullable: true),
                    choice_1_institution = table.Column<string>(type: "TEXT", nullable: true),
                    choice_2 = table.Column<string>(type: "TEXT", nullable: true),
                    choice_2_institution = table.Column<string>(type: "TEXT", nullable: true),
                    choice_3 = table.Column<string>(type: "TEXT", nullable: true),
                    choice_3_institution = table.Column<string>(type: "TEXT", nullable: true),
                    extra_choices_json = table.Column<string>(type: "TEXT", nullable: true),
                    assigned_stream = table.Column<string>(type: "TEXT", nullable: true),
                    receiving_institution = table.Column<string>(type: "TEXT", nullable: true),
                    decision_status = table.Column<string>(type: "TEXT", nullable: false),
                    deviation_reason = table.Column<string>(type: "TEXT", nullable: true),
                    average = table.Column<double>(type: "REAL", nullable: true),
                    rank_num = table.Column<int>(type: "INTEGER", nullable: true),
                    notes = table.Column<string>(type: "TEXT", nullable: true),
                    school_year = table.Column<string>(type: "TEXT", nullable: false),
                    cycle_code = table.Column<string>(type: "TEXT", nullable: false),
                    approved_by_user_id = table.Column<long>(type: "INTEGER", nullable: true),
                    approved_by_name = table.Column<string>(type: "TEXT", nullable: true),
                    approved_at_utc = table.Column<string>(type: "TEXT", nullable: true),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    deleted_at = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_student_orientation", x => x.id);
                    table.CheckConstraint("CK_student_orientation_cycle_nonempty", "length(trim(cycle_code)) > 0");
                    table.CheckConstraint("CK_student_orientation_decision_status", "decision_status IN ('no_request','under_review','approved')");
                    table.ForeignKey(
                        name: "FK_student_orientation_cycles_cycle_code",
                        column: x => x.cycle_code,
                        principalTable: "cycles",
                        principalColumn: "code",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_student_orientation_students_student_id_school_year",
                        columns: x => new { x.student_id, x.school_year },
                        principalTable: "students",
                        principalColumns: new[] { "id", "school_year" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "exam_paper_receipt_events",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    receipt_id = table.Column<int>(type: "INTEGER", nullable: false),
                    school_year = table.Column<string>(type: "TEXT", nullable: false),
                    cycle_code = table.Column<string>(type: "TEXT", nullable: false),
                    action = table.Column<string>(type: "TEXT", nullable: false),
                    previous_status = table.Column<string>(type: "TEXT", nullable: true),
                    new_status = table.Column<string>(type: "TEXT", nullable: false),
                    actor_user_id = table.Column<long>(type: "INTEGER", nullable: false),
                    actor_user_name = table.Column<string>(type: "TEXT", nullable: false),
                    occurred_at = table.Column<string>(type: "TEXT", nullable: false),
                    reason = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_exam_paper_receipt_events", x => x.id);
                    table.CheckConstraint("CK_exam_paper_receipt_events_action", "action IN ('recorded','corrected')");
                    table.ForeignKey(
                        name: "FK_exam_paper_receipt_events_exam_paper_receipts_receipt_id",
                        column: x => x.receipt_id,
                        principalTable: "exam_paper_receipts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_class_council_decisions_current_active",
                table: "class_council_decisions",
                columns: new[] { "school_year", "cycle_code", "term_code", "student_code" },
                unique: true,
                filter: "is_current = 1 AND deleted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_class_council_decisions_cycle_code",
                table: "class_council_decisions",
                column: "cycle_code");

            migrationBuilder.CreateIndex(
                name: "ix_class_council_decisions_revision_active",
                table: "class_council_decisions",
                columns: new[] { "school_year", "cycle_code", "term_code", "student_code", "revision" },
                unique: true,
                filter: "deleted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_class_council_decisions_section_term",
                table: "class_council_decisions",
                columns: new[] { "school_year", "cycle_code", "term_code", "section_code" },
                filter: "deleted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_class_council_decisions_student_id_school_year",
                table: "class_council_decisions",
                columns: new[] { "student_id", "school_year" });

            migrationBuilder.CreateIndex(
                name: "IX_class_council_decisions_supersedes_decision_id",
                table: "class_council_decisions",
                column: "supersedes_decision_id");

            migrationBuilder.CreateIndex(
                name: "ix_exam_paper_receipt_events_receipt_occurred",
                table: "exam_paper_receipt_events",
                columns: new[] { "receipt_id", "occurred_at" });

            migrationBuilder.CreateIndex(
                name: "ix_exam_paper_receipt_events_scope",
                table: "exam_paper_receipt_events",
                columns: new[] { "school_year", "cycle_code" });

            migrationBuilder.CreateIndex(
                name: "ix_exam_paper_receipts_assignment_id",
                table: "exam_paper_receipts",
                column: "assignment_id");

            migrationBuilder.CreateIndex(
                name: "IX_exam_paper_receipts_cycle_code",
                table: "exam_paper_receipts",
                column: "cycle_code");

            migrationBuilder.CreateIndex(
                name: "ix_exam_paper_receipts_scope",
                table: "exam_paper_receipts",
                columns: new[] { "school_year", "cycle_code", "semester" });

            migrationBuilder.CreateIndex(
                name: "IX_exam_paper_receipts_section_cycle_code_school_year",
                table: "exam_paper_receipts",
                columns: new[] { "section", "cycle_code", "school_year" });

            migrationBuilder.CreateIndex(
                name: "IX_exam_paper_receipts_subject_code",
                table: "exam_paper_receipts",
                column: "subject_code");

            migrationBuilder.CreateIndex(
                name: "IX_exam_paper_receipts_teacher_id_school_year",
                table: "exam_paper_receipts",
                columns: new[] { "teacher_id", "school_year" });

            migrationBuilder.CreateIndex(
                name: "ix_exam_paper_receipts_unique_identity",
                table: "exam_paper_receipts",
                columns: new[] { "school_year", "cycle_code", "semester", "section", "subject_code", "assignment_id", "exam_number" },
                unique: true,
                filter: "deleted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_student_orientation_cycle_code",
                table: "student_orientation",
                column: "cycle_code");

            migrationBuilder.CreateIndex(
                name: "IX_student_orientation_school_year_cycle_code_decision_status",
                table: "student_orientation",
                columns: new[] { "school_year", "cycle_code", "decision_status" });

            migrationBuilder.CreateIndex(
                name: "IX_student_orientation_school_year_cycle_code_section",
                table: "student_orientation",
                columns: new[] { "school_year", "cycle_code", "section" });

            migrationBuilder.CreateIndex(
                name: "IX_student_orientation_school_year_origin_stream",
                table: "student_orientation",
                columns: new[] { "school_year", "origin_stream" });

            migrationBuilder.CreateIndex(
                name: "IX_student_orientation_student_code_school_year",
                table: "student_orientation",
                columns: new[] { "student_code", "school_year" },
                unique: true,
                filter: "deleted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_student_orientation_student_id_school_year",
                table: "student_orientation",
                columns: new[] { "student_id", "school_year" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(SchemaIntegrityMigrationHistory.RefuseSupersededMigrationsSql);

            migrationBuilder.DropTable(
                name: "class_council_decisions");

            migrationBuilder.DropTable(
                name: "exam_paper_receipt_events");

            migrationBuilder.DropTable(
                name: "student_orientation");

            migrationBuilder.DropTable(
                name: "exam_paper_receipts");
        }
    }
}
