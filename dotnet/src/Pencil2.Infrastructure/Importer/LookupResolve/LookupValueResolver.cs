// Step 2b: exact → alias → normalized auto-apply over the existing NameResolver
// pipeline (consumed as-is; ResolveWithAliases first-match-wins is NOT used —
// ambiguity is enforced here by counting candidates). Fuzzy NEVER auto-applies:
// it yields a suggestion-only unresolved row. Cycles resolve exact-only, with
// NULL-cycle inference from section/level; explicit unknown cycles are reviewed.
using System.Globalization;
using Pencil2.Application.Aliases;
using Pencil2.Application.Levels;
using Pencil2.Domain.Lookups;

namespace Pencil2.Infrastructure.Importer.LookupResolve;

/// <summary>Mapping-report rule names emitted by <see cref="LookupValueResolver"/>.</summary>
public static class LookupRules
{
    public const string Exact = "exact";
    public const string Alias = "alias";
    public const string NormalizedPrefix = "normalized:";
    public const string EmptyToNull = "empty-to-null";
    public const string Ambiguous = "ambiguous";
    public const string FuzzySuggestion = "fuzzy-suggestion";
    public const string Unmatched = "unmatched";
    public const string NullCycleInferred = "null-cycle-inferred";
    public const string NullCycleReview = "null-cycle-review";
    public const string ReviewedDrop = "reviewed-drop";
    public const string NormalizedCrossCycle = NormalizedPrefix + "cross-cycle";
    public const string NormalizedNoScope = NormalizedPrefix + "no-scope";
}

/// <summary>One resolved cell. Null ResolvedCode with neither flag = entity NULL.</summary>
public sealed record LookupResolution(
    string? ResolvedCode,
    string Rule,
    string? SuggestedCanonical,
    double? Score,
    bool Quarantine,
    bool Reject,
    string? Note);

public sealed class LookupValueResolver
{
    private readonly LookupCatalog _catalog;
    private readonly LookupResolvePolicy _policy;
    private readonly Dictionary<string, NameResolver> _pipelines = new(StringComparer.Ordinal);

    public LookupValueResolver(LookupCatalog catalog, LookupResolvePolicy policy)
    {
        _catalog = catalog;
        _policy = policy;
    }

    /// <param name="scopeCycle">Cycle scoping level/section/stream/subject aliases ("" = unknown).</param>
    public LookupResolution Resolve(
        string table, BoundColumn bound, object? rawCell, IDictionary<string, object?> row, string scopeCycle)
    {
        string? text = LookupSourceReader.ToText(rawCell);
        if (string.Equals(bound.Lookup, LookupKinds.Cycle, StringComparison.Ordinal))
        {
            return ResolveCycle(table, bound, text, row);
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            return EmptyOutcome(table, bound);
        }

        string trimmed = text!.Trim();
        if (_policy.IsReviewedDrop(table, bound.Column, trimmed))
        {
            return new LookupResolution(null, LookupRules.ReviewedDrop, null, null, false, false, null);
        }

        string scope = string.Equals(bound.Lookup, LookupKinds.Teacher, StringComparison.Ordinal)
            ? LookupSourceReader.CellText(row, "school_year") ?? string.Empty
            : scopeCycle ?? string.Empty;

        if (TryExact(bound.Lookup, scope, trimmed, out string canonical))
        {
            return new LookupResolution(canonical, LookupRules.Exact, null, null, false, false, null);
        }

        string normalized = LookupNormalizer.Normalize(trimmed);
        List<string> union = _catalog.AliasCandidates(bound.Lookup, scope, normalized)
            .Concat(_catalog.LabelCandidates(bound.Lookup, scope, normalized))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (union.Count > 1)
        {
            // Ambiguous: one normalized alias, two canonicals — quarantine, never pick.
            string note = "candidates: " + string.Join(", ", union.Take(5));
            return Fail(table, bound, LookupRules.Ambiguous, null, null, note, quarantineWhenMap: true);
        }

        if (_catalog.AliasCandidates(bound.Lookup, scope, normalized).Count == 1)
        {
            return new LookupResolution(union[0], LookupRules.Alias, null, null, false, false, null);
        }

        return ResolveNormalized(table, bound, trimmed, scope);
    }

    private bool TryExact(string kind, string scope, string trimmed, out string canonical)
    {
        if (string.Equals(kind, LookupKinds.Subject, StringComparison.Ordinal)
            || string.Equals(kind, LookupKinds.Cycle, StringComparison.Ordinal)
            || string.Equals(kind, LookupKinds.Teacher, StringComparison.Ordinal))
        {
            return _catalog.TryExactGlobal(kind, trimmed, out canonical);
        }

        return _catalog.TryExactScoped(kind, scope, trimmed, out canonical);
    }

    private LookupResolution ResolveNormalized(string table, BoundColumn bound, string trimmed, string scope)
    {
        if (!_pipelines.TryGetValue(bound.Lookup, out NameResolver? pipeline))
        {
            pipeline = new NameResolver(_catalog.Candidates(bound.Lookup));
            _pipelines[bound.Lookup] = pipeline;
        }

        // Fuzzy is opted in for SUGGESTION-ONLY use: fuzzy verdicts below never
        // auto-apply (they become unresolved rows with a suggestion).
        NameMatch match = pipeline.Resolve(trimmed, allowFuzzy: true);
        if ((string.Equals(match.MatchType, NameMatchTypes.Exact, StringComparison.Ordinal)
                || string.Equals(match.MatchType, NameMatchTypes.Swapped, StringComparison.Ordinal)
                || string.Equals(match.MatchType, NameMatchTypes.Stripped, StringComparison.Ordinal)
                || string.Equals(match.MatchType, NameMatchTypes.Transliterated, StringComparison.Ordinal))
            && match.CandidateId is int index)
        {
            string code = _catalog.CandidateCode(bound.Lookup, index);
            if (code.Length > 0)
            {
                // H25: NameResolver candidates are global, so a normalized name can
                // match a code from another cycle. The exact and alias paths are
                // already scope-isolated; the normalized fallback must be too.
                if (IsScopedKind(bound.Lookup))
                {
                    if (scope.Length == 0)
                    {
                        return Fail(table, bound, LookupRules.NormalizedNoScope, code, match.Confidence,
                            "cycle unknown: normalized auto-apply refused");
                    }

                    if (!_catalog.ScopedCodes(bound.Lookup, scope).Contains(code))
                    {
                        return Fail(table, bound, LookupRules.NormalizedCrossCycle, code, match.Confidence,
                            $"normalized match '{code}' is not in cycle '{scope}'");
                    }
                }

                return new LookupResolution(
                    code, LookupRules.NormalizedPrefix + match.MatchType, null, match.Confidence, false, false, null);
            }
        }

        if (string.Equals(match.MatchType, NameMatchTypes.Fuzzy, StringComparison.Ordinal))
        {
            // Fuzzy never auto-applies: suggestion only (parallel codes like
            // 2BACSM-1/2BACSM-2 score 0.875, above the 0.85 auto-hit).
            (string? suggested, double? score) = TopFuzzy(bound.Lookup, match);
            return Fail(table, bound, LookupRules.FuzzySuggestion, suggested, score, null);
        }

        return Fail(table, bound, LookupRules.Unmatched, null, null, null);
    }

    /// <summary>
    /// Level/section/stream codes are cycle-scoped in the target; subject, cycle
    /// and teacher codes are global.
    /// </summary>
    private static bool IsScopedKind(string kind) =>
        string.Equals(kind, LookupKinds.Level, StringComparison.Ordinal)
        || string.Equals(kind, LookupKinds.Section, StringComparison.Ordinal)
        || string.Equals(kind, LookupKinds.Stream, StringComparison.Ordinal);

    private (string? Suggested, double? Score) TopFuzzy(string kind, NameMatch match)
    {
        if (match.Candidates is { Count: > 0 })
        {
            FuzzyCandidateMatch top = match.Candidates.OrderByDescending(c => c.Confidence).First();
            string code = top.CandidateId is int index ? _catalog.CandidateCode(kind, index) : string.Empty;
            return (code.Length > 0 ? code : top.Name, top.Confidence);
        }

        if (match.CandidateId is int single)
        {
            string code = _catalog.CandidateCode(kind, single);
            return (code.Length > 0 ? code : match.NormalizedName, match.Confidence);
        }

        return (null, null);
    }

    private LookupResolution ResolveCycle(
        string table, BoundColumn bound, string? text, IDictionary<string, object?> row)
    {
        if (!string.IsNullOrWhiteSpace(text))
        {
            string trimmed = text!.Trim();
            if (_policy.IsReviewedDrop(table, bound.Column, trimmed))
            {
                return new LookupResolution(null, LookupRules.ReviewedDrop, null, null, false, false, null);
            }

            if (_catalog.TryExactGlobal(LookupKinds.Cycle, trimmed, out string canonical))
            {
                return new LookupResolution(canonical, LookupRules.Exact, null, null, false, false, null);
            }

            // Explicit unknown cycle: reviewed list — never infer-overwrite a stated value.
            return Fail(table, bound, LookupRules.Unmatched, null, null, null);
        }

        // Empty cycle: backfill from section/level inference, else reviewed list.
        string? section = LookupSourceReader.CellText(row, "section")
            ?? LookupSourceReader.CellText(row, "from_section")
            ?? LookupSourceReader.CellText(row, "to_section");
        string? level = LookupSourceReader.CellText(row, "level") ?? LookupSourceReader.CellText(row, "level_code");
        string? inferred = EducationCycles.InferEducationPlacement(section, level);
        if (inferred is not null && _catalog.IsKnownCycle(inferred))
        {
            return new LookupResolution(inferred, LookupRules.NullCycleInferred, null, null, false, false, null);
        }

        return Fail(table, bound, LookupRules.NullCycleReview, inferred, null,
            section is null && level is null ? "no section/level context" : null);
    }

    private LookupResolution EmptyOutcome(string table, BoundColumn bound)
    {
        // Empty-is-NULL: NULL-preserving, never neutral coercion. Fact-critical
        // empties quarantine (row meaningless); entity empties load NULL silently
        // into the mapping report only (no unresolved row for empty input).
        LookupColumnPolicy policy = _policy.EffectivePolicy(table, bound);
        return policy switch
        {
            LookupColumnPolicy.Reject => new LookupResolution(
                null, LookupRules.EmptyToNull, null, null, false, true, null),
            LookupColumnPolicy.Quarantine => new LookupResolution(
                null, LookupRules.EmptyToNull, null, null, true, false, null),
            _ => new LookupResolution(null, LookupRules.EmptyToNull, null, null, false, false, null),
        };
    }

    private LookupResolution Fail(
        string table, BoundColumn bound, string rule, string? suggested, double? score, string? note,
        bool quarantineWhenMap = false)
    {
        LookupColumnPolicy policy = _policy.EffectivePolicy(table, bound);
        return policy switch
        {
            LookupColumnPolicy.Reject => new LookupResolution(null, rule, suggested, score, false, true, note),
            LookupColumnPolicy.Quarantine => new LookupResolution(null, rule, suggested, score, true, false, note),
            _ => quarantineWhenMap
                ? new LookupResolution(null, rule, suggested, score, true, false, note)
                : new LookupResolution(null, rule, suggested, score, false, false, note),
        };
    }
}
