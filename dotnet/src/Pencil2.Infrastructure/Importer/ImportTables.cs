using Pencil2.Domain.Grading;

namespace Pencil2.Infrastructure.Importer;

/// <summary>
/// Canonical import table order (parents before children) and the DROP
/// whitelist per §7. Refined by P0.3/P0.19; step 2a fixed the names to the real
/// legacy schema (schema.final.sql) and added every lookup table. Unknown source
/// tables are skipped with a reject entry, never silently copied.
/// </summary>
public static class ImportTables
{
    /// <summary>
    /// Tables copied in order. FK children always come after parents. Entries that
    /// exist only in the target model (cycles, stream_master, section_aliases) are
    /// position markers: a source without them simply skips them.
    /// </summary>
    public static readonly IReadOnlyList<string> OrderedTables = new[]
    {
        // Lookup masters (step 2a): parents before children.
        "cycles", // canonical master; target-only unless a source carries it
        "institution_cycles", // legacy source, renamed to cycles on write
        "education_levels",
        "education_subjects",
        "stream_master", // target-only (new master)
        "level_aliases",
        "subject_aliases",
        "sections",
        "section_aliases", // target-only (new; lookup-time resolution)
        // Identity / access / singletons.
        "users",
        "user_cycle_access",
        "page_role_access",
        "page_visibility",
        "school_identity",
        "institution_config",
        "app_meta",
        "settings",
        // Staff.
        "teachers",
        "teacher_absences",
        "teacher_cycle_affiliations",
        "teacher_teaching_assignments",
        "teacher_aliases",
        // Stage rules.
        "stage_rule_sets",
        "cycle_profiles",
        "cycle_profile_assignments",
        "subject_coefficients",
        "subject_weight_rules",
        "exam_count_rules",
        // Students + children.
        "students",
        "student_files",
        "student_movements",
        "student_profile_data",
        "student_profile_data_v2",
        "student_risk_snapshot",
        "student_orientation",
        "student_stage_transitions",
        // Assessment.
        "grades",
        "absences",
        "correspondence",
        "exams",
        "exam_rooms",
        "exam_proctors",
        "exam_attendance",
        "exam_invitations",
        "exam_config_data",
        "tests",
        // Operations.
        "timetable_data", // Preserve cycle_code and canonicalize its legacy short values.
        "inspectors",
        "staff_attendance",
        "compensation_tracking",
        "support_sessions",
        "school_events",
        "system_tags",
        "system_tags_v3",
        "name_aliases",
        "notifications",
        "system_logs",
    };

    /// <summary>Source tables that must never be imported (§7 DROP set). support_sessions
    /// left the set (Q7): the performance page reads it from the imported copy.</summary>
    public static readonly IReadOnlySet<string> DropTables = new HashSet<string>(StringComparer.Ordinal)
    {
        "sync_outbox", "sync_id_map", "sync_config", "sync_pull_state",
        "sync_quarantine", "sync_snapshots", "sync_conflicts",
        "owner_sync_outbox", "owner_sync_state",
        "licenses", "license_activations", "linked_devices", "device_otp",
        "schema_migrations",
        "students_new", "student_movements_quarantine",
        "login_attempts",
    };

    /// <summary>True when a table name matches the DROP set (incl. sync_/license_ prefixes).</summary>
    public static bool IsDropped(string table) =>
        DropTables.Contains(table)
        || table.StartsWith("sync_", StringComparison.Ordinal)
        || table.StartsWith("owner_sync_", StringComparison.Ordinal)
        || table.StartsWith("license", StringComparison.Ordinal);

    /// <summary>
    /// Source-to-target table renames (step-2a cycles decision: ADOPT rows, new
    /// name). The legacy institution_cycles rows migrate into the cycles master;
    /// seed_profile_version_hint and the surrogate id do not carry over (profile
    /// bindings live in cycle_profile_assignments). system_tags_v3 is the transient
    /// name the legacy 2026-04 tags migration uses before renaming the table back
    /// to system_tags; older sources carrying it write the same v3-shaped columns.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> TargetTableOverrides =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["institution_cycles"] = "cycles",
            ["system_tags_v3"] = "system_tags",
            ["student_profile_data_v2"] = "student_profile_data",
        };

    /// <summary>Source-to-target column renames, keyed by (source table, source column).</summary>
    public static readonly IReadOnlyDictionary<(string Table, string Column), string> TargetColumnOverrides =
        new Dictionary<(string Table, string Column), string>
        {
            [("institution_cycles", "cycle_code")] = "code",
        };

    /// <summary>Target table for a source table (identity when no rename applies).</summary>
    public static string TargetTableFor(string sourceTable) =>
        TargetTableOverrides.TryGetValue(sourceTable, out string? target) ? target : sourceTable;

    /// <summary>Target column for a source column (identity when no rename applies).</summary>
    public static string TargetColumnFor(string sourceTable, string sourceColumn) =>
        TargetColumnOverrides.TryGetValue((sourceTable, sourceColumn), out string? target)
            ? target
            : sourceColumn;

    /// <summary>
    /// Maps the short cycle codes stored by legacy timetable_data rows to the
    /// canonical codes used by the current model. A missing/blank code becomes the
    /// legacy Electron default (qualifiant), because the target column is NOT NULL
    /// and an empty cycle would hide the row from every cycle-scoped reader. Unknown
    /// custom codes are retained after trimming.
    /// </summary>
    public static string MapLegacyCycleCode(string? cycleCode)
    {
        if (string.IsNullOrWhiteSpace(cycleCode))
        {
            return CycleCodes.Qualifiant;
        }

        string trimmed = cycleCode.Trim();
        return trimmed.ToLowerInvariant() switch
        {
            "qual" or "qualifiant" or CycleCodes.Qualifiant => CycleCodes.Qualifiant,
            "coll" or "collegial" or CycleCodes.Collegial => CycleCodes.Collegial,
            "primary" or "primaire" => CycleCodes.Primary,
            _ => trimmed,
        };
    }

    /// <summary>
    /// Columns treated as timestamps per table (P0.19 refines this list).
    /// <c>*</c> is the fallback rule for any column named created_at/updated_at.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlySet<string>> TimestampColumns =
        new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal)
        {
            ["*"] = new HashSet<string>(StringComparer.Ordinal)
            {
                "created_at", "updated_at", "deleted_at",
            },
        };

    public static bool IsTimestampColumn(string table, string column)
    {
        if (TimestampColumns.TryGetValue(table, out var cols) && cols.Contains(column))
        {
            return true;
        }

        return TimestampColumns["*"].Contains(column);
    }
}
