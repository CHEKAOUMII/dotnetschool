using Pencil2.Application.ImportCenter;
using Xunit;

namespace Pencil2.Application.Tests.ImportCenter;

public sealed class ImportPreflightPolicyTests
{
    [Fact]
    public void DecideMatchesLegacyDecisionMatrix()
    {
        // Replicating tests from gestionScholaire3/tests/import-preflight-policy.test.js
        string students = ImportKind.MassarStudents.ToString();
        string grades = ImportKind.Grades.ToString();

        Assert.Equal(PreflightDecision.Block,
            ImportPreflight.Decide(students, "schoolYear", "mismatch", source: "explicit"));

        Assert.Equal(PreflightDecision.RequireReview,
            ImportPreflight.Decide(students, "schoolYear", "mismatch", source: "filename"));

        Assert.Equal(PreflightDecision.Block,
            ImportPreflight.Decide(students, "institutionCode", "mismatch"));

        Assert.Equal(PreflightDecision.RequireReview,
            ImportPreflight.Decide(students, "institutionName", "mismatch"));

        Assert.Equal(PreflightDecision.Block,
            ImportPreflight.Decide(students, "cycle", "mismatch", confidence: "high"));

        Assert.Equal(PreflightDecision.RequireReview,
            ImportPreflight.Decide(students, "cycle", "mismatch", confidence: "medium"));

        Assert.Equal(PreflightDecision.Block,
            ImportPreflight.Decide(grades, "semester", "missing"));

        Assert.Equal(PreflightDecision.Block,
            ImportPreflight.Decide(grades, "studentCodes", "mismatch"));

        Assert.Equal(PreflightDecision.Block,
            ImportPreflight.Decide(students, "templateVersion", "unknown"));

        Assert.Equal(PreflightDecision.Allow,
            ImportPreflight.Decide(students, "scope", "info"));
    }

    [Fact]
    public void StudentStatusCycleMismatchIsBlocked()
    {
        string studentStatus = ImportKind.StudentStatus.ToString();

        Assert.Equal(PreflightDecision.Block,
            ImportPreflight.Decide(studentStatus, "cycle", "mismatch", confidence: "high"));
        Assert.Equal(PreflightDecision.Block,
            ImportPreflight.Decide(studentStatus, "cycle", "unknown"));
    }

    [Theory]
    [InlineData("", "", "والسلك التعليمي غير محددين")]
    [InlineData("", "college", "السنة الدراسية غير محددة")]
    [InlineData("2025/2026", "", "السلك التعليمي غير محدد")]
    public void EvaluateBlocksWhenDestinationContextMissing(string schoolYear, string cycleCode, string expectedMessageSubstring)
    {
        var context = new ImportContext(schoolYear, "INST001", cycleCode, 0);
        var result = ImportPreflight.Evaluate(ImportKind.MassarStudents, "test.xlsx", context);

        Assert.False(result.CanProceed);
        Assert.True(result.IsBlocked);
        Assert.Equal(ImportErrorCodes.DestinationContextUnavailable, result.PrimaryErrorCode);
        PreflightCheck check = Assert.Single(result.Checks);
        Assert.Equal("destinationContext", check.Key);
        Assert.Contains(expectedMessageSubstring, check.Message);
    }

    [Fact]
    public void EvaluateBlocksWhenDestinationContextMissingWithLocalizeDelegate()
    {
        var frMap = new Dictionary<string, string>
        {
            ["Import_Error_DESTINATION_CYCLE_MISSING"] = "Impossible de déterminer la destination d'enregistrement (cycle d'enseignement non spécifié).",
        };

        var context = new ImportContext("2025/2026", "INST001", "", 0);
        var result = ImportPreflight.Evaluate(ImportKind.MassarStudents, "test.xlsx", context, localize: key => frMap.GetValueOrDefault(key, string.Empty));

        Assert.True(result.IsBlocked);
        PreflightCheck check = Assert.Single(result.Checks);
        Assert.Contains("cycle d'enseignement non spécifié", check.Message);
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
    public void EvaluateBlocksOnInstitutionNameMismatch()
    {
        var context = new ImportContext(
            SchoolYear: "2025/2026", InstitutionCode: "INST001", CycleCode: "college",
            ActorUserId: 1, InstitutionName: "ثانوية ابن سينا");
        var metadata = new SheetMetadata(
            SchoolName: "ثانوية أخرى",
            Level: "1AC",
            Section: "1",
            SchoolYear: "2025/2026");

        var result = ImportPreflight.Evaluate(ImportKind.MassarStudents, "test.xlsx", context, fileMetadata: metadata);

        // Institution name mismatch requires review / warns
        Assert.True(result.RequiresReview);
        Assert.Contains(result.Checks, c => c.Key == "institutionName" && c.Status == "mismatch");
    }

    [Fact]
    public void EvaluateDoesNotCompareTheSchoolNameWithTheInstitutionCode()
    {
        // M4: a matching name must not warn just because it differs from the code.
        var context = new ImportContext(
            SchoolYear: "2025/2026", InstitutionCode: "INST001", CycleCode: "college",
            ActorUserId: 1, InstitutionName: "ثانوية ابن سينا");
        var metadata = new SheetMetadata(
            SchoolName: "ثانوية ابن سينا",
            Level: "1AC",
            Section: "1",
            SchoolYear: "2025/2026");

        var result = ImportPreflight.Evaluate(ImportKind.MassarStudents, "test.xlsx", context, fileMetadata: metadata);

        Assert.True(result.CanProceed);
        Assert.DoesNotContain(result.Checks, c => c.Key == "institutionName");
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

    [Theory]
    [InlineData("secondary_qualifiant", "الجذع المشترك العلمي – خيار فرنسية", true)]
    [InlineData("secondary_qualifiant", "الأولى باكالوريا", true)]
    [InlineData("secondary_collegial", "الأولى إعدادي", true)]
    [InlineData("secondary_collegial", "الجذع المشترك العلمي", false)]
    public void EvaluateComparesDetectedCycleWithCanonicalCycleCode(string cycleCode, string level, bool matches)
    {
        var context = new ImportContext("2026/2027", "INST001", cycleCode, 1);
        var rows = new List<ImportRow>
        {
            new(1, new Dictionary<string, string?> { ["level"] = level })
        };

        var result = ImportPreflight.Evaluate(ImportKind.MassarStudents, "test.xlsx", context, parsedRows: rows);

        Assert.Equal(matches, !result.Checks.Any(c => c.Key == "cycle" && c.Status == "mismatch"));
    }

    [Fact]
    public void EvaluatePassesWhenContextAndMetadataMatch()
    {
        var context = new ImportContext(
            SchoolYear: "2025/2026", InstitutionCode: "INST001", CycleCode: "college",
            ActorUserId: 1, InstitutionName: "ثانوية ابن سينا");
        var metadata = new SheetMetadata(
            SchoolName: "ثانوية ابن سينا",
            Level: "1AC",
            Section: "1",
            SchoolYear: "2025/2026");

        var result = ImportPreflight.Evaluate(ImportKind.MassarStudents, "test.xlsx", context, fileMetadata: metadata);

        Assert.True(result.CanProceed);
        Assert.False(result.IsBlocked);
        Assert.Null(result.PrimaryErrorCode);
    }
}
