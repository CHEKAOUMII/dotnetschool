using Pencil2.Application.Councils;

namespace Pencil2.Contracts;

/// <summary>
/// Available teaching sections, role capabilities, and optional initial overview payload
/// for the Phase 3 read-only class councils overview scoped to one education cycle and school year.
/// </summary>
public sealed record ClassCouncilOverviewScopeResponse(
    string CycleCode,
    string SchoolYear,
    bool IsReadOnlyMode,
    bool CanView,
    bool CanReview,
    bool CanApprove,
    IReadOnlyList<ClassCouncilSectionOptionDto> Sections,
    ClassCouncilOverviewResponse? DefaultOverview = null);

/// <summary>Teaching section available in the scoped education cycle and data school year.</summary>
public sealed record ClassCouncilSectionOptionDto(
    string Code,
    string LabelAr,
    string? LabelFr,
    int StudentCount);

/// <summary>
/// Scoped coarse read-only class council overview payload for one cycle, school year,
/// term, and section, reusing <see cref="ClassCouncilLoadResult"/> and server-verified printable rows.
/// </summary>
public sealed record ClassCouncilOverviewResponse(
    string CycleCode,
    string SchoolYear,
    string TermCode,
    string SectionCode,
    bool IsReadOnlyMode,
    bool CanReview,
    bool CanApprove,
    ClassCouncilLoadResult Result,
    IReadOnlyList<ClassCouncilStudentRowDto> PrintableRows);

/// <summary>Headers copied from the active pilot session for one class council overview request.</summary>
public sealed record ClassCouncilOverviewCallScope(
    string? SessionToken,
    string? CycleCode,
    string? SchoolYear,
    string AppVersion)
{
    /// <summary>Normalized tenant login code (<c>X-School-Code</c>); null in single-school mode.</summary>
    public string? SchoolCode { get; init; }
}
