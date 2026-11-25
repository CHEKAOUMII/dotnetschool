// Step 2a drift test: the import order must name only real tables, and every live
// source table must be ordered or DROP-listed — otherwise real tables fall into
// the unknown-table reject path (or worse, drift silently). The inventory below is
// the 72 reconstructed legacy tables (docs/dotnet-migration/schema.final.sql) plus
// the runtime-created login_attempts (docs/dotnet-migration/mapping.md).

using Microsoft.EntityFrameworkCore;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Importer;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Lookups;

public sealed class ImportDriftTest
{
    /// <summary>Live-source table inventory (72 reconstructed + 1 runtime).</summary>
    public static readonly IReadOnlySet<string> LegacySourceTables = new HashSet<string>(StringComparer.Ordinal)
    {
        "absences", "app_meta", "compensation_tracking", "correspondence",
        "cycle_profile_assignments", "cycle_profiles", "device_otp",
        "education_levels", "education_subjects",
        "exam_attendance", "exam_config_data", "exam_count_rules",
        "exam_invitations", "exam_proctors", "exam_rooms", "exams",
        "grades", "inspectors", "institution_config", "institution_cycles",
        "level_aliases",
        "license_activations", "license_events", "license_plans", "licenses",
        "linked_devices", "name_aliases", "notifications",
        "owner_sync_config", "owner_sync_outbox",
        "page_role_access", "page_visibility",
        "schema_migrations", "school_events", "school_identity",
        "sections", "settings", "staff_attendance",
        "stage_rule_sets", "student_files", "student_movements",
        "student_movements_quarantine", "student_orientation",
        "student_profile_data", "student_profile_data_v2",
        "student_risk_snapshot", "student_stage_transitions",
        "students", "students_new",
        "subject_aliases", "subject_coefficients", "subject_weight_rules",
        "support_sessions",
        "sync_config", "sync_conflicts", "sync_id_map", "sync_outbox",
        "sync_pull_state", "sync_quarantine", "sync_snapshots",
        "system_logs", "system_tags", "system_tags_v3",
        "teacher_absences", "teacher_aliases", "teacher_cycle_affiliations",
        "teacher_teaching_assignments", "teachers",
        "tests", "timetable_data",
        "user_cycle_access", "users",
        "login_attempts",
    };

    /// <summary>Target-only tables: new in step 2a, absent from legacy sources.</summary>
    public static readonly IReadOnlySet<string> NewModelTables = new HashSet<string>(StringComparer.Ordinal)
    {
        "cycles", "stream_master", "section_aliases",
    };

    public static readonly IReadOnlyList<string> LookupTargetTables = new[]
    {
        "cycles", "education_levels", "education_subjects", "sections", "stream_master",
        "level_aliases", "subject_aliases", "teacher_aliases", "section_aliases",
        "cycle_profiles", "cycle_profile_assignments",
        "stage_rule_sets", "subject_coefficients", "exam_count_rules", "subject_weight_rules",
        "rule_change_log",
    };

    [Fact]
    public void InventoryHasExpectedSize()
    {
        Assert.Equal(73, LegacySourceTables.Count);
    }

    [Fact]
    public void EveryOrderedTableIsKnownSourceOrTargetModelTable()
    {
        foreach (string table in ImportTables.OrderedTables)
        {
            Assert.True(
                LegacySourceTables.Contains(table) || NewModelTables.Contains(table),
                $"Ordered table '{table}' is neither a live-source table nor a new-model table.");
        }
    }

    [Fact]
    public void EveryLiveSourceTableIsOrderedOrDropped()
    {
        var ordered = new HashSet<string>(ImportTables.OrderedTables, StringComparer.Ordinal);
        foreach (string table in LegacySourceTables)
        {
            Assert.True(
                ordered.Contains(table) || ImportTables.IsDropped(table),
                $"Live-source table '{table}' is neither ordered nor DROP-listed.");
        }
    }

    [Fact]
    public void OrderedTablesHaveNoDuplicatesAndDisjointFromDrop()
    {
        Assert.Equal(
            ImportTables.OrderedTables.Count,
            new HashSet<string>(ImportTables.OrderedTables, StringComparer.Ordinal).Count);
        foreach (string table in ImportTables.OrderedTables)
        {
            Assert.False(ImportTables.IsDropped(table), $"Ordered table '{table}' is also DROP-listed.");
        }
    }

    [Fact]
    public void PhantomNamesAreGone()
    {
        string[] phantoms =
        [
            "student_cycle", "staff", "daily_reports", // never existed
            "student_profile", "teacher_affiliations", "stage_rules", // renamed to real names
            "subject_weights", "exam_counts", "timetable", "orientation",
            "stage_transitions", "compensation",
        ];
        foreach (string phantom in phantoms)
        {
            Assert.DoesNotContain(phantom, ImportTables.OrderedTables);
        }
    }

    [Fact]
    public void LookupTablesExistInTargetModel()
    {
        using var db = new Pencil2DbContext(
            new DbContextOptionsBuilder<Pencil2DbContext>().UseSqlite("Data Source=:memory:").Options);
        var mapped = new HashSet<string>(
            db.Model.GetEntityTypes().Select(e => e.GetTableName()!),
            StringComparer.Ordinal);
        foreach (string table in LookupTargetTables)
        {
            Assert.Contains(table, mapped);
        }

        // The cycles decision: institution_cycles is replaced as the master table.
        Assert.DoesNotContain("institution_cycles", mapped);
    }

    [Fact]
    public void ParentsComeBeforeChildren()
    {
        (string Parent, string Child)[] pairs =
        [
            ("cycles", "education_levels"),
            ("institution_cycles", "education_levels"),
            ("education_levels", "sections"),
            ("education_subjects", "subject_coefficients"),
            ("stream_master", "sections"),
            ("level_aliases", "sections"), // aliases load before the rows they help resolve
            ("subject_aliases", "sections"),
            ("sections", "section_aliases"),
            ("sections", "students"),
            ("users", "user_cycle_access"),
            ("teachers", "teacher_aliases"),
            ("teachers", "teacher_teaching_assignments"),
            ("teachers", "teacher_cycle_affiliations"),
            ("stage_rule_sets", "subject_coefficients"),
            ("stage_rule_sets", "subject_weight_rules"),
            ("stage_rule_sets", "exam_count_rules"),
            ("stage_rule_sets", "cycle_profile_assignments"),
            ("cycle_profiles", "cycle_profile_assignments"),
            ("students", "student_files"),
            ("students", "student_movements"),
            ("students", "student_profile_data"),
            ("students", "student_orientation"),
            ("exams", "exam_proctors"),
        ];
        foreach ((string parent, string child) in pairs)
        {
            int parentIndex = ImportTables.OrderedTables.ToList().IndexOf(parent);
            int childIndex = ImportTables.OrderedTables.ToList().IndexOf(child);
            Assert.True(parentIndex >= 0, $"Parent '{parent}' is not ordered.");
            Assert.True(childIndex >= 0, $"Child '{child}' is not ordered.");
            Assert.True(parentIndex < childIndex, $"'{parent}' must come before '{child}'.");
        }
    }

    [Fact]
    public void CyclesRenameIsPinned()
    {
        Assert.Equal("cycles", ImportTables.TargetTableFor("institution_cycles"));
        Assert.Equal("code", ImportTables.TargetColumnFor("institution_cycles", "cycle_code"));
        Assert.Equal("students", ImportTables.TargetTableFor("students"));
        Assert.Equal("code", ImportTables.TargetColumnFor("students", "code"));
    }
}
