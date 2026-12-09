// Pencil2 — M3/M4 stage rules + grades (package rules-grades-core).
// Context derivation mirrors buildCoefficientContext + STAGE_GRADING_POLICIES
// in js/cc-rules.js. Explicit fields always win over derivation.
using System.Text.RegularExpressions;
using Pencil2.Domain.Grading;

namespace Pencil2.Application.StageRules;

/// <summary>Raw caller-supplied resolution context (partial allowed).</summary>
public sealed class GradingContextInput
{
    public string? CycleCode { get; set; }
    public string? CycleLabel { get; set; }
    public string? LevelCode { get; set; }
    public string? LevelLabel { get; set; }
    public string? StreamCode { get; set; }
    public string? StreamLabel { get; set; }
    public string? Stream { get; set; }
    public string? Section { get; set; }
    public string? ClassName { get; set; }
    public string? SubjectCode { get; set; }
    public string? Subject { get; set; }
    public string? SchoolYear { get; set; }
    public RuleSetPayload? RuleSet { get; set; }
}

/// <summary>Fully derived resolution context handed to the resolvers.</summary>
public sealed record GradingContext(
    string? CycleCode,
    string? CycleLabel,
    string? LevelCode,
    string? LevelLabel,
    string? StreamCode,
    string? StreamLabel,
    string Subject,
    string? NormalizedSubject,
    string? SubjectCode,
    string? SchoolYear,
    RuleSetPayload? RuleSet);

/// <summary>Builds GradingContext from partial input + branch (stage-keyed derivation).</summary>
public static class GradingContextBuilder
{
    public delegate (string? Code, string? Label) LevelDeriver(GradingContextInput source, string? branch);

    private static readonly Regex PrimaryLevelPattern =
        new(@"(?<![A-Za-z0-9])([1-6])AP(?![A-Za-z])", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Dictionary<string, string> PrimaryLabels =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["1AP"] = "الأولى ابتدائي",
            ["2AP"] = "الثانية ابتدائي",
            ["3AP"] = "الثالثة ابتدائي",
            ["4AP"] = "الرابعة ابتدائي",
            ["5AP"] = "الخامسة ابتدائي",
            ["6AP"] = "السادسة ابتدائي",
        };

    private static readonly Dictionary<string, (string Label, string? DefaultStream, LevelDeriver DeriveLevel)> Policies =
        new Dictionary<string, (string, string?, LevelDeriver)>(StringComparer.Ordinal)
        {
            [CycleCodes.Primary] = ("الابتدائي", "*", static (source, _) =>
                MatchPrimaryLevel(FirstText(source.LevelCode, source.Section, source.ClassName))),
            [CycleCodes.Collegial] = ("الثانوي الإعدادي", "*", static (source, _) =>
                CollegialLevels.MatchFromSection(FirstText(source.Section, source.ClassName, source.LevelCode))),
            [CycleCodes.Qualifiant] = ("الثانوي التأهيلي", null, static (_, branch) =>
                BranchDetection.InferQualifiantLevel(branch)),
        };

    public static GradingContext Build(string? subjectName, string? normalizedName, string? branch, GradingContextInput? input)
    {
        var source = input ?? new GradingContextInput();
        string? cycleCode = Text(source.CycleCode);
        bool hasPolicy = Policies.TryGetValue(cycleCode ?? string.Empty, out var found) && cycleCode is not null;

        var derived = hasPolicy
            ? found.DeriveLevel(source, branch)
            : BranchDetection.InferQualifiantLevel(branch);

        string? levelCode = Text(source.LevelCode) ?? derived.Code;
        string? streamCode = Text(source.StreamCode) ?? (hasPolicy ? found.DefaultStream : null) ?? branch;
        string? streamLabel = Text(source.StreamLabel) ?? Text(source.Stream) ?? streamCode;

        return new GradingContext(
            cycleCode,
            Text(source.CycleLabel) ?? (hasPolicy ? found.Label : null),
            levelCode,
            Text(source.LevelLabel) ?? derived.Label,
            streamCode,
            streamLabel,
            Text(source.Subject) ?? subjectName?.Trim() ?? string.Empty,
            normalizedName,
            Text(source.SubjectCode)?.ToUpperInvariant(),
            Text(source.SchoolYear),
            source.RuleSet);
    }

    internal static string ResolveLevelCode(
        string? storedLevel,
        string? section,
        string? cycleCode,
        IReadOnlyDictionary<string, string>? sectionLevelMap = null)
    {
        string normalizedSection = section?.Trim() ?? string.Empty;
        if (normalizedSection.Length > 0
            && sectionLevelMap is not null
            && TryGetMappedLevel(sectionLevelMap, normalizedSection, out string? mapped)
            && !string.IsNullOrWhiteSpace(mapped))
        {
            return mapped.Trim();
        }

        if (string.Equals(cycleCode, CycleCodes.Primary, StringComparison.Ordinal))
        {
            (string? code, _) = MatchPrimaryLevel(
                !string.IsNullOrWhiteSpace(normalizedSection) ? normalizedSection : storedLevel);
            if (!string.IsNullOrWhiteSpace(code))
            {
                return code;
            }
        }
        else if (string.Equals(cycleCode, CycleCodes.Collegial, StringComparison.Ordinal))
        {
            (string? code, _) = CollegialLevels.MatchFromSection(normalizedSection);
            if (!string.IsNullOrWhiteSpace(code))
            {
                return code;
            }
        }
        else if (string.Equals(cycleCode, CycleCodes.Qualifiant, StringComparison.Ordinal))
        {
            string? branch = BranchDetection.DetectBranch(normalizedSection);
            (string? code, _) = BranchDetection.InferQualifiantLevel(branch);
            if (!string.IsNullOrWhiteSpace(code))
            {
                return code;
            }
        }

        return storedLevel?.Trim() ?? string.Empty;
    }

    internal static string ResolveGradeSection(
        IEnumerable<GradeRecord> grades,
        string? requestedSection = null)
    {
        string[] sections = grades
            .Select(g => g.Section?.Trim())
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (sections.Length == 1)
        {
            return sections[0];
        }

        return sections.Length == 0
            ? requestedSection?.Trim() ?? string.Empty
            : string.Empty;
    }

    private static bool TryGetMappedLevel(
        IReadOnlyDictionary<string, string> sectionLevelMap,
        string section,
        out string? mapped)
    {
        if (sectionLevelMap.TryGetValue(section, out mapped))
        {
            return true;
        }

        foreach ((string key, string value) in sectionLevelMap)
        {
            if (string.Equals(key.Trim(), section, StringComparison.OrdinalIgnoreCase))
            {
                mapped = value;
                return true;
            }
        }

        mapped = null;
        return false;
    }

    private static (string? Code, string? Label) MatchPrimaryLevel(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return (null, null);
        }

        Match match = PrimaryLevelPattern.Match(text.Trim());
        if (!match.Success)
        {
            return (null, null);
        }

        string code = match.Groups[1].Value + "AP";
        return PrimaryLabels.TryGetValue(code, out string? label)
            ? (code, label)
            : (code, null);
    }

    private static string? Text(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? FirstText(params string?[] values)
    {
        foreach (string? value in values)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value;
            }
        }

        return null;
    }
}
