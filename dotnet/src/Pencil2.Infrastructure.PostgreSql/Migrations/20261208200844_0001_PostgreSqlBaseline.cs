using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Pencil2.Infrastructure.PostgreSql.Migrations
{
    /// <inheritdoc />
    public partial class _0001_PostgreSqlBaseline : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterDatabase()
                .Annotation("Npgsql:CollationDefinition:pencil2_nocase", "und-u-ks-level2,und-u-ks-level2,icu,False");

            migrationBuilder.CreateTable(
                name: "audit_log",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    utc_at = table.Column<string>(type: "TEXT", nullable: false),
                    actor_user_id = table.Column<long>(type: "bigint", nullable: true),
                    action = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    entity_type = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    entity_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    cycle_code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    before_json = table.Column<string>(type: "text", nullable: true),
                    after_json = table.Column<string>(type: "text", nullable: true),
                    reason = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_audit_log", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "calculation_issuances",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    issuance_key = table.Column<string>(type: "text", nullable: false),
                    document_school_year = table.Column<string>(type: "text", nullable: false),
                    data_school_year = table.Column<string>(type: "text", nullable: false),
                    cycle_code = table.Column<string>(type: "text", nullable: false),
                    student_code = table.Column<string>(type: "text", nullable: false),
                    student_id = table.Column<int>(type: "integer", nullable: true),
                    student_name = table.Column<string>(type: "text", nullable: true),
                    rule_set_id = table.Column<int>(type: "integer", nullable: true),
                    rule_revision = table.Column<int>(type: "integer", nullable: true),
                    algorithm = table.Column<string>(type: "text", nullable: true),
                    reference_date = table.Column<DateOnly>(type: "date", nullable: true),
                    reference_date_source = table.Column<string>(type: "text", nullable: true),
                    reference_date_label = table.Column<string>(type: "text", nullable: true),
                    status = table.Column<string>(type: "text", nullable: false),
                    is_blank = table.Column<bool>(type: "boolean", nullable: false),
                    is_legacy = table.Column<bool>(type: "boolean", nullable: false),
                    is_provisional = table.Column<bool>(type: "boolean", nullable: false),
                    general_average = table.Column<double>(type: "double precision", nullable: true),
                    term1_average = table.Column<double>(type: "double precision", nullable: true),
                    term2_average = table.Column<double>(type: "double precision", nullable: true),
                    passing_text = table.Column<string>(type: "text", nullable: true),
                    mention = table.Column<string>(type: "text", nullable: true),
                    grading_snapshot_json = table.Column<string>(type: "text", nullable: false),
                    grading_snapshot_hash = table.Column<string>(type: "text", nullable: false),
                    destination = table.Column<string>(type: "text", nullable: true),
                    actor_user_id = table.Column<string>(type: "text", nullable: false),
                    actor_name = table.Column<string>(type: "text", nullable: true),
                    prepared_at = table.Column<string>(type: "TEXT", nullable: false),
                    submitted_at = table.Column<string>(type: "TEXT", nullable: true),
                    failure_reason = table.Column<string>(type: "text", nullable: true),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    deleted_at = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_calculation_issuances", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "cycle_profiles",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    cycle_code = table.Column<string>(type: "text", nullable: false),
                    profile_version = table.Column<string>(type: "text", nullable: false),
                    uses_coefficients = table.Column<bool>(type: "boolean", nullable: false),
                    assessment_model = table.Column<string>(type: "text", nullable: false),
                    is_official = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    deleted_at = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_cycle_profiles", x => x.id);
                    table.UniqueConstraint("AK_cycle_profiles_cycle_code_profile_version", x => new { x.cycle_code, x.profile_version });
                    table.CheckConstraint("CK_cycle_profiles_assessment_model", "assessment_model IN ('exams','continuous','exams_activities')");
                });

            migrationBuilder.CreateTable(
                name: "cycles",
                columns: table => new
                {
                    code = table.Column<string>(type: "text", nullable: false),
                    label_ar = table.Column<string>(type: "text", nullable: false),
                    label_fr = table.Column<string>(type: "text", nullable: true),
                    sort_order = table.Column<int>(type: "integer", nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    source = table.Column<string>(type: "text", nullable: true),
                    seed_version = table.Column<int>(type: "integer", nullable: true),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    deleted_at = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_cycles", x => x.code);
                    table.CheckConstraint("CK_cycles_source", "source IS NULL OR source IN ('official','custom')");
                });

            migrationBuilder.CreateTable(
                name: "education_levels",
                columns: table => new
                {
                    level_code = table.Column<string>(type: "text", nullable: false),
                    cycle_code = table.Column<string>(type: "text", nullable: false),
                    label_ar = table.Column<string>(type: "text", nullable: false),
                    label_fr = table.Column<string>(type: "text", nullable: true),
                    sort_order = table.Column<int>(type: "integer", nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    is_wildcard = table.Column<bool>(type: "boolean", nullable: false),
                    source = table.Column<string>(type: "text", nullable: true),
                    seed_version = table.Column<int>(type: "integer", nullable: true),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    deleted_at = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_education_levels", x => new { x.level_code, x.cycle_code });
                    table.CheckConstraint("CK_education_levels_source", "source IS NULL OR source IN ('official','custom')");
                });

            migrationBuilder.CreateTable(
                name: "education_subjects",
                columns: table => new
                {
                    subject_code = table.Column<string>(type: "text", nullable: false),
                    label_ar = table.Column<string>(type: "text", nullable: false),
                    label_fr = table.Column<string>(type: "text", nullable: true),
                    sort_order = table.Column<int>(type: "integer", nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    source = table.Column<string>(type: "text", nullable: true),
                    seed_version = table.Column<int>(type: "integer", nullable: true),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    deleted_at = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_education_subjects", x => x.subject_code);
                    table.CheckConstraint("CK_education_subjects_source", "source IS NULL OR source IN ('official','custom')");
                });

            migrationBuilder.CreateTable(
                name: "inspectors",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    school_year = table.Column<string>(type: "text", nullable: false),
                    last_name = table.Column<string>(type: "text", nullable: false),
                    first_name = table.Column<string>(type: "text", nullable: false),
                    specialty = table.Column<string>(type: "text", nullable: false),
                    phone = table.Column<string>(type: "text", nullable: true),
                    email = table.Column<string>(type: "text", nullable: true),
                    status = table.Column<string>(type: "text", nullable: false),
                    last_visit_date = table.Column<string>(type: "text", nullable: true),
                    notes = table.Column<string>(type: "text", nullable: true),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    deleted_at = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_inspectors", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "page_role_access",
                columns: table => new
                {
                    page_key = table.Column<string>(type: "text", nullable: false),
                    role = table.Column<string>(type: "text", nullable: false),
                    allowed = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_page_role_access", x => new { x.page_key, x.role });
                });

            migrationBuilder.CreateTable(
                name: "rule_change_log",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    changed_at = table.Column<string>(type: "TEXT", nullable: false),
                    changed_by = table.Column<string>(type: "text", nullable: false),
                    table_name = table.Column<string>(type: "text", nullable: false),
                    rule_set_id = table.Column<int>(type: "integer", nullable: true),
                    entity_key = table.Column<string>(type: "text", nullable: false),
                    action = table.Column<string>(type: "text", nullable: false),
                    old_value = table.Column<string>(type: "text", nullable: true),
                    new_value = table.Column<string>(type: "text", nullable: true),
                    reason = table.Column<string>(type: "text", nullable: true),
                    memo_ref = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_rule_change_log", x => x.id);
                    table.CheckConstraint("CK_rule_change_log_action", "action IN ('upsert_custom','reset_official','seed_update','label_update','label_reset')");
                });

            migrationBuilder.CreateTable(
                name: "school_holidays",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    school_year = table.Column<string>(type: "text", nullable: false),
                    holiday_date = table.Column<DateOnly>(type: "date", nullable: false),
                    label = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    deleted_at = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_school_holidays", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "school_identity",
                columns: table => new
                {
                    key = table.Column<string>(type: "text", nullable: false),
                    value = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_school_identity", x => x.key);
                });

            migrationBuilder.CreateTable(
                name: "school_years",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    school_year = table.Column<string>(type: "text", nullable: false),
                    state = table.Column<string>(type: "text", nullable: false, defaultValue: "preparing"),
                    start_date = table.Column<DateOnly>(type: "date", nullable: false),
                    end_date = table.Column<DateOnly>(type: "date", nullable: false),
                    closed_at = table.Column<string>(type: "TEXT", nullable: true),
                    reopened_by_user_id = table.Column<long>(type: "bigint", nullable: true),
                    reopened_at = table.Column<string>(type: "TEXT", nullable: true),
                    reopen_until = table.Column<string>(type: "TEXT", nullable: true),
                    reopen_reason = table.Column<string>(type: "text", nullable: true),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    deleted_at = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_school_years", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "section_aliases",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    cycle_code = table.Column<string>(type: "text", nullable: false),
                    raw_alias = table.Column<string>(type: "text", nullable: true),
                    normalized_alias = table.Column<string>(type: "text", nullable: false),
                    section_code = table.Column<string>(type: "text", nullable: false),
                    source = table.Column<string>(type: "text", nullable: true),
                    normalizer_version = table.Column<int>(type: "integer", nullable: false),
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
                    key = table.Column<string>(type: "text", nullable: false),
                    value = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_settings", x => x.key);
                });

            migrationBuilder.CreateTable(
                name: "stage_rule_sets",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    school_year = table.Column<string>(type: "text", nullable: false),
                    revision = table.Column<int>(type: "integer", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    created_by = table.Column<string>(type: "text", nullable: true),
                    reason = table.Column<string>(type: "text", nullable: false),
                    seed_version = table.Column<int>(type: "integer", nullable: true),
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
                    cycle_code = table.Column<string>(type: "text", nullable: false),
                    stream_code = table.Column<string>(type: "text", nullable: false),
                    label_ar = table.Column<string>(type: "text", nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    is_wildcard = table.Column<bool>(type: "boolean", nullable: false),
                    source = table.Column<string>(type: "text", nullable: true),
                    seed_version = table.Column<int>(type: "integer", nullable: true),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    deleted_at = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_stream_master", x => new { x.cycle_code, x.stream_code });
                    table.UniqueConstraint("AK_stream_master_stream_code_cycle_code", x => new { x.stream_code, x.cycle_code });
                    table.CheckConstraint("CK_stream_master_source", "source IS NULL OR source IN ('official','custom')");
                });

            migrationBuilder.CreateTable(
                name: "support_sessions",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    teacher_id = table.Column<int>(type: "integer", nullable: true),
                    teacher_name = table.Column<string>(type: "text", nullable: true),
                    subject = table.Column<string>(type: "text", nullable: false),
                    section = table.Column<string>(type: "text", nullable: false),
                    room = table.Column<string>(type: "text", nullable: true),
                    session_date = table.Column<DateOnly>(type: "date", nullable: false),
                    time_from = table.Column<string>(type: "text", nullable: false),
                    time_to = table.Column<string>(type: "text", nullable: false),
                    duration_hours = table.Column<double>(type: "double precision", nullable: true),
                    attendance_status = table.Column<string>(type: "text", nullable: false),
                    school_year = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_support_sessions", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "system_tags",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    tag_date = table.Column<DateOnly>(type: "date", nullable: false),
                    entity_type = table.Column<string>(type: "text", nullable: false),
                    entity_id = table.Column<int>(type: "integer", nullable: true),
                    entity_name = table.Column<string>(type: "text", nullable: false),
                    tag_key = table.Column<string>(type: "text", nullable: false),
                    tag_label = table.Column<string>(type: "text", nullable: false),
                    details = table.Column<string>(type: "text", nullable: true),
                    school_year = table.Column<string>(type: "text", nullable: false),
                    note_group = table.Column<string>(type: "text", nullable: true),
                    note_text = table.Column<string>(type: "text", nullable: true),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    deleted_at = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_system_tags", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "teachers",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    school_year = table.Column<string>(type: "text", nullable: false),
                    full_name = table.Column<string>(type: "text", nullable: false),
                    ppr = table.Column<string>(type: "text", nullable: true),
                    subject = table.Column<string>(type: "text", nullable: true),
                    source_function_code = table.Column<string>(type: "text", nullable: true),
                    phone = table.Column<string>(type: "text", nullable: true),
                    email = table.Column<string>(type: "text", nullable: true),
                    full_name_fr = table.Column<string>(type: "text", nullable: true),
                    cin = table.Column<string>(type: "text", nullable: true),
                    gender = table.Column<string>(type: "text", nullable: true),
                    cadre = table.Column<string>(type: "text", nullable: true),
                    grade = table.Column<string>(type: "text", nullable: true),
                    echelon = table.Column<int>(type: "integer", nullable: true),
                    function_title = table.Column<string>(type: "text", nullable: true),
                    specialty_subject = table.Column<string>(type: "text", nullable: true),
                    birth_date = table.Column<string>(type: "text", nullable: true),
                    birth_place = table.Column<string>(type: "text", nullable: true),
                    hire_date = table.Column<string>(type: "text", nullable: true),
                    marital_status = table.Column<string>(type: "text", nullable: true),
                    address = table.Column<string>(type: "text", nullable: true),
                    source = table.Column<string>(type: "text", nullable: true),
                    is_surplus = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    position = table.Column<string>(type: "text", nullable: true),
                    statut = table.Column<string>(type: "text", nullable: true),
                    scope_type = table.Column<string>(type: "text", nullable: true),
                    is_assigned = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    active = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                    archived_at = table.Column<string>(type: "TEXT", nullable: true),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    deleted_at = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_teachers", x => x.id);
                    table.UniqueConstraint("AK_teachers_id_school_year", x => new { x.id, x.school_year });
                });

            migrationBuilder.CreateTable(
                name: "timetable_data",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    school_year = table.Column<string>(type: "text", nullable: false),
                    cycle_code = table.Column<string>(type: "text", nullable: false),
                    data_json = table.Column<string>(type: "text", nullable: false),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    revision = table.Column<int>(type: "integer", nullable: false, defaultValue: 1),
                    generation_id = table.Column<string>(type: "text", nullable: false, defaultValue: ""),
                    policy_json = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_timetable_data", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "unresolved_reference",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    entity_type = table.Column<string>(type: "text", nullable: false),
                    entity_row_id = table.Column<long>(type: "bigint", nullable: false),
                    column_name = table.Column<string>(type: "text", nullable: false),
                    raw_text = table.Column<string>(type: "text", nullable: false),
                    suggested_canonical = table.Column<string>(type: "text", nullable: true),
                    score = table.Column<double>(type: "double precision", nullable: true),
                    status = table.Column<string>(type: "text", nullable: false),
                    reviewed_by = table.Column<string>(type: "text", nullable: true),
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
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    name = table.Column<string>(type: "text", nullable: false, collation: "pencil2_nocase"),
                    email = table.Column<string>(type: "text", nullable: true),
                    role = table.Column<string>(type: "text", nullable: false),
                    password_hash = table.Column<string>(type: "text", nullable: true),
                    disabled = table.Column<bool>(type: "boolean", nullable: false),
                    must_change_password = table.Column<bool>(type: "boolean", nullable: false),
                    last_login_at = table.Column<string>(type: "TEXT", nullable: true),
                    created_at = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_users", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "absence_days",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    student_id = table.Column<long>(type: "bigint", nullable: true),
                    student_code = table.Column<string>(type: "text", nullable: false),
                    absence_date = table.Column<DateOnly>(type: "date", nullable: false),
                    is_full_day = table.Column<bool>(type: "boolean", nullable: false),
                    slots = table.Column<string>(type: "text", nullable: false),
                    hours = table.Column<double>(type: "double precision", nullable: false),
                    absence_type = table.Column<string>(type: "text", nullable: false),
                    reason = table.Column<string>(type: "text", nullable: true),
                    source = table.Column<string>(type: "text", nullable: false),
                    school_year = table.Column<string>(type: "text", nullable: false),
                    cycle_code = table.Column<string>(type: "text", nullable: false),
                    deleted_at = table.Column<string>(type: "TEXT", nullable: true),
                    created_at = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_absence_days", x => x.id);
                    table.ForeignKey(
                        name: "FK_absence_days_cycles_cycle_code",
                        column: x => x.cycle_code,
                        principalTable: "cycles",
                        principalColumn: "code",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "absences",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    student_id = table.Column<long>(type: "bigint", nullable: true),
                    student_code = table.Column<string>(type: "text", nullable: false),
                    absence_date = table.Column<DateOnly>(type: "date", nullable: true),
                    month = table.Column<string>(type: "text", nullable: false),
                    absence_type = table.Column<string>(type: "text", nullable: false),
                    hours = table.Column<double>(type: "double precision", nullable: false),
                    days = table.Column<double>(type: "double precision", nullable: false),
                    reason = table.Column<string>(type: "text", nullable: true),
                    school_year = table.Column<string>(type: "text", nullable: false),
                    cycle_code = table.Column<string>(type: "text", nullable: false),
                    deleted_at = table.Column<string>(type: "TEXT", nullable: true),
                    created_at = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_absences", x => x.id);
                    table.ForeignKey(
                        name: "FK_absences_cycles_cycle_code",
                        column: x => x.cycle_code,
                        principalTable: "cycles",
                        principalColumn: "code",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "class_session_status",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    section = table.Column<string>(type: "text", nullable: false),
                    session_date = table.Column<DateOnly>(type: "date", nullable: false),
                    slot = table.Column<string>(type: "text", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    school_year = table.Column<string>(type: "text", nullable: false),
                    cycle_code = table.Column<string>(type: "text", nullable: false),
                    deleted_at = table.Column<string>(type: "TEXT", nullable: true),
                    created_at = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_class_session_status", x => x.id);
                    table.ForeignKey(
                        name: "FK_class_session_status_cycles_cycle_code",
                        column: x => x.cycle_code,
                        principalTable: "cycles",
                        principalColumn: "code",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "correspondence",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    student_id = table.Column<long>(type: "bigint", nullable: true),
                    student_code = table.Column<string>(type: "text", nullable: true),
                    letter_type = table.Column<string>(type: "text", nullable: false),
                    letter_date = table.Column<DateOnly>(type: "date", nullable: true),
                    total_hours = table.Column<double>(type: "double precision", nullable: false),
                    school_year = table.Column<string>(type: "text", nullable: false),
                    cycle_code = table.Column<string>(type: "text", nullable: true),
                    printed = table.Column<bool>(type: "boolean", nullable: false),
                    deleted_at = table.Column<string>(type: "TEXT", nullable: true),
                    created_at = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_correspondence", x => x.id);
                    table.ForeignKey(
                        name: "FK_correspondence_cycles_cycle_code",
                        column: x => x.cycle_code,
                        principalTable: "cycles",
                        principalColumn: "code",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "level_aliases",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    cycle_code = table.Column<string>(type: "text", nullable: false),
                    raw_alias = table.Column<string>(type: "text", nullable: false),
                    normalized_alias = table.Column<string>(type: "text", nullable: false),
                    level_code = table.Column<string>(type: "text", nullable: false),
                    source = table.Column<string>(type: "text", nullable: true),
                    normalizer_version = table.Column<int>(type: "integer", nullable: false),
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
                name: "grade_import_batches",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    school_year = table.Column<string>(type: "text", nullable: false),
                    cycle_code = table.Column<string>(type: "text", nullable: false),
                    section = table.Column<string>(type: "text", nullable: true),
                    subject_code = table.Column<string>(type: "text", nullable: false),
                    semester = table.Column<string>(type: "text", nullable: true),
                    file_name = table.Column<string>(type: "text", nullable: false),
                    source_sha256 = table.Column<string>(type: "text", nullable: true),
                    actor_user_id = table.Column<long>(type: "bigint", nullable: true),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    inserted = table.Column<int>(type: "integer", nullable: false),
                    updated = table.Column<int>(type: "integer", nullable: false),
                    undone_at = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_grade_import_batches", x => x.id);
                    table.UniqueConstraint("AK_grade_import_batches_id_school_year_cycle_code", x => new { x.id, x.school_year, x.cycle_code });
                    table.ForeignKey(
                        name: "FK_grade_import_batches_cycles_cycle_code",
                        column: x => x.cycle_code,
                        principalTable: "cycles",
                        principalColumn: "code",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_grade_import_batches_education_subjects_subject_code",
                        column: x => x.subject_code,
                        principalTable: "education_subjects",
                        principalColumn: "subject_code",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "subject_aliases",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    cycle_code = table.Column<string>(type: "text", nullable: false),
                    raw_alias = table.Column<string>(type: "text", nullable: false),
                    normalized_alias = table.Column<string>(type: "text", nullable: false),
                    subject_code = table.Column<string>(type: "text", nullable: false),
                    source = table.Column<string>(type: "text", nullable: true),
                    normalizer_version = table.Column<int>(type: "integer", nullable: false),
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
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    school_year = table.Column<string>(type: "text", nullable: false),
                    cycle_code = table.Column<string>(type: "text", nullable: false),
                    profile_version = table.Column<string>(type: "text", nullable: false),
                    rule_set_id = table.Column<int>(type: "integer", nullable: true),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    deleted_at = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_cycle_profile_assignments", x => x.id);
                    table.ForeignKey(
                        name: "FK_cycle_profile_assignments_cycle_profiles_cycle_code_profile~",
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
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    rule_set_id = table.Column<int>(type: "integer", nullable: false),
                    cycle_code = table.Column<string>(type: "text", nullable: false),
                    level_code = table.Column<string>(type: "text", nullable: false),
                    subject_code = table.Column<string>(type: "text", nullable: false),
                    exam_count = table.Column<int>(type: "integer", nullable: false),
                    source = table.Column<string>(type: "text", nullable: false),
                    updated_by = table.Column<string>(type: "text", nullable: true),
                    reason = table.Column<string>(type: "text", nullable: true),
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
                name: "rule_cycle_policies",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    rule_set_id = table.Column<int>(type: "integer", nullable: false),
                    cycle_code = table.Column<string>(type: "text", nullable: false),
                    algorithm = table.Column<string>(type: "text", nullable: false),
                    effective_from = table.Column<string>(type: "text", nullable: false),
                    effective_to = table.Column<string>(type: "text", nullable: false),
                    source_kind = table.Column<string>(type: "text", nullable: false),
                    memo_ref = table.Column<string>(type: "text", nullable: false),
                    source_note = table.Column<string>(type: "text", nullable: true),
                    grading_json = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    deleted_at = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_rule_cycle_policies", x => x.id);
                    table.ForeignKey(
                        name: "FK_rule_cycle_policies_cycles_cycle_code",
                        column: x => x.cycle_code,
                        principalTable: "cycles",
                        principalColumn: "code",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_rule_cycle_policies_stage_rule_sets_rule_set_id",
                        column: x => x.rule_set_id,
                        principalTable: "stage_rule_sets",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "subject_weight_rules",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    rule_set_id = table.Column<int>(type: "integer", nullable: false),
                    cycle_code = table.Column<string>(type: "text", nullable: false),
                    level_code = table.Column<string>(type: "text", nullable: false, defaultValue: "*"),
                    subject_code = table.Column<string>(type: "text", nullable: false),
                    exam_weight_bps = table.Column<int>(type: "integer", nullable: false),
                    activity_weight_bps = table.Column<int>(type: "integer", nullable: false),
                    source = table.Column<string>(type: "text", nullable: false),
                    updated_by = table.Column<string>(type: "text", nullable: true),
                    reason = table.Column<string>(type: "text", nullable: true),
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
                        name: "FK_subject_weight_rules_education_levels_level_code_cycle_code",
                        columns: x => new { x.level_code, x.cycle_code },
                        principalTable: "education_levels",
                        principalColumns: new[] { "level_code", "cycle_code" },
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
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    section_code = table.Column<string>(type: "text", nullable: false),
                    raw_name = table.Column<string>(type: "text", nullable: false),
                    normalized_name = table.Column<string>(type: "text", nullable: false),
                    cycle_code = table.Column<string>(type: "text", nullable: false),
                    level_code = table.Column<string>(type: "text", nullable: false),
                    stream_code = table.Column<string>(type: "text", nullable: true),
                    school_year = table.Column<string>(type: "text", nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    normalizer_version = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    deleted_at = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_sections", x => x.id);
                    table.UniqueConstraint("AK_sections_section_code_cycle_code_school_year", x => new { x.section_code, x.cycle_code, x.school_year });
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
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    rule_set_id = table.Column<int>(type: "integer", nullable: false),
                    cycle_code = table.Column<string>(type: "text", nullable: false),
                    level_code = table.Column<string>(type: "text", nullable: false),
                    stream_code = table.Column<string>(type: "text", nullable: false),
                    subject_code = table.Column<string>(type: "text", nullable: false),
                    coefficient = table.Column<int>(type: "integer", nullable: false),
                    source = table.Column<string>(type: "text", nullable: false),
                    updated_by = table.Column<string>(type: "text", nullable: true),
                    reason = table.Column<string>(type: "text", nullable: true),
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
                name: "compensation_tracking",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    absence_date = table.Column<DateOnly>(type: "date", nullable: false),
                    teacher_id = table.Column<int>(type: "integer", nullable: true),
                    teacher_name = table.Column<string>(type: "text", nullable: false),
                    section = table.Column<string>(type: "text", nullable: false),
                    period_slot = table.Column<string>(type: "text", nullable: false),
                    period_time = table.Column<string>(type: "text", nullable: true),
                    subject = table.Column<string>(type: "text", nullable: true),
                    compensated = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    compensated_date = table.Column<DateOnly>(type: "date", nullable: true),
                    reason = table.Column<string>(type: "text", nullable: true),
                    notes = table.Column<string>(type: "text", nullable: true),
                    school_year = table.Column<string>(type: "text", nullable: false),
                    cycle_code = table.Column<string>(type: "text", nullable: true),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    deleted_at = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_compensation_tracking", x => x.id);
                    table.ForeignKey(
                        name: "FK_compensation_tracking_cycles_cycle_code",
                        column: x => x.cycle_code,
                        principalTable: "cycles",
                        principalColumn: "code",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_compensation_tracking_teachers_teacher_id_school_year",
                        columns: x => new { x.teacher_id, x.school_year },
                        principalTable: "teachers",
                        principalColumns: new[] { "id", "school_year" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "staff_attendance",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    teacher_id = table.Column<int>(type: "integer", nullable: true),
                    teacher_name = table.Column<string>(type: "text", nullable: true),
                    subject = table.Column<string>(type: "text", nullable: true),
                    attendance_date = table.Column<DateOnly>(type: "date", nullable: false),
                    type = table.Column<string>(type: "text", nullable: false),
                    absence_period = table.Column<string>(type: "text", nullable: false),
                    arrival_time = table.Column<string>(type: "text", nullable: true),
                    late_duration = table.Column<int>(type: "integer", nullable: true),
                    reason = table.Column<string>(type: "text", nullable: true),
                    notes = table.Column<string>(type: "text", nullable: true),
                    school_year = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    deleted_at = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_staff_attendance", x => x.id);
                    table.ForeignKey(
                        name: "FK_staff_attendance_teachers_teacher_id_school_year",
                        columns: x => new { x.teacher_id, x.school_year },
                        principalTable: "teachers",
                        principalColumns: new[] { "id", "school_year" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "teacher_aliases",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    teacher_id = table.Column<int>(type: "integer", nullable: false),
                    alias_name = table.Column<string>(type: "text", nullable: false),
                    alias_normalized = table.Column<string>(type: "text", nullable: false),
                    source = table.Column<string>(type: "text", nullable: true),
                    school_year = table.Column<string>(type: "text", nullable: false),
                    normalizer_version = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    deleted_at = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_teacher_aliases", x => x.id);
                    table.ForeignKey(
                        name: "FK_teacher_aliases_teachers_teacher_id_school_year",
                        columns: x => new { x.teacher_id, x.school_year },
                        principalTable: "teachers",
                        principalColumns: new[] { "id", "school_year" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "teacher_cycle_affiliations",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    teacher_id = table.Column<int>(type: "integer", nullable: false),
                    school_year = table.Column<string>(type: "text", nullable: false),
                    cycle_code = table.Column<string>(type: "text", nullable: false),
                    source = table.Column<string>(type: "text", nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    reason = table.Column<string>(type: "text", nullable: true),
                    note = table.Column<string>(type: "text", nullable: true)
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
                    table.ForeignKey(
                        name: "FK_teacher_cycle_affiliations_teachers_teacher_id_school_year",
                        columns: x => new { x.teacher_id, x.school_year },
                        principalTable: "teachers",
                        principalColumns: new[] { "id", "school_year" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "teacher_profile_details",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    teacher_id = table.Column<int>(type: "integer", nullable: false),
                    school_year = table.Column<string>(type: "text", nullable: false),
                    nationality = table.Column<string>(type: "text", nullable: true),
                    salary_scale = table.Column<string>(type: "text", nullable: true),
                    institution_appointment_date = table.Column<string>(type: "text", nullable: true),
                    last_academic_qualification_type = table.Column<string>(type: "text", nullable: true),
                    last_academic_qualification_title = table.Column<string>(type: "text", nullable: true),
                    last_academic_qualification_specialty = table.Column<string>(type: "text", nullable: true),
                    last_academic_qualification_institution = table.Column<string>(type: "text", nullable: true),
                    last_academic_qualification_year = table.Column<string>(type: "text", nullable: true),
                    last_professional_qualification_title = table.Column<string>(type: "text", nullable: true),
                    last_professional_qualification_specialty = table.Column<string>(type: "text", nullable: true),
                    last_professional_qualification_institution = table.Column<string>(type: "text", nullable: true),
                    last_professional_qualification_year = table.Column<string>(type: "text", nullable: true),
                    inspection_score = table.Column<double>(type: "double precision", nullable: true),
                    inspection_year = table.Column<string>(type: "text", nullable: true),
                    administrative_score = table.Column<double>(type: "double precision", nullable: true),
                    children_count = table.Column<int>(type: "integer", nullable: true),
                    spouse_works_in_ministry = table.Column<bool>(type: "boolean", nullable: true),
                    spouse_ppr = table.Column<string>(type: "text", nullable: true),
                    weekly_support_hours = table.Column<double>(type: "double precision", nullable: true),
                    weekly_activity_hours = table.Column<double>(type: "double precision", nullable: true),
                    support_note = table.Column<string>(type: "text", nullable: true),
                    activity_note = table.Column<string>(type: "text", nullable: true),
                    reference_weekly_hours = table.Column<int>(type: "integer", nullable: true),
                    notes = table.Column<string>(type: "text", nullable: true),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    deleted_at = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_teacher_profile_details", x => x.id);
                    table.ForeignKey(
                        name: "FK_teacher_profile_details_teachers_teacher_id_school_year",
                        columns: x => new { x.teacher_id, x.school_year },
                        principalTable: "teachers",
                        principalColumns: new[] { "id", "school_year" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "work_certificates",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    school_year = table.Column<string>(type: "text", nullable: false),
                    number = table.Column<int>(type: "integer", nullable: false),
                    language = table.Column<string>(type: "text", nullable: false),
                    issue_date = table.Column<DateOnly>(type: "date", nullable: false),
                    teacher_id = table.Column<int>(type: "integer", nullable: false),
                    employee_name = table.Column<string>(type: "text", nullable: false),
                    gender = table.Column<string>(type: "text", nullable: true),
                    ppr = table.Column<string>(type: "text", nullable: true),
                    cin = table.Column<string>(type: "text", nullable: true),
                    cadre = table.Column<string>(type: "text", nullable: true),
                    function = table.Column<string>(type: "text", nullable: true),
                    hire_date = table.Column<string>(type: "text", nullable: true),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    deleted_at = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_work_certificates", x => x.id);
                    table.CheckConstraint("CK_work_certificates_language", "language IN ('Arabic','French')");
                    table.CheckConstraint("CK_work_certificates_number", "number BETWEEN 1 AND 999999999");
                    table.ForeignKey(
                        name: "FK_work_certificates_teachers_teacher_id_school_year",
                        columns: x => new { x.teacher_id, x.school_year },
                        principalTable: "teachers",
                        principalColumns: new[] { "id", "school_year" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "login_attempts",
                columns: table => new
                {
                    user_id = table.Column<long>(type: "bigint", nullable: false),
                    attempts = table.Column<long>(type: "bigint", nullable: false),
                    locked_until_ms = table.Column<long>(type: "bigint", nullable: false),
                    updated_at_ms = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_login_attempts", x => x.user_id);
                    table.ForeignKey(
                        name: "FK_login_attempts_users_user_id",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "user_cycle_access",
                columns: table => new
                {
                    user_id = table.Column<long>(type: "bigint", nullable: false),
                    cycle_code = table.Column<string>(type: "text", nullable: false)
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
                name: "import_batches",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    actor_user_id = table.Column<long>(type: "bigint", nullable: false),
                    kind = table.Column<string>(type: "text", nullable: true),
                    school_year = table.Column<string>(type: "text", nullable: true),
                    cycle_code = table.Column<string>(type: "text", nullable: true),
                    source_file_name = table.Column<string>(type: "text", nullable: true),
                    source_sha256 = table.Column<string>(type: "text", nullable: true),
                    executor_instance_id = table.Column<string>(type: "text", nullable: false),
                    started_at_utc = table.Column<string>(type: "TEXT", nullable: false),
                    finished_at_utc = table.Column<string>(type: "TEXT", nullable: true),
                    status = table.Column<string>(type: "text", nullable: false),
                    committed_count = table.Column<int>(type: "integer", nullable: false),
                    skipped_count = table.Column<int>(type: "integer", nullable: false),
                    rejected_count = table.Column<int>(type: "integer", nullable: false),
                    count_unit = table.Column<string>(type: "text", nullable: true),
                    error_code = table.Column<string>(type: "text", nullable: true),
                    grade_batch_id = table.Column<int>(type: "integer", nullable: true),
                    raw_coverage = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_import_batches", x => x.id);
                    table.CheckConstraint("CK_import_batches_grade_batch_scope", "grade_batch_id IS NULL OR (school_year IS NOT NULL AND cycle_code IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_import_batches_cycles_cycle_code",
                        column: x => x.cycle_code,
                        principalTable: "cycles",
                        principalColumn: "code",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_import_batches_grade_import_batches_grade_batch_id_school_y~",
                        columns: x => new { x.grade_batch_id, x.school_year, x.cycle_code },
                        principalTable: "grade_import_batches",
                        principalColumns: new[] { "id", "school_year", "cycle_code" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "fet_section_mappings",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    school_year = table.Column<string>(type: "text", nullable: false),
                    cycle_code = table.Column<string>(type: "text", nullable: false),
                    source_name = table.Column<string>(type: "text", nullable: false),
                    section_code = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    deleted_at = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_fet_section_mappings", x => x.id);
                    table.ForeignKey(
                        name: "FK_fet_section_mappings_sections_section_code_cycle_code_schoo~",
                        columns: x => new { x.section_code, x.cycle_code, x.school_year },
                        principalTable: "sections",
                        principalColumns: new[] { "section_code", "cycle_code", "school_year" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "students",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    code = table.Column<string>(type: "text", nullable: false),
                    full_name = table.Column<string>(type: "text", nullable: false),
                    family_name = table.Column<string>(type: "text", nullable: true),
                    normalized_full_name = table.Column<string>(type: "text", nullable: true),
                    normalizer_version = table.Column<int>(type: "integer", nullable: true),
                    birth_date = table.Column<DateOnly>(type: "date", nullable: true),
                    birth_place = table.Column<string>(type: "text", nullable: false),
                    gender = table.Column<string>(type: "text", nullable: true),
                    section = table.Column<string>(type: "text", nullable: true),
                    level = table.Column<string>(type: "text", nullable: false),
                    school_name = table.Column<string>(type: "text", nullable: false),
                    school_year = table.Column<string>(type: "text", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    registration_type = table.Column<string>(type: "text", nullable: false),
                    cycle_code = table.Column<string>(type: "text", nullable: false),
                    archived_at = table.Column<string>(type: "TEXT", nullable: true),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    deleted_at = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_students", x => x.id);
                    table.UniqueConstraint("AK_students_id_school_year", x => new { x.id, x.school_year });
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
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    teacher_id = table.Column<int>(type: "integer", nullable: false),
                    school_year = table.Column<string>(type: "text", nullable: false),
                    cycle_code = table.Column<string>(type: "text", nullable: false),
                    level_code = table.Column<string>(type: "text", nullable: true),
                    section = table.Column<string>(type: "text", nullable: true),
                    subject_code = table.Column<string>(type: "text", nullable: true),
                    subject_label = table.Column<string>(type: "text", nullable: true),
                    source = table.Column<string>(type: "text", nullable: false),
                    source_file_name = table.Column<string>(type: "text", nullable: true),
                    decision_source = table.Column<string>(type: "text", nullable: false, defaultValue: "import_suggestion"),
                    decided_by_user_id = table.Column<int>(type: "integer", nullable: true),
                    decided_at = table.Column<string>(type: "text", nullable: true),
                    confidence = table.Column<string>(type: "text", nullable: false, defaultValue: "review_required"),
                    is_active = table.Column<bool>(type: "boolean", nullable: false)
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
                        name: "FK_teacher_teaching_assignments_education_levels_level_code_cy~",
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
                        name: "FK_teacher_teaching_assignments_sections_section_cycle_code_sc~",
                        columns: x => new { x.section, x.cycle_code, x.school_year },
                        principalTable: "sections",
                        principalColumns: new[] { "section_code", "cycle_code", "school_year" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_teacher_teaching_assignments_teachers_teacher_id_school_year",
                        columns: x => new { x.teacher_id, x.school_year },
                        principalTable: "teachers",
                        principalColumns: new[] { "id", "school_year" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "teacher_qualifications",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    teacher_profile_details_id = table.Column<int>(type: "integer", nullable: false),
                    kind = table.Column<string>(type: "text", nullable: false),
                    title = table.Column<string>(type: "text", nullable: true),
                    specialty = table.Column<string>(type: "text", nullable: true),
                    awarding_institution = table.Column<string>(type: "text", nullable: true),
                    year = table.Column<string>(type: "text", nullable: true),
                    sort_order = table.Column<int>(type: "integer", nullable: false, defaultValue: 0)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_teacher_qualifications", x => x.id);
                    table.CheckConstraint("CK_teacher_qualifications_kind", "kind IN ('academic', 'professional')");
                    table.ForeignKey(
                        name: "FK_teacher_qualifications_teacher_profile_details_teacher_prof~",
                        column: x => x.teacher_profile_details_id,
                        principalTable: "teacher_profile_details",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "teacher_service_history",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    teacher_profile_details_id = table.Column<int>(type: "integer", nullable: false),
                    task = table.Column<string>(type: "text", nullable: true),
                    institution = table.Column<string>(type: "text", nullable: true),
                    locality = table.Column<string>(type: "text", nullable: true),
                    directorate = table.Column<string>(type: "text", nullable: true),
                    from_date = table.Column<string>(type: "text", nullable: true),
                    to_date = table.Column<string>(type: "text", nullable: true),
                    sort_order = table.Column<int>(type: "integer", nullable: false, defaultValue: 0)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_teacher_service_history", x => x.id);
                    table.ForeignKey(
                        name: "FK_teacher_service_history_teacher_profile_details_teacher_pro~",
                        column: x => x.teacher_profile_details_id,
                        principalTable: "teacher_profile_details",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "class_council_decisions",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    school_year = table.Column<string>(type: "text", nullable: false),
                    cycle_code = table.Column<string>(type: "text", nullable: false),
                    term_code = table.Column<string>(type: "text", nullable: false),
                    student_id = table.Column<int>(type: "integer", nullable: true),
                    student_code = table.Column<string>(type: "text", nullable: false),
                    student_name = table.Column<string>(type: "text", nullable: false),
                    section_code = table.Column<string>(type: "text", nullable: false),
                    level_code = table.Column<string>(type: "text", nullable: true),
                    revision = table.Column<int>(type: "integer", nullable: false),
                    supersedes_decision_id = table.Column<int>(type: "integer", nullable: true),
                    is_current = table.Column<bool>(type: "boolean", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    rule_set_id = table.Column<int>(type: "integer", nullable: true),
                    rule_revision = table.Column<int>(type: "integer", nullable: true),
                    algorithm = table.Column<string>(type: "text", nullable: true),
                    reference_date = table.Column<DateOnly>(type: "date", nullable: true),
                    reference_date_source = table.Column<string>(type: "text", nullable: true),
                    reference_date_label = table.Column<string>(type: "text", nullable: true),
                    term1_average = table.Column<double>(type: "double precision", nullable: true),
                    term2_average = table.Column<double>(type: "double precision", nullable: true),
                    general_average = table.Column<double>(type: "double precision", nullable: true),
                    class_rank = table.Column<int>(type: "integer", nullable: true),
                    class_cohort_size = table.Column<int>(type: "integer", nullable: false),
                    is_class_tie = table.Column<bool>(type: "boolean", nullable: false),
                    level_rank = table.Column<int>(type: "integer", nullable: true),
                    level_cohort_size = table.Column<int>(type: "integer", nullable: false),
                    is_level_tie = table.Column<bool>(type: "boolean", nullable: false),
                    mention = table.Column<string>(type: "text", nullable: true),
                    comment = table.Column<string>(type: "text", nullable: true),
                    passing_text = table.Column<string>(type: "text", nullable: true),
                    is_provisional = table.Column<bool>(type: "boolean", nullable: false),
                    missing_data_summary = table.Column<string>(type: "text", nullable: true),
                    suggested_decision_code = table.Column<string>(type: "text", nullable: true),
                    suggested_decision_label = table.Column<string>(type: "text", nullable: true),
                    decision_code = table.Column<string>(type: "text", nullable: true),
                    decision_label = table.Column<string>(type: "text", nullable: false),
                    is_override = table.Column<bool>(type: "boolean", nullable: false),
                    override_reason = table.Column<string>(type: "text", nullable: true),
                    council_note = table.Column<string>(type: "text", nullable: true),
                    input_snapshot_hash = table.Column<string>(type: "text", nullable: false),
                    snapshot_json = table.Column<string>(type: "text", nullable: false),
                    snapshot_hash = table.Column<string>(type: "text", nullable: false),
                    reviewed_by_user_id = table.Column<string>(type: "text", nullable: true),
                    reviewed_by_name = table.Column<string>(type: "text", nullable: true),
                    reviewed_at = table.Column<string>(type: "TEXT", nullable: true),
                    approved_by_user_id = table.Column<string>(type: "text", nullable: true),
                    approved_by_name = table.Column<string>(type: "text", nullable: true),
                    approved_at = table.Column<string>(type: "TEXT", nullable: true),
                    revision_reason = table.Column<string>(type: "text", nullable: true),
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
                        name: "FK_class_council_decisions_class_council_decisions_supersedes_~",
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
                name: "grades",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    school_year = table.Column<string>(type: "text", nullable: false),
                    cycle_code = table.Column<string>(type: "text", nullable: false),
                    student_id = table.Column<int>(type: "integer", nullable: true),
                    student_code = table.Column<string>(type: "text", nullable: false),
                    section = table.Column<string>(type: "text", nullable: true),
                    subject = table.Column<string>(type: "text", nullable: false),
                    grade = table.Column<double>(type: "double precision", nullable: true),
                    semester = table.Column<string>(type: "text", nullable: true),
                    subject_code = table.Column<string>(type: "text", nullable: true),
                    assessment = table.Column<string>(type: "text", nullable: true),
                    absence = table.Column<string>(type: "text", nullable: true),
                    massar_student_id = table.Column<long>(type: "bigint", nullable: true),
                    source_file_name = table.Column<string>(type: "text", nullable: true),
                    source_sha256 = table.Column<string>(type: "text", nullable: true),
                    import_batch_id = table.Column<int>(type: "integer", nullable: true),
                    teacher_id = table.Column<int>(type: "integer", nullable: true),
                    teacher_name = table.Column<string>(type: "text", nullable: true),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    deleted_at = table.Column<string>(type: "TEXT", nullable: true),
                    teacher_resolution = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_grades", x => x.id);
                    table.CheckConstraint("CK_grades_mark_absence", "(grade IS NULL OR (grade BETWEEN 0 AND CASE WHEN cycle_code = 'primary' THEN 10 ELSE 20 END)) AND (absence IS NULL OR (absence = 'justified' AND grade IS NULL))");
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
                    table.ForeignKey(
                        name: "FK_grades_education_subjects_subject_code",
                        column: x => x.subject_code,
                        principalTable: "education_subjects",
                        principalColumn: "subject_code",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_grades_grade_import_batches_import_batch_id",
                        column: x => x.import_batch_id,
                        principalTable: "grade_import_batches",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_grades_students_student_id_school_year",
                        columns: x => new { x.student_id, x.school_year },
                        principalTable: "students",
                        principalColumns: new[] { "id", "school_year" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_grades_teachers_teacher_id_school_year",
                        columns: x => new { x.teacher_id, x.school_year },
                        principalTable: "teachers",
                        principalColumns: new[] { "id", "school_year" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "student_files",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    student_id = table.Column<int>(type: "integer", nullable: false),
                    doc_key = table.Column<string>(type: "text", nullable: false),
                    is_present = table.Column<bool>(type: "boolean", nullable: false),
                    school_year = table.Column<string>(type: "text", nullable: false),
                    cycle_code = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    deleted_at = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_student_files", x => x.id);
                    table.ForeignKey(
                        name: "FK_student_files_students_student_id_school_year",
                        columns: x => new { x.student_id, x.school_year },
                        principalTable: "students",
                        principalColumns: new[] { "id", "school_year" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "student_movements",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    student_id = table.Column<int>(type: "integer", nullable: false),
                    movement_type = table.Column<string>(type: "text", nullable: false),
                    from_section = table.Column<string>(type: "text", nullable: true),
                    to_section = table.Column<string>(type: "text", nullable: true),
                    movement_date = table.Column<DateOnly>(type: "date", nullable: false),
                    notes = table.Column<string>(type: "text", nullable: true),
                    school_year = table.Column<string>(type: "text", nullable: false),
                    cycle_code = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    deleted_at = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_student_movements", x => x.id);
                    table.UniqueConstraint("AK_student_movements_id_school_year_cycle_code", x => new { x.id, x.school_year, x.cycle_code });
                    table.ForeignKey(
                        name: "FK_student_movements_students_student_id_school_year",
                        columns: x => new { x.student_id, x.school_year },
                        principalTable: "students",
                        principalColumns: new[] { "id", "school_year" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "student_orientation",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    student_id = table.Column<int>(type: "integer", nullable: false),
                    student_code = table.Column<string>(type: "text", nullable: false),
                    full_name = table.Column<string>(type: "text", nullable: true),
                    gender = table.Column<string>(type: "text", nullable: true),
                    section = table.Column<string>(type: "text", nullable: true),
                    level = table.Column<string>(type: "text", nullable: true),
                    origin_stream = table.Column<string>(type: "text", nullable: false),
                    choice_1 = table.Column<string>(type: "text", nullable: true),
                    choice_1_institution = table.Column<string>(type: "text", nullable: true),
                    choice_2 = table.Column<string>(type: "text", nullable: true),
                    choice_2_institution = table.Column<string>(type: "text", nullable: true),
                    choice_3 = table.Column<string>(type: "text", nullable: true),
                    choice_3_institution = table.Column<string>(type: "text", nullable: true),
                    extra_choices_json = table.Column<string>(type: "text", nullable: true),
                    assigned_stream = table.Column<string>(type: "text", nullable: true),
                    receiving_institution = table.Column<string>(type: "text", nullable: true),
                    decision_status = table.Column<string>(type: "text", nullable: false),
                    deviation_reason = table.Column<string>(type: "text", nullable: true),
                    average = table.Column<double>(type: "double precision", nullable: true),
                    rank_num = table.Column<int>(type: "integer", nullable: true),
                    notes = table.Column<string>(type: "text", nullable: true),
                    school_year = table.Column<string>(type: "text", nullable: false),
                    cycle_code = table.Column<string>(type: "text", nullable: false),
                    approved_by_user_id = table.Column<long>(type: "bigint", nullable: true),
                    approved_by_name = table.Column<string>(type: "text", nullable: true),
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
                name: "student_profile_data",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    student_id = table.Column<int>(type: "integer", nullable: false),
                    student_code = table.Column<string>(type: "text", nullable: false),
                    tab_key = table.Column<string>(type: "text", nullable: false),
                    data_json = table.Column<string>(type: "text", nullable: false),
                    school_year = table.Column<string>(type: "text", nullable: false),
                    cycle_code = table.Column<string>(type: "text", nullable: false),
                    updated_by = table.Column<string>(type: "text", nullable: true),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    deleted_at = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_student_profile_data", x => x.id);
                    table.CheckConstraint("ck_profile_tab_key", "tab_key IN ('economic','social','health','followup','guidance')");
                    table.ForeignKey(
                        name: "FK_student_profile_data_students_student_id_school_year",
                        columns: x => new { x.student_id, x.school_year },
                        principalTable: "students",
                        principalColumns: new[] { "id", "school_year" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "student_risk_snapshot",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    student_id = table.Column<int>(type: "integer", nullable: false),
                    student_code = table.Column<string>(type: "text", nullable: false),
                    school_year = table.Column<string>(type: "text", nullable: false),
                    risk_score = table.Column<long>(type: "bigint", nullable: true),
                    risk_level = table.Column<string>(type: "text", nullable: true),
                    updated_by = table.Column<string>(type: "text", nullable: true),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    deleted_at = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_student_risk_snapshot", x => x.id);
                    table.ForeignKey(
                        name: "FK_student_risk_snapshot_students_student_id_school_year",
                        columns: x => new { x.student_id, x.school_year },
                        principalTable: "students",
                        principalColumns: new[] { "id", "school_year" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "exam_paper_receipts",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    school_year = table.Column<string>(type: "text", nullable: false),
                    cycle_code = table.Column<string>(type: "text", nullable: false),
                    semester = table.Column<string>(type: "text", nullable: false),
                    section = table.Column<string>(type: "text", nullable: false),
                    level_code = table.Column<string>(type: "text", nullable: true),
                    subject_code = table.Column<string>(type: "text", nullable: false),
                    subject_label = table.Column<string>(type: "text", nullable: false),
                    assignment_id = table.Column<int>(type: "integer", nullable: false),
                    teacher_id = table.Column<int>(type: "integer", nullable: false),
                    teacher_name_snapshot = table.Column<string>(type: "text", nullable: false),
                    exam_number = table.Column<int>(type: "integer", nullable: false),
                    expected_exam_count_at_record = table.Column<int>(type: "integer", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    received_at = table.Column<string>(type: "TEXT", nullable: false),
                    recorded_by_user_id = table.Column<long>(type: "bigint", nullable: false),
                    recorded_by_user_name = table.Column<string>(type: "text", nullable: false),
                    corrected_at = table.Column<string>(type: "TEXT", nullable: true),
                    corrected_by_user_id = table.Column<long>(type: "bigint", nullable: true),
                    corrected_by_user_name = table.Column<string>(type: "text", nullable: true),
                    correction_reason = table.Column<string>(type: "text", nullable: true),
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
                        name: "FK_exam_paper_receipts_teacher_teaching_assignments_assignment~",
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
                name: "grade_import_changes",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    batch_id = table.Column<int>(type: "integer", nullable: false),
                    grade_id = table.Column<int>(type: "integer", nullable: false),
                    action = table.Column<string>(type: "text", nullable: false),
                    old_grade = table.Column<double>(type: "double precision", nullable: true),
                    old_absence = table.Column<string>(type: "text", nullable: true),
                    new_grade = table.Column<double>(type: "double precision", nullable: true),
                    new_absence = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_grade_import_changes", x => x.id);
                    table.CheckConstraint("CK_grade_import_changes_action", "action IN ('insert','update')");
                    table.CheckConstraint("CK_grade_import_changes_new_value", "(new_grade IS NULL OR (new_grade BETWEEN 0 AND 20)) AND (new_absence IS NULL OR (new_absence = 'justified' AND new_grade IS NULL))");
                    table.CheckConstraint("CK_grade_import_changes_old_value", "(old_grade IS NULL OR (old_grade BETWEEN 0 AND 20)) AND (old_absence IS NULL OR (old_absence = 'justified' AND old_grade IS NULL))");
                    table.ForeignKey(
                        name: "FK_grade_import_changes_grade_import_batches_batch_id",
                        column: x => x.batch_id,
                        principalTable: "grade_import_batches",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_grade_import_changes_grades_grade_id",
                        column: x => x.grade_id,
                        principalTable: "grades",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "student_massar_transfers",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    student_code = table.Column<string>(type: "text", nullable: false),
                    family_name = table.Column<string>(type: "text", nullable: false),
                    given_name = table.Column<string>(type: "text", nullable: false),
                    direction = table.Column<string>(type: "text", nullable: false),
                    transfer_date = table.Column<DateOnly>(type: "date", nullable: false),
                    transfer_type = table.Column<string>(type: "text", nullable: false),
                    origin_school = table.Column<string>(type: "text", nullable: false),
                    receiving_school = table.Column<string>(type: "text", nullable: false),
                    other_directorate = table.Column<string>(type: "text", nullable: false),
                    other_academy = table.Column<string>(type: "text", nullable: false),
                    level = table.Column<string>(type: "text", nullable: false),
                    school_year = table.Column<string>(type: "text", nullable: false),
                    cycle_code = table.Column<string>(type: "text", nullable: false),
                    movement_id = table.Column<int>(type: "integer", nullable: true),
                    certificate_number = table.Column<string>(type: "text", nullable: true),
                    certificate_date = table.Column<DateOnly>(type: "date", nullable: true),
                    request_number = table.Column<string>(type: "text", nullable: true),
                    request_date = table.Column<DateOnly>(type: "date", nullable: true),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    deleted_at = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_student_massar_transfers", x => x.id);
                    table.ForeignKey(
                        name: "FK_student_massar_transfers_cycles_cycle_code",
                        column: x => x.cycle_code,
                        principalTable: "cycles",
                        principalColumn: "code",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_student_massar_transfers_student_movements_movement_id_scho~",
                        columns: x => new { x.movement_id, x.school_year, x.cycle_code },
                        principalTable: "student_movements",
                        principalColumns: new[] { "id", "school_year", "cycle_code" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "exam_paper_receipt_events",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    receipt_id = table.Column<int>(type: "integer", nullable: false),
                    school_year = table.Column<string>(type: "text", nullable: false),
                    cycle_code = table.Column<string>(type: "text", nullable: false),
                    action = table.Column<string>(type: "text", nullable: false),
                    previous_status = table.Column<string>(type: "text", nullable: true),
                    new_status = table.Column<string>(type: "text", nullable: false),
                    actor_user_id = table.Column<long>(type: "bigint", nullable: false),
                    actor_user_name = table.Column<string>(type: "text", nullable: false),
                    occurred_at = table.Column<string>(type: "TEXT", nullable: false),
                    reason = table.Column<string>(type: "text", nullable: true)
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

            migrationBuilder.CreateTable(
                name: "school_file_letters",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    transfer_id = table.Column<int>(type: "integer", nullable: false),
                    batch_id = table.Column<Guid>(type: "uuid", nullable: false),
                    issuance_kind = table.Column<string>(type: "text", nullable: false),
                    is_authoritative = table.Column<bool>(type: "boolean", nullable: false),
                    supersedes_letter_id = table.Column<int>(type: "integer", nullable: true),
                    reference = table.Column<string>(type: "text", nullable: false),
                    letter_date = table.Column<DateOnly>(type: "date", nullable: false),
                    recipient_school = table.Column<string>(type: "text", nullable: false),
                    recipient_directorate = table.Column<string>(type: "text", nullable: false),
                    recipient_academy = table.Column<string>(type: "text", nullable: false),
                    student_code = table.Column<string>(type: "text", nullable: false),
                    student_name = table.Column<string>(type: "text", nullable: false),
                    section = table.Column<string>(type: "text", nullable: false),
                    incoming_request_reference = table.Column<string>(type: "text", nullable: true),
                    incoming_request_date = table.Column<DateOnly>(type: "date", nullable: true),
                    dispatch_reference = table.Column<string>(type: "text", nullable: true),
                    dispatched_on = table.Column<DateOnly>(type: "date", nullable: true),
                    receipt_reference = table.Column<string>(type: "text", nullable: true),
                    received_on = table.Column<DateOnly>(type: "date", nullable: true),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    deleted_at = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_school_file_letters", x => x.id);
                    table.UniqueConstraint("AK_school_file_letters_id_transfer_id", x => new { x.id, x.transfer_id });
                    table.CheckConstraint("CK_school_file_letters_issuance_kind", "issuance_kind IN ('initial','renewal','correction')");
                    table.CheckConstraint("CK_school_file_letters_lineage", "(issuance_kind = 'initial' AND supersedes_letter_id IS NULL) OR (issuance_kind IN ('renewal','correction') AND supersedes_letter_id IS NOT NULL)");
                    table.CheckConstraint("CK_school_file_letters_no_self_supersede", "supersedes_letter_id IS NULL OR supersedes_letter_id <> id");
                    table.ForeignKey(
                        name: "FK_school_file_letters_school_file_letters_supersedes_letter_i~",
                        columns: x => new { x.supersedes_letter_id, x.transfer_id },
                        principalTable: "school_file_letters",
                        principalColumns: new[] { "id", "transfer_id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_school_file_letters_student_massar_transfers_transfer_id",
                        column: x => x.transfer_id,
                        principalTable: "student_massar_transfers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_absence_days_cycle_code",
                table: "absence_days",
                column: "cycle_code");

            migrationBuilder.CreateIndex(
                name: "IX_absence_days_school_year_cycle_code_absence_date",
                table: "absence_days",
                columns: new[] { "school_year", "cycle_code", "absence_date" });

            migrationBuilder.CreateIndex(
                name: "IX_absence_days_student_code_absence_date_school_year",
                table: "absence_days",
                columns: new[] { "student_code", "absence_date", "school_year" },
                unique: true,
                filter: "deleted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_absences_cycle_code",
                table: "absences",
                column: "cycle_code");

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

            migrationBuilder.CreateIndex(
                name: "ix_class_council_decisions_current_active",
                table: "class_council_decisions",
                columns: new[] { "school_year", "cycle_code", "term_code", "student_code" },
                unique: true,
                filter: "is_current = TRUE AND deleted_at IS NULL");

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
                name: "IX_class_session_status_cycle_code",
                table: "class_session_status",
                column: "cycle_code");

            migrationBuilder.CreateIndex(
                name: "IX_class_session_status_section_session_date_slot_school_year_~",
                table: "class_session_status",
                columns: new[] { "section", "session_date", "slot", "school_year", "cycle_code" },
                unique: true,
                filter: "deleted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_compensation_tracking_absence_date_teacher_name_section_per~",
                table: "compensation_tracking",
                columns: new[] { "absence_date", "teacher_name", "section", "period_slot", "school_year" },
                unique: true,
                filter: "deleted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_compensation_tracking_cycle_code",
                table: "compensation_tracking",
                column: "cycle_code");

            migrationBuilder.CreateIndex(
                name: "IX_compensation_tracking_school_year_teacher_id",
                table: "compensation_tracking",
                columns: new[] { "school_year", "teacher_id" });

            migrationBuilder.CreateIndex(
                name: "IX_compensation_tracking_teacher_id_school_year",
                table: "compensation_tracking",
                columns: new[] { "teacher_id", "school_year" });

            migrationBuilder.CreateIndex(
                name: "IX_correspondence_cycle_code",
                table: "correspondence",
                column: "cycle_code");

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
                unique: true,
                filter: "deleted_at IS NULL");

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
                name: "IX_exam_count_rules_rule_set_id_cycle_code_level_code_subject_~",
                table: "exam_count_rules",
                columns: new[] { "rule_set_id", "cycle_code", "level_code", "subject_code", "source" },
                unique: true,
                filter: "deleted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_exam_count_rules_subject_code",
                table: "exam_count_rules",
                column: "subject_code");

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
                name: "IX_fet_section_mappings_school_year_cycle_code_source_name",
                table: "fet_section_mappings",
                columns: new[] { "school_year", "cycle_code", "source_name" },
                unique: true,
                filter: "deleted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_fet_section_mappings_section_code_cycle_code_school_year",
                table: "fet_section_mappings",
                columns: new[] { "section_code", "cycle_code", "school_year" });

            migrationBuilder.CreateIndex(
                name: "IX_grade_import_batches_created_at",
                table: "grade_import_batches",
                column: "created_at");

            migrationBuilder.CreateIndex(
                name: "IX_grade_import_batches_cycle_code",
                table: "grade_import_batches",
                column: "cycle_code");

            migrationBuilder.CreateIndex(
                name: "IX_grade_import_batches_school_year_cycle_code_subject_code_se~",
                table: "grade_import_batches",
                columns: new[] { "school_year", "cycle_code", "subject_code", "semester" });

            migrationBuilder.CreateIndex(
                name: "IX_grade_import_batches_subject_code",
                table: "grade_import_batches",
                column: "subject_code");

            migrationBuilder.CreateIndex(
                name: "IX_grade_import_changes_batch_id",
                table: "grade_import_changes",
                column: "batch_id");

            migrationBuilder.CreateIndex(
                name: "IX_grade_import_changes_grade_id",
                table: "grade_import_changes",
                column: "grade_id");

            migrationBuilder.CreateIndex(
                name: "IX_grades_cycle_code",
                table: "grades",
                column: "cycle_code");

            migrationBuilder.CreateIndex(
                name: "ix_grades_identity_active",
                table: "grades",
                columns: new[] { "school_year", "student_code", "subject_code", "assessment", "semester" },
                unique: true,
                filter: "subject_code IS NOT NULL AND assessment IS NOT NULL AND semester IS NOT NULL AND deleted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_grades_identity_null_semester_active",
                table: "grades",
                columns: new[] { "school_year", "student_code", "subject_code", "assessment" },
                unique: true,
                filter: "subject_code IS NOT NULL AND assessment IS NOT NULL AND semester IS NULL AND deleted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_grades_import_batch_id",
                table: "grades",
                column: "import_batch_id");

            migrationBuilder.CreateIndex(
                name: "ix_grades_legacy_active",
                table: "grades",
                columns: new[] { "school_year", "student_code", "subject", "semester" },
                unique: true,
                filter: "subject_code IS NULL AND semester IS NOT NULL AND deleted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_grades_legacy_null_semester_active",
                table: "grades",
                columns: new[] { "school_year", "student_code", "subject" },
                unique: true,
                filter: "subject_code IS NULL AND semester IS NULL AND deleted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_grades_school_year_cycle_code",
                table: "grades",
                columns: new[] { "school_year", "cycle_code" });

            migrationBuilder.CreateIndex(
                name: "IX_grades_school_year_cycle_code_section_student_code_subject_~",
                table: "grades",
                columns: new[] { "school_year", "cycle_code", "section", "student_code", "subject", "semester" },
                filter: "deleted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_grades_school_year_cycle_code_subject_code_semester",
                table: "grades",
                columns: new[] { "school_year", "cycle_code", "subject_code", "semester" });

            migrationBuilder.CreateIndex(
                name: "IX_grades_school_year_teacher_id",
                table: "grades",
                columns: new[] { "school_year", "teacher_id" });

            migrationBuilder.CreateIndex(
                name: "IX_grades_student_id_school_year",
                table: "grades",
                columns: new[] { "student_id", "school_year" });

            migrationBuilder.CreateIndex(
                name: "IX_grades_subject",
                table: "grades",
                column: "subject");

            migrationBuilder.CreateIndex(
                name: "IX_grades_subject_code",
                table: "grades",
                column: "subject_code");

            migrationBuilder.CreateIndex(
                name: "IX_grades_teacher_id_school_year",
                table: "grades",
                columns: new[] { "teacher_id", "school_year" });

            migrationBuilder.CreateIndex(
                name: "IX_import_batches_cycle_code",
                table: "import_batches",
                column: "cycle_code");

            migrationBuilder.CreateIndex(
                name: "IX_import_batches_grade_batch_id_school_year_cycle_code",
                table: "import_batches",
                columns: new[] { "grade_batch_id", "school_year", "cycle_code" });

            migrationBuilder.CreateIndex(
                name: "ix_import_batches_grade_batch_id_unique",
                table: "import_batches",
                column: "grade_batch_id",
                unique: true,
                filter: "grade_batch_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_import_batches_school_year_cycle_code_started_at_utc",
                table: "import_batches",
                columns: new[] { "school_year", "cycle_code", "started_at_utc" });

            migrationBuilder.CreateIndex(
                name: "IX_inspectors_school_year",
                table: "inspectors",
                column: "school_year");

            migrationBuilder.CreateIndex(
                name: "IX_level_aliases_cycle_code_normalized_alias",
                table: "level_aliases",
                columns: new[] { "cycle_code", "normalized_alias" },
                unique: true,
                filter: "deleted_at IS NULL");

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
                name: "IX_rule_cycle_policies_cycle_code",
                table: "rule_cycle_policies",
                column: "cycle_code");

            migrationBuilder.CreateIndex(
                name: "IX_rule_cycle_policies_rule_set_id_cycle_code",
                table: "rule_cycle_policies",
                columns: new[] { "rule_set_id", "cycle_code" },
                unique: true,
                filter: "deleted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_school_file_letters_batch_id_transfer_id",
                table: "school_file_letters",
                columns: new[] { "batch_id", "transfer_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_school_file_letters_supersedes_letter_id_active",
                table: "school_file_letters",
                column: "supersedes_letter_id",
                unique: true,
                filter: "supersedes_letter_id IS NOT NULL AND deleted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_school_file_letters_supersedes_letter_id_transfer_id",
                table: "school_file_letters",
                columns: new[] { "supersedes_letter_id", "transfer_id" });

            migrationBuilder.CreateIndex(
                name: "ix_school_file_letters_transfer_authoritative_active",
                table: "school_file_letters",
                column: "transfer_id",
                unique: true,
                filter: "is_authoritative = TRUE AND deleted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_school_file_letters_transfer_id",
                table: "school_file_letters",
                column: "transfer_id");

            migrationBuilder.CreateIndex(
                name: "ix_school_holidays_school_year_holiday_date",
                table: "school_holidays",
                columns: new[] { "school_year", "holiday_date" },
                unique: true,
                filter: "deleted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_school_years_school_year",
                table: "school_years",
                column: "school_year",
                unique: true,
                filter: "deleted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_section_aliases_cycle_code_normalized_alias",
                table: "section_aliases",
                columns: new[] { "cycle_code", "normalized_alias" },
                unique: true,
                filter: "deleted_at IS NULL");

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
                name: "IX_staff_attendance_school_year_attendance_date",
                table: "staff_attendance",
                columns: new[] { "school_year", "attendance_date" });

            migrationBuilder.CreateIndex(
                name: "IX_staff_attendance_teacher_id_school_year",
                table: "staff_attendance",
                columns: new[] { "teacher_id", "school_year" });

            migrationBuilder.CreateIndex(
                name: "IX_stage_rule_sets_school_year",
                table: "stage_rule_sets",
                column: "school_year");

            migrationBuilder.CreateIndex(
                name: "IX_stage_rule_sets_school_year_revision",
                table: "stage_rule_sets",
                columns: new[] { "school_year", "revision" },
                unique: true,
                filter: "deleted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_student_files_student_id_doc_key_school_year",
                table: "student_files",
                columns: new[] { "student_id", "doc_key", "school_year" },
                unique: true,
                filter: "deleted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_student_files_student_id_school_year",
                table: "student_files",
                columns: new[] { "student_id", "school_year" });

            migrationBuilder.CreateIndex(
                name: "IX_student_massar_transfers_cycle_code",
                table: "student_massar_transfers",
                column: "cycle_code");

            migrationBuilder.CreateIndex(
                name: "IX_student_massar_transfers_movement_id",
                table: "student_massar_transfers",
                column: "movement_id",
                unique: true,
                filter: "movement_id IS NOT NULL AND deleted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_student_massar_transfers_movement_id_school_year_cycle_code",
                table: "student_massar_transfers",
                columns: new[] { "movement_id", "school_year", "cycle_code" });

            migrationBuilder.CreateIndex(
                name: "IX_student_massar_transfers_school_year_cycle_code_direction_s~",
                table: "student_massar_transfers",
                columns: new[] { "school_year", "cycle_code", "direction", "student_code", "transfer_date" },
                unique: true,
                filter: "deleted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_student_movements_school_year_cycle_code",
                table: "student_movements",
                columns: new[] { "school_year", "cycle_code" });

            migrationBuilder.CreateIndex(
                name: "IX_student_movements_student_id_school_year",
                table: "student_movements",
                columns: new[] { "student_id", "school_year" });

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

            migrationBuilder.CreateIndex(
                name: "IX_student_profile_data_student_code_tab_key_school_year",
                table: "student_profile_data",
                columns: new[] { "student_code", "tab_key", "school_year" },
                unique: true,
                filter: "deleted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_student_profile_data_student_id_school_year",
                table: "student_profile_data",
                columns: new[] { "student_id", "school_year" });

            migrationBuilder.CreateIndex(
                name: "IX_student_risk_snapshot_student_code_school_year",
                table: "student_risk_snapshot",
                columns: new[] { "student_code", "school_year" },
                unique: true,
                filter: "deleted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_student_risk_snapshot_student_id_school_year",
                table: "student_risk_snapshot",
                columns: new[] { "student_id", "school_year" });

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
                unique: true,
                filter: "deleted_at IS NULL");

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
                name: "IX_subject_coefficients_rule_set_id_cycle_code_level_code_stre~",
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
                name: "IX_subject_weight_rules_level_code_cycle_code",
                table: "subject_weight_rules",
                columns: new[] { "level_code", "cycle_code" });

            migrationBuilder.CreateIndex(
                name: "IX_subject_weight_rules_rule_set_id_cycle_code_level_code_subj~",
                table: "subject_weight_rules",
                columns: new[] { "rule_set_id", "cycle_code", "level_code", "subject_code", "source" },
                unique: true,
                filter: "deleted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_subject_weight_rules_subject_code",
                table: "subject_weight_rules",
                column: "subject_code");

            migrationBuilder.CreateIndex(
                name: "IX_system_tags_note_group",
                table: "system_tags",
                column: "note_group");

            migrationBuilder.CreateIndex(
                name: "IX_system_tags_school_year_tag_date",
                table: "system_tags",
                columns: new[] { "school_year", "tag_date" });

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
                unique: true,
                filter: "deleted_at IS NULL");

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
                name: "IX_teacher_profile_details_teacher_id_school_year",
                table: "teacher_profile_details",
                columns: new[] { "teacher_id", "school_year" },
                unique: true,
                filter: "deleted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_teacher_qualifications_teacher_profile_details_id_sort_order",
                table: "teacher_qualifications",
                columns: new[] { "teacher_profile_details_id", "sort_order" });

            migrationBuilder.CreateIndex(
                name: "IX_teacher_service_history_teacher_profile_details_id_sort_ord~",
                table: "teacher_service_history",
                columns: new[] { "teacher_profile_details_id", "sort_order" });

            migrationBuilder.CreateIndex(
                name: "IX_teacher_teaching_assignments_cycle_code",
                table: "teacher_teaching_assignments",
                column: "cycle_code");

            migrationBuilder.CreateIndex(
                name: "IX_teacher_teaching_assignments_cycle_code_school_year",
                table: "teacher_teaching_assignments",
                columns: new[] { "cycle_code", "school_year" });

            migrationBuilder.CreateIndex(
                name: "IX_teacher_teaching_assignments_cycle_code_school_year_confide~",
                table: "teacher_teaching_assignments",
                columns: new[] { "cycle_code", "school_year", "confidence", "is_active" });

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
                name: "IX_teachers_ppr_school_year",
                table: "teachers",
                columns: new[] { "ppr", "school_year" },
                unique: true,
                filter: "ppr IS NOT NULL AND ppr <> '' AND deleted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_teachers_school_year",
                table: "teachers",
                column: "school_year");

            migrationBuilder.CreateIndex(
                name: "IX_timetable_data_school_year_cycle_code",
                table: "timetable_data",
                columns: new[] { "school_year", "cycle_code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_unresolved_reference_entity_type_entity_row_id_column_name",
                table: "unresolved_reference",
                columns: new[] { "entity_type", "entity_row_id", "column_name" },
                unique: true,
                filter: "deleted_at IS NULL");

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
                column: "name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_work_certificates_school_year_number_language",
                table: "work_certificates",
                columns: new[] { "school_year", "number", "language" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_work_certificates_teacher_id_school_year",
                table: "work_certificates",
                columns: new[] { "teacher_id", "school_year" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "absence_days");

            migrationBuilder.DropTable(
                name: "absences");

            migrationBuilder.DropTable(
                name: "audit_log");

            migrationBuilder.DropTable(
                name: "calculation_issuances");

            migrationBuilder.DropTable(
                name: "class_council_decisions");

            migrationBuilder.DropTable(
                name: "class_session_status");

            migrationBuilder.DropTable(
                name: "compensation_tracking");

            migrationBuilder.DropTable(
                name: "correspondence");

            migrationBuilder.DropTable(
                name: "cycle_profile_assignments");

            migrationBuilder.DropTable(
                name: "exam_count_rules");

            migrationBuilder.DropTable(
                name: "exam_paper_receipt_events");

            migrationBuilder.DropTable(
                name: "fet_section_mappings");

            migrationBuilder.DropTable(
                name: "grade_import_changes");

            migrationBuilder.DropTable(
                name: "import_batches");

            migrationBuilder.DropTable(
                name: "inspectors");

            migrationBuilder.DropTable(
                name: "level_aliases");

            migrationBuilder.DropTable(
                name: "login_attempts");

            migrationBuilder.DropTable(
                name: "page_role_access");

            migrationBuilder.DropTable(
                name: "rule_change_log");

            migrationBuilder.DropTable(
                name: "rule_cycle_policies");

            migrationBuilder.DropTable(
                name: "school_file_letters");

            migrationBuilder.DropTable(
                name: "school_holidays");

            migrationBuilder.DropTable(
                name: "school_identity");

            migrationBuilder.DropTable(
                name: "school_years");

            migrationBuilder.DropTable(
                name: "section_aliases");

            migrationBuilder.DropTable(
                name: "settings");

            migrationBuilder.DropTable(
                name: "staff_attendance");

            migrationBuilder.DropTable(
                name: "student_files");

            migrationBuilder.DropTable(
                name: "student_orientation");

            migrationBuilder.DropTable(
                name: "student_profile_data");

            migrationBuilder.DropTable(
                name: "student_risk_snapshot");

            migrationBuilder.DropTable(
                name: "subject_aliases");

            migrationBuilder.DropTable(
                name: "subject_coefficients");

            migrationBuilder.DropTable(
                name: "subject_weight_rules");

            migrationBuilder.DropTable(
                name: "support_sessions");

            migrationBuilder.DropTable(
                name: "system_tags");

            migrationBuilder.DropTable(
                name: "teacher_aliases");

            migrationBuilder.DropTable(
                name: "teacher_cycle_affiliations");

            migrationBuilder.DropTable(
                name: "teacher_qualifications");

            migrationBuilder.DropTable(
                name: "teacher_service_history");

            migrationBuilder.DropTable(
                name: "timetable_data");

            migrationBuilder.DropTable(
                name: "unresolved_reference");

            migrationBuilder.DropTable(
                name: "user_cycle_access");

            migrationBuilder.DropTable(
                name: "work_certificates");

            migrationBuilder.DropTable(
                name: "cycle_profiles");

            migrationBuilder.DropTable(
                name: "exam_paper_receipts");

            migrationBuilder.DropTable(
                name: "grades");

            migrationBuilder.DropTable(
                name: "student_massar_transfers");

            migrationBuilder.DropTable(
                name: "stage_rule_sets");

            migrationBuilder.DropTable(
                name: "teacher_profile_details");

            migrationBuilder.DropTable(
                name: "users");

            migrationBuilder.DropTable(
                name: "teacher_teaching_assignments");

            migrationBuilder.DropTable(
                name: "grade_import_batches");

            migrationBuilder.DropTable(
                name: "student_movements");

            migrationBuilder.DropTable(
                name: "teachers");

            migrationBuilder.DropTable(
                name: "education_subjects");

            migrationBuilder.DropTable(
                name: "students");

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
