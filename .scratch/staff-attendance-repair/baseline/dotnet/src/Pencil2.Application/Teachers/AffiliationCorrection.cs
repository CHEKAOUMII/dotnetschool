using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Pencil2.Application.Auth;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;
using Pencil2.Domain.Teachers;

namespace Pencil2.Application.Teachers;

public sealed record AffiliationCorrectionRequest(
    int TeacherId,
    string SchoolYear,
    string CycleCode,
    string ExpectedStateHash,
    bool ShouldExist,
    string? Note,
    bool IsActive,
    string Reason,
    int? ExpectedRowId = null);

public sealed record AffiliationCorrectionSnapshot(
    int TeacherId,
    string TeacherFullName,
    string SchoolYear,
    string CycleCode,
    bool Exists,
    int? Id,
    AffiliationSource? Source,
    bool IsActive,
    string? Reason,
    string? Note,
    string StateHash)
{
    public AffiliationCorrectionSnapshot(
        int teacherId,
        string teacherFullName,
        string schoolYear,
        string cycleCode,
        bool exists,
        AffiliationSource? source,
        bool isActive,
        string? note,
        string stateHash,
        int? id = null)
        : this(teacherId, teacherFullName, schoolYear, cycleCode, exists, id, source, isActive, null, note, stateHash)
    {
    }
}

public interface IAffiliationCorrectionStore
{
    Task<AffiliationCorrectionSnapshot?> ReadSnapshotAsync(
        int teacherId, string schoolYear, string cycleCode, CancellationToken ct = default);

    Task CorrectAsync(AffiliationCorrectionRequest request, CancellationToken ct = default);
}

public static class AffiliationCorrection
{
    public const string Operation = "teacher_affiliation.manual";

    public static CorrectionOperation For(AffiliationCorrectionRequest request, string actorCycleCode)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(actorCycleCode);

        string noteSha256 = Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(request.Note ?? string.Empty)));

        byte[] digestBytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            request.TeacherId,
            request.SchoolYear,
            request.CycleCode,
            request.ExpectedStateHash,
            request.ShouldExist,
            NoteSha256 = noteSha256,
            request.IsActive,
            request.ExpectedRowId,
        });

        string inputDigest = Convert.ToHexString(SHA256.HashData(digestBytes));

        return new CorrectionOperation(
            Operation,
            request.SchoolYear,
            actorCycleCode,
            Capability.TeachersWrite,
            new CorrectionTarget(
                "TeacherCycleAffiliation",
                $"{request.TeacherId.ToString(CultureInfo.InvariantCulture)}:{request.CycleCode}",
                InputDigest: inputDigest));
    }

    public static string Fingerprint(TeacherCycleAffiliation row)
    {
        ArgumentNullException.ThrowIfNull(row);
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            row.Id,
            row.TeacherId,
            row.SchoolYear,
            row.CycleCode,
            Source = (int)row.Source,
            row.IsActive,
            row.Reason,
            row.Note,
        });
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    public static string FingerprintAbsent(int teacherId, string schoolYear, string cycleCode)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            present = false,
            TeacherId = teacherId,
            SchoolYear = schoolYear,
            CycleCode = cycleCode,
        });
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    public static void Validate(AffiliationCorrectionRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.TeacherId <= 0)
        {
            throw new ArgumentException("Teacher ID must be positive.", nameof(request));
        }

        SchoolYearCalendar.ValidateSchoolYear(request.SchoolYear);

        if (string.IsNullOrWhiteSpace(request.CycleCode))
        {
            throw new ArgumentException("Cycle code is required.", nameof(request));
        }

        if (string.IsNullOrWhiteSpace(request.ExpectedStateHash))
        {
            throw new ArgumentException("Expected state hash is required.", nameof(request));
        }

        if (request.Note is not null && request.Note.Length > AffiliationErrors.ManualNoteMaxLength)
        {
            throw new BusinessRuleException(
                "سبب الانتماء اليدوي يتجاوز الحد الأقصى",
                "INVALID_TRANSITION");
        }
    }
}
