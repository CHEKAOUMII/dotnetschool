using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Pencil2.Application.Levels;
using Pencil2.Domain.Grading;

namespace Pencil2.Application.ImportCenter;

internal static class MassarStudentCycleClassifier
{
    private const string SectionFromSheetName = "__section_from_sheet_name";
    private const string LevelFromSheetName = "__level_from_sheet_name";

    private static readonly Regex CycleCodeSignal = new(
        @"(?<![A-Z0-9])(?:(?<collegial>[1-3]\s*A\s*" +
        @"(?:P\s*I\s*C|C(?:\s*S\s*M)?|S\s*C\s*G))|" +
        @"(?<primary>[1-6]\s*A\s*P)|" +
        @"(?<massarPrimary>10[1-6])|" +
        @"(?<massarCollegial>2\s*A(?:[0-9]{8}|[1-3]))|" +
        @"(?<massarQualifiant>3\s*A(?:[0-9]{8}|[1-3]))|" +
        @"(?<qualifiant>[1-3]\s*B\s*A\s*C[A-Z0-9]{0,4}|T\s*C[A-Z0-9]{0,3}|B\s*A\s*C))" +
        @"(?![A-Z0-9])",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex CodeSeparators = new(
        @"[\s_\-]+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex PrimaryLevelSignal = new(
        @"(?<![\p{L}\p{N}])(?:(?:ال)?ابتدايي(?:ه)?|primaire|primary)(?![\p{L}\p{N}])",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex CollegialLevelSignal = new(
        @"(?<![\p{L}\p{N}])(?:(?:ال)?اعدادي(?:ه)?|collegial|collegiale|college)(?![\p{L}\p{N}])",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex QualifiantLevelSignal = new(
        @"(?<![\p{L}\p{N}])(?:(?:ال)?تاهيلي(?:ه)?|(?:ال)?(?:باكالوريا|بكالوريا|باك)|" +
        @"(?:ال)?جذع|qualifiant|qualifiante|baccalaureat|bac|tronc\s+commun)(?![\p{L}\p{N}])",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// Source-evidence classification of one row as normalized cycle evidence:
    /// sheet-name fallback signals are ignored per field (as before), recognized
    /// signals combine centrally, and disagreements surface as an explicit
    /// <see cref="EducationCycleEvidenceStatus.Conflict"/>.
    /// </summary>
    public static EducationCycleEvidence ClassifyEvidence(ImportRow row)
    {
        ArgumentNullException.ThrowIfNull(row);

        return ClassifyEvidence(ExplicitSection(row.Values), ExplicitLevel(row.Values));
    }

    internal static string? ExplicitSection(IReadOnlyDictionary<string, string?> values) =>
        IsSheetNameFallback(values, SectionFromSheetName) ? null : GetValue(values, "section");

    internal static string? ExplicitLevel(IReadOnlyDictionary<string, string?> values) =>
        IsSheetNameFallback(values, LevelFromSheetName) ? null : GetValue(values, "level");

    /// <summary>
    /// Evidence from explicit section/level texts (file metadata, absence
    /// level/section header cells, or a Massar <c>nefstat</c> code read as level
    /// evidence). A Massar code such as <c>3APIC</c> stays collegial: the
    /// <c>3A</c> qualifiant alias only matches as a whole code.
    /// </summary>
    public static EducationCycleEvidence ClassifyEvidence(string? section, string? level)
    {
        var cycles = new HashSet<string>(StringComparer.Ordinal);
        AddEvidence(section, isLevel: false, cycles);
        AddEvidence(level, isLevel: true, cycles);
        return Combine(cycles);
    }

    public static (string? CycleCode, bool IsConflicting) Classify(ImportRow row)
    {
        EducationCycleEvidence evidence = ClassifyEvidence(row);
        return (evidence.CycleCode, evidence.IsConflict);
    }

    private static EducationCycleEvidence Combine(HashSet<string> cycles) =>
        EducationCycles.CombineEvidence(
            cycles.Select(EducationCycleEvidence.FromCycle).ToList());

    private static void AddEvidence(
        string? value,
        bool isLevel,
        HashSet<string> cycles)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        // Short ministry codes are level evidence. A section named "2-A"
        // may be a local label unrelated to the institution's cycle.
        string compact = CompactCode(value);
        string? canonical = !isLevel && compact is "00" or "10" or "2A" or "3A"
            ? null
            : EducationCycles.CanonicalizeCycleCode(compact);
        if (canonical is not null
            && (isLevel || canonical is not CycleCodes.Primary))
        {
            cycles.Add(canonical);
        }

        string latinText = ImportNormalizer.ToLatinDigits(value);
        foreach (Match match in CycleCodeSignal.Matches(latinText))
        {
            AddCodeCycle(match, cycles);
        }

        string levelText = FoldLevelText(value);
        if (PrimaryLevelSignal.IsMatch(levelText))
        {
            cycles.Add(CycleCodes.Primary);
        }

        if (CollegialLevelSignal.IsMatch(levelText))
        {
            cycles.Add(CycleCodes.Collegial);
        }

        if (QualifiantLevelSignal.IsMatch(levelText))
        {
            cycles.Add(CycleCodes.Qualifiant);
        }
    }

    private static void AddCodeCycle(Match match, HashSet<string> cycles)
    {
        if (match.Groups["massarPrimary"].Success)
        {
            cycles.Add(CycleCodes.Primary);
            return;
        }

        if (match.Groups["massarCollegial"].Success)
        {
            cycles.Add(CycleCodes.Collegial);
            return;
        }

        if (match.Groups["massarQualifiant"].Success)
        {
            cycles.Add(CycleCodes.Qualifiant);
            return;
        }

        string code = CompactCode(match.Value);
        string? sharedCycle = EducationCycles.InferCycleFromSection(code)
            ?? EducationCycles.InferCycleFromLevel(code);
        if (sharedCycle is not null)
        {
            cycles.Add(sharedCycle);
            return;
        }

        if (match.Groups["primary"].Success)
        {
            cycles.Add(CycleCodes.Primary);
            return;
        }

        if (match.Groups["collegial"].Success)
        {
            cycles.Add(CycleCodes.Collegial);
            return;
        }

        if (match.Groups["qualifiant"].Success)
        {
            var qualifiant = QualifiantLevels.MatchLevelFromSection(code);
            if (!string.Equals(qualifiant.Code, "other", StringComparison.Ordinal))
            {
                cycles.Add(CycleCodes.Qualifiant);
                return;
            }

            if (string.Equals(code, "BAC", StringComparison.Ordinal)
                || code.StartsWith("TC", StringComparison.Ordinal))
            {
                cycles.Add(CycleCodes.Qualifiant);
            }
        }
    }

    private static string CompactCode(string value) =>
        CodeSeparators.Replace(
            ImportNormalizer.ToLatinDigits(value),
            string.Empty).ToUpperInvariant();

    private static string FoldLevelText(string? value)
    {
        string folded = ImportNormalizer.FoldArabic(value).Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(folded.Length);
        foreach (char character in folded)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)
            {
                builder.Append(character);
            }
        }

        return builder.ToString();
    }

    private static bool IsSheetNameFallback(
        IReadOnlyDictionary<string, string?> values,
        string key)
    {
        string? value = GetValue(values, key);
        return bool.TryParse(ImportNormalizer.Text(value), out bool isFallback) && isFallback;
    }

    private static string? GetValue(
        IReadOnlyDictionary<string, string?> values,
        string key)
    {
        if (values.TryGetValue(key, out string? value))
        {
            return value;
        }

        foreach ((string currentKey, string? currentValue) in values)
        {
            if (string.Equals(currentKey, key, StringComparison.OrdinalIgnoreCase))
            {
                return currentValue;
            }
        }

        return null;
    }
}
