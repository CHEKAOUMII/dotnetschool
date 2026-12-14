// Pencil2 — W6 levels engine.
// Qualifiant catalog + matcher mirror js/shared/education/qualifiant-levels.js
// (Electron spec, read-only): the UNION of the legacy LEVEL_CODE_TO_AR map and
// the legacy LEVEL_CODES array, js/utils.js insertion order, no '*' adapter row.
using System.Text.RegularExpressions;

namespace Pencil2.Application.Levels;

/// <summary>
/// Canonical 41-code qualifiant level catalog with section-to-level matching.
/// </summary>
public static partial class QualifiantLevels
{
    public static readonly IReadOnlyList<(string Code, string Name, int Order)> Levels =
        new (string, string, int)[]
        {
            ("TCSF", "الجذع المشترك العلمي خيار فرنسية", 1),
            ("TCSA", "الجذع المشترك العلمي خيار عربية", 2),
            ("TCS", "الجذع المشترك العلمي", 1),
            ("TCLSH", "الجذع المشترك للآداب والعلوم الإنسانية", 3),
            ("TCL", "الجذع المشترك للآداب والعلوم الإنسانية", 3),
            ("TCTF", "الجذع المشترك التكنولوجي", 4),
            ("1BACSMF", "الأولى باكالوريا علوم رياضية خيار فرنسية", 5),
            ("1BACSMA", "الأولى باكالوريا علوم رياضية خيار عربية", 6),
            ("1BACSM", "الأولى باكالوريا العلوم الرياضية", 5),
            ("1BACSEF", "الأولى باكالوريا علوم تجريبية خيار فرنسية", 7),
            ("1BACSEA", "الأولى باكالوريا علوم تجريبية خيار عربية", 8),
            ("1BACSE", "الأولى باكالوريا علوم تجريبية", 7),
            ("1BACSH", "الأولى باكالوريا آداب وعلوم إنسانية", 9),
            ("1BACL", "الأولى باكالوريا آداب وعلوم إنسانية", 9),
            ("1BACSEG", "الأولى باكالوريا علوم الإقتصاد والتدبير", 10),
            ("1BACECO", "الأولى باكالوريا علوم الإقتصاد والتدبير", 10),
            ("1BACGE", "الأولى باكالوريا علوم الإقتصاد والتدبير", 10),
            ("2BACSMA", "الثانية باكالوريا علوم رياضية أ", 11),
            ("2BACSMB", "الثانية باكالوريا علوم رياضية ب", 12),
            ("2BACSM", "الثانية باكالوريا علوم رياضية", 11),
            ("2BACSVTF", "الثانية باكالوريا علوم الحياة والأرض", 13),
            ("2BACSVT", "الثانية باكالوريا علوم الحياة والأرض", 13),
            ("2BACPCF", "الثانية باكالوريا علوم فيزيائية خيار فرنسية", 14),
            ("2BACPC", "الثانية باكالوريا علوم فيزيائية", 14),
            ("2BACSPF", "الثانية باكالوريا علوم فيزيائية خيار فرنسية", 14),
            ("2BACSP", "الثانية باكالوريا علوم فيزيائية", 14),
            ("2BACSHF", "الثانية باكالوريا آداب وعلوم إنسانية", 15),
            ("2BACSH", "الثانية باكالوريا آداب وعلوم إنسانية", 15),
            ("2BACL", "الثانية باكالوريا آداب وعلوم إنسانية", 15),
            ("2BACLETF", "الثانية باكالوريا آداب", 16),
            ("2BACLET", "الثانية باكالوريا آداب", 16),
            ("2BACSECF", "الثانية باكالوريا علوم الإقتصاد والتدبير", 17),
            ("2BACSEC", "الثانية باكالوريا علوم الإقتصاد والتدبير", 17),
            ("2BACSE", "الثانية باكالوريا علوم الإقتصاد والتدبير", 17),
            ("2BACECO", "الثانية باكالوريا علوم الإقتصاد والتدبير", 17),
            ("2BACSGCF", "الثانية باكالوريا علوم التدبير المحاسباتي", 18),
            ("2BACSGC", "الثانية باكالوريا علوم التدبير المحاسباتي", 18),
            ("2BACGC", "الثانية باكالوريا علوم التدبير المحاسباتي", 18),
            ("2BACSA", "الثانية باكالوريا علوم شرعية", 19),
            ("2BACOAF", "الثانية باكالوريا تعليم أصيل", 20),
            ("2BACAO", "الثانية باكالوريا تعليم أصيل", 20),
        };

    [GeneratedRegex(@"[-_\s]?\d+$")]
    private static partial Regex TrailingSectionNumber { get; }

    private static readonly IReadOnlyList<string> KeysByDescendingLength =
        Levels.Select(level => level.Code).OrderByDescending(code => code.Length).ToArray();

    private static readonly Dictionary<string, (string Name, int Order)> LevelByCode =
        Levels.ToDictionary(level => level.Code, level => (level.Name, level.Order));

    /// <summary>
    /// Matches a section code to a qualifiant level. Never returns null: exact or
    /// longest-prefix catalog hits return the lowercase code, then the coarse
    /// TC/1BAC/2BAC fallbacks, then the `other` fallback.
    /// </summary>
    public static (string Code, string Name, int Order) MatchLevelFromSection(string? section)
    {
        if (string.IsNullOrEmpty(section))
        {
            return ("other", "أخرى", 99);
        }

        string upper = TrailingSectionNumber.Replace(section.Trim().ToUpperInvariant(), string.Empty).Trim();
        foreach (string key in KeysByDescendingLength)
        {
            if (string.Equals(upper, key, StringComparison.Ordinal) || upper.StartsWith(key, StringComparison.Ordinal))
            {
                (string Name, int Order) hit = LevelByCode[key];
                return (key.ToLowerInvariant(), hit.Name, hit.Order);
            }
        }

        if (upper.StartsWith("TC", StringComparison.Ordinal))
        {
            return ("tc", "الجذع المشترك", 90);
        }

        if (upper.StartsWith("1BAC", StringComparison.Ordinal))
        {
            return ("1bac", "الأولى باكالوريا", 91);
        }

        if (upper.StartsWith("2BAC", StringComparison.Ordinal))
        {
            return ("2bac", "الثانية باكالوريا", 92);
        }

        // Preserved quirk: the `other` fallback echoes the ORIGINAL section text.
        return ("other", section, 99);
    }

    public static bool IsCoarseLevelCode(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return false;
        }

        string trimmed = code.Trim();
        return string.Equals(trimmed, "TC", StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmed, "1BAC", StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmed, "2BAC", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsCoarseLevelLabel(string? label)
    {
        if (string.IsNullOrWhiteSpace(label))
        {
            return false;
        }

        string trimmed = label.Trim();
        return IsCoarseLevelCode(trimmed)
            || string.Equals(trimmed, "الجذع المشترك", StringComparison.Ordinal)
            || string.Equals(trimmed, "الأولى باكالوريا", StringComparison.Ordinal)
            || string.Equals(trimmed, "الأولى بكالوريا", StringComparison.Ordinal)
            || string.Equals(trimmed, "الثانية باكالوريا", StringComparison.Ordinal)
            || string.Equals(trimmed, "الثانية بكالوريا", StringComparison.Ordinal);
    }

    public static bool TryMatchSpecificTrack(string? section, out string levelCode, out string labelAr)
    {
        var matched = MatchLevelFromSection(section);
        if (string.Equals(matched.Code, "other", StringComparison.Ordinal)
            || IsCoarseLevelCode(matched.Code))
        {
            levelCode = string.Empty;
            labelAr = string.Empty;
            return false;
        }

        levelCode = matched.Code.ToUpperInvariant();
        labelAr = matched.Name;
        return true;
    }
}
