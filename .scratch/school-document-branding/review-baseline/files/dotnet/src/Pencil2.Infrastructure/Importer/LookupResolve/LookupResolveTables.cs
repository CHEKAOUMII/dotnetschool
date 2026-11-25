// Step 2b: importer phase split + lookup-bound column registry (contract C5).
// Lookup/section/alias tables load first; the resolve stage runs; then child rows.
// Bound columns are rewritten in place by the stage: entity columns load NULL plus
// an unresolved_reference row on failure; fact-critical columns quarantine the row.
namespace Pencil2.Infrastructure.Importer.LookupResolve;

/// <summary>Lookup dimensions the resolve stage understands.</summary>
public static class LookupKinds
{
    public const string Section = "section";
    public const string Level = "level";
    public const string Subject = "subject";
    public const string Cycle = "cycle";
    public const string Stream = "stream";

    /// <summary>
    /// Alias catalog only (migration + worklist + ambiguity counting). No child-row
    /// column binds teacher names today; the timetable feed resolves teachers via
    /// M7 TeacherKeyResolver until the parent wires this kind into a row binding.
    /// </summary>
    public const string Teacher = "teacher";
}

/// <summary>One lookup-bound column: its dimension + whether failure quarantines the row.</summary>
public sealed record BoundColumn(string Column, string Lookup, bool FactCritical);

public static class LookupResolveTables
{
    /// <summary>
    /// Tables that must load before the resolve stage runs. The hook fires at the
    /// first ordered table outside this set (C5). Catalog reads come from the
    /// source connection, so alias tables ordered later (teacher_aliases,
    /// name_aliases) are still fully visible to the stage.
    /// </summary>
    public static readonly IReadOnlySet<string> LookupPhaseTables = new HashSet<string>(StringComparer.Ordinal)
    {
        "cycles", "institution_cycles",
        "education_levels", "education_subjects", "sections", "stream_master",
        "level_aliases", "subject_aliases", "teacher_aliases", "section_aliases", "name_aliases",
        "cycle_profiles", "cycle_profile_assignments", "stage_rule_sets",
        "teachers",
    };

    public static bool IsLookupPhase(string table) => LookupPhaseTables.Contains(table);

    /// <summary>
    /// Lookup-bound columns per child table. grades.(section, level) stay bound as
    /// non-critical context (open decision in §4: same FK treatment or drop).
    /// </summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlyList<BoundColumn>> BoundColumns =
        new Dictionary<string, IReadOnlyList<BoundColumn>>(StringComparer.Ordinal)
        {
            ["students"] =
            [
                new("section", LookupKinds.Section, false),
                new("level", LookupKinds.Level, false),
                new("cycle_code", LookupKinds.Cycle, false),
            ],
            ["sections"] =
            [
                new("level_code", LookupKinds.Level, false),
                new("stream_code", LookupKinds.Stream, false),
                new("cycle_code", LookupKinds.Cycle, false),
            ],
            ["subject_aliases"] =
            [
                // Legacy global shape has no cycle_code: NULL-cycle rows quarantine
                // at the target (cycle_code is NOT NULL there) and the post-copy
                // migration writes the policy-mapped per-cycle rows instead.
                // Already-scoped rows carry a value and pass through untouched.
                new("cycle_code", LookupKinds.Cycle, false),
            ],
            ["grades"] =
            [
                new("subject", LookupKinds.Subject, true),
                new("section", LookupKinds.Section, false),
                new("level", LookupKinds.Level, false),
                new("cycle_code", LookupKinds.Cycle, false),
            ],
            ["teacher_teaching_assignments"] =
            [
                new("level_code", LookupKinds.Level, true),
                new("section", LookupKinds.Section, true),
                new("subject_code", LookupKinds.Subject, true),
                new("cycle_code", LookupKinds.Cycle, false),
            ],
            ["subject_coefficients"] =
            [
                new("level_code", LookupKinds.Level, true),
                new("stream_code", LookupKinds.Stream, true),
                new("subject_code", LookupKinds.Subject, true),
                new("cycle_code", LookupKinds.Cycle, false),
            ],
            ["exam_count_rules"] =
            [
                new("level_code", LookupKinds.Level, true),
                new("subject_code", LookupKinds.Subject, true),
                new("cycle_code", LookupKinds.Cycle, false),
            ],
            ["subject_weight_rules"] =
            [
                new("subject_code", LookupKinds.Subject, true),
                new("cycle_code", LookupKinds.Cycle, false),
            ],
            ["correspondence"] = [new("cycle_code", LookupKinds.Cycle, false)],
            ["exams"] = [new("cycle_code", LookupKinds.Cycle, false)],
            ["student_files"] = [new("cycle_code", LookupKinds.Cycle, false)],
            ["student_movements"] =
            [
                new("cycle_code", LookupKinds.Cycle, false),
                new("from_section", LookupKinds.Section, false),
                new("to_section", LookupKinds.Section, false),
            ],
            ["student_profile_data"] = [new("cycle_code", LookupKinds.Cycle, false)],
            ["tests"] = [new("cycle_code", LookupKinds.Cycle, false)],
        };

    public static bool IsBoundTable(string table) => BoundColumns.ContainsKey(table);
}
