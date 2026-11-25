using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Pencil2.Application.Auth;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;
using Pencil2.Domain.Lookups;

namespace Pencil2.Application.Teachers;

public sealed record AssignmentCorrectionRequest(
    int AssignmentId,
    string SchoolYear,
    string SourceCycleCode,
    string TargetCycleCode,
    string ExpectedStateHash,
    string Confidence,
    string Reason);

public sealed record AssignmentCorrectionSnapshot(
    TeacherTeachingAssignment Assignment,
    string TeacherName,
    string StateHash)
{
    public AssignmentCorrectionSnapshot(
        int assignmentId,
        int teacherId,
        string teacherName,
        string schoolYear,
        string cycleCode,
        string levelCode,
        string section,
        string subjectCode,
        string source,
        string confidence,
        bool isActive,
        string decisionSource,
        int? decidedByUserId,
        string? decidedAt,
        string stateHash)
        : this(
            new TeacherTeachingAssignment
            {
                Id = assignmentId,
                TeacherId = teacherId,
                SchoolYear = schoolYear,
                CycleCode = cycleCode,
                LevelCode = levelCode,
                Section = section,
                SubjectCode = subjectCode,
                SubjectLabel = subjectCode,
                Source = source,
                Confidence = confidence,
                IsActive = isActive,
                DecisionSource = decisionSource,
                DecidedByUserId = decidedByUserId,
                DecidedAt = decidedAt,
            },
            teacherName,
            stateHash)
    {
    }
}

public interface IAssignmentCorrectionStore
{
    Task<AssignmentCorrectionSnapshot?> ReadSnapshotAsync(
        int assignmentId, CancellationToken ct = default);

    Task CorrectAsync(AssignmentCorrectionRequest request, CancellationToken ct = default);
}

public static class AssignmentCorrection
{
    public const string Operation = "teacher_assignment.review";

    public static CorrectionOperation For(AssignmentCorrectionRequest request, string actorCycleCode)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(actorCycleCode);

        byte[] digestBytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            request.AssignmentId,
            request.SchoolYear,
            SourceCycle = request.SourceCycleCode,
            TargetCycle = request.TargetCycleCode,
            request.ExpectedStateHash,
            request.Confidence,
        });

        string inputDigest = Convert.ToHexString(SHA256.HashData(digestBytes));

        return new CorrectionOperation(
            Operation,
            request.SchoolYear,
            actorCycleCode,
            Capability.TeachersWrite,
            new CorrectionTarget(
                "TeacherTeachingAssignment",
                request.AssignmentId.ToString(CultureInfo.InvariantCulture),
                InputDigest: inputDigest));
    }

    public static string Fingerprint(TeacherTeachingAssignment row)
    {
        ArgumentNullException.ThrowIfNull(row);
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            row.Id,
            row.TeacherId,
            row.SchoolYear,
            row.CycleCode,
            row.LevelCode,
            row.Section,
            row.SubjectCode,
            row.SubjectLabel,
            row.Source,
            row.SourceFileName,
            row.DecisionSource,
            row.DecidedByUserId,
            row.DecidedAt,
            row.Confidence,
            row.IsActive,
        });
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    public static void Validate(AssignmentCorrectionRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.AssignmentId <= 0)
        {
            throw new ArgumentException("Assignment ID must be positive.", nameof(request));
        }

        SchoolYearCalendar.ValidateSchoolYear(request.SchoolYear);

        if (string.IsNullOrWhiteSpace(request.SourceCycleCode))
        {
            throw new ArgumentException("Source cycle code is required.", nameof(request));
        }

        if (string.IsNullOrWhiteSpace(request.TargetCycleCode))
        {
            throw new ArgumentException("Target cycle code is required.", nameof(request));
        }

        if (string.IsNullOrWhiteSpace(request.ExpectedStateHash))
        {
            throw new ArgumentException("Expected state hash is required.", nameof(request));
        }

        string confidence = (request.Confidence ?? string.Empty).Trim();
        if (!AssignmentConfidence.IsValid(confidence))
        {
            throw new BusinessRuleException("حالة التعيين غير صالحة", "INVALID_CONFIDENCE");
        }
    }
}
