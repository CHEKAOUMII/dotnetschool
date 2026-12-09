using Pencil2.Application.Levels;
using Pencil2.Domain.Grading;

namespace Pencil2.Application.ImportCenter.Ppr;

/// <summary>
/// Parsed PPR cycle codes. <see cref="Mapped"/> holds canonical codes produced
/// by <see cref="PprCycleMap.TryMap"/>; <see cref="Unmapped"/> holds trimmed
/// <c>cycle_codes</c> tokens with no known mapping (they may still be
/// configured institution codes); <see cref="Unknown"/> holds tokens the
/// reader already classified as unknown ministry codes.
/// </summary>
public sealed record PprCycleCodes(
    IReadOnlyList<string> Mapped,
    IReadOnlyList<string> Unmapped,
    IReadOnlyList<string> Unknown);

/// <summary>
/// The single PPR cycle-code map shared by the XML reader, the preview
/// validator, and the committer. Ministry aliases and canonical codes map to
/// the canonical <see cref="CycleCodes"/> values; anything else returns null
/// and is left to each caller's unknown/configured-code handling.
/// </summary>
public static class PprCycleMap
{
    public static string? TryMap(string? rawCycleCode) =>
        rawCycleCode?.Trim() switch
        {
            "00" or "10" => CycleCodes.Primary,
            _ => EducationCycles.CanonicalizeCycleCode(rawCycleCode),
        };

    /// <summary>
    /// Splits a row's cycle fields for preview diagnostics: ministry aliases
    /// become canonical codes, other <c>cycle_codes</c> tokens stay unmapped,
    /// and <c>unknown_cycle_codes</c> tokens stay unknown.
    /// </summary>
    public static PprCycleCodes Parse(string? cycleCodes, string? unknownCycleCodes)
    {
        var mapped = new List<string>();
        var unmapped = new List<string>();
        foreach (string token in SplitCodes(cycleCodes))
        {
            string? mappedCode = TryMap(token);
            AddDistinct(mappedCode is null ? unmapped : mapped, mappedCode ?? token);
        }

        var unknown = new List<string>();
        foreach (string token in SplitCodes(unknownCycleCodes))
        {
            AddDistinct(unknown, token);
        }

        return new PprCycleCodes(mapped, unmapped, unknown);
    }

    /// <summary>
    /// Commit-time candidates: known ministry aliases normalize to canonical
    /// codes, while unmapped tokens pass through trimmed so configured
    /// institution codes (checked against the institution cycle list by the
    /// caller) keep working.
    /// </summary>
    public static IReadOnlyList<string> ParseCandidates(string? cycleCodes)
    {
        var candidates = new List<string>();
        foreach (string token in SplitCodes(cycleCodes))
        {
            AddDistinct(candidates, TryMap(token) ?? token);
        }

        return candidates;
    }

    private static List<string> SplitCodes(string? codes) =>
        string.IsNullOrWhiteSpace(codes)
            ? new List<string>()
            : codes.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(code => code.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

    private static void AddDistinct(List<string> codes, string code)
    {
        if (!codes.Contains(code, StringComparer.OrdinalIgnoreCase))
        {
            codes.Add(code);
        }
    }
}
