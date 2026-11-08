// Pencil2 — M3/M4 stage rules + grades (package rules-grades-core).
// Context derivation mirrors buildCoefficientContext + STAGE_GRADING_POLICIES
// in js/cc-rules.js. Explicit fields always win over derivation.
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

    private static readonly Dictionary<string, (string Label, string? DefaultStream, LevelDeriver DeriveLevel)> Policies =
        new Dictionary<string, (string, string?, LevelDeriver)>(StringComparer.Ordinal)
        {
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
