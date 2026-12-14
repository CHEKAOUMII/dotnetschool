using Pencil2.Application.Absences;

namespace Pencil2.Contracts;

/// <summary>
/// Correspondence listing and candidate summary response scoped to the active education cycle and session school year.
/// </summary>
public sealed record CorrespondenceListResponse(
    string CycleCode,
    string SchoolYear,
    IReadOnlyList<CorrespondenceLetterSummaryDto> Letters,
    IReadOnlyList<StudentAbsenceSummaryDto>? Summaries = null,
    IReadOnlyList<StudentSectionLevelDto>? SectionCatalog = null);

public sealed record SaveCorrespondenceLetterResponse(long Id);

public sealed record SaveCorrespondenceBatchResponse(IReadOnlyList<long> Ids);

public sealed record MarkCorrespondencePrintedBatchRequest(string SchoolYear, IReadOnlyList<long> Ids);

/// <summary>
/// Minimal correspondence letter fields required by the absence correspondence page.
/// </summary>
public sealed record CorrespondenceLetterSummaryDto(
    long Id,
    string? StudentCode,
    string? FullName,
    string? Section,
    string LetterType,
    DateOnly? LetterDate,
    double TotalHours,
    bool Printed);

/// <summary>
/// Headers copied from the active pilot session for one correspondence read request.
/// </summary>
public sealed record CorrespondenceCallScope(
    string? SessionToken,
    string? CycleCode,
    string? SchoolYear,
    string AppVersion)
{
    /// <summary>Normalized tenant login code (<c>X-School-Code</c>); null in single-school mode.</summary>
    public string? SchoolCode { get; init; }
}
