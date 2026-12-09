namespace Pencil2.Contracts;

/// <summary>
/// Read-only correspondence listing response scoped to the active education cycle and session school year.
/// </summary>
public sealed record CorrespondenceListResponse(
    string CycleCode,
    string SchoolYear,
    IReadOnlyList<CorrespondenceLetterSummaryDto> Letters);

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
    string AppVersion);
