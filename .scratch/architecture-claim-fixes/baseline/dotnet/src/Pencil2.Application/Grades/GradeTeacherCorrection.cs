using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Pencil2.Application.Auth;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;

namespace Pencil2.Application.Grades;

public sealed record ReviewedTeacherTarget(
    int TeacherId,
    string TeacherName,
    string SchoolYear,
    bool Active,
    int AffiliationId,
    string AffiliationCycleCode,
    bool AffiliationActive);

public sealed record EligibleTeacherOption(
    int TeacherId,
    string FullName,
    string? SpecialtySubject,
    string SchoolYear,
    string CycleCode,
    int AffiliationId = 0)
{
    public string DisplayName => string.IsNullOrWhiteSpace(SpecialtySubject)
        ? FullName
        : $"{FullName} ({SpecialtySubject})";
}

public sealed record GradeTeacherCorrectionRequest(
    int GradeId,
    string SchoolYear,
    string CycleCode,
    string StudentCode,
    string Subject,
    string? SubjectCode,
    string? Assessment,
    string? Semester,
    string? Section,
    int? ExpectedTeacherId,
    string? ExpectedTeacherName,
    string? ExpectedTeacherResolution,
    DateTime ExpectedUpdatedAt,
    int ProposedTeacherId,
    string ProposedTeacherName,
    ReviewedTeacherTarget ReviewedTarget,
    string Reason,
    string ExpectedStateHash);

public sealed record GradeTeacherCorrectionSnapshot(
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
    int? TeacherId,
    string? TeacherName,
    string? TeacherResolution,
    DateTime UpdatedAt,
    string StateHash);

public interface IGradeTeacherCorrectionStore
{
    Task<GradeTeacherCorrectionSnapshot?> ReadSnapshotAsync(int gradeId, CancellationToken ct = default);
    Task<IReadOnlyList<EligibleTeacherOption>> ListEligibleTeachersAsync(string schoolYear, string cycleCode, CancellationToken ct = default);
    Task CorrectAsync(GradeTeacherCorrectionRequest request, CancellationToken ct = default);
}

public static class GradeTeacherCorrection
{
    public const string Operation = "grade.teacher.update";
    public const string ResolvedResolution = "resolved";

    public static CorrectionOperation For(GradeTeacherCorrectionRequest request, string cycleCode)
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
            request.ExpectedTeacherId,
            request.ExpectedTeacherName,
            request.ExpectedTeacherResolution,
            request.ExpectedUpdatedAt,
            request.ExpectedStateHash,
            request.ProposedTeacherId,
            request.ProposedTeacherName,
            request.ReviewedTarget,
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

    public static void Validate(GradeTeacherCorrectionRequest request)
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

        if (request.ProposedTeacherId <= 0)
        {
            throw new BusinessRuleException(
                "يجب اختيار أستاذ صالح ومعرف صحيح.",
                StageRuleErrorCodes.RulesInputInvalid);
        }

        if (string.IsNullOrWhiteSpace(request.ProposedTeacherName))
        {
            throw new BusinessRuleException(
                "اسم الأستاذ المستهدف مطلوب.",
                StageRuleErrorCodes.RulesInputInvalid);
        }

        ArgumentNullException.ThrowIfNull(request.ReviewedTarget);
        if (request.ReviewedTarget.TeacherId <= 0 || request.ReviewedTarget.TeacherId != request.ProposedTeacherId)
        {
            throw new BusinessRuleException(
                "بيانات الأستاذ المستهدف لا تتطابق مع الاختيار المعتمد.",
                StageRuleErrorCodes.RulesInputInvalid);
        }

        if (!string.Equals(request.ReviewedTarget.TeacherName, request.ProposedTeacherName, StringComparison.Ordinal))
        {
            throw new BusinessRuleException(
                "اسم الأستاذ المستهدف لا يتطابق مع بيانات السجل.",
                StageRuleErrorCodes.RulesInputInvalid);
        }

        if (!string.Equals(request.ReviewedTarget.SchoolYear, request.SchoolYear, StringComparison.Ordinal))
        {
            throw new BusinessRuleException(
                "سنة الأستاذ المستهدف لا تطابق سنة النقطة.",
                StageRuleErrorCodes.RulesInputInvalid);
        }

        if (!request.ReviewedTarget.Active)
        {
            throw new BusinessRuleException(
                "الأستاذ المستهدف غير نشط في هذه السنة.",
                StageRuleErrorCodes.RulesInputInvalid);
        }

        if (request.ReviewedTarget.AffiliationId <= 0
            || !string.Equals(request.ReviewedTarget.AffiliationCycleCode, request.CycleCode, StringComparison.Ordinal)
            || !request.ReviewedTarget.AffiliationActive)
        {
            throw new BusinessRuleException(
                "الأستاذ المستهدف غير منتسب لهذا السلك في هذه السنة.",
                StageRuleErrorCodes.RulesInputInvalid);
        }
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

    public static string TeacherAuditJson(int gradeId, string schoolYear, string cycleCode,
        int? teacherId, string? teacherName, string? teacherResolution) =>
        JsonSerializer.Serialize(new
        {
            operation = Operation,
            gradeId,
            schoolYear,
            cycleCode,
            teacherId,
            teacherName,
            teacherResolution,
        });
}
