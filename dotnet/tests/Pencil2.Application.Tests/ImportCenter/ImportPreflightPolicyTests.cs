using Pencil2.Application.ImportCenter;
using Pencil2.Application.Levels;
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

    [Fact]
    public void MixedMassarRosterDoesNotCreateACycleMismatchBlock()
    {
        var context = new ImportContext(
            "2026/2027", "INST001", "secondary_collegial", 1);
        var rows = new List<ImportRow>
        {
            new(1, new Dictionary<string, string?> { ["level"] = "1AC" }),
            new(2, new Dictionary<string, string?> { ["level"] = "1BAC" }),
        };

        PreflightResult result = ImportPreflight.Evaluate(
            ImportKind.MassarStudents, "mixed.xlsx", context, parsedRows: rows);

        Assert.True(result.CanProceed);
        Assert.DoesNotContain(result.Checks, check =>
            check.Key == "cycle" && check.IsBlocking);
    }

    [Theory]
    [InlineData("secondary_collegial", "1BAC", "secondary_qualifiant")]
    [InlineData("secondary_qualifiant", "1AC", "secondary_collegial")]
    public void PureConfidentForeignRosterBlocksAndOffersOnlyTheUniqueSwitch(
        string destinationCycle,
        string sourceLevel,
        string expectedTargetCycle)
    {
        var context = new ImportContext(
            "2026/2027", "INST001", destinationCycle, 1);
        var rows = new List<ImportRow>
        {
            new(1, new Dictionary<string, string?> { ["level"] = sourceLevel }),
        };

        PreflightResult result = ImportPreflight.Evaluate(
            ImportKind.MassarStudents, "students.xlsx", context, parsedRows: rows);

        Assert.True(result.IsBlocked);
        Assert.Equal(ImportErrorCodes.CycleMismatch, result.PrimaryErrorCode);
        Assert.Equal(expectedTargetCycle, result.Switch?.TargetCycleCode);
    }

    [Fact]
    public void LaterWorksheetYearConflictBlocksTheWholeRoster()
    {
        var context = new ImportContext(
            "2026/2027", "INST001", "secondary_collegial", 1);
        var rows = new List<ImportRow>
        {
            new(1, new Dictionary<string, string?>
            {
                ["level"] = "1AC",
                ["__sheet"] = "Current",
                ["schoolYear"] = "2026/2027",
                ["__sheet_year"] = "2026/2027",
            }),
            new(2, new Dictionary<string, string?>
            {
                ["level"] = "2AC",
                ["__sheet"] = "Older",
                ["schoolYear"] = "2025/2026",
                ["__sheet_year"] = "2025/2026",
            }),
        };

        PreflightResult result = ImportPreflight.Evaluate(
            ImportKind.MassarStudents, "students.xlsx", context, parsedRows: rows);

        Assert.True(result.IsBlocked);
        Assert.Equal(ImportErrorCodes.SchoolYearMismatch, result.PrimaryErrorCode);
        PreflightCheck yearConflict = Assert.Single(
            result.BlockingChecks,
            check => check.Key == "schoolYear");
        Assert.Contains("متعارضة", yearConflict.Message);
    }

    [Fact]
    public void ConflictingExplicitYearsPreventADestinationSwitch()
    {
        var context = new ImportContext(
            "2026/2027", "INST001", "secondary_collegial", 1);
        var rows = new List<ImportRow>
        {
            new(1, new Dictionary<string, string?>
            {
                ["level"] = "1BAC",
                ["schoolYear"] = "2026/2027",
            }),
            new(2, new Dictionary<string, string?>
            {
                ["level"] = "2BAC",
                ["schoolYear"] = "2025/2026",
            }),
        };

        PreflightResult result = ImportPreflight.Evaluate(
            ImportKind.MassarStudents, "students.xlsx", context, parsedRows: rows);

        Assert.True(result.IsBlocked);
        Assert.Null(result.Switch);
    }

    [Fact]
    public void InstitutionWarningsAreRetainedForEveryExplicitWorksheetGroup()
    {
        var context = new ImportContext(
            "2026/2027",
            "INST001",
            "secondary_collegial",
            1,
            InstitutionName: "المؤسسة الحالية");
        var rows = new List<ImportRow>
        {
            new(1, new Dictionary<string, string?>
            {
                ["level"] = "1AC",
                ["__sheet"] = "A",
                ["__sheet_school"] = "مؤسسة ألف",
            }),
            new(2, new Dictionary<string, string?>
            {
                ["level"] = "2AC",
                ["__sheet"] = "B",
                ["__sheet_school"] = "مؤسسة باء",
            }),
        };

        PreflightResult result = ImportPreflight.Evaluate(
            ImportKind.MassarStudents, "students.xlsx", context, parsedRows: rows);

        Assert.True(result.CanProceed);
        PreflightCheck[] warnings = result.WarningChecks
            .Where(check => check.Key == "institutionName")
            .ToArray();
        Assert.Equal(2, warnings.Length);
        Assert.Contains(warnings, warning => warning.Message!.Contains('A'));
        Assert.Contains(warnings, warning => warning.Message!.Contains('B'));
    }

    [Fact]
    public void AbsenceL1SchoolCodeMismatchBlocksWithoutASwitch()
    {
        var context = new ImportContext("2025/2026", "INST001", "secondary_collegial", 1);
        var metadata = new SheetMetadata("INST001", "1AC", "1AC-1", "2025/2026")
        {
            Extra = new Dictionary<string, string?>
            {
                ["absence.layout"] = "L1",
                ["school_code"] = "OTHER01",
                ["level"] = "1AC",
                ["section"] = "1AC-1",
            },
        };
        var rows = new List<ImportRow>
        {
            new(11, new Dictionary<string, string?> { ["level"] = "1AC", ["section"] = "1AC-1" }),
        };

        PreflightResult result = ImportPreflight.Evaluate(
            ImportKind.Absences, "export_abs_mois_1.xlsx", context,
            fileMetadata: metadata, parsedRows: rows);

        Assert.True(result.IsBlocked);
        Assert.Equal(ImportErrorCodes.InstitutionCodeMismatch, result.PrimaryErrorCode);
        Assert.Contains(result.BlockingChecks, c => c.Key == "institutionCode" && c.Status == "mismatch");
        Assert.Null(result.Switch);
    }

    [Fact]
    public void AbsenceWithoutSchoolCodeProducesNoInstitutionCodeFinding()
    {
        var context = new ImportContext("2025/2026", "INST001", "secondary_collegial", 1);
        var metadata = new SheetMetadata("INST001", "1AC", "1AC-1", "2025/2026")
        {
            Extra = new Dictionary<string, string?>
            {
                ["absence.layout"] = "L2",
                ["level"] = "1AC",
                ["section"] = "1AC-1",
            },
        };
        var rows = new List<ImportRow>
        {
            new(12, new Dictionary<string, string?> { ["level"] = "1AC", ["section"] = "1AC-1" }),
        };

        PreflightResult result = ImportPreflight.Evaluate(
            ImportKind.Absences, "export_abs_classe_x_mois_1.xlsx", context,
            fileMetadata: metadata, parsedRows: rows);

        Assert.True(result.CanProceed);
        Assert.DoesNotContain(result.Checks, c => c.Key == "institutionCode");
    }

    [Fact]
    public void AbsenceCycleMismatchSuggestsOnlyTheCycleSwitch()
    {
        var context = new ImportContext("2025/2026", "INST001", "secondary_collegial", 1);
        var metadata = new SheetMetadata("", "الأولى باكالوريا", "1BAC-1", "2025/2026");
        var rows = new List<ImportRow>
        {
            new(11, new Dictionary<string, string?> { ["level"] = "الأولى باكالوريا", ["section"] = "1BAC-1" }),
        };

        PreflightResult result = ImportPreflight.Evaluate(
            ImportKind.Absences, "absences.xlsx", context,
            fileMetadata: metadata, parsedRows: rows);

        Assert.True(result.IsBlocked);
        DestinationSwitch target = Assert.IsType<DestinationSwitch>(result.Switch);
        Assert.Equal("secondary_qualifiant", target.TargetCycleCode);
        Assert.Null(target.TargetSchoolYear);
    }

    [Fact]
    public void AbsenceYearMismatchSuggestsOnlyTheYearSwitch()
    {
        var context = new ImportContext("2025/2026", "INST001", "secondary_collegial", 1);
        var metadata = new SheetMetadata("", "1AC", "1AC-1", "2024/2025");
        var rows = new List<ImportRow>
        {
            new(11, new Dictionary<string, string?> { ["level"] = "1AC", ["section"] = "1AC-1" }),
        };

        PreflightResult result = ImportPreflight.Evaluate(
            ImportKind.Absences, "absences.xlsx", context,
            fileMetadata: metadata, parsedRows: rows);

        Assert.True(result.IsBlocked);
        DestinationSwitch target = Assert.IsType<DestinationSwitch>(result.Switch);
        Assert.Equal("2024/2025", target.TargetSchoolYear);
        Assert.Null(target.TargetCycleCode);
    }

    [Fact]
    public void AbsenceNefstatIsExplicitCycleEvidence()
    {
        var context = new ImportContext("2025/2026", "INST001", "secondary_collegial", 1);
        var metadata = new SheetMetadata("", "", "", "2025/2026")
        {
            Extra = new Dictionary<string, string?>
            {
                ["absence.layout"] = "L1",
                ["absence.nefstat"] = "3A31101110",
            },
        };
        var rows = new List<ImportRow>
        {
            new(11, new Dictionary<string, string?> { ["level"] = "مستوى", ["section"] = "قسم" }),
        };

        PreflightResult result = ImportPreflight.Evaluate(
            ImportKind.Absences, "export_abs_mois_1.xlsx", context,
            fileMetadata: metadata, parsedRows: rows);

        Assert.True(result.IsBlocked);
        Assert.Contains(result.BlockingChecks, c => c.Key == "cycle" && c.Status == "mismatch");
        Assert.Equal("secondary_qualifiant", result.Switch?.TargetCycleCode);
    }

    [Fact]
    public void ConflictingAbsenceCycleEvidenceBlocksWithoutASwitch()
    {
        var context = new ImportContext("2025/2026", "INST001", "secondary_collegial", 1);
        var rows = new List<ImportRow>
        {
            new(11, new Dictionary<string, string?> { ["level"] = "1AC", ["section"] = "1AC-1" }),
            new(12, new Dictionary<string, string?> { ["level"] = "1BAC", ["section"] = "1BAC-1" }),
        };

        PreflightResult result = ImportPreflight.Evaluate(
            ImportKind.Absences, "absences.xlsx", context, parsedRows: rows);

        Assert.True(result.IsBlocked);
        Assert.Contains(result.BlockingChecks, c => c.Key == "cycle" && c.Status == "conflict");
        Assert.Null(result.Switch);
    }

    [Fact]
    public void StudentStatusUnknownExplicitLevelBlocksWithoutASwitch()
    {
        var context = new ImportContext("2025/2026", "INST001", "secondary_collegial", 1);
        var rows = new List<ImportRow>
        {
            new(2, new Dictionary<string, string?> { ["level"] = "مستوى غير معروف", ["section"] = "قسم" }),
        };

        PreflightResult result = ImportPreflight.Evaluate(
            ImportKind.StudentStatus, "status.xlsx", context, parsedRows: rows);

        Assert.True(result.IsBlocked);
        Assert.Contains(result.BlockingChecks, c => c.Key == "cycle" && c.Status == "unknown");
        Assert.Null(result.Switch);
    }

    [Fact]
    public void TransferInstitutionMismatchSuppressesTheYearSwitch()
    {
        var context = new ImportContext(
            "2025/2026", "INST001", "secondary_collegial", 1,
            InstitutionName: "المؤسسة الحالية");
        var metadata = new SheetMetadata("مؤسسة أخرى", "1AC", "1AC-1", "2024/2025");
        var rows = new List<ImportRow>
        {
            new(3, new Dictionary<string, string?> { ["level"] = "1AC", ["section"] = "1AC-1" }),
        };

        PreflightResult result = ImportPreflight.Evaluate(
            ImportKind.StudentDepartures, "departures.xlsx", context,
            fileMetadata: metadata, parsedRows: rows);

        Assert.True(result.IsBlocked);
        Assert.Contains(result.Checks, c => c.Key == "institutionName" && c.Status == "mismatch");
        Assert.Null(result.Switch);
    }

    [Theory]
    [InlineData("الأولى بكالوريا", "secondary_qualifiant")]
    [InlineData("الأولى باكالوريا", "secondary_qualifiant")]
    [InlineData("الجذع المشترك العلمي", "secondary_qualifiant")]
    [InlineData("tronc commun", "secondary_qualifiant")]
    [InlineData("collegial", "secondary_collegial")]
    [InlineData("qualifiant", "secondary_qualifiant")]
    [InlineData("2A", "secondary_collegial")]
    [InlineData("3A", "secondary_qualifiant")]
    [InlineData("3APIC", "secondary_collegial")]
    [InlineData("1AC", "secondary_collegial")]
    [InlineData("الأولى إعدادي", "secondary_collegial")]
    [InlineData("السادسة ابتدائي", "primary")]
    [InlineData("مستوى غير معروف", null)]
    [InlineData("", null)]
    [InlineData("1APIC و الأولى باكالوريا", null)]
    public void DetectCycleFromLevelLabelUsesSharedEvidence(string? label, string? expected)
    {
        Assert.Equal(expected, ImportPreflight.DetectCycleFromLevelLabel(label));
    }

    [Theory]
    [InlineData("2a", "secondary_collegial")]
    [InlineData("3A", "secondary_qualifiant")]
    [InlineData("00", "primary")]
    [InlineData("10", "primary")]
    [InlineData("college", "secondary_collegial")]
    [InlineData("qualifying", "secondary_qualifiant")]
    [InlineData("3APIC", null)]
    [InlineData("secondary_unknown", null)]
    public void CanonicalizeCycleCodeMapsWholeAliasesOnly(string? code, string? expected)
    {
        Assert.Equal(expected, EducationCycles.CanonicalizeCycleCode(code));
    }

    [Fact]
    public void MissingExplicitYearKeepsFilenameReviewPolicy()
    {
        var context = new ImportContext(
            "2026/2027", "INST001", "secondary_collegial", 1);
        var rows = new List<ImportRow>
        {
            new(1, new Dictionary<string, string?> { ["level"] = "1AC" }),
        };

        PreflightResult result = ImportPreflight.Evaluate(
            ImportKind.MassarStudents,
            "roster-2025-2026.xlsx",
            context,
            parsedRows: rows);

        Assert.True(result.CanProceed);
        Assert.True(result.RequiresReview);
        PreflightCheck warning = Assert.Single(result.WarningChecks, check =>
            check.Key == "schoolYear");
        Assert.Equal("filename", warning.Source);
    }
}
