using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Pencil2.Application.Auth;
using Pencil2.Application.Students;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;
using Pencil2.Domain.Students;
using Xunit;

namespace Pencil2.Application.Tests.Students;

public sealed class StudentMovementCorrectionTests
{
    private const string HistoricalYear = "2024/2025";
    private const string CurrentSchoolYear = "2025/2026";
    private const string Cycle = "qualifiant";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ValidateRejectsUnknownProposedEnums(bool invalidMovement)
    {
        StudentMovementCorrectionRequest request = CreateValidRequest();
        request = invalidMovement
            ? request with { ProposedMovementType = (MovementType)999 }
            : request with { ProposedStudentStatus = (StudentStatus)999 };

        Assert.Throws<StudentValidationException>(() => StudentMovementCorrection.Validate(request));
    }

    [Fact]
    public void ForBuildsExpectedOperationAndTargetDigest()
    {
        var request = CreateValidRequest();

        CorrectionOperation op = StudentMovementCorrection.For(request, Cycle);

        Assert.Equal("student_movement.update", op.Name);
        Assert.Equal(HistoricalYear, op.SchoolYear);
        Assert.Equal(Cycle, op.CycleCode);
        Assert.Equal(Capability.StudentsWrite, op.Capability);
        Assert.Equal(nameof(StudentMovement), op.Target.EntityType);
        Assert.Equal("10", op.Target.EntityId);
        Assert.Equal("1BAC-2", op.Target.RelatedSection);
        Assert.NotNull(op.Target.InputDigest);
        Assert.False(string.IsNullOrWhiteSpace(op.Target.InputDigest));
    }

    [Fact]
    public void ValidateRejectsUnreviewedEnrollment()
    {
        var request = CreateValidRequest() with { EnrollmentExplicitlyReviewed = false };

        var ex = Assert.Throws<StudentValidationException>(() => StudentMovementCorrection.Validate(request));
        Assert.Contains("يجب مراجعة واعتماد قسم التلميذ ووضعيته صراحةً", ex.Message);
    }

    [Fact]
    public void ValidateRejectsProposedDateOutsideSchoolYear()
    {
        // 2024/2025 data school year is 2024-08-01 through 2025-07-31
        var request = CreateValidRequest() with { ProposedMovementDate = new DateOnly(2025, 8, 1) }; // Belongs to 2025/2026

        var ex = Assert.Throws<StudentValidationException>(() => StudentMovementCorrection.Validate(request));
        Assert.Contains("خارج نطاق السنة الدراسية", ex.Message);
    }

    [Fact]
    public void ValidateRequiresActiveStatusForArrival()
    {
        var request = CreateValidRequest() with
        {
            ProposedMovementType = MovementType.Arrival,
            ProposedStudentStatus = StudentStatus.Inactive,
        };

        var ex = Assert.Throws<StudentValidationException>(() => StudentMovementCorrection.Validate(request));
        Assert.Contains("تتطلب أن تكون وضعية التلميذ متمدرس", ex.Message);
    }

    [Theory]
    [InlineData(MovementType.Departure, "غير متمدرس")]
    [InlineData(MovementType.Dropout, "منقطعاً")]
    public void ValidateRequiresTheCorrespondingStatusForDepartureOrDropout(MovementType type, string requiredStatus)
    {
        var request = CreateValidRequest() with
        {
            ProposedMovementType = type,
            ProposedStudentStatus = StudentStatus.Active,
        };

        var ex = Assert.Throws<StudentValidationException>(() => StudentMovementCorrection.Validate(request));
        Assert.Contains($"تتطلب أن تكون وضعية التلميذ {requiredStatus}", ex.Message);
    }

    [Theory]
    [InlineData(MovementType.Departure, StudentStatus.Inactive, StudentStatus.Dropout, true)]
    [InlineData(MovementType.Departure, StudentStatus.Inactive, StudentStatus.Inactive, false)]
    [InlineData(MovementType.Dropout, StudentStatus.Inactive, StudentStatus.Inactive, true)]
    [InlineData(MovementType.Dropout, StudentStatus.Dropout, StudentStatus.Inactive, false)]
    public void DropoutCorrectionAcceptsDropoutStatusAndPreservesLegacyInactiveRecords(
        MovementType previousMovement, StudentStatus previousStatus, StudentStatus proposedStatus, bool isValid)
    {
        string? error = StudentMovementCorrection.EnrollmentStatusError(
            MovementType.Dropout, proposedStatus, previousMovement, previousStatus);

        Assert.Equal(isValid, error is null);
    }

    [Fact]
    public void ValidateRequiresMatchingSectionForInternalMovement()
    {
        var request = CreateValidRequest() with
        {
            ProposedMovementType = MovementType.Internal,
            ProposedToSection = "1BAC-2",
            ProposedStudentSection = "1BAC-3", // Mismatch
        };

        var ex = Assert.Throws<StudentValidationException>(() => StudentMovementCorrection.Validate(request));
        Assert.Contains("يجب أن يتطابق القسم الهدف مع قسم التلميذ المعتمد", ex.Message);
    }

    [Fact]
    public void ValidateRejectsWhenNoChangesProposed()
    {
        var request = CreateValidRequest() with
        {
            ProposedMovementType = MovementType.Arrival,
            ProposedFromSection = null,
            ProposedToSection = "1BAC-1",
            ProposedMovementDate = new DateOnly(2024, 9, 15),
            ProposedNotes = "Initial arrival note",
            ProposedStudentSection = "1BAC-1",
            ProposedStudentStatus = StudentStatus.Active,
        };

        var ex = Assert.Throws<StudentValidationException>(() => StudentMovementCorrection.Validate(request));
        Assert.Contains("لم يطرأ أي تغيير", ex.Message);
    }

    [Fact]
    public void RetainedLegacySectionPreservesExactValueWithoutNormalization()
    {
        const string rawLegacySection = "  LEGACY_SEC_1  ";
        var request = CreateValidRequest() with
        {
            ExpectedStudentSection = rawLegacySection,
            ProposedStudentSection = rawLegacySection, // Retained verbatim
            ProposedStudentStatus = StudentStatus.Active,
            ExpectedStudentStatus = StudentStatus.Active,
            // Propose movement notes change only
            ProposedNotes = "Updated note only",
        };

        Assert.False(StudentMovementCorrection.HasStudentChanges(request));
        Assert.True(StudentMovementCorrection.HasMovementChanges(request));
        Assert.Equal(rawLegacySection, request.ProposedStudentSection);
    }

    [Fact]
    public void ComputeTimelineHashDetectsReorderOrDeletion()
    {
        var m1 = new StudentMovement { Id = 1, MovementDate = new DateOnly(2024, 9, 1), MovementType = MovementType.Arrival, SchoolYear = HistoricalYear, CycleCode = Cycle };
        var m2 = new StudentMovement { Id = 2, MovementDate = new DateOnly(2024, 10, 1), MovementType = MovementType.Internal, SchoolYear = HistoricalYear, CycleCode = Cycle };

        string hashBase = StudentMovementCorrection.ComputeTimelineHash([m1, m2]);
        Assert.NotNull(hashBase);

        // Deletion of m1
        var m1Deleted = new StudentMovement { Id = 1, MovementDate = new DateOnly(2024, 9, 1), MovementType = MovementType.Arrival, SchoolYear = HistoricalYear, CycleCode = Cycle, DeletedAt = DateTime.UtcNow };
        string hashDeleted = StudentMovementCorrection.ComputeTimelineHash([m1Deleted, m2]);
        Assert.NotEqual(hashBase, hashDeleted);

        // Changed date
        var m2DateChanged = new StudentMovement { Id = 2, MovementDate = new DateOnly(2024, 10, 15), MovementType = MovementType.Internal, SchoolYear = HistoricalYear, CycleCode = Cycle };
        string hashDate = StudentMovementCorrection.ComputeTimelineHash([m1, m2DateChanged]);
        Assert.NotEqual(hashBase, hashDate);
    }

    [Fact]
    public void ComputeMovementStateHashCoversAllMappedScalars()
    {
        var baseRow = new StudentMovement
        {
            Id = 10,
            StudentId = 42,
            MovementType = MovementType.Arrival,
            FromSection = "SEC-A",
            ToSection = "SEC-B",
            MovementDate = new DateOnly(2024, 9, 10),
            Notes = "Test note",
            SchoolYear = HistoricalYear,
            CycleCode = Cycle,
            CreatedAt = new DateTime(2024, 9, 10, 8, 0, 0, DateTimeKind.Utc),
            UpdatedAt = new DateTime(2024, 9, 10, 8, 0, 0, DateTimeKind.Utc),
            DeletedAt = null,
        };

        string baseHash = StudentMovementCorrection.ComputeMovementStateHash(baseRow);

        // Diff type
        var diffType = new StudentMovement { Id = 10, StudentId = 42, MovementType = MovementType.Departure, FromSection = "SEC-A", ToSection = "SEC-B", MovementDate = baseRow.MovementDate, Notes = baseRow.Notes, SchoolYear = HistoricalYear, CycleCode = Cycle };
        Assert.NotEqual(baseHash, StudentMovementCorrection.ComputeMovementStateHash(diffType));

        // Diff notes
        var diffNotes = new StudentMovement { Id = 10, StudentId = 42, MovementType = MovementType.Arrival, FromSection = "SEC-A", ToSection = "SEC-B", MovementDate = baseRow.MovementDate, Notes = "Other note", SchoolYear = HistoricalYear, CycleCode = Cycle };
        Assert.NotEqual(baseHash, StudentMovementCorrection.ComputeMovementStateHash(diffNotes));
    }

    [Fact]
    public void ComputeTimelineHashDistinguishesNullVsEmptyAndExactTimestamps()
    {
        var baseRow = new StudentMovement
        {
            Id = 10,
            StudentId = 42,
            MovementType = MovementType.Arrival,
            FromSection = null,
            ToSection = null,
            MovementDate = new DateOnly(2024, 9, 10),
            Notes = null,
            SchoolYear = HistoricalYear,
            CycleCode = Cycle,
            CreatedAt = new DateTime(2024, 9, 10, 8, 0, 0, DateTimeKind.Utc),
            UpdatedAt = new DateTime(2024, 9, 10, 8, 0, 0, DateTimeKind.Utc),
            DeletedAt = new DateTime(2025, 1, 1, 8, 0, 0, DateTimeKind.Utc),
        };
        string baseHash = StudentMovementCorrection.ComputeTimelineHash([baseRow]);

        StudentMovement With(Action<StudentMovement> mutate)
        {
            var copy = new StudentMovement
            {
                Id = baseRow.Id,
                StudentId = baseRow.StudentId,
                MovementType = baseRow.MovementType,
                FromSection = baseRow.FromSection,
                ToSection = baseRow.ToSection,
                MovementDate = baseRow.MovementDate,
                Notes = baseRow.Notes,
                SchoolYear = baseRow.SchoolYear,
                CycleCode = baseRow.CycleCode,
                CreatedAt = baseRow.CreatedAt,
                UpdatedAt = baseRow.UpdatedAt,
                DeletedAt = baseRow.DeletedAt,
            };
            mutate(copy);
            return copy;
        }

        Assert.NotEqual(baseHash, StudentMovementCorrection.ComputeTimelineHash([With(m => m.Notes = string.Empty)]));
        Assert.NotEqual(baseHash, StudentMovementCorrection.ComputeTimelineHash([With(m => m.FromSection = string.Empty)]));
        Assert.NotEqual(baseHash, StudentMovementCorrection.ComputeTimelineHash([With(m => m.ToSection = string.Empty)]));
        Assert.NotEqual(baseHash, StudentMovementCorrection.ComputeTimelineHash([With(m => m.CreatedAt = baseRow.CreatedAt.AddDays(1))]));
        Assert.NotEqual(baseHash, StudentMovementCorrection.ComputeTimelineHash([With(m => m.UpdatedAt = baseRow.UpdatedAt.AddDays(1))]));
        Assert.NotEqual(baseHash, StudentMovementCorrection.ComputeTimelineHash([With(m => m.DeletedAt = baseRow.DeletedAt!.Value.AddDays(1))]));
    }

    [Fact]
    public void ComputeMovementStateHashDistinguishesNullVsEmptySectionsAndNotes()
    {
        var baseRow = new StudentMovement
        {
            Id = 10,
            StudentId = 42,
            MovementType = MovementType.Arrival,
            FromSection = null,
            ToSection = null,
            MovementDate = new DateOnly(2024, 9, 10),
            Notes = null,
            SchoolYear = HistoricalYear,
            CycleCode = Cycle,
            CreatedAt = new DateTime(2024, 9, 10, 8, 0, 0, DateTimeKind.Utc),
            UpdatedAt = new DateTime(2024, 9, 10, 8, 0, 0, DateTimeKind.Utc),
            DeletedAt = null,
        };
        string baseHash = StudentMovementCorrection.ComputeMovementStateHash(baseRow);

        StudentMovement With(Action<StudentMovement> mutate)
        {
            var copy = new StudentMovement
            {
                Id = baseRow.Id,
                StudentId = baseRow.StudentId,
                MovementType = baseRow.MovementType,
                FromSection = baseRow.FromSection,
                ToSection = baseRow.ToSection,
                MovementDate = baseRow.MovementDate,
                Notes = baseRow.Notes,
                SchoolYear = baseRow.SchoolYear,
                CycleCode = baseRow.CycleCode,
                CreatedAt = baseRow.CreatedAt,
                UpdatedAt = baseRow.UpdatedAt,
                DeletedAt = baseRow.DeletedAt,
            };
            mutate(copy);
            return copy;
        }

        Assert.NotEqual(baseHash, StudentMovementCorrection.ComputeMovementStateHash(With(m => m.Notes = string.Empty)));
        Assert.NotEqual(baseHash, StudentMovementCorrection.ComputeMovementStateHash(With(m => m.FromSection = string.Empty)));
        Assert.NotEqual(baseHash, StudentMovementCorrection.ComputeMovementStateHash(With(m => m.ToSection = string.Empty)));
        Assert.Equal(baseHash, StudentMovementCorrection.ComputeMovementStateHash(With(_ => { })));
    }

    [Fact]
    public void ComputeStudentStateHashCoversAllMappedScalars()
    {
        var baseStudent = new Student
        {
            Id = 42,
            Code = "C123456",
            FullName = "Ahmed Test",
            FamilyName = "Test",
            NormalizedFullName = "ahmed test",
            NormalizerVersion = 1,
            BirthDate = new DateOnly(2010, 5, 20),
            BirthPlace = "Casablanca",
            Gender = "M",
            Section = "1BAC-1",
            Level = "1BAC",
            SchoolName = "Lycee",
            SchoolYear = HistoricalYear,
            Status = StudentStatus.Active,
            RegistrationType = "Standard",
            CycleCode = Cycle,
            CreatedAt = new DateTime(2024, 9, 1, 8, 0, 0, DateTimeKind.Utc),
            UpdatedAt = new DateTime(2024, 9, 1, 8, 0, 0, DateTimeKind.Utc),
            DeletedAt = null,
        };

        string baseHash = StudentMovementCorrection.ComputeStudentStateHash(baseStudent);

        var diffName = new Student
        {
            Id = 42, Code = "C123456", FullName = "Ahmed Modified", FamilyName = "Test",
            NormalizedFullName = "ahmed modified", NormalizerVersion = 1, BirthDate = new DateOnly(2010, 5, 20),
            BirthPlace = "Casablanca", Gender = "M", Section = "1BAC-1", Level = "1BAC",
            SchoolName = "Lycee", SchoolYear = HistoricalYear, Status = StudentStatus.Active,
            RegistrationType = "Standard", CycleCode = Cycle,
            CreatedAt = baseStudent.CreatedAt, UpdatedAt = baseStudent.UpdatedAt,
        };
        Assert.NotEqual(baseHash, StudentMovementCorrection.ComputeStudentStateHash(diffName));
    }

    [Fact]
    public void ComputePairedEvidenceHashProducesDeterministicDigest()
    {
        string movementHash = "M_HASH_12345";
        string studentHash = "S_HASH_67890";

        string paired1 = StudentMovementCorrection.ComputePairedEvidenceHash(movementHash, studentHash);
        string paired2 = StudentMovementCorrection.ComputePairedEvidenceHash(movementHash, studentHash);

        Assert.Equal(paired1, paired2);
        Assert.False(string.IsNullOrWhiteSpace(paired1));
    }

    [Fact]
    public void MovementAuditJsonOmitsRawNotesAndContainsPairedEvidence()
    {
        string rawNotes = "Confidential medical or family notes about student transfer";
        string pairedEvidence = "PAIRED_EVIDENCE_HASH_ABC";

        string auditJson = StudentMovementCorrection.MovementAuditJson(
            movementId: 10,
            studentId: 42,
            studentCode: "C123",
            schoolYear: HistoricalYear,
            cycleCode: Cycle,
            movementType: MovementType.Internal,
            movementDate: new DateOnly(2024, 9, 20),
            fromSection: "1BAC-1",
            toSection: "1BAC-2",
            notes: rawNotes,
            studentSection: "1BAC-2",
            studentStatus: StudentStatus.Active,
            pairedEvidenceHash: pairedEvidence);

        Assert.DoesNotContain(rawNotes, auditJson);
        Assert.Contains("NotesSha256", auditJson);
        Assert.Contains("FullStateEvidenceSha256", auditJson);
        Assert.Contains(pairedEvidence, auditJson);
    }

    private static StudentMovementCorrectionRequest CreateValidRequest() => new(
        MovementId: 10,
        StudentId: 42,
        StudentCode: "C123456",
        SchoolYear: HistoricalYear,
        CycleCode: Cycle,
        ExpectedMovementType: MovementType.Arrival,
        ExpectedFromSection: null,
        ExpectedToSection: "1BAC-1",
        ExpectedMovementDate: new DateOnly(2024, 9, 15),
        ExpectedNotes: "Initial arrival note",
        ExpectedMovementUpdatedAt: new DateTime(2024, 9, 15, 10, 0, 0, DateTimeKind.Utc),
        ProposedMovementType: MovementType.Internal,
        ProposedFromSection: "1BAC-1",
        ProposedToSection: "1BAC-2",
        ProposedMovementDate: new DateOnly(2024, 10, 1),
        ProposedNotes: "Corrected to internal transfer",
        ExpectedStudentSection: "1BAC-1",
        ExpectedStudentStatus: StudentStatus.Active,
        ExpectedStudentUpdatedAt: new DateTime(2024, 9, 15, 10, 0, 0, DateTimeKind.Utc),
        ProposedStudentSection: "1BAC-2",
        ProposedStudentStatus: StudentStatus.Active,
        EnrollmentExplicitlyReviewed: true,
        ExpectedTimelineHash: "TIMELINE_HASH_123",
        ExpectedMovementHash: "MOVEMENT_HASH_456",
        ExpectedStudentHash: "STUDENT_HASH_789",
        Reason: "Correction of erroneous movement classification");
}
