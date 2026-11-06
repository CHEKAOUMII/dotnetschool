// Pencil2 — shared test data for offline rule-package tests (ticket 10).
// Every helper produces a complete, valid package document; tests override only the
// fragments they exercise. The catalog lists mirror the seeded reference-data CSVs
// (levels 1APIC..3BAC, qualifiant streams) and SubjectCatalog — the validator is given
// them explicitly, exactly as a production caller would.
using Pencil2.Application.StageRules.Packages;
using Pencil2.Domain.Grading;
using Xunit;

namespace Pencil2.Application.Tests.StageRules.Packages;

internal static class PackageTestData
{
    public const string Qualifiant = "secondary_qualifiant";
    public const string Collegial = "secondary_collegial";

    private static readonly string[] QualifiantLevels = ["TC", "1BAC", "2BAC"];
    private static readonly string[] CollegialLevels = ["1APIC", "2APIC", "3APIC"];
    private static readonly string[] QualifiantStreams =
    [
        "TCS", "TCLSH", "1BACSM", "1BACSE", "1BACSEG", "1BACSH",
        "2BACSMA", "2BACSMB", "2BACSVT", "2BACSP", "2BACSH", "2BACLET", "2BACSEC", "2BACSGC", "2BACAO",
    ];

    private static readonly string[] SubjectCodes = SubjectCatalog.CodeToLabel.Keys.ToArray();
    private static readonly RulePackageLevelStreamAssociation[] QualifiantLevelStreams = QualifiantStreams
        .Select(stream => new RulePackageLevelStreamAssociation(
            QualifiantLevels.Single(level => stream.StartsWith(level, StringComparison.Ordinal)), stream))
        .ToArray();

    public static RulePackageValidationContext QualifiantContext(string schoolYear = "2026/2027") =>
        new(schoolYear, Qualifiant, QualifiantLevels, QualifiantStreams, SubjectCodes, QualifiantLevelStreams);

    public static RulePackageValidationContext CollegialContext(string schoolYear = "2026/2027") =>
        new(schoolYear, Collegial, CollegialLevels, Array.Empty<string>(), SubjectCodes, Array.Empty<RulePackageLevelStreamAssociation>());

    public static RulePackageValidationContext PrimaryContext(string schoolYear = "2026/2027") =>
        new(schoolYear, "primary", Array.Empty<string>(), Array.Empty<string>(), SubjectCodes, Array.Empty<RulePackageLevelStreamAssociation>());

    // Default fragments mirror the current embedded defaults (StageThresholds / RiskConfig).
    public const string DefaultApplicability = """{"effectiveFrom":"2026-08-01","effectiveTo":"2027-07-31"}""";
    public const string DefaultSource = """{"kind":"official","memoRef":"MEN/2026/AA6","note":"Official renewal 2026/2027"}""";

    public const string MentionBands = """[{"key":"weak","label":"ضعيف","min":0,"max":10},{"key":"acceptable","label":"مقبول","min":10,"max":12},{"key":"good","label":"حسن","min":12,"max":14},{"key":"veryGood","label":"حسن جدا","min":14,"max":16},{"key":"excellent","label":"ممتاز","min":16,"max":20}]""";
    public const string CommentBands = """[{"key":"weak","label":"ضعيف","min":0,"max":8},{"key":"belowAverage","label":"دون المتوسط","min":8,"max":10},{"key":"average","label":"متوسط","min":10,"max":12},{"key":"good","label":"حسن","min":12,"max":14},{"key":"veryGood","label":"حسن جداً","min":14,"max":16},{"key":"excellent","label":"ممتاز","min":16,"max":20}]""";

    public const string DefaultGrading = """{"passMark":10,"scaleMax":20,"mentionBands":"""
        + MentionBands + ""","commentBands":""" + CommentBands + """}""";

    public const string DefaultCoefficients = """[{"levelCode":"*","streamCode":"*","subjectCode":"MATH","coefficient":7,"source":"official"},{"levelCode":"2BAC","streamCode":"2BACSP","subjectCode":"PHYSICS_CHEMISTRY","coefficient":7,"source":"official"},{"levelCode":"2BAC","streamCode":"*","subjectCode":"PHILOSOPHY","coefficient":2,"source":"official"},{"levelCode":"*","streamCode":"*","subjectCode":"MATH","coefficient":9,"source":"custom"}]""";
    public const string DefaultExamCounts = """[{"levelCode":"*","subjectCode":"MATH","examCount":4,"source":"official"},{"levelCode":"2BAC","subjectCode":"PHYSICS_CHEMISTRY","examCount":4,"source":"official"}]""";
    public const string DefaultWeights = """[{"subjectCode":"MATH","examWeightBps":10000,"activityWeightBps":0,"source":"official"},{"subjectCode":"PHYSICS_CHEMISTRY","examWeightBps":7500,"activityWeightBps":2500,"source":"official"},{"subjectCode":"PHYSICS_CHEMISTRY","examWeightBps":7500,"activityWeightBps":2500,"source":"custom"}]""";

    public const string DefaultAbsenceRisk = """{"riskHours":8,"criticalHours":24,"saturationHours":24,"rateGain":5,"absenceWeight":0.6,"disciplineWeight":0.4,"disciplineGain":20}""";

    public static string Grading(string mentionBands, string commentBands, string passMark = "10", string scaleMax = "20") =>
        $$"""{"passMark":{{passMark}},"scaleMax":{{scaleMax}},"mentionBands":{{mentionBands}},"commentBands":{{commentBands}}}""";

    public static string ValidPackage(
        string schemaVersion = "1",
        string algorithm = "pencil2.stage-rules/current-v1",
        string schoolYear = "2026/2027",
        string cycleCode = Qualifiant,
        string applicability = DefaultApplicability,
        string source = DefaultSource,
        string grading = DefaultGrading,
        string coefficients = DefaultCoefficients,
        string examCounts = DefaultExamCounts,
        string weights = DefaultWeights,
        string? absenceRisk = null)
    {
        string riskTail = absenceRisk is null ? string.Empty : $",\"absenceRisk\":{absenceRisk}";
        return $$"""
        {"schemaVersion":{{schemaVersion}},"algorithm":"{{algorithm}}","schoolYear":"{{schoolYear}}","cycleCode":"{{cycleCode}}","applicability":{{applicability}},"source":{{source}},"grading":{{grading}},"coefficients":{{coefficients}},"examCounts":{{examCounts}},"weights":{{weights}}{{riskTail}}}
        """.Trim();
    }

    public static void AssertRejected(RulePackageResult result, params string[] expectedCodes)
    {
        Assert.False(result.Ok);
        Assert.Null(result.Package);
        Assert.Null(result.ContentHash);
        foreach (string code in expectedCodes)
        {
            Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == code);
        }
    }
}
