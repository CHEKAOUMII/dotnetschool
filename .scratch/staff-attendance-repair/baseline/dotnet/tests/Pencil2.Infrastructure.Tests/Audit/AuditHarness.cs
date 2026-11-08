// Step-1 audit harness: normalized DISTINCT passes (A3/A4/A5/A7 case variants),
// A4 collision re-run, A5 level-derivation coverage, and policy-record helpers.
// Works over exported values only; never opens a database connection.
// Normalization goes exclusively through the pinned C1 contract
// (Pencil2.Domain.Lookups.LookupNormalizer).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Pencil2.Domain.Lookups;

namespace Pencil2.Infrastructure.Tests.Audit;

public enum PolicyDecision
{
    Map,
    Alias,
    Quarantine,
    Reject,
}

public sealed record CoverageResult(
    int Total,
    int NullOrEmpty,
    int ExactHits,
    int NormalizedOnlyHits,
    IReadOnlyList<string> Unmatched,
    IReadOnlyList<(string Observed, string MatchedCatalog)> NormalizedMatches)
{
    public int Comparable => Total - NullOrEmpty;

    public double CoveragePercent =>
        Comparable == 0 ? 100.0 : 100.0 * (ExactHits + NormalizedOnlyHits) / Comparable;
}

public sealed record AliasCollision(
    string NormalizedAlias,
    IReadOnlyList<string> CanonicalIds,
    IReadOnlyList<string> RawAliases);

public sealed record DerivationCoverage(
    int Total,
    int Excluded,
    int Derived,
    IReadOnlyList<(string? Section, string? Level)> Underived)
{
    public double Percent =>
        Total - Excluded == 0 ? 100.0 : 100.0 * Derived / (Total - Excluded);
}

public sealed record ColumnPolicy(
    string Column,
    PolicyDecision Decision,
    long NullCycleCount,
    long MismatchCount,
    double? CoveragePercent,
    string Notes);

public static partial class AuditHarness
{
    [GeneratedRegex("^-- == ([A-Za-z0-9-]+) ==$")]
    private static partial Regex MarkerPattern();

    // A3/A7 case-variant pass: exact hits, normalized-only hits (alias
    // candidates), and true mismatches. NULL/empty observed values are
    // counted separately (A1's domain) and excluded from coverage.
    public static CoverageResult NormalizedCoverage(
        IEnumerable<string?> observed, IEnumerable<string> catalog)
    {
        HashSet<string> catalogSet = new(catalog);
        Dictionary<string, string> normalizedCatalog = new();
        foreach (string code in catalogSet)
        {
            normalizedCatalog.TryAdd(LookupNormalizer.Normalize(code), code);
        }

        int nullOrEmpty = 0;
        int exact = 0;
        int normalizedOnly = 0;
        List<string> unmatched = new();
        List<(string Observed, string MatchedCatalog)> matches = new();
        int total = 0;
        foreach (string? raw in observed)
        {
            total++;
            if (string.IsNullOrWhiteSpace(raw))
            {
                nullOrEmpty++;
                continue;
            }
            if (catalogSet.Contains(raw))
            {
                exact++;
                continue;
            }
            if (normalizedCatalog.TryGetValue(LookupNormalizer.Normalize(raw), out string? hit))
            {
                normalizedOnly++;
                matches.Add((raw, hit));
            }
            else
            {
                unmatched.Add(raw);
            }
        }

        return new CoverageResult(total, nullOrEmpty, exact, normalizedOnly, unmatched, matches);
    }

    // A4 re-run through the step-0 normalizer: regroup raw (alias, canonical)
    // pairs by normalized alias; groups pointing at 2+ canonicals collide.
    public static IReadOnlyList<AliasCollision> FindAliasCollisions(
        IEnumerable<(string Alias, string CanonicalId)> rows)
    {
        return rows
            .GroupBy(r => LookupNormalizer.Normalize(r.Alias))
            .Where(g => g.Select(r => r.CanonicalId).Distinct().Count() > 1)
            .Select(g => new AliasCollision(
                g.Key,
                g.Select(r => r.CanonicalId).Distinct().Order().ToList(),
                g.Select(r => r.Alias).Distinct().Order().ToList()))
            .OrderBy(c => c.NormalizedAlias)
            .ToList();
    }

    // A4 acceptance: every collision dispositioned — the policy maps each to
    // a decision (null = unresolved). True only when none are unresolved.
    public static bool NoUnresolvedCollisions(
        IEnumerable<AliasCollision> collisions,
        Func<AliasCollision, PolicyDecision?> policy)
    {
        foreach (AliasCollision collision in collisions)
        {
            if (policy(collision) is null)
            {
                return false;
            }
        }
        return true;
    }

    // A5 harness over a DISTINCT (section, level) export: % of rows whose
    // level the section matchers derive. Rows with NULL/empty section or
    // level are excluded from the denominator and reported separately.
    public static DerivationCoverage LevelDerivationCoverage(
        IEnumerable<(string? Section, string? Level)> pairs,
        Func<string?, string?> deriveLevel)
    {
        int total = 0;
        int excluded = 0;
        int derived = 0;
        List<(string? Section, string? Level)> underived = new();
        foreach ((string? section, string? level) in pairs)
        {
            total++;
            if (string.IsNullOrWhiteSpace(section) || string.IsNullOrWhiteSpace(level))
            {
                excluded++;
                continue;
            }
            string? guess = deriveLevel(section);
            if (guess is not null
                && LookupNormalizer.Normalize(guess) == LookupNormalizer.Normalize(level))
            {
                derived++;
            }
            else
            {
                underived.Add((section, level));
            }
        }

        return new DerivationCoverage(total, excluded, derived, underived);
    }

    // Policy template output: per-column decision record. NULL-cycle and
    // mismatch counts stay in separate columns by construction.
    public static string RenderPolicyTable(IEnumerable<ColumnPolicy> policies)
    {
        StringBuilder sb = new();
        sb.AppendLine("| Column | Decision | NULL-cycle (A2) | Mismatches (A3/A7) | Coverage % | Notes |");
        sb.AppendLine("| ------ | -------- | --------------- | ------------------ | ---------- | ----- |");
        foreach (ColumnPolicy p in policies)
        {
            sb.Append("| ").Append(p.Column).Append(" | ").Append(p.Decision)
                .Append(" | ").Append(p.NullCycleCount).Append(" | ").Append(p.MismatchCount)
                .Append(" | ").Append(p.CoveragePercent?.ToString("F1", CultureInfo.InvariantCulture) ?? "n/a")
                .Append(" | ").Append(p.Notes).AppendLine(" |");
        }
        return sb.ToString();
    }

    // Splits a kit .sql file into runnable blocks on `-- == <ID> ==` markers.
    public static IReadOnlyDictionary<string, string> LoadAuditBlocks(string sqlPath)
    {
        Dictionary<string, List<string>> blocks = new();
        string? current = null;
        foreach (string line in File.ReadLines(sqlPath))
        {
            string trimmed = line.Trim();
            Match marker = MarkerPattern().Match(trimmed);
            if (marker.Success)
            {
                current = marker.Groups[1].Value;
                blocks[current] = new List<string>();
            }
            else if (current is not null)
            {
                blocks[current].Add(line);
            }
        }

        return blocks.ToDictionary(
            kvp => kvp.Key, kvp => string.Join(Environment.NewLine, kvp.Value));
    }
}
