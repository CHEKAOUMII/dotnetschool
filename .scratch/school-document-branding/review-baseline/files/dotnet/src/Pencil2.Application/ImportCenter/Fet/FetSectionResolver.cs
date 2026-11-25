using System.Globalization;
using System.Text;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.Staff;
using Pencil2.Domain.Lookups;

namespace Pencil2.Application.ImportCenter.Fet;

/// <summary>
/// Resolves source FET class/section names against canonical institution sections for a school year and cycle.
/// Respects fail-closed matching: only unique exact matches or previously confirmed annual mappings resolve automatically.
/// Year-less aliases and similarity scoring produce suggestions for explicit review.
/// </summary>
public static class FetSectionResolver
{
    private const double HighConfidenceThreshold = 0.75;
    private const double MinimumConfidenceThreshold = 0.60;
    private const double DominantScoreMargin = 0.15;

    public static FetSectionResolution Resolve(
        string sourceName,
        IReadOnlyList<Section> canonicalSections,
        IReadOnlyList<SectionAlias>? aliases = null,
        IReadOnlyList<FetSectionMapping>? confirmedMappings = null)
    {
        string rawSource = (sourceName ?? string.Empty).Trim();
        if (rawSource.Length == 0)
        {
            return new FetSectionResolution(string.Empty, null, "unmatched", null, []);
        }

        string baseName = FetSectionNames.ExtractBaseClassName(rawSource);
        if (baseName.Length == 0)
        {
            baseName = rawSource;
        }

        List<Section> activeSections = (canonicalSections ?? [])
            .Where(s => s.IsActive && !string.IsNullOrWhiteSpace(s.SectionCode))
            .GroupBy(s => s.SectionCode, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .ToList();

        var activeByCode = activeSections.ToDictionary(
            s => s.SectionCode,
            StringComparer.OrdinalIgnoreCase);

        // 1. Previously confirmed annual mapping for this (year, cycle)
        if (confirmedMappings is not null)
        {
            string[] targets = confirmedMappings.Where(m =>
                string.Equals(m.SourceName, rawSource, StringComparison.OrdinalIgnoreCase)
                || string.Equals(m.SourceName, baseName, StringComparison.OrdinalIgnoreCase))
                .Select(m => m.SectionCode)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            if (targets.Length > 1)
            {
                return new FetSectionResolution(
                    rawSource, null, "ambiguous", null,
                    targets.Where(activeByCode.ContainsKey)
                        .Select(code => activeByCode[code].SectionCode)
                        .Order(StringComparer.OrdinalIgnoreCase).ToArray());
            }

            if (targets.Length == 1 && activeByCode.TryGetValue(targets[0], out Section? targetSection))
            {
                return new FetSectionResolution(
                    rawSource,
                    targetSection.SectionCode,
                    "confirmed",
                    null,
                    [targetSection.SectionCode]);
            }
        }

        // 2. Exact match against canonical section code, raw name, or normalized name
        List<Section> literalMatches = activeSections
            .Where(s =>
                string.Equals(s.SectionCode, baseName, StringComparison.OrdinalIgnoreCase)
                || string.Equals(s.RawName, baseName, StringComparison.OrdinalIgnoreCase))
            .DistinctBy(s => s.SectionCode, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (literalMatches.Count == 1)
        {
            return new FetSectionResolution(
                rawSource,
                literalMatches[0].SectionCode,
                "exact",
                null,
                [literalMatches[0].SectionCode]);
        }

        string normalizedBase = NormalizeKey(baseName);
        List<Section> exactMatches = activeSections
            .Where(s =>
                string.Equals(s.SectionCode, baseName, StringComparison.OrdinalIgnoreCase)
                || string.Equals(s.RawName, baseName, StringComparison.OrdinalIgnoreCase)
                || string.Equals(NormalizeKey(s.SectionCode), normalizedBase, StringComparison.Ordinal)
                || string.Equals(NormalizeKey(s.RawName), normalizedBase, StringComparison.Ordinal)
                || (!string.IsNullOrWhiteSpace(s.NormalizedName) && string.Equals(NormalizeKey(s.NormalizedName), normalizedBase, StringComparison.Ordinal)))
            .DistinctBy(s => s.SectionCode, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (exactMatches.Count == 1)
        {
            return new FetSectionResolution(
                rawSource,
                exactMatches[0].SectionCode,
                "exact",
                null,
                [exactMatches[0].SectionCode]);
        }

        if (exactMatches.Count > 1)
        {
            return new FetSectionResolution(
                rawSource,
                null,
                "ambiguous",
                null,
                exactMatches.Select(s => s.SectionCode).Order(StringComparer.OrdinalIgnoreCase).ToArray());
        }

        // 3. Year-less section alias suggestion (never auto-confirmed across years)
        if (aliases is not null)
        {
            SectionAlias? alias = aliases.FirstOrDefault(a =>
                string.Equals(NormalizeKey(a.NormalizedAlias), normalizedBase, StringComparison.Ordinal)
                || string.Equals(NormalizeKey(a.RawAlias ?? string.Empty), normalizedBase, StringComparison.Ordinal)
                || string.Equals(a.RawAlias, baseName, StringComparison.OrdinalIgnoreCase));

            if (alias is not null && activeByCode.TryGetValue(alias.SectionCode, out Section? aliasTarget))
            {
                return new FetSectionResolution(
                    rawSource,
                    null,
                    "alias-suggested",
                    aliasTarget.SectionCode,
                    [aliasTarget.SectionCode]);
            }
        }

        // 4. Similarity suggestion ranking
        var scored = new List<(Section Section, double Score)>();
        foreach (Section section in activeSections)
        {
            double codeScore = ArabicNameSimilarity.Score(baseName, section.SectionCode);
            double nameScore = ArabicNameSimilarity.Score(baseName, section.RawName);
            double maxScore = Math.Max(codeScore, nameScore);

            if (maxScore >= MinimumConfidenceThreshold)
            {
                scored.Add((section, maxScore));
            }
        }

        scored.Sort((a, b) =>
        {
            int cmp = b.Score.CompareTo(a.Score);
            return cmp != 0 ? cmp : string.Compare(a.Section.SectionCode, b.Section.SectionCode, StringComparison.OrdinalIgnoreCase);
        });

        if (scored.Count > 0)
        {
            double topScore = scored[0].Score;
            if (topScore >= HighConfidenceThreshold)
            {
                if (scored.Count == 1 || (topScore - scored[1].Score >= DominantScoreMargin))
                {
                    return new FetSectionResolution(
                        rawSource,
                        null,
                        "suggested",
                        scored[0].Section.SectionCode,
                        scored.Select(s => s.Section.SectionCode).ToArray());
                }
            }

            return new FetSectionResolution(
                rawSource,
                null,
                "ambiguous",
                null,
                scored.Select(s => s.Section.SectionCode).ToArray());
        }

        return new FetSectionResolution(
            rawSource,
            null,
            "unmatched",
            null,
            []);
    }

    private static string NormalizeKey(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        string latin = ImportNormalizer.ToLatinDigits(value).Trim();
        if (latin.Length == 0)
        {
            return string.Empty;
        }

        StringBuilder sb = new(latin.Length);
        int i = 0;
        while (i < latin.Length)
        {
            if (latin[i] >= '0' && latin[i] <= '9')
            {
                sb.Append(latin[i]);
                i++;
            }
            else
            {
                int start = i;
                while (i < latin.Length && !(latin[i] >= '0' && latin[i] <= '9'))
                {
                    i++;
                }

                string chunk = latin[start..i];
                string normalizedChunk = ArabicNameSimilarity.Normalize(chunk)
                    .Replace("-", string.Empty, StringComparison.Ordinal)
                    .Replace("_", string.Empty, StringComparison.Ordinal)
                    .Replace("/", string.Empty, StringComparison.Ordinal)
                    .Replace(" ", string.Empty, StringComparison.Ordinal);
                sb.Append(normalizedChunk);
            }
        }

        return sb.ToString();
    }
}
