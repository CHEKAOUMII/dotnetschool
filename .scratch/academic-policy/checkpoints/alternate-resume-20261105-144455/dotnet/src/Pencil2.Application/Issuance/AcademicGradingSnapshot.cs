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
    string? MetadataCode)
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
                MetadataCode: null);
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
            MetadataCode: averages?.Metadata.Code);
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
}
