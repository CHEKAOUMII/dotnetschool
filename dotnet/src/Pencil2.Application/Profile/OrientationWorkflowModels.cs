using Pencil2.Domain.Profile;

namespace Pencil2.Application.Profile;

public sealed record OrientationCaseFilter(
    string? SearchTerm = null,
    string? Section = null,
    string? FinalStream = null,
    string? ReceivingInstitution = null,
    bool TransferredOnly = false,
    OrientationDecisionStatus? Status = null);

public sealed record OrientationStreamOption(
    string Code,
    string LabelAr,
    string CycleCode);

public sealed record OrientationStreamStat(
    string StreamCode,
    string StreamLabel,
    int Count);

public sealed record OrientationInstitutionStat(
    string InstitutionName,
    int Count,
    bool IsExternal);

public sealed record OrientationKpiSummary(
    int TotalStudents,
    int NoRequestCount,
    int UnderReviewCount,
    int ApprovedCount,
    int TransferredCount,
    int DeviatedCount,
    IReadOnlyList<OrientationStreamStat> StreamStats,
    IReadOnlyList<OrientationInstitutionStat> InstitutionStats);

public sealed record OrientationCaseDto(
    int StudentId,
    string StudentCode,
    string FullName,
    string? Gender,
    string? Section,
    string? Level,
    string StudentSchoolName,
    int? OrientationId,
    string SchoolYear,
    string CycleCode,
    string OriginStream,
    IReadOnlyList<OrientationChoiceEntry> RankedChoices,
    string? Choice1,
    string? Choice1Institution,
    string? Choice2,
    string? Choice2Institution,
    string? Choice3,
    string? Choice3Institution,
    string? AssignedStream,
    string? ReceivingInstitution,
    OrientationDecisionStatus DecisionStatus,
    string? DeviationReason,
    bool DiffersFromChoices,
    bool IsTransferred,
    double? Average,
    int? RankNum,
    string? Notes,
    long? ApprovedByUserId,
    string? ApprovedByName,
    DateTime? ApprovedAtUtc,
    DateTime? UpdatedAt)
{
    public string? CouncilDecisionCode { get; init; }
    public string? CouncilDecisionLabel { get; init; }
    public string? CouncilDecisionStatus { get; init; }
}

public sealed record OrientationStudentIndexEntry(
    int StudentId,
    string StudentCode,
    string FullName,
    string? Section,
    string? Level,
    string CycleCode);

public sealed record OrientationRepositorySnapshot(
    string SchoolYear,
    string CycleCode,
    string CurrentSchoolName,
    IReadOnlyList<OrientationCaseDto> Cases,
    IReadOnlyList<OrientationStreamOption> StreamOptions,
    IReadOnlyList<string> SectionOptions,
    IReadOnlyList<string> InstitutionOptions,
    IReadOnlyDictionary<string, OrientationStudentIndexEntry> YearStudentIndex);

public sealed record OrientationWorkspaceSnapshot(
    string SchoolYear,
    string CycleCode,
    string CurrentSchoolName,
    IReadOnlyList<OrientationCaseDto> Cases,
    IReadOnlyList<OrientationCaseDto> AllCasesUnfiltered,
    OrientationKpiSummary Summary,
    IReadOnlyList<OrientationStreamOption> StreamOptions,
    IReadOnlyList<string> SectionOptions,
    IReadOnlyList<string> InstitutionOptions);

public sealed record SaveOrientationChoicesRequest(
    string StudentCode,
    string SchoolYear,
    string? OriginStream,
    IReadOnlyList<OrientationChoiceEntry> Choices,
    double? Average = null,
    int? RankNum = null,
    string? Notes = null,
    DateTime? ExpectedUpdatedAt = null);

public sealed record ApproveOrientationDecisionRequest(
    string StudentCode,
    string SchoolYear,
    string AssignedStream,
    string ReceivingInstitution,
    string? DeviationReason = null,
    string? Notes = null,
    DateTime? ExpectedUpdatedAt = null);

public sealed record ReopenOrientationDecisionRequest(
    string StudentCode,
    string SchoolYear,
    string Reason,
    DateTime? ExpectedUpdatedAt = null);

public sealed record OrientationOperationOutcome(
    bool Ok,
    string? ErrorCode,
    string? Message,
    OrientationCaseDto? UpdatedCase = null);

public sealed record OrientationChoiceImportRow(
    int RowNumber,
    string StudentCode,
    string SchoolYear,
    string? OriginStream,
    IReadOnlyList<OrientationChoiceEntry> Choices,
    double? Average = null,
    int? RankNum = null,
    string? Notes = null);

public enum OrientationPreviewRowStatus
{
    NewRequest,
    UpdateChoices,
    Unchanged,
    ProtectedApproved,
    UnknownStudent,
    ForeignCycle,
    YearMismatch,
    DuplicateInBatch,
    InvalidRow,
}

public sealed record OrientationBatchPreviewItem(
    int RowNumber,
    string StudentCode,
    string? StudentName,
    OrientationPreviewRowStatus Status,
    string? ReasonCode,
    string? Detail);

public sealed record OrientationBatchPreview(
    string SchoolYear,
    string CycleCode,
    int TotalRows,
    int NewCount,
    int UpdateCount,
    int UnchangedCount,
    int ProtectedApprovedCount,
    int ConflictOrErrorCount,
    bool CanApply,
    IReadOnlyList<OrientationBatchPreviewItem> Items);

public sealed record OrientationBatchApplyResult(
    bool Ok,
    string? ErrorCode,
    int InsertedCount,
    int UpdatedCount,
    int UnchangedCount,
    int ProtectedApprovedSkippedCount,
    int RejectedCount,
    IReadOnlyList<string> SkipReasons);

public static class OrientationWorkflowErrorCodes
{
    public const string ApprovedProtected = "ORIENTATION_DECISION_APPROVED";
    public const string DeviationReasonRequired = "DEVIATION_REASON_REQUIRED";
    public const string ReopenReasonRequired = "REOPEN_REASON_REQUIRED";
    public const string NotApproved = "ORIENTATION_NOT_APPROVED";
    public const string StudentNotFound = "STUDENT_NOT_FOUND";
    public const string ForeignCycle = "FOREIGN_CYCLE_STUDENT";
    public const string ConcurrencyConflict = "CONCURRENCY_CONFLICT";
    public const string InvalidChoices = "INVALID_ORIENTATION_CHOICES";
    public const string InvalidDecision = "INVALID_ORIENTATION_DECISION";
}
