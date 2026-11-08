using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Pencil2.Application.Auth;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;
using Pencil2.Domain.Students;

namespace Pencil2.Application.Students;

public sealed record StudentFileCorrectionRequest(
    int StudentId,
    string StudentCode,
    string SchoolYear,
    string CycleCode,
    string DocKey,
    bool ProposedIsPresent,
    DateTime? ExpectedUpdatedAt,
    string ExpectedStateHash,
    string Reason);

public sealed record StudentFileCorrectionSnapshot(
    int StudentId,
    string StudentCode,
    string StudentName,
    string SchoolYear,
    string CycleCode,
    string DocKey,
    bool Exists,
    int? Id,
    bool? IsPresent,
    DateTime? CreatedAt,
    DateTime? UpdatedAt,
    string StateHash);

public interface IStudentFileCorrectionStore
{
    Task<StudentFileCorrectionSnapshot?> ReadSnapshotAsync(
        string studentCode, string schoolYear, string cycleCode, string docKey, CancellationToken ct = default);

    Task<IReadOnlyList<string>> ListPersistedDocKeysAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default);

    Task CorrectAsync(StudentFileCorrectionRequest request, CancellationToken ct = default);
}

public static class StudentFileCorrection
{
    public const string Operation = "student_file.update";

    public static CorrectionOperation For(StudentFileCorrectionRequest request, string cycleCode)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(cycleCode);
        Validate(request);

        string trimmedKey = request.DocKey.Trim();

        byte[] digestBytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            request.StudentCode,
            request.SchoolYear,
            request.CycleCode,
            DocKey = trimmedKey,
            request.StudentId,
            request.ProposedIsPresent,
            request.ExpectedStateHash,
            request.ExpectedUpdatedAt,
        });

        string inputDigest = Convert.ToHexString(SHA256.HashData(digestBytes));

        return new CorrectionOperation(
            Operation,
            request.SchoolYear,
            cycleCode,
            Capability.StudentFilesWrite,
            new CorrectionTarget(
                nameof(StudentFile),
                $"{request.StudentId.ToString(CultureInfo.InvariantCulture)}:{trimmedKey}",
                InputDigest: inputDigest));
    }

    public static string Fingerprint(StudentFile row)
    {
        ArgumentNullException.ThrowIfNull(row);
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            row.Id,
            row.StudentId,
            row.DocKey,
            row.IsPresent,
            row.SchoolYear,
            row.CycleCode,
            row.CreatedAt,
            row.UpdatedAt,
            row.DeletedAt,
        });
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    public static string FingerprintAbsent(int studentId, string schoolYear, string cycleCode, string docKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        ArgumentException.ThrowIfNullOrWhiteSpace(cycleCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(docKey);

        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            present = false,
            StudentId = studentId,
            SchoolYear = schoolYear,
            CycleCode = cycleCode,
            DocKey = docKey.Trim(),
        });
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    public static void Validate(StudentFileCorrectionRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (request.StudentId <= 0)
        {
            throw new ArgumentException("Student ID must be positive.", nameof(request));
        }

        if (string.IsNullOrWhiteSpace(request.StudentCode))
        {
            throw new ArgumentException("Student code is required.", nameof(request));
        }

        SchoolYearCalendar.ValidateSchoolYear(request.SchoolYear);

        if (string.IsNullOrWhiteSpace(request.CycleCode))
        {
            throw new ArgumentException("Cycle code is required.", nameof(request));
        }

        if (string.IsNullOrWhiteSpace(request.DocKey))
        {
            throw new ArgumentException("Document key is required.", nameof(request));
        }

        if (request.DocKey != request.DocKey.Trim())
        {
            throw new ArgumentException("Document key must be trimmed.", nameof(request));
        }

        if (string.IsNullOrWhiteSpace(request.ExpectedStateHash))
        {
            throw new ArgumentException("Expected state hash is required.", nameof(request));
        }
    }
}
