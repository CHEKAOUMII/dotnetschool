using Pencil2.Application.Staff;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Staff;
using Pencil2.Domain.Teachers;

namespace Pencil2.Contracts;

public sealed record StaffAttendanceScheduleQueryRequest(
    int? TeacherId,
    string TeacherName,
    DateOnly Day,
    AbsencePeriod Period);

public sealed record StaffAttendanceRangeQueryRequest(
    int? TeacherId,
    string TeacherName,
    DateOnly From,
    DateOnly Through,
    AbsencePeriod Period);

public sealed record TeacherAddResponse(int Id);

public sealed record TeacherUpdateRequest(
    Teacher Teacher,
    DateTime? ExpectedUpdatedAt = null);

public sealed record TeacherDeleteYearRequest(string SchoolYear);

public sealed record TeacherDeleteYearResponse(int DeletedCount);

public sealed record AffiliationCycleStatusResponse(
    bool IsKnownCycle,
    bool IsInstitutionCycle);

public sealed record AffiliationAuditRequest(
    string Kind,
    int TeacherId,
    string SchoolYear,
    string Source,
    IReadOnlyList<string> Cycles);

public sealed record AssignmentUpdateDecisionRequest(
    int Id,
    string Confidence,
    string? TargetCycleCode = null);

public sealed record AssignmentAddSuggestionsResponse(int AddedCount);
