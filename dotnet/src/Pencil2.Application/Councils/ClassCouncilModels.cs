using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Pencil2.Application.Councils;

public sealed record ClassCouncilHistoryEntry(
    string SchoolYear,
    string? Section,
    string Level,
    double? GeneralAverage,
    string? DecisionLabel,
    string? DecisionStatus);

public sealed record ClassCouncilInputDiffItem(
    string FieldLabel,
    string SavedValue,
    string CurrentValue);

/// <summary>
/// Canonical immutable snapshot stored on ClassCouncilDecision so reprints and audits
/// always reproduce the exact approved data even if grades or stage rules later change.
/// </summary>
public sealed record ClassCouncilSnapshotPayload(
    string SchoolYear,
    string CycleCode,
    string TermCode,
    string StudentCode,
    string StudentName,
    int? StudentId,
    string SectionCode,
    string? LevelCode,
    int Revision,
    int? RuleSetId,
    int? RuleRevision,
    string? Algorithm,
    string? ReferenceDate,
    string? ReferenceDateSource,
    string? ReferenceDateLabel,
    double? Term1Average,
    double? Term2Average,
    double? GeneralAverage,
    int? ClassRank,
    int ClassCohortSize,
    bool IsClassTie,
    int? LevelRank,
    int LevelCohortSize,
    bool IsLevelTie,
    string? Mention,
    string? Comment,
    string? PassingText,
    bool IsProvisional,
    string? MissingDataSummary,
    string? SuggestedDecisionCode,
    string? SuggestedDecisionLabel,
    string? DecisionCode,
    string DecisionLabel,
    bool IsOverride,
    string? OverrideReason,
    string? CouncilNote,
    string InputSnapshotHash,
    IReadOnlyList<ClassCouncilHistoryEntry> History,
    int? GradeScaleMaximum = null)
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static (string Json, string Sha256Hash) SerializeAndHash(ClassCouncilSnapshotPayload payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        string json = JsonSerializer.Serialize(payload, JsonOptions);
        byte[] bytes = SHA256.HashData(Encoding.UTF8.GetBytes(json));
        return (json, Convert.ToHexStringLower(bytes));
    }

    public static ClassCouncilSnapshotPayload? Deserialize(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<ClassCouncilSnapshotPayload>(json, JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static bool VerifyHash(string? json, string? expectedHash)
    {
        if (string.IsNullOrWhiteSpace(json) || string.IsNullOrWhiteSpace(expectedHash))
        {
            return false;
        }

        byte[] bytes = SHA256.HashData(Encoding.UTF8.GetBytes(json));
        string actual = Convert.ToHexStringLower(bytes);
        return string.Equals(actual, expectedHash, StringComparison.OrdinalIgnoreCase);
    }
}

public sealed record ClassCouncilStudentRowDto(
    long? StudentId,
    string StudentCode,
    string StudentName,
    string SectionCode,
    string? LevelCode,
    double? Term1Average,
    double? Term2Average,
    double? GeneralAverage,
    string Term1Text,
    string Term2Text,
    string GeneralText,
    int? ClassRank,
    int ClassCohortSize,
    bool IsClassTie,
    int? LevelRank,
    int LevelCohortSize,
    bool IsLevelTie,
    string? Mention,
    string? Comment,
    string? PassingText,
    bool IsProvisional,
    bool IsIncomplete,
    bool HasGrades,
    bool IsEligibleForOfficialDecision,
    string? IneligibilityReason,
    IReadOnlyList<string> MissingReasons,
    IReadOnlyList<ClassCouncilHistoryEntry> History,
    string LiveInputSnapshotHash,
    int? DecisionId,
    int Revision,
    string DecisionState,
    string? SuggestedDecisionCode,
    string? SuggestedDecisionLabel,
    string? DecisionCode,
    string? DecisionLabel,
    bool IsOverride,
    string? OverrideReason,
    string? CouncilNote,
    string? ReviewedByName,
    DateTime? ReviewedAt,
    string? ApprovedByName,
    DateTime? ApprovedAt,
    string? RevisionReason,
    bool HasStaleInputs,
    IReadOnlyList<ClassCouncilInputDiffItem> InputDiffs,
    IReadOnlyList<ClassCouncilRevisionDto> RevisionHistory);

public sealed record ClassCouncilRevisionDto(
    int Id,
    int Revision,
    string Status,
    string DecisionLabel,
    string? DecisionCode,
    bool IsOverride,
    string? OverrideReason,
    string? RevisionReason,
    string? ApprovedByName,
    DateTime? ApprovedAt,
    DateTime UpdatedAt);

public sealed record ClassCouncilDecisionCategoryCount(string DecisionLabel, int Count);

public sealed record ClassCouncilSectionSummaryDto(
    int TotalStudents,
    int ApprovedCount,
    int DraftCount,
    int PendingReviewCount,
    int IncompleteCount,
    int EligibleCount,
    int ClassTieCount,
    int LevelTieCount,
    IReadOnlyList<ClassCouncilDecisionCategoryCount> CategoryCounts);

public sealed record ClassCouncilLoadResult(
    string SchoolYear,
    string CycleCode,
    string TermCode,
    string? SectionCode,
    string? ReferenceDateLabel,
    bool IsInvalidReferenceDate,
    bool IsHistoricalDefault,
    bool RulesAvailable,
    bool PolicyAvailable,
    int? RuleSetId,
    int? RuleRevision,
    DateOnly? ReferenceDate,
    string? ReferenceDateSource,
    IReadOnlyList<ClassCouncilStudentRowDto> Rows,
    ClassCouncilSectionSummaryDto Summary);

public sealed record SaveClassCouncilReviewRequest(
    string SchoolYear,
    string TermCode,
    string SectionCode,
    string StudentCode,
    string? DecisionCode,
    string DecisionLabel,
    string? OverrideReason,
    string? CouncilNote,
    DateOnly? ReferenceDate = null,
    string? ReferenceDateText = null);

public sealed record ApproveClassCouncilStudentInput(
    string StudentCode,
    string ExpectedInputSnapshotHash,
    string? DecisionCode = null,
    string? DecisionLabel = null,
    string? OverrideReason = null,
    string? CouncilNote = null);

public sealed record ApproveClassCouncilRequest(
    string SchoolYear,
    string TermCode,
    string SectionCode,
    IReadOnlyList<ApproveClassCouncilStudentInput> Students,
    DateOnly? ReferenceDate = null,
    string? ReferenceDateText = null);

public sealed record ClassCouncilApprovalConflict(
    string StudentCode,
    string StudentName,
    IReadOnlyList<ClassCouncilInputDiffItem> Diffs);

public sealed record ApproveClassCouncilResult(
    bool Succeeded,
    int ApprovedCount,
    IReadOnlyList<ClassCouncilApprovalConflict> Conflicts,
    IReadOnlyList<string> BlockedReasons);

public sealed record ReviseClassCouncilDecisionRequest(
    string SchoolYear,
    string TermCode,
    string SectionCode,
    string StudentCode,
    string? DecisionCode,
    string DecisionLabel,
    string? OverrideReason,
    string? CouncilNote,
    string RevisionReason,
    string ExpectedInputSnapshotHash,
    DateOnly? ReferenceDate = null,
    string? ReferenceDateText = null);
