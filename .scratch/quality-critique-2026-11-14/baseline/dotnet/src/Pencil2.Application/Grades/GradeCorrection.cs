using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Pencil2.Application.Auth;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;

namespace Pencil2.Application.Grades;

public sealed record GradeCorrectionRequest(
    int GradeId,
    string SchoolYear,
    string CycleCode,
    string StudentCode,
    string Subject,
    string? SubjectCode,
    string? Assessment,
    string? Semester,
    string? Section,
    double? ExpectedGrade,
    string? ExpectedAbsence,
    DateTime ExpectedUpdatedAt,
    double? ProposedGrade,
    string? ProposedAbsence,
    string Reason,
    string ExpectedStateHash);

public sealed record GradeCorrectionSnapshot(
    int GradeId,
    string SchoolYear,
    string CycleCode,
    string StudentCode,
    string StudentName,
    string Subject,
    string? SubjectCode,
    string? Assessment,
    string? Semester,
    string? Section,
    double? Grade,
    string? Absence,
    DateTime UpdatedAt,
    string StateHash);

public interface IGradeCorrectionStore
{
    Task<GradeCorrectionSnapshot?> ReadSnapshotAsync(int gradeId, CancellationToken ct = default);
    Task CorrectAsync(GradeCorrectionRequest request, CancellationToken ct = default);
}

public static class GradeCorrection
{
    public const string Operation = "grade.update";

    public static CorrectionOperation For(GradeCorrectionRequest request, string cycleCode)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(cycleCode);

        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            request.GradeId,
            request.SchoolYear,
            request.CycleCode,
            request.StudentCode,
            request.Subject,
            request.SubjectCode,
            request.Assessment,
            request.Semester,
            request.Section,
            request.ExpectedGrade,
            request.ExpectedAbsence,
            request.ExpectedUpdatedAt,
            request.ExpectedStateHash,
            request.ProposedGrade,
            request.ProposedAbsence,
        });

        return new CorrectionOperation(
            Operation,
            request.SchoolYear,
            cycleCode,
            Capability.GradesWrite,
            new CorrectionTarget(
                "GradeRecord",
                request.GradeId.ToString(CultureInfo.InvariantCulture),
                RelatedSection: request.Section,
                InputDigest: Convert.ToHexString(SHA256.HashData(bytes))));
    }

    public static void Validate(GradeCorrectionRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.ExpectedStateHash);
        if (request.GradeId <= 0)
        {
            throw new ArgumentException("Grade ID must be positive.", nameof(request));
        }

        SchoolYearCalendar.ValidateSchoolYear(request.SchoolYear);

        if (string.IsNullOrWhiteSpace(request.CycleCode))
        {
            throw new ArgumentException("Cycle code is required.", nameof(request));
        }

        if (string.IsNullOrWhiteSpace(request.StudentCode))
        {
            throw new ArgumentException("Student code is required.", nameof(request));
        }

        if (string.IsNullOrWhiteSpace(request.Subject))
        {
            throw new ArgumentException("Subject is required.", nameof(request));
        }

        ValidateProposedValues(request.ProposedGrade, request.ProposedAbsence);
        ValidateExpectedValues(request.ExpectedGrade, request.ExpectedAbsence);
    }

    public static string Fingerprint(GradeRecord row)
    {
        ArgumentNullException.ThrowIfNull(row);
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            row.Id, row.SchoolYear, row.CycleCode, row.StudentId, row.StudentCode, row.Section,
            row.Subject, row.SubjectCode, row.Assessment, row.Semester, row.Grade, row.Absence,
            row.MassarStudentId, row.SourceFileName, row.SourceSha256, row.ImportBatchId,
            row.TeacherId, row.TeacherName, row.TeacherResolution,
            row.CreatedAt, row.UpdatedAt, row.DeletedAt,
        });
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    private static void ValidateProposedValues(double? grade, string? absence)
    {
        bool hasGrade = grade.HasValue;
        bool hasAbsence = absence is not null;

        if (hasGrade && hasAbsence)
        {
            throw new BusinessRuleException(
                "لا يمكن الجمع بين النقطة والغياب المبرر.",
                StageRuleErrorCodes.RulesInputInvalid);
        }

        if (!hasGrade && !hasAbsence)
        {
            throw new BusinessRuleException(
                "يجب إدخال نقطة صالحة أو تحديد غياب مبرر.",
                StageRuleErrorCodes.RulesInputInvalid);
        }

        if (hasGrade)
        {
            double val = grade!.Value;
            if (double.IsNaN(val) || double.IsInfinity(val) || !GradeValues.IsInRange(val))
            {
                throw new BusinessRuleException(
                    "النقطة يجب أن تكون بين 0 و20.",
                    StageRuleErrorCodes.InvalidAverage);
            }
        }

        if (hasAbsence)
        {
            if (!string.Equals(absence, GradeValues.JustifiedAbsence, StringComparison.Ordinal))
            {
                throw new BusinessRuleException(
                    "نوع الغياب غير معروف.",
                    StageRuleErrorCodes.RulesInputInvalid);
            }
        }
    }

    private static void ValidateExpectedValues(double? grade, string? absence)
    {
        if (grade.HasValue)
        {
            double val = grade.Value;
            if (double.IsNaN(val) || double.IsInfinity(val))
            {
                throw new BusinessRuleException(
                    "القيمة الأصلية للنقطة غير صالحة.",
                    StageRuleErrorCodes.InvalidAverage);
            }
        }

        if (!string.IsNullOrWhiteSpace(absence))
        {
            string norm = absence.Trim();
            if (!string.Equals(norm, GradeValues.JustifiedAbsence, StringComparison.OrdinalIgnoreCase))
            {
                throw new BusinessRuleException(
                    "نوع الغياب الأصلي غير معروف.",
                    StageRuleErrorCodes.RulesInputInvalid);
            }
        }
    }
}
