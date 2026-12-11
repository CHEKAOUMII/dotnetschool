// Pencil2 — codec behavior tests: valid packages, roundtrip, canonical hash, defaults parity.
using System.Security.Cryptography;
using System.Text;
using Pencil2.Application.StageRules.Packages;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Profile;
using Xunit;

namespace Pencil2.Application.Tests.StageRules.Packages;

public sealed class RulePackageCodecTests
{
    private const string ShuffledWeights =
        """[{"activityWeightBps":0,"examWeightBps":10000,"subjectCode":"MATH","source":"official"},"""
        + """{"subjectCode":"PHYSICS_CHEMISTRY","source":"custom","activityWeightBps":2500,"examWeightBps":7500},"""
        + """{"subjectCode":"PHYSICS_CHEMISTRY","source":"official","examWeightBps":7500,"activityWeightBps":2500}]""";

    private const string ShuffledCoefficients =
        """[{"coefficient":9,"subjectCode":"MATH","streamCode":"*","levelCode":"*","source":"custom"},"""
        + """{"coefficient":2,"subjectCode":"PHILOSOPHY","streamCode":"*","levelCode":"2BAC","source":"official"},"""
        + """{"coefficient":7,"subjectCode":"PHYSICS_CHEMISTRY","streamCode":"2BACSP","levelCode":"2BAC","source":"official"},"""
        + """{"coefficient":7,"subjectCode":"MATH","streamCode":"*","levelCode":"*","source":"official"}]""";

    private const string ShuffledExamCounts =
        """[{"examCount":4,"subjectCode":"PHYSICS_CHEMISTRY","levelCode":"2BAC","source":"official"},"""
        + """{"examCount":4,"subjectCode":"MATH","levelCode":"*","source":"official"}]""";

    private const string ShuffledGrading =
        """{"scaleMax":20,"passMark":10,"commentBands":"""
        + PackageTestData.CommentBands
        + ""","mentionBands":"""
        + PackageTestData.MentionBands
        + """}""";

    [Fact]
    public void ParseValidPackageReturnsNormalizedModel()
    {
        RulePackageResult result = RulePackageCodec.Parse(PackageTestData.ValidPackage(), PackageTestData.QualifiantContext());

        Assert.True(result.Ok);
        Assert.Empty(result.Diagnostics);
        RulePackage package = result.Package!;
        Assert.Equal(RulePackageFormat.SupportedSchemaVersion, package.SchemaVersion);
        Assert.Equal(RulePackageFormat.SupportedAlgorithm, package.Algorithm);
        Assert.Equal("2026/2027", package.SchoolYear);
        Assert.Equal(PackageTestData.Qualifiant, package.CycleCode);
        Assert.Equal(new DateOnly(2026, 8, 1), package.Applicability.EffectiveFrom);
        Assert.Equal(new DateOnly(2027, 7, 31), package.Applicability.EffectiveTo);
        Assert.Equal("official", package.Source.Kind);
        Assert.Equal("MEN/2026/AA6", package.Source.MemoRef);
        Assert.Equal("Official renewal 2026/2027", package.Source.Note);
        Assert.Equal(10, package.Grading.PassMark);
        Assert.Equal(20, package.Grading.ScaleMax);
        Assert.Null(package.AbsenceRisk);

        // Rows are returned in canonical (ordinal) key order.
        Assert.Equal(
            ["*|*|MATH|custom", "*|*|MATH|official", "2BAC|*|PHILOSOPHY|official", "2BAC|2BACSP|PHYSICS_CHEMISTRY|official"],
            package.Coefficients.Select(row => $"{row.LevelCode}|{row.StreamCode}|{row.SubjectCode}|{row.Source}"));
        Assert.Equal(
            ["*|MATH|official", "*|PHYSICS_CHEMISTRY|custom", "*|PHYSICS_CHEMISTRY|official"],
            package.Weights.Select(row => $"{row.LevelCode}|{row.SubjectCode}|{row.Source}"));
    }

    [Fact]
    public void ParseValidPackageContentHashIsSha256OfCanonicalBytes()
    {
        RulePackageResult result = RulePackageCodec.Parse(PackageTestData.ValidPackage(), PackageTestData.QualifiantContext());

        Assert.True(result.Ok);
        string expected = Convert.ToHexString(
                SHA256.HashData(Encoding.UTF8.GetBytes(RulePackageCodec.Serialize(result.Package!))))
            .ToLowerInvariant();
        Assert.Equal(expected, result.ContentHash);
        Assert.Equal(RulePackageCodec.Serialize(result.Package!), result.CanonicalJson);
        Assert.Matches("^[0-9a-f]{64}$", result.ContentHash!);
    }

    [Fact]
    public void ParsedCollectionsCannotMutateReviewedCanonicalContent()
    {
        RulePackageResult parsed = RulePackageCodec.Parse(PackageTestData.ValidPackage(), PackageTestData.QualifiantContext());
        Assert.True(parsed.Ok);
        var coefficients = Assert.IsAssignableFrom<IList<RulePackageCoefficient>>(parsed.Package!.Coefficients);
        var mentions = Assert.IsAssignableFrom<IList<RulePackageBand>>(parsed.Package.Grading.MentionBands);

        Assert.Throws<NotSupportedException>(() => coefficients.Clear());
        Assert.Throws<NotSupportedException>(() => mentions.Clear());
        Assert.Equal(parsed.CanonicalJson, RulePackageCodec.Serialize(parsed.Package));
        Assert.Equal(parsed.ContentHash, RulePackageCodec.ContentHash(parsed.Package));
    }

    [Fact]
    public void DocumentedCustomExampleParsesAndRoundTrips()
    {
        const string example = """
            {
              "schemaVersion": 1,
              "algorithm": "pencil2.stage-rules/current-v1",
              "schoolYear": "2026/2027",
              "cycleCode": "secondary_qualifiant",
              "applicability": {"effectiveFrom": "2026-08-01", "effectiveTo": "2027-07-31"},
              "source": {"kind": "custom", "memoRef": "example-only"},
              "grading": {
                "passMark": 10, "scaleMax": 20,
                "mentionBands": [{"key": "all", "label": "Example", "min": 0, "max": 20}],
                "commentBands": [{"key": "all", "label": "Example", "min": 0, "max": 20}]
              },
              "coefficients": [{"levelCode": "2BAC", "streamCode": "2BACSP", "subjectCode": "MATH", "coefficient": 1, "source": "custom"}],
              "examCounts": [{"levelCode": "2BAC", "subjectCode": "MATH", "examCount": 1, "source": "custom"}],
              "weights": [{"subjectCode": "MATH", "examWeightBps": 10000, "activityWeightBps": 0, "source": "custom"}]
            }
            """;

        RulePackageResult parsed = RulePackageCodec.Parse(example, PackageTestData.QualifiantContext());
        Assert.True(parsed.Ok);
        RulePackageResult roundTrip = RulePackageCodec.Parse(parsed.CanonicalJson, PackageTestData.QualifiantContext());
        Assert.True(roundTrip.Ok);
        Assert.Equal(parsed.ContentHash, roundTrip.ContentHash);
    }

    [Fact]
    public void ParseExportRoundtripYieldsIdenticalModelAndHash()
    {
        RulePackageResult first = RulePackageCodec.Parse(
            PackageTestData.ValidPackage(absenceRisk: PackageTestData.DefaultAbsenceRisk),
            PackageTestData.QualifiantContext());
        Assert.True(first.Ok);

        string exported = RulePackageCodec.Serialize(first.Package!, indented: true);
        RulePackageResult second = RulePackageCodec.Parse(exported, PackageTestData.QualifiantContext());

        Assert.True(second.Ok);
        Assert.Equal(first.ContentHash, second.ContentHash);
        AssertPackageValuesEqual(first.Package!, second.Package!);
    }

    [Fact]
    public void ParseSemanticallyIdenticalInputWithShuffledKeysAndRowsHasSameContentHash()
    {
        string baseline = PackageTestData.ValidPackage();
        string shuffled =
            "{\"weights\":" + ShuffledWeights
            + ",\"coefficients\":" + ShuffledCoefficients
            + ",\"examCounts\":" + ShuffledExamCounts
            + ",\"grading\":" + ShuffledGrading
            + ",\"source\":{\"note\":\"Official renewal 2026/2027\",\"memoRef\":\"MEN/2026/AA6\",\"kind\":\"official\"}"
            + ",\"applicability\":{\"effectiveTo\":\"2027-07-31\",\"effectiveFrom\":\"2026-08-01\"}"
            + ",\"cycleCode\":\"secondary_qualifiant\""
            + ",\"schoolYear\":\"2026/2027\""
            + ",\"algorithm\":\"pencil2.stage-rules/current-v1\""
            + ",\"schemaVersion\": 1}";

        RulePackageResult baselineResult = RulePackageCodec.Parse(baseline, PackageTestData.QualifiantContext());
        RulePackageResult shuffledResult = RulePackageCodec.Parse(shuffled, PackageTestData.QualifiantContext());

        Assert.True(baselineResult.Ok);
        Assert.True(shuffledResult.Ok);
        Assert.Equal(baselineResult.ContentHash, shuffledResult.ContentHash);
    }

    [Fact]
    public void ParseMeaningfulPackageChangeChangesContentHash()
    {
        RulePackageResult baseline = RulePackageCodec.Parse(PackageTestData.ValidPackage(), PackageTestData.QualifiantContext());
        RulePackageResult changed = RulePackageCodec.Parse(
            PackageTestData.ValidPackage(
                weights: """[{"subjectCode":"MATH","examWeightBps":9000,"activityWeightBps":1000,"source":"official"},{"subjectCode":"PHYSICS_CHEMISTRY","examWeightBps":7500,"activityWeightBps":2500,"source":"official"},{"subjectCode":"PHYSICS_CHEMISTRY","examWeightBps":7500,"activityWeightBps":2500,"source":"custom"}]"""),
            PackageTestData.QualifiantContext());

        Assert.True(baseline.Ok);
        Assert.True(changed.Ok);
        Assert.NotEqual(baseline.ContentHash, changed.ContentHash);
    }

    [Fact]
    public void DefaultsMatchCurrentStageThresholdsAndRiskConfig()
    {
        RulePackageGrading grading = RulePackageDefaults.Grading();

        Assert.Equal(StageThresholds.PassMark, grading.PassMark);
        Assert.Equal(StageThresholds.ScaleMax, grading.ScaleMax);
        Assert.Equal(StageThresholds.MentionBandsQualifiant.Count, grading.MentionBands.Count);
        Assert.Equal(StageThresholds.GradeCommentBandsQualifiant.Count, grading.CommentBands.Count);
        Assert.Equal(
            StageThresholds.MentionBandsQualifiant.Select(band => (band.Key, band.Label, band.Min, band.Max)),
            grading.MentionBands.Select(band => (band.Key, band.Label, band.Min, band.Max)));
        Assert.Equal(
            StageThresholds.GradeCommentBandsQualifiant.Select(band => (band.Key, band.Label, band.Min, band.Max)),
            grading.CommentBands.Select(band => (band.Key, band.Label, band.Min, band.Max)));

        RulePackageAbsenceRisk risk = RulePackageDefaults.AbsenceRisk();
        RiskConfig config = RiskConfig.Default;
        Assert.Equal(config.RiskHours, risk.RiskHours);
        Assert.Equal(config.CriticalHours, risk.CriticalHours);
        Assert.Equal(config.SaturationHours, risk.SaturationHours);
        Assert.Equal(config.RateGain, risk.RateGain);
        Assert.Equal(config.AbsenceWeight, risk.AbsenceWeight);
        Assert.Equal(config.DisciplineWeight, risk.DisciplineWeight);
        Assert.Equal(config.DisciplineGain, risk.DisciplineGain);
    }

    [Fact]
    public void DefaultsSerializeToAValidPackageWhichReparses()
    {
        // A package authored from the export path must contain the current defaults verbatim.
        var package = new RulePackage(
            RulePackageFormat.SupportedSchemaVersion,
            RulePackageFormat.SupportedAlgorithm,
            "2026/2027",
            PackageTestData.Qualifiant,
            new RulePackageApplicability(new DateOnly(2026, 8, 1), new DateOnly(2027, 7, 31)),
            new RulePackageSource(RulePackageSourceKinds.Official, "MEN/2026/AA6", null),
            RulePackageDefaults.Grading(),
            Array.Empty<RulePackageCoefficient>(),
            Array.Empty<RulePackageExamCount>(),
            Array.Empty<RulePackageSubjectWeight>(),
            RulePackageDefaults.AbsenceRisk());

        string exported = RulePackageCodec.Serialize(package, indented: true);
        RulePackageResult reparsed = RulePackageCodec.Parse(exported, PackageTestData.QualifiantContext());

        Assert.True(reparsed.Ok);
        AssertPackageValuesEqual(package, reparsed.Package!);
        Assert.DoesNotContain("\"note\"", exported); // null note is omitted
    }

    [Fact]
    public void ParseCatalogCodesWithWrongCaseAreCanonicalizedToCatalogSpelling()
    {
        RulePackageResult result = RulePackageCodec.Parse(
            PackageTestData.ValidPackage(
                coefficients: """[{"levelCode":"2bac","streamCode":"2bacsp","subjectCode":"math","coefficient":7,"source":"OFFICIAL"}]"""),
            PackageTestData.QualifiantContext());

        Assert.True(result.Ok);
        RulePackageCoefficient row = Assert.Single(result.Package!.Coefficients);
        Assert.Equal("2BAC", row.LevelCode);
        Assert.Equal("2BACSP", row.StreamCode);
        Assert.Equal("MATH", row.SubjectCode);
        Assert.Equal("official", row.Source);
    }

    [Fact]
    public void ParseWildcardKeysArePreservedAndValid()
    {
        RulePackageResult result = RulePackageCodec.Parse(PackageTestData.ValidPackage(), PackageTestData.QualifiantContext());

        Assert.True(result.Ok);
        Assert.Contains(result.Package!.Coefficients, row => row.LevelCode == "*" && row.StreamCode == "*");
        Assert.Contains(result.Package.ExamCounts, row => row.LevelCode == "*");
        Assert.Contains(result.Package.Weights, row => row.LevelCode == "*");
    }

    [Fact]
    public void ParseExplicitPerLevelWeightsRoundTripAndNormalize()
    {
        RulePackageResult parsed = RulePackageCodec.Parse(
            PackageTestData.ValidPackage(
                weights: """[{"levelCode":"2bac","subjectCode":"math","examWeightBps":8000,"activityWeightBps":2000,"source":"OFFICIAL"}]"""),
            PackageTestData.QualifiantContext());

        Assert.True(parsed.Ok);
        RulePackageSubjectWeight weight = Assert.Single(parsed.Package!.Weights);
        Assert.Equal("2BAC", weight.LevelCode);
        Assert.Equal("MATH", weight.SubjectCode);
        Assert.Equal("official", weight.Source);

        string exported = RulePackageCodec.Serialize(parsed.Package, indented: true);
        Assert.Contains("\"levelCode\": \"2BAC\"", exported, StringComparison.Ordinal);
        RulePackageResult reparsed = RulePackageCodec.Parse(exported, PackageTestData.QualifiantContext());
        Assert.True(reparsed.Ok);
        Assert.Equal(parsed.ContentHash, reparsed.ContentHash);
    }

    [Fact]
    public void ParseAbsenceRiskPresentParsesAndRoundtrips()
    {
        RulePackageResult result = RulePackageCodec.Parse(
            PackageTestData.ValidPackage(absenceRisk: PackageTestData.DefaultAbsenceRisk),
            PackageTestData.QualifiantContext());

        Assert.True(result.Ok);
        RulePackageAbsenceRisk risk = result.Package!.AbsenceRisk!;
        Assert.Equal(8, risk.RiskHours);
        Assert.Equal(24, risk.CriticalHours);
        Assert.Equal(0.6, risk.AbsenceWeight);
        Assert.Equal(0.4, risk.DisciplineWeight);

        string exported = RulePackageCodec.Serialize(result.Package);
        RulePackageResult reparsed = RulePackageCodec.Parse(exported, PackageTestData.QualifiantContext());
        Assert.True(reparsed.Ok);
        Assert.Equal(result.Package.AbsenceRisk, reparsed.Package!.AbsenceRisk);
    }

    [Fact]
    public void SerializeOmitsEntirelyAbsentAbsenceRiskSection()
    {
        RulePackageResult result = RulePackageCodec.Parse(PackageTestData.ValidPackage(), PackageTestData.QualifiantContext());
        Assert.True(result.Ok);

        string exported = RulePackageCodec.Serialize(result.Package!);
        Assert.DoesNotContain("absenceRisk", exported);
        Assert.Contains("\"note\":\"Official renewal 2026/2027\"", exported);
    }

    [Fact]
    public void ParseInvalidDestinationThrowsInsteadOfValidating()
    {
        // A caller bug (garbage destination) must be loud, not a package diagnostic.
        Assert.Throws<ArgumentException>(() =>
            RulePackageCodec.Parse(PackageTestData.ValidPackage(), PackageTestData.QualifiantContext(schoolYear: "2026")));
        Assert.Throws<ArgumentException>(() =>
            RulePackageCodec.Parse(PackageTestData.ValidPackage(), PackageTestData.QualifiantContext(schoolYear: "0000/0001")));
        Assert.Throws<ArgumentNullException>(() =>
            RulePackageCodec.Parse(PackageTestData.ValidPackage(), null!));
        Assert.Throws<ArgumentException>(() =>
            RulePackageCodec.Parse(PackageTestData.ValidPackage(),
                new RulePackageValidationContext("2026/2027", "not_a_cycle", Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>(), Array.Empty<RulePackageLevelStreamAssociation>())));
    }

    [Fact]
    public void ParseCatalogContainingWildcardSentinelThrowsInsteadOfValidating()
    {
        Assert.Throws<ArgumentException>(() =>
            RulePackageCodec.Parse(PackageTestData.ValidPackage(),
                new RulePackageValidationContext("2026/2027", PackageTestData.Qualifiant, ["*", "TC"], Array.Empty<string>(), Array.Empty<string>(), Array.Empty<RulePackageLevelStreamAssociation>())));
    }

    private static void AssertPackageValuesEqual(RulePackage expected, RulePackage actual)
    {
        Assert.Equal(expected.SchemaVersion, actual.SchemaVersion);
        Assert.Equal(expected.Algorithm, actual.Algorithm);
        Assert.Equal(expected.SchoolYear, actual.SchoolYear);
        Assert.Equal(expected.CycleCode, actual.CycleCode);
        Assert.Equal(expected.Applicability, actual.Applicability);
        Assert.Equal(expected.Source, actual.Source);
        Assert.Equal(expected.Grading.PassMark, actual.Grading.PassMark);
        Assert.Equal(expected.Grading.ScaleMax, actual.Grading.ScaleMax);
        Assert.Equal(expected.Grading.MentionBands.OrderBy(band => band.Min),
            actual.Grading.MentionBands.OrderBy(band => band.Min));
        Assert.Equal(expected.Grading.CommentBands.OrderBy(band => band.Min),
            actual.Grading.CommentBands.OrderBy(band => band.Min));
        Assert.Equal<RulePackageCoefficient>(expected.Coefficients, actual.Coefficients);
        Assert.Equal<RulePackageExamCount>(expected.ExamCounts, actual.ExamCounts);
        Assert.Equal<RulePackageSubjectWeight>(expected.Weights, actual.Weights);
        Assert.Equal(expected.AbsenceRisk, actual.AbsenceRisk);
    }
}
