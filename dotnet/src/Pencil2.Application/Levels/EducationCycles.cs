// Pencil2 — W6 levels engine.
// Cycle inference mirrors js/shared/education/cycles.js (Electron spec, read-only).
using System.Text.RegularExpressions;
using Pencil2.Domain.Grading;

namespace Pencil2.Application.Levels;

/// <summary>Section/level placement input for cycle inference.</summary>
public sealed record EducationPlacement(string? Section, string? Level);

/// <summary>Disposition of one piece of education-cycle evidence.</summary>
public enum EducationCycleEvidenceStatus
{
    Known,
    Unknown,
    Conflict,
}

/// <summary>
/// Normalized education-cycle evidence: exactly one known canonical cycle, no
/// recognized cycle (unknown), or two or more conflicting known cycles.
/// <paramref name="CycleCode"/> is set only for <see cref="EducationCycleEvidenceStatus.Known"/>;
/// <paramref name="CandidateCycles"/> holds the distinct canonical candidates
/// (empty when unknown, one when known, two or more when conflicting).
/// </summary>
public sealed record EducationCycleEvidence(
    string? CycleCode,
    EducationCycleEvidenceStatus Status,
    IReadOnlyList<string> CandidateCycles)
{
    public bool IsKnown => Status == EducationCycleEvidenceStatus.Known;

    public bool IsUnknown => Status == EducationCycleEvidenceStatus.Unknown;

    public bool IsConflict => Status == EducationCycleEvidenceStatus.Conflict;

    public static EducationCycleEvidence Unknown { get; } = new(
        null,
        EducationCycleEvidenceStatus.Unknown,
        Array.Empty<string>());

    /// <summary>Evidence from one already-canonical cycle code; null/unknown codes stay unknown.</summary>
    public static EducationCycleEvidence FromCycle(string? cycleCode)
    {
        string? canonical = EducationCycles.CanonicalizeCycleCode(cycleCode);
        return canonical is null
            ? Unknown
            : new EducationCycleEvidence(
                canonical,
                EducationCycleEvidenceStatus.Known,
                new[] { canonical });
    }
}

/// <summary>
/// Cycle inference from section codes and level labels.
/// Ports inferCycleFromSection, inferCycleFromLevel and inferEducationPlacement.
/// Unknown or conflicting placements return null (fail closed, never guessed).
/// </summary>
public static partial class EducationCycles
{
    private const int UnicodeDashFirst = 0x2010;
    private const int UnicodeDashLast = 0x2015;

    [GeneratedRegex(@"^[123]APIC(?:-|$)")]
    private static partial Regex ApicSection { get; }

    [GeneratedRegex(@"^[1-6]AP(?:-|$)")]
    private static partial Regex PrimarySection { get; }

    [GeneratedRegex(@"^(?:[123]BAC|TCS|TCL)(?:[A-Z0-9-]*|$)")]
    private static partial Regex QualifiantSection { get; }

    [GeneratedRegex(@"^(?:[123]BAC|TCS|TCL)")]
    private static partial Regex QualifiantLevelPrefix { get; }

    [GeneratedRegex(@"(?:الأولى|الثانية|الثالثة)\s*إعدادي")]
    private static partial Regex CollegialLevelName { get; }

    [GeneratedRegex(@"(?:الأولى|الثانية|الثالثة|الرابعة|الخامسة|السادسة)\s*ابتدائي")]
    private static partial Regex PrimaryLevelName { get; }

    [GeneratedRegex(@"باكالوريا|باك|الجذع\s*المشترك")]
    private static partial Regex QualifiantLevelName { get; }

    [GeneratedRegex(@"[\s_]+")]
    private static partial Regex WhitespaceOrUnderscore { get; }

    /// <summary>
    /// Canonicalizes a cycle code or alias (<c>2A</c>/<c>00</c>/<c>10</c>,
    /// <c>collegial</c>/<c>college</c>, <c>qualifiant</c>/<c>qualifying</c>,
    /// <c>primary</c>/<c>primaire</c>, and the canonical constants) to a
    /// <see cref="CycleCodes"/> constant. Anything else returns null (unknown);
    /// callers must not treat an unrecognized code as a guessed cycle. This only
    /// canonicalizes whole codes — it never reads a prefix out of a longer code,
    /// so <c>3APIC</c> is not a <c>3A</c> (qualifiant) code.
    /// </summary>
    public static string? CanonicalizeCycleCode(string? cycleCode)
    {
        if (string.IsNullOrWhiteSpace(cycleCode))
        {
            return null;
        }

        string compact = NormalizePlacementValue(ToLatinDigits(cycleCode))
            .Replace("-", string.Empty, StringComparison.Ordinal);
        return compact switch
        {
            "SECONDARYCOLLEGIAL" or "COLLEGIAL" or "COLLEGIALE" or "COLLEGE" or "2A" => CycleCodes.Collegial,
            "SECONDARYQUALIFIANT" or "QUALIFIANT" or "QUALIFIANTE" or "QUALIFYING" or "SECONDARYQUALIFYING" or "3A" => CycleCodes.Qualifiant,
            "PRIMARY" or "PRIMAIRE" or "00" or "10" => CycleCodes.Primary,
            _ => null,
        };
    }

    /// <summary>
    /// True when both codes canonicalize to the same cycle. When either side is
    /// not a recognized alias, falls back to a case-insensitive text comparison
    /// (preserving the historical roster-policy semantics for stored codes).
    /// </summary>
    public static bool CyclesMatch(string? left, string? right)
    {
        string? leftCanonical = CanonicalizeCycleCode(left);
        string? rightCanonical = CanonicalizeCycleCode(right);
        if (leftCanonical is not null || rightCanonical is not null)
        {
            return leftCanonical is not null
                && rightCanonical is not null
                && string.Equals(leftCanonical, rightCanonical, StringComparison.Ordinal);
        }

        return string.Equals(
            left?.Trim() ?? string.Empty,
            right?.Trim() ?? string.Empty,
            StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Combines independent cycle signals. Zero known candidates is
    /// <see cref="EducationCycleEvidenceStatus.Unknown"/>, one is
    /// <see cref="EducationCycleEvidenceStatus.Known"/>, and two or more is an
    /// explicit <see cref="EducationCycleEvidenceStatus.Conflict"/> — a conflict
    /// is never resolved by picking a side.
    /// </summary>
    public static EducationCycleEvidence CombineEvidence(
        IEnumerable<EducationCycleEvidence> evidences)
    {
        ArgumentNullException.ThrowIfNull(evidences);

        var candidates = new HashSet<string>(StringComparer.Ordinal);
        foreach (EducationCycleEvidence? evidence in evidences)
        {
            if (evidence is null)
            {
                continue;
            }

            foreach (string candidate in evidence.CandidateCycles)
            {
                string? canonical = CanonicalizeCycleCode(candidate);
                if (canonical is not null)
                {
                    candidates.Add(canonical);
                }
            }

            if (evidence.CycleCode is not null)
            {
                string? canonical = CanonicalizeCycleCode(evidence.CycleCode);
                if (canonical is not null)
                {
                    candidates.Add(canonical);
                }
            }
        }

        if (candidates.Count == 0)
        {
            return EducationCycleEvidence.Unknown;
        }

        string[] sorted = candidates.Order(StringComparer.Ordinal).ToArray();
        return candidates.Count == 1
            ? new EducationCycleEvidence(sorted[0], EducationCycleEvidenceStatus.Known, sorted)
            : new EducationCycleEvidence(null, EducationCycleEvidenceStatus.Conflict, sorted);
    }

    /// <summary>Infers the cycle from a section code; null when unrecognized.</summary>
    public static string? InferCycleFromSection(string? section)
    {
        string value = NormalizePlacementValue(section);
        if (value.Length == 0)
        {
            return null;
        }

        // Collegial is matched before primary on purpose: `1APIC` begins with `1AP`,
        // and the anchored `(?:-|$)` suffix alone cannot tell them apart.
        if (ApicSection.IsMatch(value))
        {
            return CycleCodes.Collegial;
        }

        if (PrimarySection.IsMatch(value))
        {
            return CycleCodes.Primary;
        }

        if (QualifiantSection.IsMatch(value))
        {
            return CycleCodes.Qualifiant;
        }

        return null;
    }

    /// <summary>Infers the cycle from a level label (Latin code or Arabic name); null when unrecognized.</summary>
    public static string? InferCycleFromLevel(string? level)
    {
        string raw = level is null ? string.Empty : level.Trim();
        string value = NormalizePlacementValue(level);
        if (value.Length == 0 && raw.Length == 0)
        {
            return null;
        }

        if (ApicSection.IsMatch(value) || CollegialLevelName.IsMatch(raw))
        {
            return CycleCodes.Collegial;
        }

        if (PrimarySection.IsMatch(value) || PrimaryLevelName.IsMatch(raw))
        {
            return CycleCodes.Primary;
        }

        if (QualifiantLevelPrefix.IsMatch(value) || QualifiantLevelName.IsMatch(raw))
        {
            return CycleCodes.Qualifiant;
        }

        return null;
    }

    /// <summary>
    /// Resolves the placement cycle. Agreement wins; a section/level conflict
    /// returns null (never guesses) and either side alone resolves.
    /// </summary>
    public static string? InferEducationPlacement(string? section, string? level)
    {
        string? sectionCycle = InferCycleFromSection(section);
        string? levelCycle = InferCycleFromLevel(level);
        if (sectionCycle is not null && levelCycle is not null
            && !string.Equals(sectionCycle, levelCycle, StringComparison.Ordinal))
        {
            return null;
        }

        return sectionCycle ?? levelCycle;
    }

    /// <summary>
    /// Placement-object overload. A null placement throws: the Electron source
    /// destructures its argument, so a null input throws there too (preserved quirk).
    /// </summary>
    public static string? InferEducationPlacement(EducationPlacement? placement)
    {
        ArgumentNullException.ThrowIfNull(placement);

        return InferEducationPlacement(placement.Section, placement.Level);
    }

    private static string ToLatinDigits(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        char[] buffer = new char[value.Length];
        for (int i = 0; i < value.Length; i++)
        {
            char ch = value[i];
            buffer[i] = ch switch
            {
                >= '\u0660' and <= '\u0669' => (char)('0' + (ch - '\u0660')),
                >= '\u06F0' and <= '\u06F9' => (char)('0' + (ch - '\u06F0')),
                _ => ch,
            };
        }

        return new string(buffer);
    }

    private static string NormalizePlacementValue(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        string trimmed = value.Trim();
        char[] buffer = new char[trimmed.Length];
        int length = 0;
        foreach (char ch in trimmed)
        {
            if (ch >= UnicodeDashFirst && ch <= UnicodeDashLast)
            {
                buffer[length] = '-';
                length++;
            }
            else
            {
                buffer[length] = ch;
                length++;
            }
        }

        string folded = new(buffer, 0, length);
        string compact = WhitespaceOrUnderscore.Replace(folded, string.Empty);
        return compact.ToUpperInvariant();
    }
}
