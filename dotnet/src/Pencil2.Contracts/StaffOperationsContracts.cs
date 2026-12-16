using Pencil2.Application.Staff;
using Pencil2.Domain.Staff;

namespace Pencil2.Contracts;

/// <summary>Shared write-gate status returned by staff screen endpoints.</summary>
public sealed record StaffWriteDecisionDto(bool IsAllowed, string? Code, string? Reason);

/// <summary>Projected active employee record for work certificates and staff minutes.</summary>
public sealed record StaffEmployeeDto(
    int Id,
    string SchoolYear,
    string FullName,
    string? FullNameFr,
    string? Ppr,
    string? Cin,
    string? Gender,
    string? Cadre,
    string? Grade,
    string? FunctionTitle,
    string? FunctionCode,
    string? ScopeType,
    string? SpecialtySubject,
    string? Subject,
    string? Address,
    string? Phone,
    string? HireDate,
    bool Active);

// ── 1. compensation-tracking ──

public sealed record CompensationScreenResponse(
    string CycleCode,
    string SchoolYear,
    CompensationFilterOptions FilterOptions,
    CompensationStats Stats,
    IReadOnlyList<CompensationTopItem> TopTeachers,
    IReadOnlyList<CompensationTopItem> TopSections,
    CompensationPage Page,
    StaffWriteDecisionDto WriteDecision);

public sealed record CompensationSeedRequest(
    string SchoolYear,
    DateOnly From,
    DateOnly Through);

public sealed record CompensationSeedResponse(
    string CycleCode,
    string SchoolYear,
    CompensationSeedOutcome Outcome);

public sealed record CompensationToggleRequest(
    string SchoolYear,
    IReadOnlyList<int> Ids,
    bool Done);

public sealed record CompensationToggleResponse(int UpdatedCount, bool Done);

// ── 2. staff-daily-report ──

public sealed record DailyReportScreenResponse(
    string CycleCode,
    string SchoolYear,
    DailyReportDto Report,
    StaffWriteDecisionDto WriteDecision);

public sealed record DailyReportMentionsResponse(
    string CycleCode,
    string SchoolYear,
    IReadOnlyList<MentionCandidate> Candidates);

public sealed record DailyReportNoteSaveHttpRequest(
    string SchoolYear,
    DateOnly Date,
    string TagKey,
    string? EventTime,
    string? Title,
    string NoteText);

public sealed record DailyReportNoteOperationResponse(bool Saved);

// ── 3. staff-work-certificates ──

public sealed record WorkCertificatesScreenResponse(
    string CycleCode,
    string SchoolYear,
    IReadOnlyList<StaffEmployeeDto> Employees,
    IReadOnlyList<WorkCertificate> Certificates,
    int NextNumber,
    StaffWriteDecisionDto WriteDecision);

public sealed record WorkCertificateIssueHttpRequest(
    string SchoolYear,
    int TeacherId,
    int Number,
    DateOnly IssueDate,
    WorkCertificateLanguage Language,
    WorkCertificateFrenchDetails? FrenchDetails = null);

public sealed record WorkCertificateRemoveHttpRequest(
    string SchoolYear,
    IReadOnlyList<int> Ids);

public sealed record WorkCertificateRemoveResponse(int RemovedCount);

// ── 4. staff-minutes ──

public sealed record StaffMinutesScreenResponse(
    string CycleCode,
    string SchoolYear,
    IReadOnlyList<StaffEmployeeDto> Employees,
    IReadOnlyDictionary<StaffMinutesKind, StaffMinutesLayout?> Layouts,
    StaffWriteDecisionDto WriteDecision);

public sealed record StaffMinutesSaveLayoutHttpRequest(
    string SchoolYear,
    StaffMinutesKind Kind,
    StaffMinutesLayout Layout);

// ── 5. tracking-teachers-performance ──

public sealed record TeacherPerformanceScreenResponse(
    string CycleCode,
    string SchoolYear,
    IReadOnlyList<string> SubjectOptions,
    IReadOnlyList<string> SemesterOptions,
    IReadOnlyList<PerformanceTeacherOption> TeacherOptions,
    string? EffectiveSubject,
    string? EffectiveSemester,
    string? EffectiveTeacherKey,
    PerformanceAnalysis Analysis);
