using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Pencil2.Application.Profile;
using Pencil2.Application.StageRules;
using Pencil2.Application.StageRules.Packages;
using Pencil2.Domain.Issuance;

namespace Pencil2.Application.Issuance;

/// <summary>
/// Deterministic immutable academic calculation snapshot matching what is printed on the student profile.
/// Excludes all sensitive health, socioeconomic, contact, and psychological tabs.
/// </summary>
public sealed record AcademicGradingSnapshot(
    string DocumentSchoolYear,
    string DataSchoolYear,
    string CycleCode,
    string StudentCode,
    string? StudentName,
    int? RuleSetId,
    int? RuleRevision,
    string? Algorithm,
    string? ReferenceDate,
    string? ReferenceDateSource,
    string? ReferenceDateLabel,
    double? GeneralAverage,
    double? Term1Average,
    double? Term2Average,
    int SubjectCount,
    IReadOnlyDictionary<string, double> SubjectAverages,
    string? PassingText,
    string? Mention,
    bool IsBlank,
    bool IsLegacy,
    bool Incomplete,
    bool OfficialExportBlocked,
    string? MetadataStatus,
    string? MetadataCode,
    int? StudentId = null,
    bool? IsProvisional = null)
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static AcademicGradingSnapshot FromProfile(
        StudentProfileDto? profile,
        string documentSchoolYear,
        string cycleCode,
        bool blank)
    {
        if (blank || profile?.Student is null)
        {
            return new AcademicGradingSnapshot(
                DocumentSchoolYear: documentSchoolYear,
                DataSchoolYear: documentSchoolYear,
                CycleCode: cycleCode,
                StudentCode: profile?.Student?.Code ?? string.Empty,
                StudentName: profile?.Student?.FullName,
                RuleSetId: null,
                RuleRevision: null,
                Algorithm: null,
                ReferenceDate: null,
                ReferenceDateSource: null,
                ReferenceDateLabel: null,
                GeneralAverage: null,
                Term1Average: null,
                Term2Average: null,
                SubjectCount: 0,
                SubjectAverages: new Dictionary<string, double>(StringComparer.Ordinal),
                PassingText: null,
                Mention: null,
                IsBlank: true,
                IsLegacy: false,
                Incomplete: false,
                OfficialExportBlocked: false,
                MetadataStatus: "blank",
                MetadataCode: null,
                StudentId: profile?.Student?.Id is { } blankId ? (int?)blankId : null,
                IsProvisional: false);
        }

        var averages = profile.Averages;
        var policy = averages?.Metadata.Policy;
        var refDate = profile.ReferenceDate;

        // Deterministic ordering of subject averages by key
        var sortedSubjects = new SortedDictionary<string, double>(
            profile.SubjectAverages.ToDictionary(k => k.Key, v => v.Value),
            StringComparer.Ordinal);

        return new AcademicGradingSnapshot(
            DocumentSchoolYear: documentSchoolYear,
            DataSchoolYear: profile.Student.SchoolYear,
            CycleCode: cycleCode,
            StudentCode: profile.Student.Code,
            StudentName: profile.Student.FullName,
            RuleSetId: policy?.RuleSetId,
            RuleRevision: policy?.Revision,
            Algorithm: policy?.Algorithm ?? (policy?.IsLegacy == true ? RulePackageFormat.SupportedAlgorithm : null),
            ReferenceDate: refDate?.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ReferenceDateSource: refDate?.SourceKind,
            ReferenceDateLabel: profile.ReferenceDateLabel,
            GeneralAverage: averages?.General,
            Term1Average: averages?.Term1,
            Term2Average: averages?.Term2,
            SubjectCount: profile.SubjectCount,
            SubjectAverages: sortedSubjects,
            PassingText: profile.PassingText,
            Mention: profile.Mention,
            IsBlank: false,
            IsLegacy: policy?.IsLegacy ?? false,
            Incomplete: averages?.Incomplete ?? true,
            OfficialExportBlocked: averages?.Metadata.OfficialExportBlocked ?? true,
            MetadataStatus: averages?.Metadata.Status,
            MetadataCode: averages?.Metadata.Code,
            StudentId: (int?)profile.Student.Id,
            IsProvisional: averages?.Incomplete ?? true);
    }

    public static (string Json, string Sha256Hash) SerializeAndHash(AcademicGradingSnapshot snapshot)
    {
        string json = JsonSerializer.Serialize(snapshot, JsonOptions);
        byte[] hashBytes = SHA256.HashData(Encoding.UTF8.GetBytes(json));
        string hash = Convert.ToHexStringLower(hashBytes);
        return (json, hash);
    }

    public static AcademicGradingSnapshot? Deserialize(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<AcademicGradingSnapshot>(json, JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Validates that a deserialized snapshot is internally consistent with the
    /// persisted record headers. Returns a human-readable mismatch or null when consistent.
    /// Legacy snapshots without StudentId/IsProvisional are tolerated (nullable).
    /// </summary>
    public string? ValidateHeaderConsistency(
        string documentSchoolYear,
        string dataSchoolYear,
        string cycleCode,
        string studentCode,
        string? studentName,
        int? studentId,
        int? ruleSetId,
        int? ruleRevision,
        string? algorithm,
        DateOnly? referenceDate,
        string? referenceDateSource,
        string? referenceDateLabel,
        double? generalAverage,
        double? term1Average,
        double? term2Average,
        string? passingText,
        string? mention,
        bool isLegacy,
        bool isBlank,
        bool isProvisional)
    {
        if (!string.Equals(DocumentSchoolYear, documentSchoolYear, StringComparison.Ordinal))
        {
            return $"Snapshot DocumentSchoolYear '{DocumentSchoolYear}' does not match record '{documentSchoolYear}'.";
        }
        if (!string.Equals(DataSchoolYear, dataSchoolYear, StringComparison.Ordinal))
        {
            return $"Snapshot DataSchoolYear '{DataSchoolYear}' does not match record '{dataSchoolYear}'.";
        }
        if (!string.Equals(CycleCode, cycleCode, StringComparison.Ordinal))
        {
            return $"Snapshot CycleCode '{CycleCode}' does not match record '{cycleCode}'.";
        }
        if (!string.Equals(StudentCode, studentCode, StringComparison.Ordinal))
        {
            return $"Snapshot StudentCode '{StudentCode}' does not match record '{studentCode}'.";
        }
        if (!string.Equals(StudentName, studentName, StringComparison.Ordinal))
        {
            return $"Snapshot StudentName '{StudentName}' does not match record '{studentName}'.";
        }
        if (StudentId is { } snapStudentId && snapStudentId != studentId)
        {
            return $"Snapshot StudentId '{snapStudentId}' does not match record '{studentId}'.";
        }
        if (RuleSetId != ruleSetId)
        {
            return $"Snapshot RuleSetId '{RuleSetId}' does not match record '{ruleSetId}'.";
        }
        if (RuleRevision != ruleRevision)
        {
            return $"Snapshot RuleRevision '{RuleRevision}' does not match record '{ruleRevision}'.";
        }
        if (!string.Equals(Algorithm, algorithm, StringComparison.OrdinalIgnoreCase))
        {
            return $"Snapshot Algorithm '{Algorithm}' does not match record '{algorithm}'.";
        }
        string? snapRefDate = ReferenceDate;
        string? recRefDate = referenceDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (!string.Equals(snapRefDate, recRefDate, StringComparison.Ordinal))
        {
            return $"Snapshot ReferenceDate '{snapRefDate}' does not match record '{recRefDate}'.";
        }
        if (!string.Equals(ReferenceDateSource, referenceDateSource, StringComparison.Ordinal))
        {
            return $"Snapshot ReferenceDateSource '{ReferenceDateSource}' does not match record '{referenceDateSource}'.";
        }
        if (!string.Equals(ReferenceDateLabel, referenceDateLabel, StringComparison.Ordinal))
        {
            return $"Snapshot ReferenceDateLabel '{ReferenceDateLabel}' does not match record '{referenceDateLabel}'.";
        }
        if (GeneralAverage != generalAverage)
        {
            return $"Snapshot GeneralAverage '{GeneralAverage}' does not match record '{generalAverage}'.";
        }
        if (Term1Average != term1Average)
        {
            return $"Snapshot Term1Average '{Term1Average}' does not match record '{term1Average}'.";
        }
        if (Term2Average != term2Average)
        {
            return $"Snapshot Term2Average '{Term2Average}' does not match record '{term2Average}'.";
        }
        if (!string.Equals(PassingText, passingText, StringComparison.Ordinal))
        {
            return $"Snapshot PassingText '{PassingText}' does not match record '{passingText}'.";
        }
        if (!string.Equals(Mention, mention, StringComparison.Ordinal))
        {
            return $"Snapshot Mention '{Mention}' does not match record '{mention}'.";
        }
        if (IsLegacy != isLegacy)
        {
            return $"Snapshot IsLegacy '{IsLegacy}' does not match record '{isLegacy}'.";
        }
        if (IsBlank != isBlank)
        {
            return $"Snapshot IsBlank '{IsBlank}' does not match record '{isBlank}'.";
        }
        if (IsProvisional is { } snapProv && snapProv != isProvisional)
        {
            return $"Snapshot IsProvisional '{snapProv}' does not match record '{isProvisional}'.";
        }
        return null;
    }
}
