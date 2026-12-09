using Pencil2.Application.SettingsMin;

namespace Pencil2.Contracts;

/// <summary>Overview of school years and holidays for the active education cycle.</summary>
public sealed record CalendarYearsOverviewResponse(
    string CycleCode,
    string? ActiveSchoolYear,
    long ConfigVersion,
    IReadOnlyList<SchoolYearSummaryDto> Years,
    IReadOnlyList<CalendarHolidayDto> Holidays);

/// <summary>Summary of a single school year and its evaluated lifecycle state.</summary>
public sealed record SchoolYearSummaryDto(
    string SchoolYear,
    string State,
    bool IsActive,
    DateOnly? StartDate,
    DateOnly? EndDate);

/// <summary>Configured school holiday entry.</summary>
public sealed record CalendarHolidayDto(
    long Id,
    string Name,
    DateOnly StartDate,
    DateOnly EndDate,
    string? SchoolYear);

/// <summary>Request payload to transition a school year's lifecycle state.</summary>
public sealed record CalendarYearTransitionRequest(
    string TargetState,
    string? Reason = null);

/// <summary>Result of a school-year state transition including updated configuration version.</summary>
public sealed record CalendarYearTransitionResponse(
    string SchoolYear,
    string PreviousState,
    string CurrentState,
    long ConfigVersion);

/// <summary>Coarse bootstrap payload with school identity, role permissions, and configuration version.</summary>
public sealed record SettingsBootstrapResponse(
    string CycleCode,
    string Role,
    long ConfigVersion,
    string? SchoolName,
    string? AcademyName,
    string? ProvinceName,
    string? SchoolCode,
    IReadOnlyList<string> AllowedPages,
    IReadOnlyList<string> GrantedCapabilities)
{
    public bool SupportsTimetableRoomScope { get; init; }

    /// <summary>Pages implemented by the server for clients that support their HTTP contracts.</summary>
    public IReadOnlyList<string> SupportedPages { get; init; } = [];
}

public sealed record SchoolIdentityResponse(SchoolIdentity Identity, string Revision);

public sealed record SchoolIdentityUpdateRequest(string ExpectedRevision, SchoolIdentitySaveCommand Change);

/// <summary>Result of revoking all active opaque sessions for a target user account.</summary>
public sealed record RevokeUserSessionsResponse(
    long TargetUserId,
    long ConfigVersion,
    DateTimeOffset RevokedAtUtc);
