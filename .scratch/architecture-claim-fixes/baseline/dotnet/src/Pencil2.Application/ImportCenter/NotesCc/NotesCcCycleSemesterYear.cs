// Pencil2 — cycle, semester and year mapping for a NotesCC file (design §3.3/§3.4).
// O5 is authoritative for the cycle; D9 is a cross-check. D13 is authoritative for
// the year; M5 is only a review warning because its formula is unproven.

using System.Globalization;
using Pencil2.Domain.Grading;

namespace Pencil2.Application.ImportCenter.NotesCc;

public sealed record NotesCcCycleResolution(
    string? CycleCode,
    string Prefix,
    string? LabelCycleCode,
    bool LabelMismatch)
{
    public bool IsKnown => CycleCode is not null;
}

public static class NotesCcCycle
{
    public const string CollegialPrefix = "2A";
    public const string QualifiantPrefix = "3A";

    private static readonly string[] KnownPrefixes = [CollegialPrefix, QualifiantPrefix];


    /// <summary>
    /// Resolves O5's prefix. Any other prefix is unknown and must block, including
    /// primary files (decision D5). A D9 label that implies another cycle is
    /// reported as a mismatch (R3.1).
    /// </summary>
    public static NotesCcCycleResolution Resolve(string? levelCode, string? levelLabel)
    {
        string code = ImportNormalizer.ToLatinDigits(levelCode).Trim().ToUpperInvariant();
        string prefix = code.Length >= 2 ? code[..2] : string.Empty;

        string? cycle = prefix switch
        {
            CollegialPrefix => CycleCodes.Collegial,
            QualifiantPrefix => CycleCodes.Qualifiant,
            _ => null,
        };

        string? labelCycle = ImportPreflight.DetectCycleFromLevelLabel(levelLabel);
        bool mismatch = cycle is not null
            && labelCycle is not null
            && !string.Equals(cycle, labelCycle, StringComparison.OrdinalIgnoreCase);

        return new NotesCcCycleResolution(cycle, prefix, labelCycle, mismatch);
    }

    public static bool IsKnownPrefix(string? levelCode)
    {
        string code = ImportNormalizer.ToLatinDigits(levelCode).Trim().ToUpperInvariant();
        string prefix = code.Length >= 2 ? code[..2] : string.Empty;
        return prefix is CollegialPrefix or QualifiantPrefix;
    }
}

public static class NotesCcSemester
{
    public const string First = "1";
    public const string Second = "2";

    /// <summary>D11 → the stored semester key ("1"/"2"); null when unrecognized.</summary>
    public static string? Resolve(string? sessionLabel)
    {
        string key = ImportNormalizer.NormalizeKey(sessionLabel);
        if (key.Contains("الاولي", StringComparison.Ordinal)
            || key.Contains("الاولى", StringComparison.Ordinal))
        {
            return First;
        }

        if (key.Contains("الثانيه", StringComparison.Ordinal)
            || key.Contains("الثانية", StringComparison.Ordinal))
        {
            return Second;
        }

        return null;
    }
}

public sealed record NotesCcYearResolution(
    string? SchoolYear,
    int? StartYear,
    int? YearId,
    bool? YearIdMatches);

public static class NotesCcYear
{
    /// <summary>M5 = start year − 2007 (18 ↔ 2025/2026, 19 ↔ 2026/2027).</summary>
    public const int YearIdOffset = 2007;

    /// <summary>D13 is authoritative; M5 is checked but only warns (R3.3).</summary>
    public static NotesCcYearResolution Resolve(string? yearLabel, string? yearId)
    {
        string? schoolYear = ImportNormalizer.NormalizeSchoolYear(yearLabel);
        int? startYear = schoolYear is not null
            && int.TryParse(
                schoolYear[..4],
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out int start)
            ? start
            : null;

        int? id = ParseYearId(yearId);
        bool? matches = startYear.HasValue && id.HasValue
            ? id.Value == startYear.Value - YearIdOffset
            : null;

        return new NotesCcYearResolution(schoolYear, startYear, id, matches);
    }

    public static int? ParseYearId(string? yearId)
    {
        string text = ImportNormalizer.ToLatinDigits(yearId).Trim();
        return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int id)
            ? id
            : null;
    }
}
