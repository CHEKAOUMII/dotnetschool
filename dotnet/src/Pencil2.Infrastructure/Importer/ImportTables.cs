namespace Pencil2.Infrastructure.Importer;

/// <summary>
/// Canonical import table order (parents before children) and the DROP
/// whitelist per §7. Refined by P0.3/P0.19; unknown source tables are
/// skipped with a reject entry, never silently copied.
/// </summary>
public static class ImportTables
{
    /// <summary>Tables copied in order. FK children always come after parents.</summary>
    public static readonly IReadOnlyList<string> OrderedTables = new[]
    {
        "cycles",
        "users",
        "user_cycle_access",
        "page_role_access",
        "school_identity",
        "students",
        "student_cycle",
        "student_movements",
        "student_files",
        "student_profile",
        "absences",
        "correspondence",
        "teachers",
        "teacher_affiliations",
        "teacher_absences",
        "staff",
        "staff_attendance",
        "inspectors",
        "stage_rules",
        "subject_coefficients",
        "subject_weights",
        "exam_counts",
        "grades",
        "exams",
        "timetable",
        "orientation",
        "stage_transitions",
        "school_events",
        "system_tags",
        "notifications",
        "compensation",
        "daily_reports",
        "system_logs",
    };

    /// <summary>Source tables that must never be imported (§7 DROP set).</summary>
    public static readonly IReadOnlySet<string> DropTables = new HashSet<string>(StringComparer.Ordinal)
    {
        "sync_outbox", "sync_id_map", "sync_config", "sync_pull_state",
        "sync_quarantine", "sync_snapshots", "sync_conflicts",
        "owner_sync_outbox", "owner_sync_state",
        "licenses", "license_activations", "linked_devices", "device_otp",
        "support_sessions", "schema_migrations",
        "students_new", "student_movements_quarantine",
    };

    /// <summary>True when a table name matches the DROP set (incl. sync_/license_ prefixes).</summary>
    public static bool IsDropped(string table) =>
        DropTables.Contains(table)
        || table.StartsWith("sync_", StringComparison.Ordinal)
        || table.StartsWith("owner_sync_", StringComparison.Ordinal)
        || table.StartsWith("license", StringComparison.Ordinal);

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
