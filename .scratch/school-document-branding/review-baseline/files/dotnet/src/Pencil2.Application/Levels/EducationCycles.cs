// Pencil2 — W6 levels engine.
// Cycle inference mirrors js/shared/education/cycles.js (Electron spec, read-only).
using System.Text.RegularExpressions;
using Pencil2.Domain.Grading;

namespace Pencil2.Application.Levels;

/// <summary>Section/level placement input for cycle inference.</summary>
public sealed record EducationPlacement(string? Section, string? Level);

/// <summary>
/// Cycle inference from section codes and level labels.
/// Ports inferCycleFromSection, inferCycleFromLevel and inferEducationPlacement.
/// Unknown or conflicting placements return null (fail closed, never guessed).
/// </summary>
public static class EducationCycles
{
    private const int UnicodeDashFirst = 0x2010;
    private const int UnicodeDashLast = 0x2015;

    private static readonly Regex ApicSection = new(@"^[123]APIC(?:-|$)", RegexOptions.Compiled);
    private static readonly Regex PrimarySection = new(@"^[1-6]AP(?:-|$)", RegexOptions.Compiled);
    private static readonly Regex QualifiantSection = new(@"^(?:[123]BAC|TCS|TCL)(?:[A-Z0-9-]*|$)", RegexOptions.Compiled);
    private static readonly Regex QualifiantLevelPrefix = new(@"^(?:[123]BAC|TCS|TCL)", RegexOptions.Compiled);
    private static readonly Regex CollegialLevelName = new(@"(?:الأولى|الثانية|الثالثة)\s*إعدادي", RegexOptions.Compiled);
    private static readonly Regex PrimaryLevelName = new(@"(?:الأولى|الثانية|الثالثة|الرابعة|الخامسة|السادسة)\s*ابتدائي", RegexOptions.Compiled);
    private static readonly Regex QualifiantLevelName = new(@"باكالوريا|باك|الجذع\s*المشترك", RegexOptions.Compiled);
    private static readonly Regex WhitespaceOrUnderscore = new(@"[\s_]+", RegexOptions.Compiled);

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
