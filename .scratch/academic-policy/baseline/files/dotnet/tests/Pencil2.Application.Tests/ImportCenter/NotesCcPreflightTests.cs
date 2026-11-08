using Pencil2.Application.ImportCenter;
using Pencil2.Application.ImportCenter.NotesCc;
using Pencil2.Domain.Grading;
using Xunit;

namespace Pencil2.Application.Tests.ImportCenter;

public sealed class NotesCcPreflightTests
{
    [Fact]
    public void MatchingNotesCcFileProceedsWithoutWarnings()
    {
        PreflightResult result = NotesCcPreflightFixtures.Evaluate(NotesCcPreflightFixtures.Metadata());

        Assert.True(result.CanProceed);
        Assert.False(result.IsBlocked);
        Assert.False(result.RequiresReview);
        Assert.Null(result.PrimaryErrorCode);
        Assert.Null(result.Switch);
        Assert.Contains(result.Checks, c => c.Key == "schoolYear" && c.Status == "match");
        Assert.Contains(result.Checks, c => c.Key == "cycle" && c.Status == "match");
        Assert.Contains(result.Checks, c => c.Key == "institutionCode" && c.Status == "match");
        Assert.Contains(result.Checks, c => c.Key == "subject" && c.Status == "match");
        Assert.Contains(result.Checks, c => c.Key == "semester" && c.Status == "match");
        Assert.Contains(result.Checks, c => c.Key == "assessment" && c.Status == "match");
    }

    [Fact]
    public void CycleLabelDisagreementBlocksAsInconsistent()
    {
        SheetMetadata metadata = NotesCcPreflightFixtures.Metadata(extra =>
            extra[NotesCcMetadataKeys.LevelLabel] = "الأولى باكالوريا");

        PreflightResult result = NotesCcPreflightFixtures.Evaluate(metadata);

        Assert.True(result.IsBlocked);
        Assert.Equal(ImportErrorCodes.NotesCcInconsistent, result.PrimaryErrorCode);
        Assert.Contains(result.BlockingChecks, c => c.Key == "notesccConsistency");
        Assert.Null(result.Switch);
    }

    [Fact]
    public void PrimaryCyclePrefixIsBlockedAsUnknownCycle()
    {
        SheetMetadata metadata = NotesCcPreflightFixtures.Metadata(extra =>
        {
            extra[NotesCcMetadataKeys.LevelCode] = "1A";
            extra[NotesCcMetadataKeys.LevelLabel] = "الخامسة ابتدائي";
        });

        PreflightResult result = NotesCcPreflightFixtures.Evaluate(metadata);

        Assert.True(result.IsBlocked);
        Assert.Equal(ImportErrorCodes.CycleMismatch, result.PrimaryErrorCode);
        Assert.Contains(result.BlockingChecks, c => c.Key == "cycle" && c.Status == "unknown");
        Assert.Null(result.Switch);
    }

    [Fact]
    public void InstitutionCodeMismatchBlocks()
    {
        SheetMetadata metadata = NotesCcPreflightFixtures.Metadata(extra =>
            extra[NotesCcMetadataKeys.SchoolCode] = "OTHER");

        PreflightResult result = NotesCcPreflightFixtures.Evaluate(metadata);

        Assert.True(result.IsBlocked);
        Assert.Equal(ImportErrorCodes.InstitutionCodeMismatch, result.PrimaryErrorCode);
        Assert.Null(result.Switch);
    }

    [Fact]
    public void MissingConfiguredSchoolCodeIsReviewOnly()
    {
        SheetMetadata metadata = NotesCcPreflightFixtures.Metadata();
        ImportContext context = NotesCcPreflightFixtures.Context(institutionCode: "");

        PreflightResult result = NotesCcPreflightFixtures.Evaluate(metadata, context);

        Assert.True(result.CanProceed);
        Assert.True(result.RequiresReview);
        Assert.Contains(
            result.WarningChecks,
            c => c.Key == "institutionCode" && c.Code == ImportErrorCodes.InstitutionCodeMismatch);
    }

    [Fact]
    public void MissingFileSchoolCodeIsReviewOnly()
    {
        SheetMetadata metadata = NotesCcPreflightFixtures.Metadata(extra =>
            extra[NotesCcMetadataKeys.SchoolCode] = null);

        PreflightResult result = NotesCcPreflightFixtures.Evaluate(metadata);

        Assert.True(result.CanProceed);
        Assert.Contains(result.WarningChecks, c => c.Key == "institutionCode");
    }

    [Fact]
    public void SchoolYearMismatchSuggestsAYearSwitch()
    {
        ImportContext context = NotesCcPreflightFixtures.Context(schoolYear: "2026/2027");

        PreflightResult result = NotesCcPreflightFixtures.Evaluate(NotesCcPreflightFixtures.Metadata(), context);

        Assert.True(result.IsBlocked);
        Assert.Equal(ImportErrorCodes.SchoolYearMismatch, result.PrimaryErrorCode);
        DestinationSwitch target = Assert.IsType<DestinationSwitch>(result.Switch);
        Assert.Equal("2025/2026", target.TargetSchoolYear);
        Assert.Null(target.TargetCycleCode);
        Assert.Equal("الثانوي الإعدادي", target.TargetCycleLabelAr);
    }

    [Fact]
    public void CycleMismatchSuggestsACycleSwitch()
    {
        ImportContext context = NotesCcPreflightFixtures.Context(cycleCode: CycleCodes.Qualifiant);

        PreflightResult result = NotesCcPreflightFixtures.Evaluate(NotesCcPreflightFixtures.Metadata(), context);

        Assert.True(result.IsBlocked);
        Assert.Equal(ImportErrorCodes.CycleMismatch, result.PrimaryErrorCode);
        DestinationSwitch target = Assert.IsType<DestinationSwitch>(result.Switch);
        Assert.Null(target.TargetSchoolYear);
        Assert.Equal(CycleCodes.Collegial, target.TargetCycleCode);
        Assert.Equal("الثانوي الإعدادي", target.TargetCycleLabelAr);
    }

    [Fact]
    public void YearAndCycleMismatchSuggestsBoth()
    {
        ImportContext context = NotesCcPreflightFixtures.Context(
            schoolYear: "2026/2027",
            cycleCode: CycleCodes.Qualifiant);

        PreflightResult result = NotesCcPreflightFixtures.Evaluate(NotesCcPreflightFixtures.Metadata(), context);

        Assert.True(result.IsBlocked);
        DestinationSwitch target = Assert.IsType<DestinationSwitch>(result.Switch);
        Assert.Equal("2025/2026", target.TargetSchoolYear);
        Assert.Equal(CycleCodes.Collegial, target.TargetCycleCode);
        Assert.Equal("الثانوي الإعدادي", target.TargetCycleLabelAr);
    }

    [Fact]
    public void NoSwitchSuggestionWhenAnotherBlockerExists()
    {
        ImportContext context = NotesCcPreflightFixtures.Context(schoolYear: "2026/2027");
        SheetMetadata metadata = NotesCcPreflightFixtures.Metadata(extra =>
        {
            extra[NotesCcMetadataKeys.SubjectCode] = "#9999#";
            extra[NotesCcMetadataKeys.SubjectLabel] = "مادة غير معروفة";
        });

        PreflightResult result = NotesCcPreflightFixtures.Evaluate(metadata, context);

        Assert.True(result.IsBlocked);
        Assert.Contains(result.BlockingChecks, c => c.Key == "subject");
        Assert.Null(result.Switch);
    }

    [Fact]
    public void UnreadableFileYearBlocksWithoutSwitch()
    {
        SheetMetadata metadata = NotesCcPreflightFixtures.Metadata(extra =>
            extra[NotesCcMetadataKeys.YearLabel] = "غير معروف");

        PreflightResult result = NotesCcPreflightFixtures.Evaluate(metadata);

        Assert.True(result.IsBlocked);
        Assert.Equal(ImportErrorCodes.SchoolYearMismatch, result.PrimaryErrorCode);
        Assert.Null(result.Switch);
    }

    [Fact]
    public void YearIdMismatchWarnsButUsesD13()
    {
        SheetMetadata metadata = NotesCcPreflightFixtures.Metadata(extra =>
            extra[NotesCcMetadataKeys.YearId] = "19");

        PreflightResult result = NotesCcPreflightFixtures.Evaluate(metadata);

        Assert.True(result.CanProceed);
        Assert.True(result.RequiresReview);
        Assert.Contains(
            result.WarningChecks,
            c => c.Key == "yearId" && c.Code == ImportErrorCodes.YearIdMismatch);
        Assert.Contains(result.Checks, c => c.Key == "schoolYear" && c.Status == "match");
    }

    [Fact]
    public void TeachingTypeOtherThanGeneralWarns()
    {
        SheetMetadata metadata = NotesCcPreflightFixtures.Metadata(extra =>
            extra[NotesCcMetadataKeys.TeachingType] = "2");

        PreflightResult result = NotesCcPreflightFixtures.Evaluate(metadata);

        Assert.True(result.CanProceed);
        Assert.True(result.RequiresReview);
        Assert.Contains(
            result.WarningChecks,
            c => c.Key == "teachingType" && c.Code == ImportErrorCodes.TeachingTypeUnsupported);
    }

    [Fact]
    public void SubjectLabelMismatchWarnsAndKeepsK5()
    {
        SheetMetadata metadata = NotesCcPreflightFixtures.Metadata(extra =>
            extra[NotesCcMetadataKeys.SubjectLabel] = "اللغة الفرنسية");

        PreflightResult result = NotesCcPreflightFixtures.Evaluate(metadata);

        Assert.True(result.CanProceed);
        Assert.True(result.RequiresReview);
        Assert.Contains(
            result.WarningChecks,
            c => c.Key == "subjectLabel" && c.Code == ImportErrorCodes.SubjectLabelMismatch);
        Assert.Contains(result.Checks, c => c.Key == "subject" && c.Status == "match");
    }

    [Fact]
    public void UnresolvedSubjectBlocks()
    {
        SheetMetadata metadata = NotesCcPreflightFixtures.Metadata(extra =>
        {
            extra[NotesCcMetadataKeys.SubjectCode] = "#9999#";
            extra[NotesCcMetadataKeys.SubjectLabel] = "مادة غير معروفة";
        });

        PreflightResult result = NotesCcPreflightFixtures.Evaluate(metadata);

        Assert.True(result.IsBlocked);
        Assert.Equal(ImportErrorCodes.SubjectUnresolved, result.PrimaryErrorCode);
    }

    [Fact]
    public void UnresolvedSemesterBlocks()
    {
        SheetMetadata metadata = NotesCcPreflightFixtures.Metadata(extra =>
            extra[NotesCcMetadataKeys.Session] = "دورة غير معروفة");

        PreflightResult result = NotesCcPreflightFixtures.Evaluate(metadata);

        Assert.True(result.IsBlocked);
        Assert.Equal(ImportErrorCodes.SemesterUnresolved, result.PrimaryErrorCode);
    }

    [Fact]
    public void UnknownAssessmentMarkerBlocks()
    {
        SheetMetadata metadata = NotesCcPreflightFixtures.Metadata(extra =>
        {
            extra[NotesCcMetadataKeys.Markers] = "G:#77#;J:#100#";
            extra[NotesCcMetadataKeys.AssessmentHeaders] = "G:فرض;J:ملاحظات الأستاذ";
        });

        PreflightResult result = NotesCcPreflightFixtures.Evaluate(metadata);

        Assert.True(result.IsBlocked);
        Assert.Equal(ImportErrorCodes.AssessmentUnresolved, result.PrimaryErrorCode);
    }

    [Fact]
    public void IgnoredMarkerOnlyBlocksAsNoAssessment()
    {
        SheetMetadata metadata = NotesCcPreflightFixtures.Metadata(extra =>
        {
            extra[NotesCcMetadataKeys.Markers] = "G:#100#";
            extra[NotesCcMetadataKeys.AssessmentHeaders] = "G:ملاحظات الأستاذ";
        });

        PreflightResult result = NotesCcPreflightFixtures.Evaluate(metadata);

        Assert.True(result.IsBlocked);
        Assert.Equal(ImportErrorCodes.AssessmentUnresolved, result.PrimaryErrorCode);
    }

    [Fact]
    public void AssessmentHeaderMismatchWarnsAndKeepsTheMarker()
    {
        SheetMetadata metadata = NotesCcPreflightFixtures.Metadata(extra =>
            extra[NotesCcMetadataKeys.AssessmentHeaders] =
                "G:الفرض الثاني;I:الفرض الثاني;J:ملاحظات الأستاذ");

        PreflightResult result = NotesCcPreflightFixtures.Evaluate(metadata);

        Assert.True(result.CanProceed);
        Assert.True(result.RequiresReview);
        Assert.Contains(
            result.WarningChecks,
            c => c.Key == "assessmentLabel" && c.Code == ImportErrorCodes.AssessmentLabelMismatch);
    }

    [Fact]
    public void InstitutionNameIsNotCheckedWhenTheCodeWasEvaluated()
    {
        ImportContext context = NotesCcPreflightFixtures.Context(institutionName: "ثانوية أخرى");

        PreflightResult result = NotesCcPreflightFixtures.Evaluate(NotesCcPreflightFixtures.Metadata(), context);

        Assert.True(result.CanProceed);
        Assert.DoesNotContain(result.Checks, c => c.Key == "institutionName");
    }
}
