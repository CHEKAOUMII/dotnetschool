namespace Pencil2.Contracts;

/// <summary>
/// Coarse read model for the home-page student summary. Counts follow the roster rules used by
/// <c>StudentDashboardQuery</c> when timetable ratios and age-risk cohorts are not part of the slice.
/// </summary>
public sealed record StudentDashboardSubjectRatioDto(
    string Subject,
    int Ratio,
    int FemaleRatio,
    int TeacherCount,
    int StudentCount,
    int MaleCount,
    int FemaleCount,
    int SectionCount,
    int SharePercent);

public sealed record StudentDashboardSummaryResponse(
    string CycleCode,
    string SchoolYear,
    int Total,
    int Active,
    int Sections,
    int Levels,
    int AveragePerSection,
    int NotEnrolled,
    int Dropouts,
    int Males,
    int Females,
    int Arrivals,
    int Departures,
    IReadOnlyList<StudentDashboardLevelSummaryDto> LevelBreakdowns,
    IReadOnlyList<StudentDashboardAgeBucketDto> Ages,
    IReadOnlyList<StudentDashboardRiskDto> Risks,
    IReadOnlyList<StudentDashboardMilestoneDto> Milestones,
    IReadOnlyList<StudentDashboardSubjectRatioDto>? Ratios = null);

/// <summary>One education level on the dashboard summary.</summary>
public sealed record StudentDashboardLevelSummaryDto(
    string LevelCode,
    string Name,
    int Classes,
    int TotalStudents,
    int Males,
    int Females,
    double AvgPerClass,
    int SharePercent,
    int ActiveStudents,
    int NotEnrolledStudents);

/// <summary>Age counts only. Individual birth dates are not returned.</summary>
public sealed record StudentDashboardAgeBucketDto(int Age, int Males, int Females);

/// <summary>Roster risk cohort. <see cref="Level"/> is a <c>RiskLevel</c> name.</summary>
public sealed record StudentDashboardRiskDto(
    string Level,
    string Label,
    string Note,
    int Value,
    int WidthPercent);

/// <summary>School-year milestone. <see cref="Kind"/> is a <c>MilestoneKind</c> name.</summary>
public sealed record StudentDashboardMilestoneDto(
    string Kind,
    string Title,
    string Date,
    string Text,
    string MetricsText);

/// <summary>
/// Scoped student-profile header and academic trajectory. Health, economic, social, guidance,
/// and follow-up tab payloads are never part of this response.
/// </summary>
public sealed record StudentProfileOverviewResponse(
    string CycleCode,
    string SchoolYear,
    string StudentCode,
    bool Found,
    bool IdentityAvailable,
    StudentProfileHeaderDto? Header,
    IReadOnlyList<StudentProfileEnrollmentDto> History);

/// <summary>Identity fields already shown on the profile header and personal-information card.</summary>
public sealed record StudentProfileHeaderDto(
    long Id,
    string Code,
    string FullName,
    string? Section,
    string Level,
    string Status,
    string? Gender,
    string? BirthDate,
    string BirthPlace,
    string RegistrationType);

/// <summary>One year of the student's enrollment trajectory inside the active education cycle.</summary>
public sealed record StudentProfileEnrollmentDto(
    string SchoolYear,
    string? Section,
    string Level,
    string Status);
