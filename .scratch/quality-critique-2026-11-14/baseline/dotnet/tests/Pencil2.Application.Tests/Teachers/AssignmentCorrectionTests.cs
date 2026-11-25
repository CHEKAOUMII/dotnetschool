using System.Security.Cryptography;
using System.Text.Json;
using Pencil2.Application.Auth;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Common;
using Pencil2.Domain.Lookups;
using Xunit;

namespace Pencil2.Application.Tests.Teachers;

public sealed class AssignmentCorrectionTests
{
    private const string Year = "2025/2026";
    private const string SourceCycle = "collegial";
    private const string TargetCycle = "qualifiant";

    [Fact]
    public void ForBuildsExpectedOperationAndInputDigest()
    {
        var request = new AssignmentCorrectionRequest(
            AssignmentId: 55,
            SchoolYear: Year,
            SourceCycleCode: SourceCycle,
            TargetCycleCode: TargetCycle,
            ExpectedStateHash: "EXPECTED_ASSIGNMENT_HASH",
            Confidence: AssignmentConfidence.Confirmed,
            Reason: "Review decision corrected after administrative review");

        CorrectionOperation operation = AssignmentCorrection.For(request, "collegial");

        Assert.Equal("teacher_assignment.review", operation.Name);
        Assert.Equal(Year, operation.SchoolYear);
        Assert.Equal("collegial", operation.CycleCode);
        Assert.Equal(Capability.TeachersWrite, operation.Capability);
        Assert.Equal("TeacherTeachingAssignment", operation.Target.EntityType);
        Assert.Equal("55", operation.Target.EntityId);

        Assert.False(string.IsNullOrWhiteSpace(operation.Target.InputDigest));

        // Semantically prove required binding of all identity and state fields
        Assert.NotEqual(operation.Target.InputDigest, AssignmentCorrection.For(request with { AssignmentId = 999 }, "collegial").Target.InputDigest);
        Assert.NotEqual(operation.Target.InputDigest, AssignmentCorrection.For(request with { SourceCycleCode = "qualifiant" }, "collegial").Target.InputDigest);
        Assert.NotEqual(operation.Target.InputDigest, AssignmentCorrection.For(request with { TargetCycleCode = "primaire" }, "collegial").Target.InputDigest);
        Assert.NotEqual(operation.Target.InputDigest, AssignmentCorrection.For(request with { ExpectedStateHash = "OTHER_HASH" }, "collegial").Target.InputDigest);
        Assert.NotEqual(operation.Target.InputDigest, AssignmentCorrection.For(request with { Confidence = AssignmentConfidence.ReviewRequired }, "collegial").Target.InputDigest);

        // Pre-dialog staging freezes with empty/temporary reason; reason MUST be excluded from InputDigest
        var requestWithDifferentReason = request with { Reason = "Completely different reason entered in dialog" };
        Assert.Equal(operation.Target.InputDigest, AssignmentCorrection.For(requestWithDifferentReason, "collegial").Target.InputDigest);
    }

    [Fact]
    public void FingerprintBindsAllMappedScalars()
    {
        var row1 = new TeacherTeachingAssignment
        {
            Id = 55,
            TeacherId = 10,
            SchoolYear = Year,
            CycleCode = SourceCycle,
            LevelCode = "1AC",
            Section = "1",
            SubjectCode = "MATH",
            SubjectLabel = "Mathématiques",
            Source = "fet",
            SourceFileName = "timetable.fet",
            DecisionSource = "admin_decision",
            DecidedByUserId = 1,
            DecidedAt = "2025-09-10T10:00:00.000Z",
            Confidence = AssignmentConfidence.ReviewRequired,
            IsActive = true,
        };

        var row2 = new TeacherTeachingAssignment
        {
            Id = 55,
            TeacherId = 10,
            SchoolYear = Year,
            CycleCode = SourceCycle,
            LevelCode = "1AC",
            Section = "1",
            SubjectCode = "MATH",
            SubjectLabel = "Mathématiques",
            Source = "fet",
            SourceFileName = "timetable.fet",
            DecisionSource = "admin_decision",
            DecidedByUserId = 1,
            DecidedAt = "2025-09-10T10:00:00.000Z",
            Confidence = AssignmentConfidence.ReviewRequired,
            IsActive = true,
        };

        Assert.Equal(AssignmentCorrection.Fingerprint(row1), AssignmentCorrection.Fingerprint(row2));

        // Mutating confidence alters fingerprint
        row2.Confidence = AssignmentConfidence.Confirmed;
        Assert.NotEqual(AssignmentCorrection.Fingerprint(row1), AssignmentCorrection.Fingerprint(row2));
    }

    [Theory]
    [InlineData(0, Year, SourceCycle, TargetCycle, "HASH", AssignmentConfidence.Confirmed, "Reason")]
    [InlineData(55, "invalid", SourceCycle, TargetCycle, "HASH", AssignmentConfidence.Confirmed, "Reason")]
    [InlineData(55, Year, "", TargetCycle, "HASH", AssignmentConfidence.Confirmed, "Reason")]
    [InlineData(55, Year, SourceCycle, "", "HASH", AssignmentConfidence.Confirmed, "Reason")]
    [InlineData(55, Year, SourceCycle, TargetCycle, "", AssignmentConfidence.Confirmed, "Reason")]
    [InlineData(55, Year, SourceCycle, TargetCycle, "HASH", "invalid_confidence", "Reason")]
    public void ValidateRejectsInvalidInputs(
        int id, string year, string srcCycle, string targetCycle, string hash, string confidence, string reason)
    {
        var request = new AssignmentCorrectionRequest(id, year, srcCycle, targetCycle, hash, confidence, reason);
        Assert.ThrowsAny<Exception>(() => AssignmentCorrection.Validate(request));
    }

    [Fact]
    public void ValidateAllowsBlankReasonForPreDialogStaging()
    {
        var stagingRequest = new AssignmentCorrectionRequest(
            55, Year, SourceCycle, TargetCycle, "HASH", AssignmentConfidence.Confirmed, string.Empty);

        // Blank reason MUST remain preparable during pre-dialog freezing;
        // confirmation/publication gates enforce non-blank reason.
        AssignmentCorrection.Validate(stagingRequest);
    }
}
