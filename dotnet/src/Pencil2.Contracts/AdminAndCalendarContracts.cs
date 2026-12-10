using Pencil2.Application.SettingsMin;
using Pencil2.Application.StageRules;
using Pencil2.Domain.Grading;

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
    public bool SupportsTimetableWorkspace { get; init; }
    public bool SupportsFullStudentProfile { get; init; }
    public bool SupportsTeacherManagement { get; init; }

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

public sealed record AdminCreateUserResponse(long Id);

public sealed record AdminSetRoleRequest(string Role);

public sealed record AdminSetDisabledRequest(bool Disabled);

public sealed record AdminSetCycleAccessRequest(IReadOnlyList<string> CycleCodes);

public sealed record AdminResetPasswordRequest(string NewPassword);

public sealed record SettingKeyValueDto(string Key, string? Value);

public sealed record SettingKeyValueUpdateRequest(string Value);

public sealed record UpsertCoefficientRequest(
    string SchoolYear, CoefficientEdit Edit, string? Reason, string? MemoRef);

public sealed record UpsertExamCountRequest(
    string SchoolYear, ExamCountEdit Edit, string? Reason, string? MemoRef);

public sealed record UpsertWeightRequest(
    string SchoolYear, SubjectWeightEdit Edit, string? Reason, string? MemoRef);

public sealed record ResetCoefficientRequest(
    string SchoolYear, string CycleCode, string LevelCode, string StreamCode, string SubjectCode,
    string? Reason, string? MemoRef);

public sealed record ResetExamCountRequest(
    string SchoolYear, string CycleCode, string LevelCode, string SubjectCode,
    string? Reason, string? MemoRef);

public sealed record ResetWeightRequest(
    string SchoolYear, string CycleCode, string LevelCode, string SubjectCode,
    string? Reason, string? MemoRef);

public sealed record UpdateLabelRequest(
    string SchoolYear, string TableName, string Code, string? CycleCode, string LabelAr,
    string? Reason, string? MemoRef);

public sealed record ResetLabelRequest(
    string SchoolYear, string TableName, string Code, string? CycleCode,
    string? Reason, string? MemoRef);
