namespace Pencil2.Contracts;

/// <summary>
/// Bounded, data-minimized screen payload for the student orientation workspace,
/// scoped to one active education cycle and session school year.
/// </summary>
public sealed record OrientationScreenResponse(
    string CycleCode,
    string SchoolYear,
    string CurrentSchoolName,
    int Page,
    int PageSize,
    int TotalCount,
    int TotalUnfilteredCount,
    OrientationScreenSummaryDto Summary,
    IReadOnlyList<OrientationStreamOptionDto> StreamOptions,
    IReadOnlyList<string> SectionOptions,
    IReadOnlyList<string> InstitutionOptions,
    IReadOnlyList<string> FinalStreamOptions,
    IReadOnlyList<string> ReceivingInstitutionOptions,
    IReadOnlyList<OrientationScreenCaseDto> Items);

/// <summary>KPI totals and distributions computed over the filtered orientation scope.</summary>
public sealed record OrientationScreenSummaryDto(
    int TotalStudents,
    int NoRequestCount,
    int UnderReviewCount,
    int ApprovedCount,
    int TransferredCount,
    int DeviatedCount,
    IReadOnlyList<OrientationStreamStatDto> StreamStats,
    IReadOnlyList<OrientationInstitutionStatDto> InstitutionStats);

/// <summary>Stream breakdown item in <see cref="OrientationScreenSummaryDto"/>.</summary>
public sealed record OrientationStreamStatDto(
    string StreamCode,
    string StreamLabel,
    int Count);

/// <summary>Receiving-institution breakdown item in <see cref="OrientationScreenSummaryDto"/>.</summary>
public sealed record OrientationInstitutionStatDto(
    string InstitutionName,
    int Count,
    bool IsExternal);

/// <summary>Active stream catalog option used to resolve stream labels.</summary>
public sealed record OrientationStreamOptionDto(
    string Code,
    string LabelAr,
    string CycleCode);

/// <summary>Ranked orientation choice for a student.</summary>
public sealed record OrientationChoiceDto(
    int Rank,
    string? StreamCode,
    string? TargetInstitution);

/// <summary>
/// Data-minimized orientation case projected for the read-only desktop screen,
/// print/PDF output, and Excel export. Omits internal surrogate keys, demographics,
/// grades/ranks, and write concurrency tokens.
/// </summary>
public sealed record OrientationScreenCaseDto(
    string StudentCode,
    string FullName,
    string? Section,
    string OriginStream,
    IReadOnlyList<OrientationChoiceDto> RankedChoices,
    string? Choice1,
    string? Choice1Institution,
    string? Choice2,
    string? Choice2Institution,
    string? Choice3,
    string? Choice3Institution,
    string? AssignedStream,
    string? ReceivingInstitution,
    string DecisionStatus,
    string? DeviationReason,
    bool DiffersFromChoices,
    bool IsTransferred,
    string? Notes,
    string? ApprovedByName,
    DateTime? ApprovedAtUtc,
    string? CouncilDecisionLabel);

/// <summary>Filter and paging parameters for <c>GET /api/v1/orientation/screen</c>.</summary>
public sealed record OrientationScreenQuery(
    string? Search = null,
    string? Section = null,
    string? FinalStream = null,
    string? ReceivingInstitution = null,
    bool TransferredOnly = false,
    string? Status = null,
    int Page = 1,
    int PageSize = 100);

/// <summary>Headers copied from the active pilot session for one orientation screen request.</summary>
public sealed record OrientationCallScope(
    string? SessionToken,
    string? CycleCode,
    string? SchoolYear,
    string AppVersion)
{
    /// <summary>Normalized tenant login code (<c>X-School-Code</c>); null in single-school mode.</summary>
    public string? SchoolCode { get; init; }
}
