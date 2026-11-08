// Step 2b: policy-driven configuration input. The step-1 agent runs concurrently,
// so policy arrives as CONFIG (defaults encode doc §4), never as a precondition.
// Vocabulary matches docs/audits/policy-template.md: map / quarantine / reject.
namespace Pencil2.Infrastructure.Importer.LookupResolve;

/// <summary>
/// Per-column failure policy. Map (default for entity columns): load NULL plus an
/// unresolved_reference row. Quarantine (default for fact-critical columns, always
/// for ambiguity): skip the row with a provenance reject. Reject: refuse the row.
/// </summary>
public enum LookupColumnPolicy
{
    Map,
    Quarantine,
    Reject,
}

/// <summary>Explicit extra section alias seed: (cycle, raw alias) → section code.</summary>
public sealed record SectionAliasSeed(string CycleCode, string RawAlias, string SectionCode);

public sealed record LookupResolvePolicy
{
    public static LookupResolvePolicy Default { get; } = new LookupResolvePolicy();

    /// <summary>
    /// Per "table.column" override. Absent = Map for entity columns, Quarantine
    /// for fact-critical columns (see <see cref="EffectivePolicy"/>).
    /// </summary>
    public IReadOnlyDictionary<string, LookupColumnPolicy> ColumnPolicies { get; init; } =
        new Dictionary<string, LookupColumnPolicy>(StringComparer.Ordinal);

    /// <summary>
    /// Subject alias (C1-normalized) → cycles of observed usage (grades +
    /// assignments per cycle; see SubjectUsageAnalyzer). Legacy global rows with
    /// no entry are unused → reviewed list.
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> SubjectAliasCycles { get; init; } =
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);

    /// <summary>Winning canonical for a colliding level alias: CollisionKey → level_code.</summary>
    public IReadOnlyDictionary<string, string> LevelAliasCollisions { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>Winning canonical for a colliding subject alias: CollisionKey → subject_code.</summary>
    public IReadOnlyDictionary<string, string> SubjectAliasCollisions { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>Winning canonical for a colliding section alias: CollisionKey → section_code.</summary>
    public IReadOnlyDictionary<string, string> SectionAliasCollisions { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>Explicit section_code → level_code backfill map (highest precedence).</summary>
    public IReadOnlyDictionary<string, string> SectionLevelMap { get; init; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// name_aliases entity_type → home alias table ("teacher_aliases",
    /// "section_aliases") or "drop". Types absent here are staged, never executed.
    /// </summary>
    public IReadOnlyDictionary<string, string> NameAliasHomes { get; init; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Explicit extra year-less section aliases (policy resolutions).</summary>
    public IReadOnlyList<SectionAliasSeed> SectionAliasSeeds { get; init; } = [];

    /// <summary>Carry forward re-observed teacher aliases on rollover (default on).</summary>
    public bool TeacherAliasRollover { get; init; } = true;

    /// <summary>
    /// Human-reviewed unresolvables: "table.column" → raw values that map to NULL
    /// with rule "reviewed-drop" (logged in the mapping report, never silent, and
    /// no new unresolved row — the reviewed rejection already stands).
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlySet<string>> ReviewedDrops { get; init; } =
        new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal);

    /// <summary>Collision-map key: "scope\0normalized".</summary>
    public static string CollisionKey(string scope, string normalized) => scope + "\0" + normalized;

    public LookupColumnPolicy EffectivePolicy(string table, BoundColumn bound) =>
        ColumnPolicies.TryGetValue(table + "." + bound.Column, out LookupColumnPolicy policy)
            ? policy
            : bound.FactCritical ? LookupColumnPolicy.Quarantine : LookupColumnPolicy.Map;

    public bool IsReviewedDrop(string table, string column, string rawTrimmed) =>
        ReviewedDrops.TryGetValue(table + "." + column, out IReadOnlySet<string>? raws) && raws.Contains(rawTrimmed);
}
