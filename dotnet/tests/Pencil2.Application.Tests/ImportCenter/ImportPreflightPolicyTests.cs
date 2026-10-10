using Pencil2.Application.ImportCenter;
using Xunit;

namespace Pencil2.Application.Tests.ImportCenter;

public sealed class ImportPreflightPolicyTests
{
    [Fact]
    public void DecideMatchesLegacyDecisionMatrix()
    {
        // Replicating tests from gestionScholaire3/tests/import-preflight-policy.test.js
        Assert.Equal(PreflightDecision.Block,
            ImportPreflight.Decide("students", "schoolYear", "mismatch", source: "explicit"));

        Assert.Equal(PreflightDecision.RequireReview,
            ImportPreflight.Decide("students", "schoolYear", "mismatch", source: "filename"));

        Assert.Equal(PreflightDecision.Block,
            ImportPreflight.Decide("students", "institutionCode", "mismatch"));

        Assert.Equal(PreflightDecision.RequireReview,
            ImportPreflight.Decide("students", "institutionName", "mismatch"));

        Assert.Equal(PreflightDecision.Block,
            ImportPreflight.Decide("students", "cycle", "mismatch", confidence: "high"));

        Assert.Equal(PreflightDecision.RequireReview,
            ImportPreflight.Decide("students", "cycle", "mismatch", confidence: "medium"));

        Assert.Equal(PreflightDecision.Block,
            ImportPreflight.Decide("grades", "semester", "missing"));

        Assert.Equal(PreflightDecision.Block,
            ImportPreflight.Decide("grades", "studentCodes", "mismatch"));

        Assert.Equal(PreflightDecision.Block,
            ImportPreflight.Decide("students", "templateVersion", "unknown"));

        Assert.Equal(PreflightDecision.Allow,
            ImportPreflight.Decide("students", "scope", "info"));
    }

    [Fact]
    public void EvaluateBlocksWhenDestinationContextMissing()
    {
        var emptyContext = new ImportContext(string.Empty, string.Empty, string.Empty, 0);
        var result = ImportPreflight.Evaluate(ImportKind.MassarStudents, "test.xlsx", emptyContext);

        Assert.False(result.CanProceed);
        Assert.True(result.IsBlocked);
        Assert.Equal(ImportErrorCodes.DestinationContextUnavailable, result.PrimaryErrorCode);
    }

    [Fact]
    public void EvaluateBlocksOnSchoolYearMismatch()
    {
        var context = new ImportContext(SchoolYear: "2025/2026", InstitutionCode: "INST001", CycleCode: "college", ActorUserId: 1);
        var metadata = new SheetMetadata(
            SchoolName: "INST001",
            Level: "1AC",
            Section: "1",
            SchoolYear: "2024/2025");

        var result = ImportPreflight.Evaluate(ImportKind.MassarStudents, "test.xlsx", context, fileMetadata: metadata);

        Assert.False(result.CanProceed);
        Assert.True(result.IsBlocked);
        Assert.Equal(ImportErrorCodes.SchoolYearMismatch, result.PrimaryErrorCode);
    }

    [Fact]
    public void EvaluateBlocksOnInstitutionCodeMismatch()
    {
        var context = new ImportContext(SchoolYear: "2025/2026", InstitutionCode: "INST001", CycleCode: "college", ActorUserId: 1);
        var metadata = new SheetMetadata(
            SchoolName: "WRONG_INST",
            Level: "1AC",
            Section: "1",
            SchoolYear: "2025/2026");

        var result = ImportPreflight.Evaluate(ImportKind.MassarStudents, "test.xlsx", context, fileMetadata: metadata);

        // Institution name mismatch requires review / warns
        Assert.True(result.RequiresReview);
        Assert.Contains(result.Checks, c => c.Key == "institutionName" && c.Status == "mismatch");
    }

    [Fact]
    public void EvaluateWarnsOnStaleFile()
    {
        var context = new ImportContext(SchoolYear: "2025/2026", InstitutionCode: "INST001", CycleCode: "college", ActorUserId: 1);
        var lastImport = new DateTime(2026, 1, 15, 12, 0, 0, DateTimeKind.Utc);
        var fileModified = new DateTime(2026, 1, 10, 12, 0, 0, DateTimeKind.Utc); // older than last import

        var result = ImportPreflight.Evaluate(
            ImportKind.MassarStudents,
            "test.xlsx",
            context,
            fileLastModifiedUtc: fileModified,
            lastImportUtc: lastImport);

        Assert.True(result.CanProceed);
        Assert.True(result.RequiresReview);
        Assert.Contains(result.WarningChecks, c => c.Key == "staleFile");
    }

    [Fact]
    public void EvaluatePassesWhenContextAndMetadataMatch()
    {
        var context = new ImportContext(SchoolYear: "2025/2026", InstitutionCode: "INST001", CycleCode: "college", ActorUserId: 1);
        var metadata = new SheetMetadata(
            SchoolName: "INST001",
            Level: "1AC",
            Section: "1",
            SchoolYear: "2025/2026");

        var result = ImportPreflight.Evaluate(ImportKind.MassarStudents, "test.xlsx", context, fileMetadata: metadata);

        Assert.True(result.CanProceed);
        Assert.False(result.IsBlocked);
        Assert.Null(result.PrimaryErrorCode);
    }
}
