// Pencil2 — validation tests: malformed, unsupported, out-of-scope and inconsistent packages.
using Pencil2.Application.StageRules.Packages;
using Xunit;

namespace Pencil2.Application.Tests.StageRules.Packages;

public sealed class RulePackageValidationTests
{
    // ---- Malformed / not JSON at all ----

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("{")]
    [InlineData("{\"schemaVersion\":")]
    [InlineData("{\"a\":1} trailing")]
    [InlineData("{\"a\":1,}")]
    [InlineData("{\"a\":/*comment*/1}")]
    [InlineData("{\"a\":NaN}")]
    [InlineData("[1,2,3]")]
    [InlineData("42")]
    [InlineData("\"just a string\"")]
    public void MalformedOrWrongRootIsRejected(string? json)
    {
        RulePackageResult result = RulePackageCodec.Parse(json, PackageTestData.QualifiantContext());

        Assert.False(result.Ok);
        Assert.Null(result.Package);
        Assert.Contains(result.Diagnostics,
            diagnostic => diagnostic.Code is RulePackageDiagnosticCodes.MalformedJson
                or RulePackageDiagnosticCodes.UnexpectedRoot);
    }

    [Fact]
    public void ExceedsInputBoundIsRejected()
    {
        string json = new('x', RulePackageFormat.MaxInputChars + 1);

        RulePackageResult result = RulePackageCodec.Parse(json, PackageTestData.QualifiantContext());

        PackageTestData.AssertRejected(result, RulePackageDiagnosticCodes.InputTooLarge);
    }

    [Fact]
    public void ExceedsDepthBoundIsRejected()
    {
        string json = "{\"schemaVersion\":1,\"nest\":" + new string('[', 40) + "1" + new string(']', 40) + "}";

        RulePackageResult result = RulePackageCodec.Parse(json, PackageTestData.QualifiantContext());

        PackageTestData.AssertRejected(result, RulePackageDiagnosticCodes.MalformedJson);
    }

    // ---- Unsupported format identities ----

    [Theory]
    [InlineData("2", RulePackageDiagnosticCodes.UnsupportedSchema)]
    [InlineData("0", RulePackageDiagnosticCodes.UnsupportedSchema)]
    [InlineData("1.5", RulePackageDiagnosticCodes.TypeMismatch)]
    [InlineData("\"1\"", RulePackageDiagnosticCodes.TypeMismatch)]
    public void UnsupportedOrInvalidSchemaVersionIsRejected(string schemaVersion, string expectedCode) =>
        PackageTestData.AssertRejected(
            RulePackageCodec.Parse(PackageTestData.ValidPackage(schemaVersion: schemaVersion), PackageTestData.QualifiantContext()),
            expectedCode);

    [Theory]
    [InlineData("pencil2.stage-rules/current-v2", RulePackageDiagnosticCodes.UnsupportedAlgorithm)]
    [InlineData("future-magic", RulePackageDiagnosticCodes.UnsupportedAlgorithm)]
    [InlineData("Pencil2.Stage-Rules/current-v1", RulePackageDiagnosticCodes.UnsupportedAlgorithm)]
    public void UnsupportedAlgorithmIsRejected(string algorithm, string expectedCode) =>
        PackageTestData.AssertRejected(
            RulePackageCodec.Parse(PackageTestData.ValidPackage(algorithm: algorithm), PackageTestData.QualifiantContext()),
            expectedCode);

    // ---- Unknown / duplicated JSON fields ----

    [Theory]
    [InlineData("\"schemaVersion\":1,", "\"schemaVersion\":1,\"bogusRoot\":true,", RulePackageDiagnosticCodes.UnknownField)]
    [InlineData("\"passMark\":10,", "\"passMark\":10,\"mystery\":1,", RulePackageDiagnosticCodes.UnknownField)]
    [InlineData("\"cycleCode\":\"secondary_qualifiant\"", "\"cycleCode\":\"secondary_qualifiant\",\"cycleCode\":\"secondary_qualifiant\"", RulePackageDiagnosticCodes.DuplicateJsonProperty)]
    [InlineData("\"memoRef\":\"MEN/2026/AA6\"", "\"memoRef\":\"MEN/2026/AA6\",\"memoRef\":\"MEN/2026/AA6\"", RulePackageDiagnosticCodes.DuplicateJsonProperty)]
    public void UnknownOrDuplicateJsonFieldsAreRejected(string find, string replace, string expectedCode) =>
        PackageTestData.AssertRejected(
            RulePackageCodec.Parse(PackageTestData.ValidPackage().Replace(find, replace), PackageTestData.QualifiantContext()),
            expectedCode);

    [Fact]
    public void DuplicateJsonPropertyInsideArrayItemIsRejected()
    {
        string json = PackageTestData.ValidPackage(
            weights: """[{"subjectCode":"MATH","subjectCode":"MATH","examWeightBps":10000,"activityWeightBps":0,"source":"official"}]""");

        RulePackageResult result = RulePackageCodec.Parse(json, PackageTestData.QualifiantContext());

        PackageTestData.AssertRejected(result, RulePackageDiagnosticCodes.DuplicateJsonProperty);
    }

    // ---- Wrong destination / wrong catalog ----

    [Theory]
    [InlineData("2025/2026", RulePackageDiagnosticCodes.ScopeMismatch)]
    [InlineData("2026", RulePackageDiagnosticCodes.InvalidSchoolYear)]
    [InlineData("2027/2026", RulePackageDiagnosticCodes.InvalidSchoolYear)]
    [InlineData("0000/0001", RulePackageDiagnosticCodes.InvalidSchoolYear)]
    [InlineData("abcd/efgh", RulePackageDiagnosticCodes.InvalidSchoolYear)]
    public void WrongOrInvalidSchoolYearIsRejected(string schoolYear, string expectedCode) =>
        PackageTestData.AssertRejected(
            RulePackageCodec.Parse(PackageTestData.ValidPackage(schoolYear: schoolYear), PackageTestData.QualifiantContext()),
            expectedCode);

    [Theory]
    [InlineData("primary", RulePackageDiagnosticCodes.ScopeMismatch)]
    [InlineData("secondary_collegial", RulePackageDiagnosticCodes.ScopeMismatch)]
    [InlineData("not_a_cycle", RulePackageDiagnosticCodes.InvalidCycle)]
    public void WrongOrUnknownCycleIsRejected(string cycleCode, string expectedCode) =>
        PackageTestData.AssertRejected(
            RulePackageCodec.Parse(PackageTestData.ValidPackage(cycleCode: cycleCode), PackageTestData.QualifiantContext()),
            expectedCode);

    [Theory]
    [InlineData("""[{"levelCode":"4APIC","streamCode":"*","subjectCode":"MATH","coefficient":7,"source":"official"}]""", RulePackageDiagnosticCodes.InvalidCatalogCode)]
    [InlineData("""[{"levelCode":"*","streamCode":"STE","subjectCode":"MATH","coefficient":7,"source":"official"}]""", RulePackageDiagnosticCodes.InvalidCatalogCode)]
    [InlineData("""[{"levelCode":"*","streamCode":"*","subjectCode":"NOT_A_SUBJECT","coefficient":7,"source":"official"}]""", RulePackageDiagnosticCodes.InvalidCatalogCode)]
    [InlineData("""[{"levelCode":"*","streamCode":"*","subjectCode":"*","coefficient":7,"source":"official"}]""", RulePackageDiagnosticCodes.InvalidCatalogCode)]
    public void CoefficientWithUnknownOrWildcardSubjectIsRejected(string coefficients, string expectedCode) =>
        PackageTestData.AssertRejected(
            RulePackageCodec.Parse(PackageTestData.ValidPackage(coefficients: coefficients), PackageTestData.QualifiantContext()),
            expectedCode);

    [Theory]
    [InlineData("""[{"levelCode":"STE","subjectCode":"MATH","examCount":4,"source":"official"}]""", RulePackageDiagnosticCodes.InvalidCatalogCode)]
    [InlineData("""[{"levelCode":"*","subjectCode":"NOT_A_SUBJECT","examCount":4,"source":"official"}]""", RulePackageDiagnosticCodes.InvalidCatalogCode)]
    [InlineData("""[{"levelCode":"*","subjectCode":"*","examCount":4,"source":"official"}]""", RulePackageDiagnosticCodes.InvalidCatalogCode)]
    public void ExamCountWithUnknownOrWildcardSubjectIsRejected(string examCounts, string expectedCode) =>
        PackageTestData.AssertRejected(
            RulePackageCodec.Parse(PackageTestData.ValidPackage(examCounts: examCounts), PackageTestData.QualifiantContext()),
            expectedCode);

    [Fact]
    public void WeightWithUnknownSubjectIsRejected()
    {
        string weights = """[{"subjectCode":"NOT_A_SUBJECT","examWeightBps":10000,"activityWeightBps":0,"source":"official"}]""";

        PackageTestData.AssertRejected(
            RulePackageCodec.Parse(PackageTestData.ValidPackage(weights: weights), PackageTestData.QualifiantContext()),
            RulePackageDiagnosticCodes.InvalidCatalogCode);
    }

    [Fact]
    public void CollegialDestinationRejectsQualifiantStream()
    {
        // The destination catalog, not the file, decides which codes are valid.
        string json = PackageTestData.ValidPackage(
            cycleCode: PackageTestData.Collegial,
            coefficients: """[{"levelCode":"1APIC","streamCode":"TCS","subjectCode":"MATH","coefficient":7,"source":"official"}]""");

        PackageTestData.AssertRejected(
            RulePackageCodec.Parse(json, PackageTestData.CollegialContext()),
            RulePackageDiagnosticCodes.InvalidCatalogCode);
    }

    [Theory]
    [InlineData("TC", "2BACSP", false)]
    [InlineData("2BAC", "2BACSP", true)]
    [InlineData("*", "2BACSP", true)]
    [InlineData("TC", "*", true)]
    public void ConcreteLevelAndStreamMustBelongToSameDestinationContext(string level, string stream, bool accepted)
    {
        string coefficients = $$"""[{"levelCode":"{{level}}","streamCode":"{{stream}}","subjectCode":"MATH","coefficient":7,"source":"official"}]""";
        RulePackageResult parsed = RulePackageCodec.Parse(
            PackageTestData.ValidPackage(coefficients: coefficients), PackageTestData.QualifiantContext());

        Assert.Equal(accepted, parsed.Ok);
        if (!accepted)
        {
            PackageTestData.AssertRejected(parsed, RulePackageDiagnosticCodes.InvalidLevelStream);
            Assert.Contains(parsed.Diagnostics, diagnostic => diagnostic.Path == "$.coefficients[0]");
        }
    }

    // ---- Duplicate normalized keys ----

    [Fact]
    public void CoefficientSameKeySameSourceTwiceIsRejected()
    {
        string json = PackageTestData.ValidPackage(
            coefficients: """[{"levelCode":"2BAC","streamCode":"*","subjectCode":"PHILOSOPHY","coefficient":2,"source":"official"},{"levelCode":"2bac","streamCode":"*","subjectCode":"PHILOSOPHY","coefficient":5,"source":"official"}]""");

        RulePackageResult result = RulePackageCodec.Parse(json, PackageTestData.QualifiantContext());

        PackageTestData.AssertRejected(result, RulePackageDiagnosticCodes.DuplicateRuleKey);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Path == "$.coefficients[1]");
    }

    [Fact]
    public void CoefficientSameKeyCustomAndOfficialAreBothAccepted()
    {
        // The official/custom override pair is the designed precedence mechanism, not a duplicate.
        string json = PackageTestData.ValidPackage(
            coefficients: """[{"levelCode":"2BAC","streamCode":"*","subjectCode":"PHILOSOPHY","coefficient":2,"source":"official"},{"levelCode":"2bac","streamCode":"*","subjectCode":"PHILOSOPHY","coefficient":5,"source":"custom"}]""");

        RulePackageResult result = RulePackageCodec.Parse(json, PackageTestData.QualifiantContext());

        Assert.True(result.Ok);
        Assert.Equal(2, result.Package!.Coefficients.Count);
    }

    [Fact]
    public void ExamCountSameKeyTwiceIsRejected()
    {
        string json = PackageTestData.ValidPackage(
            examCounts: """[{"levelCode":"*","subjectCode":"MATH","examCount":4,"source":"official"},{"levelCode":"*","subjectCode":"MATH","examCount":2,"source":"official"}]""");

        PackageTestData.AssertRejected(
            RulePackageCodec.Parse(json, PackageTestData.QualifiantContext()),
            RulePackageDiagnosticCodes.DuplicateRuleKey);
    }

    [Fact]
    public void WeightSameSubjectSameSourceTwiceIsRejected()
    {
        string json = PackageTestData.ValidPackage(
            weights: """[{"subjectCode":"MATH","examWeightBps":10000,"activityWeightBps":0,"source":"official"},{"subjectCode":"math","examWeightBps":7500,"activityWeightBps":2500,"source":"official"}]""");

        PackageTestData.AssertRejected(
            RulePackageCodec.Parse(json, PackageTestData.QualifiantContext()),
            RulePackageDiagnosticCodes.DuplicateRuleKey);
    }

    [Fact]
    public void WeightSameSubjectDifferentLevelsIsAcceptedAndInvalidLevelIsRejected()
    {
        string validJson = PackageTestData.ValidPackage(
            weights: """[{"levelCode":"TC","subjectCode":"MATH","examWeightBps":10000,"activityWeightBps":0,"source":"official"},{"levelCode":"2BAC","subjectCode":"MATH","examWeightBps":8000,"activityWeightBps":2000,"source":"official"}]""");
        RulePackageResult valid = RulePackageCodec.Parse(validJson, PackageTestData.QualifiantContext());
        Assert.True(valid.Ok);
        Assert.Equal(2, valid.Package!.Weights.Count);

        string invalidLevelJson = PackageTestData.ValidPackage(
            weights: """[{"levelCode":"NOPE","subjectCode":"MATH","examWeightBps":10000,"activityWeightBps":0,"source":"official"}]""");
        PackageTestData.AssertRejected(
            RulePackageCodec.Parse(invalidLevelJson, PackageTestData.QualifiantContext()),
            RulePackageDiagnosticCodes.InvalidCatalogCode);
    }

    // ---- Numeric policy values: finite, integral, in range ----

    [Theory]
    [InlineData("\"passMark\":1e400,", RulePackageDiagnosticCodes.NonFiniteNumber)]
    [InlineData("\"passMark\":NaN,", RulePackageDiagnosticCodes.MalformedJson)]
    public void NonFinitePassMarkIsRejected(string passMarkFragment, string expectedCode) =>
        PackageTestData.AssertRejected(
            RulePackageCodec.Parse(
                PackageTestData.ValidPackage(grading: PackageTestData.Grading(PackageTestData.MentionBands, PackageTestData.CommentBands)
                    .Replace("\"passMark\":10,", passMarkFragment)),
                PackageTestData.QualifiantContext()),
            expectedCode);

    [Theory]
    [InlineData(0)]
    [InlineData(21)]
    [InlineData(-3)]
    public void CoefficientOutOfRangeIsRejected(int coefficient) =>
        PackageTestData.AssertRejected(
            RulePackageCodec.Parse(
                PackageTestData.ValidPackage(coefficients: $$"""[{"levelCode":"*","streamCode":"*","subjectCode":"MATH","coefficient":{{coefficient}},"source":"official"}]"""),
                PackageTestData.QualifiantContext()),
            RulePackageDiagnosticCodes.OutOfRange);

    [Theory]
    [InlineData(0)]
    [InlineData(13)]
    public void ExamCountOutOfRangeIsRejected(int examCount) =>
        PackageTestData.AssertRejected(
            RulePackageCodec.Parse(
                PackageTestData.ValidPackage(examCounts: $$"""[{"levelCode":"*","subjectCode":"MATH","examCount":{{examCount}},"source":"official"}]"""),
                PackageTestData.QualifiantContext()),
            RulePackageDiagnosticCodes.OutOfRange);

    [Fact]
    public void NonIntegerCoefficientIsRejected() =>
        PackageTestData.AssertRejected(
            RulePackageCodec.Parse(
                PackageTestData.ValidPackage(coefficients: """[{"levelCode":"*","streamCode":"*","subjectCode":"MATH","coefficient":3.5,"source":"official"}]"""),
                PackageTestData.QualifiantContext()),
            RulePackageDiagnosticCodes.TypeMismatch);

    [Theory]
    [InlineData(9000, 500)]
    [InlineData(10000, 1)]
    [InlineData(0, 0)]
    public void WeightsNotSummingTo10000AreRejected(int examWeightBps, int activityWeightBps) =>
        PackageTestData.AssertRejected(
            RulePackageCodec.Parse(
                PackageTestData.ValidPackage(weights: $$"""[{"subjectCode":"MATH","examWeightBps":{{examWeightBps}},"activityWeightBps":{{activityWeightBps}},"source":"official"}]"""),
                PackageTestData.QualifiantContext()),
            RulePackageDiagnosticCodes.WeightSumMismatch);

    [Fact]
    public void NegativeWeightIsRejected() =>
        PackageTestData.AssertRejected(
            RulePackageCodec.Parse(
                PackageTestData.ValidPackage(weights: """[{"subjectCode":"MATH","examWeightBps":-500,"activityWeightBps":10500,"source":"official"}]"""),
                PackageTestData.QualifiantContext()),
            RulePackageDiagnosticCodes.OutOfRange);

    [Fact]
    public void NonIntegerWeightIsRejected() =>
        PackageTestData.AssertRejected(
            RulePackageCodec.Parse(
                PackageTestData.ValidPackage(weights: """[{"subjectCode":"MATH","examWeightBps":7500.5,"activityWeightBps":2499.5,"source":"official"}]"""),
                PackageTestData.QualifiantContext()),
            RulePackageDiagnosticCodes.TypeMismatch);

    // ---- Applicability window ----

    [Theory]
    [InlineData("2027-07-31", "2026-08-01", RulePackageDiagnosticCodes.InvalidApplicability)]
    [InlineData("2026-07-31", "2027-07-31", RulePackageDiagnosticCodes.InvalidApplicability)]
    [InlineData("2026-08-01", "2027-08-01", RulePackageDiagnosticCodes.InvalidApplicability)]
    [InlineData("01/08/2026", "2027-07-31", RulePackageDiagnosticCodes.InvalidApplicability)]
    [InlineData("2026-13-01", "2027-07-31", RulePackageDiagnosticCodes.InvalidApplicability)]
    public void InvalidApplicabilityIsRejected(string from, string to, string expectedCode) =>
        PackageTestData.AssertRejected(
            RulePackageCodec.Parse(
                PackageTestData.ValidPackage(applicability: $$"""{"effectiveFrom":"{{from}}","effectiveTo":"{{to}}"}"""),
                PackageTestData.QualifiantContext()),
            expectedCode);

    [Theory]
    [InlineData("2026-08-01", "2026-12-31")]   // sub-year window is compatible
    [InlineData("2027-01-01", "2027-07-31")]
    [InlineData("2026-08-01", "2027-07-31")]   // exactly the school year
    public void ApplicabilityWithinSchoolYearIsAccepted(string from, string to) =>
        Assert.True(RulePackageCodec.Parse(
            PackageTestData.ValidPackage(applicability: $$"""{"effectiveFrom":"{{from}}","effectiveTo":"{{to}}"}"""),
            PackageTestData.QualifiantContext()).Ok);

    // ---- Pass scale ----

    [Theory]
    [InlineData("0", "20", RulePackageDiagnosticCodes.InvalidPassScale)]
    [InlineData("-1", "20", RulePackageDiagnosticCodes.InvalidPassScale)]
    [InlineData("21", "20", RulePackageDiagnosticCodes.InvalidPassScale)]
    [InlineData("10", "0", RulePackageDiagnosticCodes.InvalidPassScale)]
    [InlineData("10", "-20", RulePackageDiagnosticCodes.InvalidPassScale)]
    public void InvalidPassScaleIsRejected(string passMark, string scaleMax, string expectedCode) =>
        PackageTestData.AssertRejected(
            RulePackageCodec.Parse(
                PackageTestData.ValidPackage(grading: PackageTestData.Grading(
                    PackageTestData.MentionBands, PackageTestData.CommentBands, passMark, scaleMax)),
                PackageTestData.QualifiantContext()),
            expectedCode);

    [Fact]
    public void UnsupportedScaleIsRejectedEvenWhenBandsCoverIt()
    {
        string bands = """[{"key":"all","label":"All","min":0,"max":100}]""";
        string grading = PackageTestData.Grading(bands, bands, "50", "100");

        RulePackageResult parsed = RulePackageCodec.Parse(
            PackageTestData.ValidPackage(grading: grading), PackageTestData.QualifiantContext());

        PackageTestData.AssertRejected(parsed, RulePackageDiagnosticCodes.InvalidPassScale);
        Assert.Contains(parsed.Diagnostics, diagnostic => diagnostic.Path == "$.grading.scaleMax");
    }

    // ---- Bands: ordering, coverage, endpoints, keys ----

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EmptyBandListIsRejectedWithoutThrowing(bool mention)
    {
        string grading = PackageTestData.Grading(
            mention ? "[]" : PackageTestData.MentionBands,
            mention ? PackageTestData.CommentBands : "[]");

        RulePackageResult parsed = RulePackageCodec.Parse(
            PackageTestData.ValidPackage(grading: grading), PackageTestData.QualifiantContext());

        PackageTestData.AssertRejected(parsed, RulePackageDiagnosticCodes.InvalidBand);
        Assert.Null(parsed.CanonicalJson);
    }

    [Fact]
    public void BandCountAboveLimitIsRejected()
    {
        string bands = "[" + string.Join(",", Enumerable.Range(0, RulePackageFormat.MaxBandsPerList + 1)
            .Select(index => $$"""{"key":"band{{index}}","label":"Band","min":{{index}},"max":{{index + 1}}}""")) + "]";
        string grading = PackageTestData.Grading(bands, PackageTestData.CommentBands);

        PackageTestData.AssertRejected(
            RulePackageCodec.Parse(PackageTestData.ValidPackage(grading: grading), PackageTestData.QualifiantContext()),
            RulePackageDiagnosticCodes.InvalidBand);
    }

    [Fact]
    public void UnsortedBandDiagnosticPointsToOriginalInput()
    {
        string bands = """[{"key":"top","label":"Top","min":12,"max":20},{"key":"bottom","label":"Bottom","min":0,"max":10}]""";
        string grading = PackageTestData.Grading(bands, PackageTestData.CommentBands);

        RulePackageResult parsed = RulePackageCodec.Parse(
            PackageTestData.ValidPackage(grading: grading), PackageTestData.QualifiantContext());

        Assert.Contains(parsed.Diagnostics, diagnostic =>
            diagnostic.Code == RulePackageDiagnosticCodes.BandsGap
            && diagnostic.Path == "$.grading.mentionBands[0]");
    }

    [Fact]
    public void OverlappingBandsAreRejected()
    {
        // 'good' starts inside the 'acceptable' band.
        string mention = """[{"key":"weak","label":"ضعيف","min":0,"max":10},{"key":"acceptable","label":"مقبول","min":10,"max":12},{"key":"good","label":"حسن","min":11,"max":14},{"key":"veryGood","label":"حسن جدا","min":14,"max":16},{"key":"excellent","label":"ممتاز","min":16,"max":20}]""";

        PackageTestData.AssertRejected(
            RulePackageCodec.Parse(
                PackageTestData.ValidPackage(grading: PackageTestData.Grading(mention, PackageTestData.CommentBands)),
                PackageTestData.QualifiantContext()),
            RulePackageDiagnosticCodes.BandsOverlap);
    }

    [Fact]
    public void GappedBandsAreRejected()
    {
        // 'good' starts above the end of the 'acceptable' band.
        string mention = """[{"key":"weak","label":"ضعيف","min":0,"max":10},{"key":"acceptable","label":"مقبول","min":10,"max":12},{"key":"good","label":"حسن","min":13,"max":14},{"key":"veryGood","label":"حسن جدا","min":14,"max":16},{"key":"excellent","label":"ممتاز","min":16,"max":20}]""";

        PackageTestData.AssertRejected(
            RulePackageCodec.Parse(
                PackageTestData.ValidPackage(grading: PackageTestData.Grading(mention, PackageTestData.CommentBands)),
                PackageTestData.QualifiantContext()),
            RulePackageDiagnosticCodes.BandsGap);
    }

    [Fact]
    public void BandsNotCoveringScaleTopAreRejected()
    {
        string mention = """[{"key":"weak","label":"ضعيف","min":0,"max":10},{"key":"acceptable","label":"مقبول","min":10,"max":12},{"key":"good","label":"حسن","min":12,"max":14},{"key":"veryGood","label":"حسن جدا","min":14,"max":16},{"key":"excellent","label":"ممتاز","min":16,"max":19}]""";

        PackageTestData.AssertRejected(
            RulePackageCodec.Parse(
                PackageTestData.ValidPackage(grading: PackageTestData.Grading(mention, PackageTestData.CommentBands)),
                PackageTestData.QualifiantContext()),
            RulePackageDiagnosticCodes.BandsGap);
    }

    [Fact]
    public void BandsExceedingScaleMaxAreRejected()
    {
        string mention = """[{"key":"weak","label":"ضعيف","min":0,"max":10},{"key":"acceptable","label":"مقبول","min":10,"max":12},{"key":"good","label":"حسن","min":12,"max":14},{"key":"veryGood","label":"حسن جدا","min":14,"max":16},{"key":"excellent","label":"ممتاز","min":16,"max":21}]""";

        PackageTestData.AssertRejected(
            RulePackageCodec.Parse(
                PackageTestData.ValidPackage(grading: PackageTestData.Grading(mention, PackageTestData.CommentBands)),
                PackageTestData.QualifiantContext()),
            RulePackageDiagnosticCodes.OutOfRange);
    }

    [Fact]
    public void BandsNotStartingAtZeroAreRejected()
    {
        string mention = """[{"key":"acceptable","label":"مقبول","min":1,"max":12},{"key":"good","label":"حسن","min":12,"max":14},{"key":"veryGood","label":"حسن جدا","min":14,"max":16},{"key":"excellent","label":"ممتاز","min":16,"max":20}]""";

        PackageTestData.AssertRejected(
            RulePackageCodec.Parse(
                PackageTestData.ValidPackage(grading: PackageTestData.Grading(mention, PackageTestData.CommentBands)),
                PackageTestData.QualifiantContext()),
            RulePackageDiagnosticCodes.BandsGap);
    }

    [Fact]
    public void NegativeBandBoundIsRejected()
    {
        string mention = """[{"key":"weak","label":"ضعيف","min":-1,"max":10},{"key":"acceptable","label":"مقبول","min":10,"max":12},{"key":"good","label":"حسن","min":12,"max":14},{"key":"veryGood","label":"حسن جدا","min":14,"max":16},{"key":"excellent","label":"ممتاز","min":16,"max":20}]""";

        PackageTestData.AssertRejected(
            RulePackageCodec.Parse(
                PackageTestData.ValidPackage(grading: PackageTestData.Grading(mention, PackageTestData.CommentBands)),
                PackageTestData.QualifiantContext()),
            RulePackageDiagnosticCodes.InvalidBand);
    }

    [Fact]
    public void EmptyBandIsRejected()
    {
        string mention = """[{"key":"weak","label":"ضعيف","min":0,"max":10},{"key":"acceptable","label":"مقبول","min":10,"max":12},{"key":"good","label":"حسن","min":14,"max":14},{"key":"veryGood","label":"حسن جدا","min":14,"max":16},{"key":"excellent","label":"ممتاز","min":16,"max":20}]""";

        PackageTestData.AssertRejected(
            RulePackageCodec.Parse(
                PackageTestData.ValidPackage(grading: PackageTestData.Grading(mention, PackageTestData.CommentBands)),
                PackageTestData.QualifiantContext()),
            RulePackageDiagnosticCodes.InvalidBand);
    }

    [Fact]
    public void DuplicateBandKeyIsRejected()
    {
        // 'WEAK' is not 'weak'; it fails the band-key format instead.
        string mention = """[{"key":"weak","label":"ضعيف","min":0,"max":10},{"key":"WEAK","label":"مقبول","min":10,"max":12},{"key":"good","label":"حسن","min":12,"max":14},{"key":"veryGood","label":"حسن جدا","min":14,"max":16},{"key":"excellent","label":"ممتاز","min":16,"max":20}]""";

        RulePackageResult result = RulePackageCodec.Parse(
            PackageTestData.ValidPackage(grading: PackageTestData.Grading(mention, PackageTestData.CommentBands)),
            PackageTestData.QualifiantContext());

        Assert.False(result.Ok);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == RulePackageDiagnosticCodes.InvalidBand);
    }

    [Fact]
    public void DuplicateBandKeyExactCaseIsRejected()
    {
        string mention = """[{"key":"weak","label":"ضعيف","min":0,"max":10},{"key":"weak","label":"مقبول","min":10,"max":12},{"key":"good","label":"حسن","min":12,"max":14},{"key":"veryGood","label":"حسن جدا","min":14,"max":16},{"key":"excellent","label":"ممتاز","min":16,"max":20}]""";

        PackageTestData.AssertRejected(
            RulePackageCodec.Parse(
                PackageTestData.ValidPackage(grading: PackageTestData.Grading(mention, PackageTestData.CommentBands)),
                PackageTestData.QualifiantContext()),
            RulePackageDiagnosticCodes.DuplicateRuleKey);
    }

    [Fact]
    public void BandWithBlankLabelIsRejected()
    {
        string mention = """[{"key":"weak","label":"  ","min":0,"max":10},{"key":"acceptable","label":"مقبول","min":10,"max":12},{"key":"good","label":"حسن","min":12,"max":14},{"key":"veryGood","label":"حسن جدا","min":14,"max":16},{"key":"excellent","label":"ممتاز","min":16,"max":20}]""";

        PackageTestData.AssertRejected(
            RulePackageCodec.Parse(
                PackageTestData.ValidPackage(grading: PackageTestData.Grading(mention, PackageTestData.CommentBands)),
                PackageTestData.QualifiantContext()),
            RulePackageDiagnosticCodes.InvalidBand);
    }

    // ---- Absence-risk (local analytical policy, kept apart from official grading) ----

    [Fact]
    public void AbsenceRiskWithZeroSaturationHoursIsRejected() =>
        PackageTestData.AssertRejected(
            RulePackageCodec.Parse(
                PackageTestData.ValidPackage(absenceRisk: """{"riskHours":8,"criticalHours":24,"saturationHours":0,"rateGain":5,"absenceWeight":0.6,"disciplineWeight":0.4,"disciplineGain":20}"""),
                PackageTestData.QualifiantContext()),
            RulePackageDiagnosticCodes.InvalidRiskParameters);

    [Fact]
    public void AbsenceRiskWithCriticalBelowRiskHoursIsRejected() =>
        PackageTestData.AssertRejected(
            RulePackageCodec.Parse(
                PackageTestData.ValidPackage(absenceRisk: """{"riskHours":10,"criticalHours":8,"saturationHours":24,"rateGain":5,"absenceWeight":0.6,"disciplineWeight":0.4,"disciplineGain":20}"""),
                PackageTestData.QualifiantContext()),
            RulePackageDiagnosticCodes.InvalidRiskParameters);

    [Fact]
    public void AbsenceRiskWithNegativeWeightIsRejected() =>
        PackageTestData.AssertRejected(
            RulePackageCodec.Parse(
                PackageTestData.ValidPackage(absenceRisk: """{"riskHours":8,"criticalHours":24,"saturationHours":24,"rateGain":5,"absenceWeight":-0.1,"disciplineWeight":0.4,"disciplineGain":20}"""),
                PackageTestData.QualifiantContext()),
            RulePackageDiagnosticCodes.InvalidRiskParameters);

    [Fact]
    public void AbsenceRiskWithNonFiniteValueIsRejected() =>
        PackageTestData.AssertRejected(
            RulePackageCodec.Parse(
                PackageTestData.ValidPackage(absenceRisk: """{"riskHours":8,"criticalHours":1e400,"saturationHours":24,"rateGain":5,"absenceWeight":0.6,"disciplineWeight":0.4,"disciplineGain":20}"""),
                PackageTestData.QualifiantContext()),
            RulePackageDiagnosticCodes.NonFiniteNumber);

    // ---- Provenance ----

    [Theory]
    [InlineData("""{"kind":"ministry","memoRef":"MEN/2026/AA6"}""", RulePackageDiagnosticCodes.InvalidSourceKind)]
    [InlineData("""{"kind":"official","memoRef":"  "}""", RulePackageDiagnosticCodes.InvalidProvenance)]
    public void InvalidProvenanceIsRejected(string source, string expectedCode) =>
        PackageTestData.AssertRejected(
            RulePackageCodec.Parse(PackageTestData.ValidPackage(source: source), PackageTestData.QualifiantContext()),
            expectedCode);

    // ---- Whole-package behaviour: never partial, always all diagnostics ----

    [Fact]
    public void PackageWithMultipleIndependentErrorsReportsAllAndReturnsNoPackage()
    {
        string json = PackageTestData.ValidPackage(
            schoolYear: "1999/2000", // wrong destination
            weights: """[{"subjectCode":"NOT_A_SUBJECT","examWeightBps":9000,"activityWeightBps":0,"source":"official"}]"""); // unknown subject + bad sum

        RulePackageResult result = RulePackageCodec.Parse(json, PackageTestData.QualifiantContext());

        Assert.False(result.Ok);
        Assert.Null(result.Package);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == RulePackageDiagnosticCodes.ScopeMismatch);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == RulePackageDiagnosticCodes.InvalidCatalogCode);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == RulePackageDiagnosticCodes.WeightSumMismatch);
    }
}
