using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pencil2.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class _0001_Baseline : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "absences",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    student_id = table.Column<long>(type: "INTEGER", nullable: true),
                    student_code = table.Column<string>(type: "TEXT", nullable: false),
                    absence_date = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    month = table.Column<string>(type: "TEXT", nullable: false),
                    absence_type = table.Column<string>(type: "TEXT", nullable: false),
                    hours = table.Column<double>(type: "REAL", nullable: false),
                    days = table.Column<double>(type: "REAL", nullable: false),
                    reason = table.Column<string>(type: "TEXT", nullable: true),
                    school_year = table.Column<string>(type: "TEXT", nullable: false),
                    cycle_code = table.Column<string>(type: "TEXT", nullable: true),
                    deleted_at = table.Column<string>(type: "TEXT", nullable: true),
                    created_at = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_absences", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "audit_log",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    utc_at = table.Column<string>(type: "TEXT", nullable: false),
                    actor_user_id = table.Column<long>(type: "INTEGER", nullable: true),
                    action = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    entity_type = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    entity_id = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    cycle_code = table.Column<string>(type: "TEXT", maxLength: 32, nullable: true),
                    before_json = table.Column<string>(type: "TEXT", nullable: true),
                    after_json = table.Column<string>(type: "TEXT", nullable: true),
                    reason = table.Column<string>(type: "TEXT", maxLength: 512, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_audit_log", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "correspondence",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    student_id = table.Column<long>(type: "INTEGER", nullable: true),
                    student_code = table.Column<string>(type: "TEXT", nullable: true),
                    letter_type = table.Column<string>(type: "TEXT", nullable: false),
                    letter_date = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    total_hours = table.Column<double>(type: "REAL", nullable: false),
                    school_year = table.Column<string>(type: "TEXT", nullable: false),
                    cycle_code = table.Column<string>(type: "TEXT", nullable: true),
                    printed = table.Column<bool>(type: "INTEGER", nullable: false),
                    deleted_at = table.Column<string>(type: "TEXT", nullable: true),
                    created_at = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_correspondence", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "cycle_profiles",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    cycle_code = table.Column<string>(type: "TEXT", nullable: false),
                    profile_version = table.Column<string>(type: "TEXT", nullable: false),
                    uses_coefficients = table.Column<bool>(type: "INTEGER", nullable: false),
                    assessment_model = table.Column<string>(type: "TEXT", nullable: false),
                    is_official = table.Column<bool>(type: "INTEGER", nullable: false),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    deleted_at = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_cycle_profiles", x => x.id);
                    table.UniqueConstraint("AK_cycle_profiles_cycle_code_profile_version", x => new { x.cycle_code, x.profile_version });
                    table.CheckConstraint("CK_cycle_profiles_assessment_model", "assessment_model IN ('exams','continuous','exams_activities')");
                    table.CheckConstraint("CK_cycle_profiles_is_official", "is_official IN (0, 1)");
                    table.CheckConstraint("CK_cycle_profiles_uses_coefficients", "uses_coefficients IN (0, 1)");
                });

            migrationBuilder.CreateTable(
                name: "cycles",
                columns: table => new
                {
                    code = table.Column<string>(type: "TEXT", nullable: false),
                    label_ar = table.Column<string>(type: "TEXT", nullable: false),
                    label_fr = table.Column<string>(type: "TEXT", nullable: true),
                    sort_order = table.Column<int>(type: "INTEGER", nullable: false),
                    is_active = table.Column<bool>(type: "INTEGER", nullable: false),
                    source = table.Column<string>(type: "TEXT", nullable: true),
                    seed_version = table.Column<int>(type: "INTEGER", nullable: true),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    deleted_at = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_cycles", x => x.code);
                    table.CheckConstraint("CK_cycles_is_active", "is_active IN (0, 1)");
                    table.CheckConstraint("CK_cycles_source", "source IS NULL OR source IN ('official','custom')");
                });

            migrationBuilder.CreateTable(
                name: "education_levels",
                columns: table => new
                {
                    level_code = table.Column<string>(type: "TEXT", nullable: false),
                    cycle_code = table.Column<string>(type: "TEXT", nullable: false),
                    label_ar = table.Column<string>(type: "TEXT", nullable: false),
                    label_fr = table.Column<string>(type: "TEXT", nullable: true),
                    sort_order = table.Column<int>(type: "INTEGER", nullable: false),
                    is_active = table.Column<bool>(type: "INTEGER", nullable: false),
                    is_wildcard = table.Column<bool>(type: "INTEGER", nullable: false),
                    source = table.Column<string>(type: "TEXT", nullable: true),
                    seed_version = table.Column<int>(type: "INTEGER", nullable: true),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    deleted_at = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_education_levels", x => new { x.level_code, x.cycle_code });
                    table.CheckConstraint("CK_education_levels_is_active", "is_active IN (0, 1)");
                    table.CheckConstraint("CK_education_levels_source", "source IS NULL OR source IN ('official','custom')");
                });

            migrationBuilder.CreateTable(
                name: "education_subjects",
                columns: table => new
                {
                    subject_code = table.Column<string>(type: "TEXT", nullable: false),
                    label_ar = table.Column<string>(type: "TEXT", nullable: false),
                    label_fr = table.Column<string>(type: "TEXT", nullable: true),
                    sort_order = table.Column<int>(type: "INTEGER", nullable: false),
                    is_active = table.Column<bool>(type: "INTEGER", nullable: false),
                    source = table.Column<string>(type: "TEXT", nullable: true),
                    seed_version = table.Column<int>(type: "INTEGER", nullable: true),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    deleted_at = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_education_subjects", x => x.subject_code);
                    table.CheckConstraint("CK_education_subjects_is_active", "is_active IN (0, 1)");
                    table.CheckConstraint("CK_education_subjects_source", "source IS NULL OR source IN ('official','custom')");
                });

            migrationBuilder.CreateTable(
                name: "login_attempts",
                columns: table => new
                {
                    user_id = table.Column<long>(type: "INTEGER", nullable: false),
                    attempts = table.Column<long>(type: "INTEGER", nullable: false),
                    locked_until_ms = table.Column<long>(type: "INTEGER", nullable: false),
                    updated_at_ms = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_login_attempts", x => x.user_id);
                });

            migrationBuilder.CreateTable(
                name: "page_role_access",
                columns: table => new
                {
                    page_key = table.Column<string>(type: "TEXT", nullable: false),
                    role = table.Column<string>(type: "TEXT", nullable: false),
                    allowed = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_page_role_access", x => new { x.page_key, x.role });
                });

            migrationBuilder.CreateTable(
                name: "rule_change_log",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    changed_at = table.Column<string>(type: "TEXT", nullable: false),
                    changed_by = table.Column<string>(type: "TEXT", nullable: false),
                    table_name = table.Column<string>(type: "TEXT", nullable: false),
                    rule_set_id = table.Column<int>(type: "INTEGER", nullable: true),
                    entity_key = table.Column<string>(type: "TEXT", nullable: false),
                    action = table.Column<string>(type: "TEXT", nullable: false),
                    old_value = table.Column<string>(type: "TEXT", nullable: true),
                    new_value = table.Column<string>(type: "TEXT", nullable: true),
                    reason = table.Column<string>(type: "TEXT", nullable: true),
                    memo_ref = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_rule_change_log", x => x.id);
                    table.CheckConstraint("CK_rule_change_log_action", "action IN ('upsert_custom','reset_official','seed_update','label_update','label_reset')");
                });

            migrationBuilder.CreateTable(
                name: "school_identity",
                columns: table => new
                {
                    key = table.Column<string>(type: "TEXT", nullable: false),
                    value = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_school_identity", x => x.key);
                });

            migrationBuilder.CreateTable(
                name: "section_aliases",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    cycle_code = table.Column<string>(type: "TEXT", nullable: false),
                    raw_alias = table.Column<string>(type: "TEXT", nullable: true),
                    normalized_alias = table.Column<string>(type: "TEXT", nullable: false),
                    section_code = table.Column<string>(type: "TEXT", nullable: false),
                    source = table.Column<string>(type: "TEXT", nullable: true),
                    normalizer_version = table.Column<int>(type: "INTEGER", nullable: false),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    deleted_at = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_section_aliases", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "settings",
                columns: table => new
                {
                    key = table.Column<string>(type: "TEXT", nullable: false),
                    value = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_settings", x => x.key);
                });

            migrationBuilder.CreateTable(
                name: "stage_rule_sets",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    school_year = table.Column<string>(type: "TEXT", nullable: false),
                    revision = table.Column<int>(type: "INTEGER", nullable: false),
                    status = table.Column<string>(type: "TEXT", nullable: false),
                    created_by = table.Column<string>(type: "TEXT", nullable: true),
                    reason = table.Column<string>(type: "TEXT", nullable: false),
                    seed_version = table.Column<int>(type: "INTEGER", nullable: true),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    deleted_at = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_stage_rule_sets", x => x.id);
                    table.CheckConstraint("CK_stage_rule_sets_status", "status IN ('draft','active','closed')");
                });

            migrationBuilder.CreateTable(
                name: "stream_master",
                columns: table => new
                {
                    cycle_code = table.Column<string>(type: "TEXT", nullable: false),
                    stream_code = table.Column<string>(type: "TEXT", nullable: false),
                    label_ar = table.Column<string>(type: "TEXT", nullable: false),
                    is_active = table.Column<bool>(type: "INTEGER", nullable: false),
                    is_wildcard = table.Column<bool>(type: "INTEGER", nullable: false),
                    source = table.Column<string>(type: "TEXT", nullable: true),
                    seed_version = table.Column<int>(type: "INTEGER", nullable: true),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    deleted_at = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_stream_master", x => new { x.cycle_code, x.stream_code });
                    table.UniqueConstraint("AK_stream_master_stream_code_cycle_code", x => new { x.stream_code, x.cycle_code });
                    table.CheckConstraint("CK_stream_master_is_active", "is_active IN (0, 1)");
                    table.CheckConstraint("CK_stream_master_source", "source IS NULL OR source IN ('official','custom')");
                });

            migrationBuilder.CreateTable(
                name: "teacher_aliases",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    teacher_id = table.Column<int>(type: "INTEGER", nullable: false),
                    alias_name = table.Column<string>(type: "TEXT", nullable: false),
                    alias_normalized = table.Column<string>(type: "TEXT", nullable: false),
                    source = table.Column<string>(type: "TEXT", nullable: true),
                    school_year = table.Column<string>(type: "TEXT", nullable: false),
                    normalizer_version = table.Column<int>(type: "INTEGER", nullable: false),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    deleted_at = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_teacher_aliases", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "unresolved_reference",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    entity_type = table.Column<string>(type: "TEXT", nullable: false),
                    entity_row_id = table.Column<long>(type: "INTEGER", nullable: false),
                    column_name = table.Column<string>(type: "TEXT", nullable: false),
                    raw_text = table.Column<string>(type: "TEXT", nullable: false),
                    suggested_canonical = table.Column<string>(type: "TEXT", nullable: true),
                    score = table.Column<double>(type: "REAL", nullable: true),
                    status = table.Column<string>(type: "TEXT", nullable: false),
                    reviewed_by = table.Column<string>(type: "TEXT", nullable: true),
                    reviewed_at = table.Column<string>(type: "TEXT", nullable: true),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    deleted_at = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_unresolved_reference", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "users",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    name = table.Column<string>(type: "TEXT", nullable: false),
                    email = table.Column<string>(type: "TEXT", nullable: true),
                    role = table.Column<string>(type: "TEXT", nullable: false),
                    password_hash = table.Column<string>(type: "TEXT", nullable: true),
                    disabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    must_change_password = table.Column<bool>(type: "INTEGER", nullable: false),
                    last_login_at = table.Column<string>(type: "TEXT", nullable: true),
                    created_at = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_users", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "teacher_cycle_affiliations",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    teacher_id = table.Column<int>(type: "INTEGER", nullable: false),
                    school_year = table.Column<string>(type: "TEXT", nullable: false),
                    cycle_code = table.Column<string>(type: "TEXT", nullable: false),
                    source = table.Column<string>(type: "TEXT", nullable: false),
                    is_active = table.Column<bool>(type: "INTEGER", nullable: false),
                    reason = table.Column<string>(type: "TEXT", nullable: true),
                    note = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_teacher_cycle_affiliations", x => x.id);
                    table.ForeignKey(
                        name: "FK_teacher_cycle_affiliations_cycles_cycle_code",
                        column: x => x.cycle_code,
                        principalTable: "cycles",
                        principalColumn: "code",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "level_aliases",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    cycle_code = table.Column<string>(type: "TEXT", nullable: false),
                    raw_alias = table.Column<string>(type: "TEXT", nullable: false),
                    normalized_alias = table.Column<string>(type: "TEXT", nullable: false),
                    level_code = table.Column<string>(type: "TEXT", nullable: false),
                    source = table.Column<string>(type: "TEXT", nullable: true),
                    normalizer_version = table.Column<int>(type: "INTEGER", nullable: false),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    deleted_at = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_level_aliases", x => x.id);
                    table.CheckConstraint("CK_level_aliases_level_no_wildcard", "level_code <> '*'");
                    table.ForeignKey(
                        name: "FK_level_aliases_education_levels_level_code_cycle_code",
                        columns: x => new { x.level_code, x.cycle_code },
                        principalTable: "education_levels",
                        principalColumns: new[] { "level_code", "cycle_code" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "grades",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    school_year = table.Column<string>(type: "TEXT", nullable: false),
                    cycle_code = table.Column<string>(type: "TEXT", nullable: false),
                    student_id = table.Column<int>(type: "INTEGER", nullable: true),
                    student_code = table.Column<string>(type: "TEXT", nullable: false),
                    section = table.Column<string>(type: "TEXT", nullable: true),
                    subject = table.Column<string>(type: "TEXT", nullable: false),
                    grade = table.Column<double>(type: "REAL", nullable: true),
                    semester = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_grades", x => x.id);
                    table.ForeignKey(
                        name: "FK_grades_cycles_cycle_code",
                        column: x => x.cycle_code,
                        principalTable: "cycles",
                        principalColumn: "code",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_grades_education_subjects_subject",
                        column: x => x.subject,
                        principalTable: "education_subjects",
                        principalColumn: "subject_code",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "subject_aliases",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    cycle_code = table.Column<string>(type: "TEXT", nullable: false),
                    raw_alias = table.Column<string>(type: "TEXT", nullable: false),
                    normalized_alias = table.Column<string>(type: "TEXT", nullable: false),
                    subject_code = table.Column<string>(type: "TEXT", nullable: false),
                    source = table.Column<string>(type: "TEXT", nullable: true),
                    normalizer_version = table.Column<int>(type: "INTEGER", nullable: false),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    deleted_at = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_subject_aliases", x => x.id);
                    table.ForeignKey(
                        name: "FK_subject_aliases_cycles_cycle_code",
                        column: x => x.cycle_code,
                        principalTable: "cycles",
                        principalColumn: "code",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_subject_aliases_education_subjects_subject_code",
                        column: x => x.subject_code,
                        principalTable: "education_subjects",
                        principalColumn: "subject_code",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "cycle_profile_assignments",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    school_year = table.Column<string>(type: "TEXT", nullable: false),
                    cycle_code = table.Column<string>(type: "TEXT", nullable: false),
                    profile_version = table.Column<string>(type: "TEXT", nullable: false),
                    rule_set_id = table.Column<int>(type: "INTEGER", nullable: true),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    deleted_at = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_cycle_profile_assignments", x => x.id);
                    table.ForeignKey(
                        name: "FK_cycle_profile_assignments_cycle_profiles_cycle_code_profile_version",
                        columns: x => new { x.cycle_code, x.profile_version },
                        principalTable: "cycle_profiles",
                        principalColumns: new[] { "cycle_code", "profile_version" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_cycle_profile_assignments_stage_rule_sets_rule_set_id",
                        column: x => x.rule_set_id,
                        principalTable: "stage_rule_sets",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "exam_count_rules",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    rule_set_id = table.Column<int>(type: "INTEGER", nullable: false),
                    cycle_code = table.Column<string>(type: "TEXT", nullable: false),
                    level_code = table.Column<string>(type: "TEXT", nullable: false),
                    subject_code = table.Column<string>(type: "TEXT", nullable: false),
                    exam_count = table.Column<int>(type: "INTEGER", nullable: false),
                    source = table.Column<string>(type: "TEXT", nullable: false),
                    updated_by = table.Column<string>(type: "TEXT", nullable: true),
                    reason = table.Column<string>(type: "TEXT", nullable: true),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    deleted_at = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_exam_count_rules", x => x.id);
                    table.CheckConstraint("CK_exam_count_rules_range", "exam_count BETWEEN 1 AND 12");
                    table.CheckConstraint("CK_exam_count_rules_source", "source IN ('official','custom')");
                    table.ForeignKey(
                        name: "FK_exam_count_rules_cycles_cycle_code",
                        column: x => x.cycle_code,
                        principalTable: "cycles",
                        principalColumn: "code",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_exam_count_rules_education_levels_level_code_cycle_code",
                        columns: x => new { x.level_code, x.cycle_code },
                        principalTable: "education_levels",
                        principalColumns: new[] { "level_code", "cycle_code" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_exam_count_rules_education_subjects_subject_code",
                        column: x => x.subject_code,
                        principalTable: "education_subjects",
                        principalColumn: "subject_code",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_exam_count_rules_stage_rule_sets_rule_set_id",
                        column: x => x.rule_set_id,
                        principalTable: "stage_rule_sets",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "subject_weight_rules",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    rule_set_id = table.Column<int>(type: "INTEGER", nullable: false),
                    cycle_code = table.Column<string>(type: "TEXT", nullable: false),
                    subject_code = table.Column<string>(type: "TEXT", nullable: false),
                    exam_weight_bps = table.Column<int>(type: "INTEGER", nullable: false),
                    activity_weight_bps = table.Column<int>(type: "INTEGER", nullable: false),
                    source = table.Column<string>(type: "TEXT", nullable: false),
                    updated_by = table.Column<string>(type: "TEXT", nullable: true),
                    reason = table.Column<string>(type: "TEXT", nullable: true),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    deleted_at = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_subject_weight_rules", x => x.id);
                    table.CheckConstraint("CK_subject_weight_rules_range", "exam_weight_bps BETWEEN 0 AND 10000 AND activity_weight_bps BETWEEN 0 AND 10000");
                    table.CheckConstraint("CK_subject_weight_rules_source", "source IN ('official','custom')");
                    table.CheckConstraint("CK_subject_weight_rules_sum", "exam_weight_bps + activity_weight_bps = 10000");
                    table.ForeignKey(
                        name: "FK_subject_weight_rules_cycles_cycle_code",
                        column: x => x.cycle_code,
                        principalTable: "cycles",
                        principalColumn: "code",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_subject_weight_rules_education_subjects_subject_code",
                        column: x => x.subject_code,
                        principalTable: "education_subjects",
                        principalColumn: "subject_code",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_subject_weight_rules_stage_rule_sets_rule_set_id",
                        column: x => x.rule_set_id,
                        principalTable: "stage_rule_sets",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "sections",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    section_code = table.Column<string>(type: "TEXT", nullable: false),
                    raw_name = table.Column<string>(type: "TEXT", nullable: false),
                    normalized_name = table.Column<string>(type: "TEXT", nullable: false),
                    cycle_code = table.Column<string>(type: "TEXT", nullable: false),
                    level_code = table.Column<string>(type: "TEXT", nullable: false),
                    stream_code = table.Column<string>(type: "TEXT", nullable: true),
                    school_year = table.Column<string>(type: "TEXT", nullable: false),
                    is_active = table.Column<bool>(type: "INTEGER", nullable: false),
                    normalizer_version = table.Column<int>(type: "INTEGER", nullable: false),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    deleted_at = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_sections", x => x.id);
                    table.UniqueConstraint("AK_sections_section_code_cycle_code_school_year", x => new { x.section_code, x.cycle_code, x.school_year });
                    table.CheckConstraint("CK_sections_is_active", "is_active IN (0, 1)");
                    table.CheckConstraint("CK_sections_level_no_wildcard", "level_code IS NULL OR level_code <> '*'");
                    table.CheckConstraint("CK_sections_stream_no_wildcard", "stream_code IS NULL OR stream_code <> '*'");
                    table.ForeignKey(
                        name: "FK_sections_cycles_cycle_code",
                        column: x => x.cycle_code,
                        principalTable: "cycles",
                        principalColumn: "code",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_sections_education_levels_level_code_cycle_code",
                        columns: x => new { x.level_code, x.cycle_code },
                        principalTable: "education_levels",
                        principalColumns: new[] { "level_code", "cycle_code" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_sections_stream_master_stream_code_cycle_code",
                        columns: x => new { x.stream_code, x.cycle_code },
                        principalTable: "stream_master",
                        principalColumns: new[] { "stream_code", "cycle_code" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "subject_coefficients",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    rule_set_id = table.Column<int>(type: "INTEGER", nullable: false),
                    cycle_code = table.Column<string>(type: "TEXT", nullable: false),
                    level_code = table.Column<string>(type: "TEXT", nullable: false),
                    stream_code = table.Column<string>(type: "TEXT", nullable: false),
                    subject_code = table.Column<string>(type: "TEXT", nullable: false),
                    coefficient = table.Column<int>(type: "INTEGER", nullable: false),
                    source = table.Column<string>(type: "TEXT", nullable: false),
                    updated_by = table.Column<string>(type: "TEXT", nullable: true),
                    reason = table.Column<string>(type: "TEXT", nullable: true),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    deleted_at = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_subject_coefficients", x => x.id);
                    table.CheckConstraint("CK_subject_coefficients_range", "coefficient BETWEEN 1 AND 20");
                    table.CheckConstraint("CK_subject_coefficients_source", "source IN ('official','custom')");
                    table.ForeignKey(
                        name: "FK_subject_coefficients_cycles_cycle_code",
                        column: x => x.cycle_code,
                        principalTable: "cycles",
                        principalColumn: "code",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_subject_coefficients_education_levels_level_code_cycle_code",
                        columns: x => new { x.level_code, x.cycle_code },
                        principalTable: "education_levels",
                        principalColumns: new[] { "level_code", "cycle_code" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_subject_coefficients_education_subjects_subject_code",
                        column: x => x.subject_code,
                        principalTable: "education_subjects",
                        principalColumn: "subject_code",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_subject_coefficients_stage_rule_sets_rule_set_id",
                        column: x => x.rule_set_id,
                        principalTable: "stage_rule_sets",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_subject_coefficients_stream_master_stream_code_cycle_code",
                        columns: x => new { x.stream_code, x.cycle_code },
                        principalTable: "stream_master",
                        principalColumns: new[] { "stream_code", "cycle_code" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "user_cycle_access",
                columns: table => new
                {
                    user_id = table.Column<long>(type: "INTEGER", nullable: false),
                    cycle_code = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_user_cycle_access", x => new { x.user_id, x.cycle_code });
                    table.ForeignKey(
                        name: "FK_user_cycle_access_cycles_cycle_code",
                        column: x => x.cycle_code,
                        principalTable: "cycles",
                        principalColumn: "code",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_user_cycle_access_users_user_id",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "students",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    code = table.Column<string>(type: "TEXT", nullable: false),
                    full_name = table.Column<string>(type: "TEXT", nullable: false),
                    family_name = table.Column<string>(type: "TEXT", nullable: true),
                    normalized_full_name = table.Column<string>(type: "TEXT", nullable: true),
                    normalizer_version = table.Column<int>(type: "INTEGER", nullable: true),
                    birth_date = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    birth_place = table.Column<string>(type: "TEXT", nullable: false),
                    gender = table.Column<string>(type: "TEXT", nullable: true),
                    section = table.Column<string>(type: "TEXT", nullable: true),
                    level = table.Column<string>(type: "TEXT", nullable: false),
                    school_name = table.Column<string>(type: "TEXT", nullable: false),
                    school_year = table.Column<string>(type: "TEXT", nullable: false),
                    status = table.Column<string>(type: "TEXT", nullable: false),
                    registration_type = table.Column<string>(type: "TEXT", nullable: false),
                    cycle_code = table.Column<string>(type: "TEXT", nullable: false),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    deleted_at = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_students", x => x.id);
                    table.ForeignKey(
                        name: "FK_students_cycles_cycle_code",
                        column: x => x.cycle_code,
                        principalTable: "cycles",
                        principalColumn: "code",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_students_sections_section_cycle_code_school_year",
                        columns: x => new { x.section, x.cycle_code, x.school_year },
                        principalTable: "sections",
                        principalColumns: new[] { "section_code", "cycle_code", "school_year" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "teacher_teaching_assignments",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    teacher_id = table.Column<int>(type: "INTEGER", nullable: false),
                    school_year = table.Column<string>(type: "TEXT", nullable: false),
                    cycle_code = table.Column<string>(type: "TEXT", nullable: false),
                    level_code = table.Column<string>(type: "TEXT", nullable: true),
                    section = table.Column<string>(type: "TEXT", nullable: true),
                    subject_code = table.Column<string>(type: "TEXT", nullable: true),
                    subject_label = table.Column<string>(type: "TEXT", nullable: true),
                    source = table.Column<string>(type: "TEXT", nullable: false),
                    is_active = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_teacher_teaching_assignments", x => x.id);
                    table.CheckConstraint("CK_teacher_teaching_assignments_level_no_wildcard", "level_code <> '*'");
                    table.ForeignKey(
                        name: "FK_teacher_teaching_assignments_cycles_cycle_code",
                        column: x => x.cycle_code,
                        principalTable: "cycles",
                        principalColumn: "code",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_teacher_teaching_assignments_education_levels_level_code_cycle_code",
                        columns: x => new { x.level_code, x.cycle_code },
                        principalTable: "education_levels",
                        principalColumns: new[] { "level_code", "cycle_code" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_teacher_teaching_assignments_education_subjects_subject_code",
                        column: x => x.subject_code,
                        principalTable: "education_subjects",
                        principalColumn: "subject_code",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_teacher_teaching_assignments_sections_section_cycle_code_school_year",
                        columns: x => new { x.section, x.cycle_code, x.school_year },
                        principalTable: "sections",
                        principalColumns: new[] { "section_code", "cycle_code", "school_year" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "student_files",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    student_id = table.Column<int>(type: "INTEGER", nullable: false),
                    doc_key = table.Column<string>(type: "TEXT", nullable: false),
                    is_present = table.Column<bool>(type: "INTEGER", nullable: false),
                    school_year = table.Column<string>(type: "TEXT", nullable: false),
                    cycle_code = table.Column<string>(type: "TEXT", nullable: false),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    deleted_at = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_student_files", x => x.id);
                    table.ForeignKey(
                        name: "FK_student_files_students_student_id",
                        column: x => x.student_id,
                        principalTable: "students",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "student_movements",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    student_id = table.Column<int>(type: "INTEGER", nullable: false),
                    movement_type = table.Column<string>(type: "TEXT", nullable: false),
                    from_section = table.Column<string>(type: "TEXT", nullable: true),
                    to_section = table.Column<string>(type: "TEXT", nullable: true),
                    movement_date = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    notes = table.Column<string>(type: "TEXT", nullable: true),
                    school_year = table.Column<string>(type: "TEXT", nullable: false),
                    cycle_code = table.Column<string>(type: "TEXT", nullable: false),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    deleted_at = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_student_movements", x => x.id);
                    table.ForeignKey(
                        name: "FK_student_movements_students_student_id",
                        column: x => x.student_id,
                        principalTable: "students",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_absences_school_year_cycle_code",
                table: "absences",
                columns: new[] { "school_year", "cycle_code" });

            migrationBuilder.CreateIndex(
                name: "IX_absences_school_year_student_code",
                table: "absences",
                columns: new[] { "school_year", "student_code" });

            migrationBuilder.CreateIndex(
                name: "IX_absences_student_code_month_school_year_absence_type",
                table: "absences",
                columns: new[] { "student_code", "month", "school_year", "absence_type" },
                unique: true,
                filter: "deleted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_audit_log_entity_type_entity_id",
                table: "audit_log",
                columns: new[] { "entity_type", "entity_id" });

            migrationBuilder.CreateIndex(
                name: "IX_audit_log_utc_at",
                table: "audit_log",
                column: "utc_at");

            migrationBuilder.CreateIndex(
                name: "IX_correspondence_school_year_cycle_code",
                table: "correspondence",
                columns: new[] { "school_year", "cycle_code" });

            migrationBuilder.CreateIndex(
                name: "IX_correspondence_school_year_student_code",
                table: "correspondence",
                columns: new[] { "school_year", "student_code" });

            migrationBuilder.CreateIndex(
                name: "IX_cycle_profile_assignments_cycle_code_profile_version",
                table: "cycle_profile_assignments",
                columns: new[] { "cycle_code", "profile_version" });

            migrationBuilder.CreateIndex(
                name: "IX_cycle_profile_assignments_rule_set_id",
                table: "cycle_profile_assignments",
                column: "rule_set_id");

            migrationBuilder.CreateIndex(
                name: "IX_cycle_profile_assignments_school_year_cycle_code",
                table: "cycle_profile_assignments",
                columns: new[] { "school_year", "cycle_code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_cycles_is_active_sort_order",
                table: "cycles",
                columns: new[] { "is_active", "sort_order" });

            migrationBuilder.CreateIndex(
                name: "IX_education_levels_cycle_code_is_active_sort_order",
                table: "education_levels",
                columns: new[] { "cycle_code", "is_active", "sort_order" });

            migrationBuilder.CreateIndex(
                name: "IX_exam_count_rules_cycle_code",
                table: "exam_count_rules",
                column: "cycle_code");

            migrationBuilder.CreateIndex(
                name: "IX_exam_count_rules_level_code_cycle_code",
                table: "exam_count_rules",
                columns: new[] { "level_code", "cycle_code" });

            migrationBuilder.CreateIndex(
                name: "IX_exam_count_rules_rule_set_id_cycle_code_level_code_subject_code_source",
                table: "exam_count_rules",
                columns: new[] { "rule_set_id", "cycle_code", "level_code", "subject_code", "source" },
                unique: true,
                filter: "deleted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_exam_count_rules_subject_code",
                table: "exam_count_rules",
                column: "subject_code");

            migrationBuilder.CreateIndex(
                name: "IX_grades_cycle_code",
                table: "grades",
                column: "cycle_code");

            migrationBuilder.CreateIndex(
                name: "IX_grades_school_year_cycle_code",
                table: "grades",
                columns: new[] { "school_year", "cycle_code" });

            migrationBuilder.CreateIndex(
                name: "IX_grades_subject",
                table: "grades",
                column: "subject");

            migrationBuilder.CreateIndex(
                name: "IX_level_aliases_cycle_code_normalized_alias",
                table: "level_aliases",
                columns: new[] { "cycle_code", "normalized_alias" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_level_aliases_level_code_cycle_code",
                table: "level_aliases",
                columns: new[] { "level_code", "cycle_code" });

            migrationBuilder.CreateIndex(
                name: "IX_rule_change_log_changed_at",
                table: "rule_change_log",
                column: "changed_at");

            migrationBuilder.CreateIndex(
                name: "IX_rule_change_log_rule_set_id",
                table: "rule_change_log",
                column: "rule_set_id");

            migrationBuilder.CreateIndex(
                name: "IX_rule_change_log_table_name",
                table: "rule_change_log",
                column: "table_name");

            migrationBuilder.CreateIndex(
                name: "IX_section_aliases_cycle_code_normalized_alias",
                table: "section_aliases",
                columns: new[] { "cycle_code", "normalized_alias" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_sections_cycle_code_level_code_school_year",
                table: "sections",
                columns: new[] { "cycle_code", "level_code", "school_year" });

            migrationBuilder.CreateIndex(
                name: "IX_sections_level_code_cycle_code",
                table: "sections",
                columns: new[] { "level_code", "cycle_code" });

            migrationBuilder.CreateIndex(
                name: "IX_sections_school_year_cycle_code",
                table: "sections",
                columns: new[] { "school_year", "cycle_code" });

            migrationBuilder.CreateIndex(
                name: "IX_sections_stream_code_cycle_code",
                table: "sections",
                columns: new[] { "stream_code", "cycle_code" });

            migrationBuilder.CreateIndex(
                name: "IX_stage_rule_sets_school_year",
                table: "stage_rule_sets",
                column: "school_year");

            migrationBuilder.CreateIndex(
                name: "IX_stage_rule_sets_school_year_revision",
                table: "stage_rule_sets",
                columns: new[] { "school_year", "revision" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_student_files_student_id_doc_key_school_year",
                table: "student_files",
                columns: new[] { "student_id", "doc_key", "school_year" },
                unique: true,
                filter: "deleted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_student_movements_school_year_cycle_code",
                table: "student_movements",
                columns: new[] { "school_year", "cycle_code" });

            migrationBuilder.CreateIndex(
                name: "IX_student_movements_student_id",
                table: "student_movements",
                column: "student_id");

            migrationBuilder.CreateIndex(
                name: "IX_students_code_school_year",
                table: "students",
                columns: new[] { "code", "school_year" },
                unique: true,
                filter: "deleted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_students_cycle_code",
                table: "students",
                column: "cycle_code");

            migrationBuilder.CreateIndex(
                name: "IX_students_school_year_cycle_code_normalized_full_name",
                table: "students",
                columns: new[] { "school_year", "cycle_code", "normalized_full_name" });

            migrationBuilder.CreateIndex(
                name: "IX_students_school_year_cycle_code_section",
                table: "students",
                columns: new[] { "school_year", "cycle_code", "section" });

            migrationBuilder.CreateIndex(
                name: "IX_students_school_year_cycle_code_status",
                table: "students",
                columns: new[] { "school_year", "cycle_code", "status" });

            migrationBuilder.CreateIndex(
                name: "IX_students_section_cycle_code_school_year",
                table: "students",
                columns: new[] { "section", "cycle_code", "school_year" });

            migrationBuilder.CreateIndex(
                name: "IX_subject_aliases_cycle_code_normalized_alias",
                table: "subject_aliases",
                columns: new[] { "cycle_code", "normalized_alias" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_subject_aliases_normalized_alias",
                table: "subject_aliases",
                column: "normalized_alias");

            migrationBuilder.CreateIndex(
                name: "IX_subject_aliases_subject_code",
                table: "subject_aliases",
                column: "subject_code");

            migrationBuilder.CreateIndex(
                name: "IX_subject_coefficients_cycle_code",
                table: "subject_coefficients",
                column: "cycle_code");

            migrationBuilder.CreateIndex(
                name: "IX_subject_coefficients_level_code_cycle_code",
                table: "subject_coefficients",
                columns: new[] { "level_code", "cycle_code" });

            migrationBuilder.CreateIndex(
                name: "IX_subject_coefficients_rule_set_id_cycle_code_level_code_stream_code_subject_code_source",
                table: "subject_coefficients",
                columns: new[] { "rule_set_id", "cycle_code", "level_code", "stream_code", "subject_code", "source" },
                unique: true,
                filter: "deleted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_subject_coefficients_stream_code_cycle_code",
                table: "subject_coefficients",
                columns: new[] { "stream_code", "cycle_code" });

            migrationBuilder.CreateIndex(
                name: "IX_subject_coefficients_subject_code",
                table: "subject_coefficients",
                column: "subject_code");

            migrationBuilder.CreateIndex(
                name: "IX_subject_weight_rules_cycle_code",
                table: "subject_weight_rules",
                column: "cycle_code");

            migrationBuilder.CreateIndex(
                name: "IX_subject_weight_rules_rule_set_id_cycle_code_subject_code_source",
                table: "subject_weight_rules",
                columns: new[] { "rule_set_id", "cycle_code", "subject_code", "source" },
                unique: true,
                filter: "deleted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_subject_weight_rules_subject_code",
                table: "subject_weight_rules",
                column: "subject_code");

            migrationBuilder.CreateIndex(
                name: "IX_teacher_aliases_school_year_alias_normalized",
                table: "teacher_aliases",
                columns: new[] { "school_year", "alias_normalized" });

            migrationBuilder.CreateIndex(
                name: "IX_teacher_aliases_teacher_id_school_year",
                table: "teacher_aliases",
                columns: new[] { "teacher_id", "school_year" });

            migrationBuilder.CreateIndex(
                name: "IX_teacher_aliases_teacher_id_school_year_alias_normalized",
                table: "teacher_aliases",
                columns: new[] { "teacher_id", "school_year", "alias_normalized" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_teacher_cycle_affiliations_cycle_code",
                table: "teacher_cycle_affiliations",
                column: "cycle_code");

            migrationBuilder.CreateIndex(
                name: "IX_teacher_cycle_affiliations_teacher_id_school_year_cycle_code",
                table: "teacher_cycle_affiliations",
                columns: new[] { "teacher_id", "school_year", "cycle_code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_teacher_teaching_assignments_cycle_code",
                table: "teacher_teaching_assignments",
                column: "cycle_code");

            migrationBuilder.CreateIndex(
                name: "IX_teacher_teaching_assignments_cycle_code_school_year",
                table: "teacher_teaching_assignments",
                columns: new[] { "cycle_code", "school_year" });

            migrationBuilder.CreateIndex(
                name: "IX_teacher_teaching_assignments_level_code_cycle_code",
                table: "teacher_teaching_assignments",
                columns: new[] { "level_code", "cycle_code" });

            migrationBuilder.CreateIndex(
                name: "IX_teacher_teaching_assignments_section_cycle_code_school_year",
                table: "teacher_teaching_assignments",
                columns: new[] { "section", "cycle_code", "school_year" });

            migrationBuilder.CreateIndex(
                name: "IX_teacher_teaching_assignments_subject_code",
                table: "teacher_teaching_assignments",
                column: "subject_code");

            migrationBuilder.CreateIndex(
                name: "IX_teacher_teaching_assignments_teacher_id_school_year",
                table: "teacher_teaching_assignments",
                columns: new[] { "teacher_id", "school_year" });

            migrationBuilder.CreateIndex(
                name: "IX_teacher_teaching_assignments_teacher_id_school_year_cycle_code_level_code_section_subject_code",
                table: "teacher_teaching_assignments",
                columns: new[] { "teacher_id", "school_year", "cycle_code", "level_code", "section", "subject_code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_unresolved_reference_entity_type_entity_row_id_column_name",
                table: "unresolved_reference",
                columns: new[] { "entity_type", "entity_row_id", "column_name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_unresolved_reference_status",
                table: "unresolved_reference",
                column: "status");

            migrationBuilder.CreateIndex(
                name: "IX_user_cycle_access_cycle_code_user_id",
                table: "user_cycle_access",
                columns: new[] { "cycle_code", "user_id" });

            migrationBuilder.CreateIndex(
                name: "IX_users_email",
                table: "users",
                column: "email",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_users_name",
                table: "users",
                column: "name");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "absences");

            migrationBuilder.DropTable(
                name: "audit_log");

            migrationBuilder.DropTable(
                name: "correspondence");

            migrationBuilder.DropTable(
                name: "cycle_profile_assignments");

            migrationBuilder.DropTable(
                name: "exam_count_rules");

            migrationBuilder.DropTable(
                name: "grades");

            migrationBuilder.DropTable(
                name: "level_aliases");

            migrationBuilder.DropTable(
                name: "login_attempts");

            migrationBuilder.DropTable(
                name: "page_role_access");

            migrationBuilder.DropTable(
                name: "rule_change_log");

            migrationBuilder.DropTable(
                name: "school_identity");

            migrationBuilder.DropTable(
                name: "section_aliases");

            migrationBuilder.DropTable(
                name: "settings");

            migrationBuilder.DropTable(
                name: "student_files");

            migrationBuilder.DropTable(
                name: "student_movements");

            migrationBuilder.DropTable(
                name: "subject_aliases");

            migrationBuilder.DropTable(
                name: "subject_coefficients");

            migrationBuilder.DropTable(
                name: "subject_weight_rules");

            migrationBuilder.DropTable(
                name: "teacher_aliases");

            migrationBuilder.DropTable(
                name: "teacher_cycle_affiliations");

            migrationBuilder.DropTable(
                name: "teacher_teaching_assignments");

            migrationBuilder.DropTable(
                name: "unresolved_reference");

            migrationBuilder.DropTable(
                name: "user_cycle_access");

            migrationBuilder.DropTable(
                name: "cycle_profiles");

            migrationBuilder.DropTable(
                name: "students");

            migrationBuilder.DropTable(
                name: "stage_rule_sets");

            migrationBuilder.DropTable(
                name: "education_subjects");

            migrationBuilder.DropTable(
                name: "users");

            migrationBuilder.DropTable(
                name: "sections");

            migrationBuilder.DropTable(
                name: "cycles");

            migrationBuilder.DropTable(
                name: "education_levels");

            migrationBuilder.DropTable(
                name: "stream_master");
        }
    }
}
