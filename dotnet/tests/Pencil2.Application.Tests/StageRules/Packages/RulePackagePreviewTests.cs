// Pencil2 — deterministic preview/diff tests.
using Pencil2.Application.StageRules.Packages;
using Xunit;

namespace Pencil2.Application.Tests.StageRules.Packages;

public sealed class RulePackagePreviewTests
{
    private static RulePackage Parse(string json, string schoolYear = "2026/2027")
    {
        RulePackageResult result = RulePackageCodec.Parse(json, PackageTestData.QualifiantContext(schoolYear));
        Assert.True(result.Ok);
        return result.Package!;
    }

    [Fact]
    public void BuildFirstPublicationFlagsEveryRowAsAddedAndBindsContentHash()
    {
        RulePackage package = Parse(PackageTestData.ValidPackage(absenceRisk: PackageTestData.DefaultAbsenceRisk));

        RulePackagePreview preview = RulePackagePreviewBuilder.Build(null, package);

        Assert.True(preview.HasChanges);
        Assert.Equal(RulePackageCodec.ContentHash(package), preview.ContentHash);
        Assert.Equal("2026/2027", preview.SchoolYear);
        Assert.Equal(PackageTestData.Qualifiant, preview.CycleCode);
        Assert.Equal(preview.Changes.Count, preview.AddedCount);
        Assert.Equal(0, preview.RemovedCount);
        Assert.Equal(0, preview.ChangedCount);
        Assert.Contains(preview.Changes, change => change.Section == RulePackagePreviewBuilder.SectionCoefficients && change.Kind == RulePackageChangeKind.Added);
        Assert.Contains(preview.Changes, change => change.Section == RulePackagePreviewBuilder.SectionWeights && change.Kind == RulePackageChangeKind.Added);
        Assert.Contains(preview.Changes, change => change.Section == RulePackagePreviewBuilder.SectionGrading && change.Key == "passMark" && change.Kind == RulePackageChangeKind.Added);
        Assert.Contains(preview.Changes, change => change.Section == RulePackagePreviewBuilder.SectionAbsenceRisk && change.Key == "riskHours");
    }

    [Fact]
    public void BuildIdenticalPackageHasNoChanges()
    {
        RulePackage baseline = Parse(PackageTestData.ValidPackage());
        RulePackage identical = Parse(PackageTestData.ValidPackage());

        RulePackagePreview preview = RulePackagePreviewBuilder.Build(baseline, identical);

        Assert.False(preview.HasChanges);
        Assert.Empty(preview.Changes);
        Assert.Equal(0, preview.AddedCount);
        Assert.Equal(0, preview.RemovedCount);
        Assert.Equal(0, preview.ChangedCount);
    }

    [Fact]
    public void BuildChangedWeightReportsOneChangedEntry()
    {
        RulePackage baseline = Parse(PackageTestData.ValidPackage());
        RulePackage changed = Parse(PackageTestData.ValidPackage(
            weights: """[{"subjectCode":"MATH","examWeightBps":9000,"activityWeightBps":1000,"source":"official"},{"subjectCode":"PHYSICS_CHEMISTRY","examWeightBps":7500,"activityWeightBps":2500,"source":"official"},{"subjectCode":"PHYSICS_CHEMISTRY","examWeightBps":7500,"activityWeightBps":2500,"source":"custom"}]"""));

        RulePackagePreview preview = RulePackagePreviewBuilder.Build(baseline, changed);

        RulePackageChange change = Assert.Single(preview.Changes);
        Assert.Equal(RulePackageChangeKind.Changed, change.Kind);
        Assert.Equal(RulePackagePreviewBuilder.SectionWeights, change.Section);
        Assert.Equal("*|MATH|official", change.Key);
        Assert.Equal("10000/0", change.OldValue);
        Assert.Equal("9000/1000", change.NewValue);
    }

    [Fact]
    public void BuildApplicabilityAndMemoChangeAreBothReportedApplicabilityFirst()
    {
        RulePackage baseline = Parse(PackageTestData.ValidPackage());
        RulePackage changed = Parse(PackageTestData.ValidPackage(
            applicability: """{"effectiveFrom":"2026-09-01","effectiveTo":"2027-07-31"}""",
            source: """{"kind":"custom","memoRef":"MEN/2026/AA7","note":"Correction locale"}"""));

        RulePackagePreview preview = RulePackagePreviewBuilder.Build(baseline, changed);

        Assert.Equal(
            [RulePackagePreviewBuilder.SectionApplicability, RulePackagePreviewBuilder.SectionSource, RulePackagePreviewBuilder.SectionSource, RulePackagePreviewBuilder.SectionSource],
            preview.Changes.Select(change => change.Section));
        Assert.Contains(preview.Changes, change => change.Section == RulePackagePreviewBuilder.SectionApplicability && change.Key == "effectiveFrom" && change.OldValue == "2026-08-01" && change.NewValue == "2026-09-01");
        Assert.Contains(preview.Changes, change => change.Section == RulePackagePreviewBuilder.SectionSource && change.Key == "kind" && change.NewValue == "custom");
        Assert.Contains(preview.Changes, change => change.Section == RulePackagePreviewBuilder.SectionSource && change.Key == "memoRef" && change.OldValue == "MEN/2026/AA6" && change.NewValue == "MEN/2026/AA7");
        Assert.Contains(preview.Changes, change => change.Section == RulePackagePreviewBuilder.SectionSource && change.Key == "note" && change.OldValue == "Official renewal 2026/2027" && change.NewValue == "Correction locale");
    }

    [Fact]
    public void BuildBandLabelChangeIsReportedAsChangedBand()
    {
        const string mention = """[{"key":"weak","label":"ضعيف","min":0,"max":10},{"key":"acceptable","label":"مقبول","min":10,"max":12},{"key":"good","label":"حسن","min":12,"max":14},{"key":"veryGood","label":"جيد جدا","min":14,"max":16},{"key":"excellent","label":"ممتاز","min":16,"max":20}]""";
        RulePackage baseline = Parse(PackageTestData.ValidPackage());
        RulePackage changed = Parse(PackageTestData.ValidPackage(
            grading: PackageTestData.Grading(mention, PackageTestData.CommentBands)));

        RulePackagePreview preview = RulePackagePreviewBuilder.Build(baseline, changed);

        RulePackageChange change = Assert.Single(preview.Changes);
        Assert.Equal(RulePackageChangeKind.Changed, change.Kind);
        Assert.Equal(RulePackagePreviewBuilder.SectionMentionBands, change.Section);
        Assert.Equal("veryGood", change.Key);
        Assert.Equal("14-16|حسن جدا", change.OldValue);
        Assert.Equal("14-16|جيد جدا", change.NewValue);
    }

    [Fact]
    public void BuildRowAddedAndRemovedAreDetected()
    {
        RulePackage baseline = Parse(PackageTestData.ValidPackage());
        RulePackage changed = Parse(PackageTestData.ValidPackage(
            coefficients: """[{"levelCode":"*","streamCode":"*","subjectCode":"MATH","coefficient":7,"source":"official"},{"levelCode":"*","streamCode":"*","subjectCode":"MATH","coefficient":9,"source":"custom"},{"levelCode":"2BAC","streamCode":"*","subjectCode":"PHILOSOPHY","coefficient":2,"source":"official"},{"levelCode":"TC","streamCode":"TCLSH","subjectCode":"HISTORY_GEOGRAPHY","coefficient":3,"source":"official"}]"""));

        RulePackagePreview preview = RulePackagePreviewBuilder.Build(baseline, changed);

        Assert.Contains(preview.Changes, change =>
            change.Kind == RulePackageChangeKind.Removed
            && change.Section == RulePackagePreviewBuilder.SectionCoefficients
            && change.Key == "2BAC|2BACSP|PHYSICS_CHEMISTRY|official");
        Assert.Contains(preview.Changes, change =>
            change.Kind == RulePackageChangeKind.Added
            && change.Section == RulePackagePreviewBuilder.SectionCoefficients
            && change.Key == "TC|TCLSH|HISTORY_GEOGRAPHY|official");
    }

    [Fact]
    public void BuildPreviewKeepsDistinctKeysWhenCatalogCodesContainSeparators()
    {
        var catalog = new RulePackageValidationContext(
            "2026/2027", PackageTestData.Qualifiant, ["A", "A|B"], ["C", "B|C"], ["MATH"],
            [new("A", "B|C"), new("A|B", "C")]);
        string coefficients = """
            [{"levelCode":"A","streamCode":"B|C","subjectCode":"MATH","coefficient":1,"source":"custom"},
             {"levelCode":"A|B","streamCode":"C","subjectCode":"MATH","coefficient":2,"source":"custom"}]
            """;
        RulePackageResult parsed = RulePackageCodec.Parse(
            PackageTestData.ValidPackage(coefficients: coefficients, examCounts: "[]", weights: "[]"), catalog);
        Assert.True(parsed.Ok);

        RulePackagePreview preview = RulePackagePreviewBuilder.Build(null, parsed.Package!);

        Assert.Contains(preview.Changes, change => change.Section == RulePackagePreviewBuilder.SectionCoefficients
            && change.Key == "A|B%7CC|MATH|custom");
        Assert.Contains(preview.Changes, change => change.Section == RulePackagePreviewBuilder.SectionCoefficients
            && change.Key == "A%7CB|C|MATH|custom");
    }

    [Fact]
    public void BuildAbsenceRiskAddedToPackageWithoutItReportsEveryParameterAdded()
    {
        RulePackage baseline = Parse(PackageTestData.ValidPackage());
        RulePackage changed = Parse(PackageTestData.ValidPackage(absenceRisk: PackageTestData.DefaultAbsenceRisk));

        RulePackagePreview preview = RulePackagePreviewBuilder.Build(baseline, changed);

        Assert.Equal(7, preview.Changes.Count(change => change.Section == RulePackagePreviewBuilder.SectionAbsenceRisk));
        Assert.All(preview.Changes.Where(change => change.Section == RulePackagePreviewBuilder.SectionAbsenceRisk),
            change => Assert.Equal(RulePackageChangeKind.Added, change.Kind));
    }

    [Fact]
    public void BuildAbsenceRiskRemovedFromPackageReportsEveryParameterRemoved()
    {
        RulePackage baseline = Parse(PackageTestData.ValidPackage(absenceRisk: PackageTestData.DefaultAbsenceRisk));
        RulePackage changed = Parse(PackageTestData.ValidPackage());

        RulePackagePreview preview = RulePackagePreviewBuilder.Build(baseline, changed);

        Assert.Equal(7, preview.Changes.Count(change => change.Section == RulePackagePreviewBuilder.SectionAbsenceRisk));
        Assert.All(preview.Changes.Where(change => change.Section == RulePackagePreviewBuilder.SectionAbsenceRisk),
            change => Assert.Equal(RulePackageChangeKind.Removed, change.Kind));
    }

    [Fact]
    public void BuildSameInputsProduceIdenticalChangeSequence()
    {
        RulePackage baseline = Parse(PackageTestData.ValidPackage());
        RulePackage changed = Parse(PackageTestData.ValidPackage(
            applicability: """{"effectiveFrom":"2026-09-01","effectiveTo":"2027-07-31"}""",
            source: """{"kind":"custom","memoRef":"MEN/2026/AA7"}""",
            weights: """[{"subjectCode":"MATH","examWeightBps":9000,"activityWeightBps":1000,"source":"official"},{"subjectCode":"PHYSICS_CHEMISTRY","examWeightBps":7500,"activityWeightBps":2500,"source":"official"},{"subjectCode":"PHYSICS_CHEMISTRY","examWeightBps":7500,"activityWeightBps":2500,"source":"custom"}]"""));

        RulePackagePreview first = RulePackagePreviewBuilder.Build(baseline, changed);
        RulePackagePreview second = RulePackagePreviewBuilder.Build(baseline, changed);

        Assert.Equal(
            first.Changes.Select(change => (change.Section, change.Key, change.Kind)),
            second.Changes.Select(change => (change.Section, change.Key, change.Kind)));
    }

    [Fact]
    public void BuildExpectedSectionOrdering()
    {
        RulePackage baseline = Parse(PackageTestData.ValidPackage());
        RulePackage changed = Parse(PackageTestData.ValidPackage(
            applicability: """{"effectiveFrom":"2026-09-01","effectiveTo":"2027-07-31"}""",
            source: """{"kind":"custom","memoRef":"MEN/2026/AA7","note":"Official renewal 2026/2027"}""",
            grading: PackageTestData.Grading(PackageTestData.MentionBands, PackageTestData.CommentBands, passMark: "11"),
            weights: """[{"subjectCode":"MATH","examWeightBps":9000,"activityWeightBps":1000,"source":"official"},{"subjectCode":"PHYSICS_CHEMISTRY","examWeightBps":7500,"activityWeightBps":2500,"source":"official"},{"subjectCode":"PHYSICS_CHEMISTRY","examWeightBps":7500,"activityWeightBps":2500,"source":"custom"}]"""));

        RulePackagePreview preview = RulePackagePreviewBuilder.Build(baseline, changed);

        Assert.Equal(
            [
                RulePackagePreviewBuilder.SectionApplicability,
                RulePackagePreviewBuilder.SectionSource,
                RulePackagePreviewBuilder.SectionSource,
                RulePackagePreviewBuilder.SectionGrading,
                RulePackagePreviewBuilder.SectionWeights,
            ],
            preview.Changes.Select(change => change.Section));
    }

    [Fact]
    public void BuildDifferentDestinationThrows()
    {
        RulePackage baseline = Parse(PackageTestData.ValidPackage(schoolYear: "2026/2027"));
        RulePackage other = Parse(PackageTestData.ValidPackage(schoolYear: "2027/2028",
            applicability: """{"effectiveFrom":"2027-08-01","effectiveTo":"2028-07-31"}"""), "2027/2028");

        Assert.Throws<ArgumentException>(() => RulePackagePreviewBuilder.Build(baseline, other));
    }

    [Fact]
    public void BuildNullNewPackageThrows()
    {
        RulePackage baseline = Parse(PackageTestData.ValidPackage());

        Assert.Throws<ArgumentNullException>(() => RulePackagePreviewBuilder.Build(baseline, null!));
    }
}
