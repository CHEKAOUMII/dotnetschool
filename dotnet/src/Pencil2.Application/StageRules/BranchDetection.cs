// Pencil2 — M3/M4 stage rules + grades (package rules-grades-core).
// Branch detection mirrors detectBranch + inferQualifiantLevel in js/cc-rules.js.
using System.Text.RegularExpressions;

namespace Pencil2.Application.StageRules;

/// <summary>Qualifiant branch-code detection from class/section labels.</summary>
public static class BranchDetection
{
    /// <summary>Detects the branch code; null when unrecognized (collegial sections → null).</summary>
    public static string? DetectBranch(string? className)
    {
        if (string.IsNullOrWhiteSpace(className))
        {
            return null;
        }

        string compact = Regex.Replace(className.Trim().ToUpperInvariant(), @"[\s\-_]+", string.Empty);

        // 2BAC branches — order matters (longest prefixes first).
        if (Regex.IsMatch(compact, @"^2BAC.*SM.*A", RegexOptions.IgnoreCase))
        {
            return "2BACSMA";
        }

        if (Regex.IsMatch(compact, @"^2BAC.*SM.*B", RegexOptions.IgnoreCase))
        {
            return "2BACSMB";
        }

        if (Regex.IsMatch(compact, @"^2BAC.*SVT", RegexOptions.IgnoreCase))
        {
            return "2BACSVT";
        }

        if (Regex.IsMatch(compact, @"^2BAC.*SP", RegexOptions.IgnoreCase))
        {
            return "2BACSP";
        }

        if (Regex.IsMatch(compact, @"^2BAC.*SGC", RegexOptions.IgnoreCase))
        {
            return "2BACSGC";
        }

        if (Regex.IsMatch(compact, @"^2BAC.*SEC", RegexOptions.IgnoreCase)
            || Regex.IsMatch(compact, @"^2BACSE(?!G)", RegexOptions.IgnoreCase))
        {
            return "2BACSEC";
        }

        if (Regex.IsMatch(compact, @"^2BAC.*LET", RegexOptions.IgnoreCase))
        {
            return "2BACLET";
        }

        if (Regex.IsMatch(compact, @"^2BAC.*SH", RegexOptions.IgnoreCase))
        {
            return "2BACSH";
        }

        if (Regex.IsMatch(compact, @"^2BAC.*OA", RegexOptions.IgnoreCase))
        {
            return "2BACAO";
        }

        // Arabic 2BAC names.
        if (Has(className, "ثانية.*رياضي.*[اأ]"))
        {
            return "2BACSMA";
        }

        if (Has(className, "ثانية.*رياضي.*ب"))
        {
            return "2BACSMB";
        }

        if (Has(className, "ثانية.*فيزيائ"))
        {
            return "2BACSP";
        }

        if (Has(className, "ثانية.*حياة|ثانية.*svt"))
        {
            return "2BACSVT";
        }

        if (Has(className, "ثانية.*اقتصاد"))
        {
            return "2BACSEC";
        }

        if (Has(className, "ثانية.*تدبير|ثانية.*محاسب"))
        {
            return "2BACSGC";
        }

        if (Has(className, "ثانية.*آداب|ثانية.*أداب"))
        {
            return "2BACLET";
        }

        if (Has(className, "ثانية.*إنسان|ثانية.*انسان"))
        {
            return "2BACSH";
        }

        if (Has(className, "ثانية.*أصيل|ثانية.*اصيل"))
        {
            return "2BACAO";
        }

        // 1BAC branches.
        if (Regex.IsMatch(compact, @"^1BAC.*SM", RegexOptions.IgnoreCase))
        {
            return "1BACSM";
        }

        if (Regex.IsMatch(compact, @"^1BAC.*SE[^G]", RegexOptions.IgnoreCase)
            || Regex.IsMatch(compact, @"^1BACSE$", RegexOptions.IgnoreCase))
        {
            return "1BACSE";
        }

        if (Regex.IsMatch(compact, @"^1BAC.*SEG", RegexOptions.IgnoreCase))
        {
            return "1BACSEG";
        }

        if (Regex.IsMatch(compact, @"^1BAC.*SH", RegexOptions.IgnoreCase))
        {
            return "1BACSH";
        }

        if (Has(className, "أولى.*رياضي"))
        {
            return "1BACSM";
        }

        if (Has(className, "أولى.*تجريب"))
        {
            return "1BACSE";
        }

        if (Has(className, "أولى.*اقتصاد|أولى.*تدبير"))
        {
            return "1BACSEG";
        }

        if (Has(className, "أولى.*آداب|أولى.*إنسان|أولى.*انسان"))
        {
            return "1BACSH";
        }

        // Tronc Commun.
        if (compact.StartsWith("TCS", StringComparison.OrdinalIgnoreCase))
        {
            return "TCS";
        }

        if (compact.StartsWith("TCL", StringComparison.OrdinalIgnoreCase))
        {
            return "TCLSH";
        }

        if (Has(className, "جذع.*علمي"))
        {
            return "TCS";
        }

        if (Has(className, "جذع.*آداب|جذع.*إنسان|جذع.*انسان"))
        {
            return "TCLSH";
        }

        return null;
    }

    /// <summary>Coarse qualifiant level from a branch code (2BAC / 1BAC / TC).</summary>
    public static (string? Code, string? Label) InferQualifiantLevel(string? branch)
    {
        if (branch is not null && branch.StartsWith("2BAC", StringComparison.OrdinalIgnoreCase))
        {
            return ("2BAC", "السنة الثانية بكالوريا");
        }

        if (branch is not null && branch.StartsWith("1BAC", StringComparison.OrdinalIgnoreCase))
        {
            return ("1BAC", "السنة الأولى بكالوريا");
        }

        if (branch is not null && branch.StartsWith("TC", StringComparison.OrdinalIgnoreCase))
        {
            return ("TC", "الجذع المشترك");
        }

        return (null, null);
    }

    private static bool Has(string className, string pattern) =>
        Regex.IsMatch(className, pattern, RegexOptions.IgnoreCase);
}

/// <summary>
/// Collegial (1APIC/2APIC/3APIC) level matching from section labels.
/// Mirrors js/shared/education/collegial-levels.js.
/// </summary>
public static partial class CollegialLevels
{
    public static readonly IReadOnlyList<(string Code, string Name, int Order)> Levels =
        new (string, string, int)[]
        {
            ("1APIC", "الأولى إعدادي مسار دولي", 1),
            ("2APIC", "الثانية إعدادي مسار دولي", 2),
            ("3APIC", "الثالثة إعدادي مسار دولي", 3),
        };

    [GeneratedRegex(@"[-_\s]?\d+$")]
    private static partial Regex SectionSuffix { get; }

    [GeneratedRegex(@"^(?:ال)?اول(?:ى)?\s+اعدادي(?:ة)?(?=\s|$)")]
    private static partial Regex Level1 { get; }

    [GeneratedRegex(@"^(?:ال)?ثاني(?:ة)?\s+اعدادي(?:ة)?(?=\s|$)")]
    private static partial Regex Level2 { get; }

    [GeneratedRegex(@"^(?:ال)?ثالث(?:ة)?\s+اعدادي(?:ة)?(?=\s|$)")]
    private static partial Regex Level3 { get; }

    /// <summary>Matches a section label to a collegial level; null when no match (never BAC/TC).</summary>
    public static (string? Code, string? Label) MatchFromSection(string? section)
    {
        if (string.IsNullOrWhiteSpace(section))
        {
            return (null, null);
        }

        string code = SectionSuffix.Replace(section.Trim(), string.Empty).Trim().ToUpperInvariant();
        var direct = Levels.FirstOrDefault(l => l.Code == code);
        if (direct.Code is not null)
        {
            return (direct.Code, direct.Name);
        }

        string normalized = Normalize(section).Trim();
        if (normalized.Length == 0 || normalized.Contains("باك") || normalized.Contains("جذع"))
        {
            return (null, null);
        }

        if (!normalized.Contains("اعدادي"))
        {
            return (null, null);
        }

        string? hit = Level1.IsMatch(normalized) ? "1APIC"
            : Level2.IsMatch(normalized) ? "2APIC"
            : Level3.IsMatch(normalized) ? "3APIC" : null;
        if (hit is null)
        {
            return (null, null);
        }

        var level = Levels.First(l => l.Code == hit);
        return (level.Code, level.Name);
    }

    private static string Normalize(string value)
    {
        string folded = value.Normalize(System.Text.NormalizationForm.FormD);
        var builder = new System.Text.StringBuilder(folded.Length);
        foreach (char ch in folded)
        {
            if (ch is >= '̀' and <= 'ͯ' or >= 'ً' and <= 'ٟ' or 'ٰ')
            {
                continue;
            }

            builder.Append(ch switch
            {
                'أ' or 'إ' or 'آ' => 'ا',
                'ؤ' => 'و',
                'ئ' => 'ي',
                _ => ch,
            });
        }

        return Regex.Replace(builder.ToString().ToLowerInvariant(), @"[^a-z0-9؀-ۿ]+", " ");
    }
}
