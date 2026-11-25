using Pencil2.Application.ImportCenter;
using Pencil2.Domain.Grading;
using Xunit;

namespace Pencil2.Application.Tests.ImportCenter.Ppr;

public sealed class PprPreflightTests
{
    [Theory]
    [InlineData(ImportKind.PprTeachers)]
    [InlineData(ImportKind.FetTimetable)]
    public void ReaderSchoolCodeMismatchRequiresReviewButNeverBlocks(ImportKind kind)
    {
        PreflightResult preflight = Evaluate(kind, schoolCode: "OTHER");

        Assert.True(preflight.CanProceed);
        Assert.False(preflight.IsBlocked);
        Assert.True(preflight.RequiresReview);
        PreflightCheck check = Assert.Single(
            preflight.WarningChecks,
            warning => warning.Key == "institutionCode");
        Assert.Equal("mismatch", check.Status);
        Assert.Equal(ImportErrorCodes.InstitutionCodeMismatch, check.Code);
        Assert.Equal(PreflightDecision.RequireReview, check.Decision);
        Assert.False(check.IsBlocking);
    }

    [Theory]
    [InlineData(ImportKind.PprTeachers, "OTHER", "")]
    [InlineData(ImportKind.FetTimetable, null, "SCHOOL1")]
    public void MissingReaderOrConfiguredSchoolCodeRequiresReviewButNeverBlocks(
        ImportKind kind,
        string? schoolCode,
        string configuredSchoolCode)
    {
        PreflightResult preflight = Evaluate(
            kind,
            schoolCode,
            institutionCode: configuredSchoolCode);

        Assert.True(preflight.CanProceed);
        Assert.False(preflight.IsBlocked);
        Assert.True(preflight.RequiresReview);
        Assert.Contains(
            preflight.WarningChecks,
            warning => warning.Key == "institutionCode"
                && warning.Code == ImportErrorCodes.InstitutionCodeMismatch
                && warning.Decision == PreflightDecision.RequireReview
                && !warning.IsBlocking);
    }

    [Theory]
    [InlineData(ImportKind.PprTeachers)]
    [InlineData(ImportKind.FetTimetable)]
    public void YearMismatchIsVisibleAsPlainWarning(ImportKind kind)
    {
        SheetMetadata metadata = Metadata(
            schoolCode: "SCHOOL1",
            schoolYear: kind == ImportKind.PprTeachers ? string.Empty : "2024/2025",
            ministryYear: kind == ImportKind.PprTeachers ? "2024/2025" : null);

        PreflightResult preflight = ImportPreflight.Evaluate(
            kind,
            "ppr.xml",
            Context(),
            fileMetadata: metadata);

        Assert.True(preflight.CanProceed);
        Assert.False(preflight.IsBlocked);
        Assert.False(preflight.RequiresReview);
        PreflightCheck warning = Assert.Single(
            preflight.WarningChecks,
            check => check.Key == "schoolYear");
        Assert.Equal("warning", warning.Status);
        Assert.Equal(ImportErrorCodes.SchoolYearMismatch, warning.Code);
        Assert.Equal(PreflightDecision.Allow, warning.Decision);
        Assert.False(warning.IsBlocking);
    }

    [Fact]
    public void PprFourDigitMinistryYearIsExpandedToSchoolYear()
    {
        PreflightResult preflight = ImportPreflight.Evaluate(
            ImportKind.PprTeachers,
            "ppr.xml",
            Context(),
            fileMetadata: Metadata("SCHOOL1", schoolYear: string.Empty, ministryYear: "2025"));

        Assert.True(preflight.CanProceed);
        Assert.False(preflight.RequiresReview);
        Assert.Contains(preflight.Checks, check =>
            check.Key == "schoolYear" && check.Status == "match");
    }

    private static PreflightResult Evaluate(
        ImportKind kind,
        string? schoolCode,
        string? institutionCode = "SCHOOL1") =>
        ImportPreflight.Evaluate(
            kind,
            "import.xml",
            Context(institutionCode ?? string.Empty),
            fileMetadata: Metadata(schoolCode));

    private static ImportContext Context(string institutionCode = "SCHOOL1") =>
        new("2025/2026", institutionCode, CycleCodes.Collegial, 1);

    private static SheetMetadata Metadata(
        string? schoolCode,
        string schoolYear = "",
        string? ministryYear = null)
    {
        var extra = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        if (schoolCode is not null)
        {
            extra["school_code"] = schoolCode;
        }

        if (ministryYear is not null)
        {
            extra["ministry_year"] = ministryYear;
        }

        return new SheetMetadata(string.Empty, string.Empty, string.Empty, schoolYear)
        {
            Extra = extra,
        };
    }
}
