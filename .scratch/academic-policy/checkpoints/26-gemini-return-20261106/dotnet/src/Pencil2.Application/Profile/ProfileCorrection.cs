using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Pencil2.Application.Auth;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Profile;

namespace Pencil2.Application.Profile;

public sealed record ProfileCorrectionRequest(
    int StudentId,
    string StudentCode,
    string SchoolYear,
    string CycleCode,
    string TabKey,
    DateTime? ExpectedUpdatedAt,
    string ExpectedStateHash,
    string ProposedDataJson,
    string Reason);

public sealed record ProfileCorrectionSnapshot(
    int StudentId,
    string StudentCode,
    string StudentName,
    string SchoolYear,
    string CycleCode,
    string TabKey,
    bool Exists,
    int? Id,
    string? DataJson,
    string? UpdatedBy,
    DateTime? CreatedAt,
    DateTime? UpdatedAt,
    string StateHash);

public interface IProfileCorrectionStore
{
    Task<ProfileCorrectionSnapshot?> ReadSnapshotAsync(
        string studentCode, string schoolYear, string cycleCode, string tabKey, CancellationToken ct = default);

    Task CorrectAsync(ProfileCorrectionRequest request, CancellationToken ct = default);
}

public static class ProfileCorrection
{
    public const string Operation = "profile.tab.update";

    public static CorrectionOperation For(ProfileCorrectionRequest request, string cycleCode)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(cycleCode);

        string proposedJsonSha256 = Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(request.ProposedDataJson ?? "{}")));

        byte[] digestBytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            request.StudentCode,
            request.SchoolYear,
            request.CycleCode,
            request.TabKey,
            request.StudentId,
            request.ExpectedStateHash,
            request.ExpectedUpdatedAt,
            ProposedJsonSha256 = proposedJsonSha256,
        });

        string inputDigest = Convert.ToHexString(SHA256.HashData(digestBytes));

        return new CorrectionOperation(
            Operation,
            request.SchoolYear,
            cycleCode,
            Capability.ProfileWrite,
            new CorrectionTarget(
                "StudentProfileData",
                $"{request.StudentId.ToString(CultureInfo.InvariantCulture)}:{request.TabKey}",
                InputDigest: inputDigest));
    }

    public static string Fingerprint(StudentProfileData row)
    {
        ArgumentNullException.ThrowIfNull(row);
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            row.Id,
            row.StudentId,
            row.StudentCode,
            row.SchoolYear,
            row.CycleCode,
            row.TabKey,
            row.DataJson,
            row.UpdatedBy,
            row.CreatedAt,
            row.UpdatedAt,
            row.DeletedAt,
        });
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    public static string FingerprintAbsent(int studentId, string studentCode, string schoolYear, string cycleCode, string tabKey)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            present = false,
            StudentId = studentId,
            StudentCode = studentCode,
            SchoolYear = schoolYear,
            CycleCode = cycleCode,
            TabKey = tabKey,
        });
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    public static void Validate(ProfileCorrectionRequest request)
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

        if (!ProfileTabs.IsKnownTab(request.TabKey))
        {
            throw new ArgumentException($"Unknown tab key: {request.TabKey}", nameof(request));
        }

        if (string.IsNullOrWhiteSpace(request.ExpectedStateHash))
        {
            throw new ArgumentException("Expected state hash is required.", nameof(request));
        }

        SaveTabResult sanitizeResult = ProfileTabSanitizer.Sanitize(
            request.TabKey, request.ProposedDataJson, out string sanitized);
        if (!sanitizeResult.Ok)
        {
            throw new BusinessRuleException(
                sanitizeResult.Error ?? "بيانات التبويب غير صالحة.",
                StageRuleErrorCodes.RulesInputInvalid);
        }

        if (!string.Equals(sanitized, request.ProposedDataJson, StringComparison.Ordinal))
        {
            throw new BusinessRuleException(
                "بيانات التبويب المقترحة يجب أن تكون منقحة ومجمدة.",
                StageRuleErrorCodes.RulesInputInvalid);
        }
    }

    public static string GetTabLabel(string tabKey) => tabKey switch
    {
        "economic" => "الجانب الاقتصادي",
        "social" => "الجانب الاجتماعي",
        "health" => "الجانب الصحي والنفسي",
        "followup" => "المواظبة والتتبع الفردي",
        "guidance" => "التوجيه الدراسي والمهني",
        _ => tabKey,
    };
}
