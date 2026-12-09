using Pencil2.Domain.Absences;

namespace Pencil2.Application.Absences;

/// <summary>Absence row DTO (list/detail shapes incl. joined student display fields).</summary>
public sealed record AbsenceDto(
    long Id,
    long? StudentId,
    string StudentCode,
    string? FullName,
    string? Section,
    DateOnly? AbsenceDate,
    string Month,
    AbsenceType AbsenceType,
    double Hours,
    double Days,
    string? Reason,
    string SchoolYear,
    string CycleCode);

/// <summary>Ports <c>getStats</c>: totals by section/month + top-10 absentees.</summary>
public sealed record AbsenceStatsDto(
    double TotalHours,
    IReadOnlyList<SectionAbsenceDto> BySection,
    IReadOnlyList<MonthAbsenceDto> ByMonth,
    IReadOnlyList<TopAbsenteeDto> TopAbsentees);

/// <summary>
/// Combined absence-analytics read containing the display statistics and the
/// per-student hours needed by the ratio buckets.
/// </summary>
public sealed record AbsenceAnalyticsDto(
    AbsenceStatsDto Stats,
    IReadOnlyList<double> StudentAbsenceHours)
{
    public int TotalRecords { get; init; }
    public double TotalDays { get; init; }
}

public sealed record SectionAbsenceDto(string? Section, double TotalHours, int StudentsCount);
public sealed record MonthAbsenceDto(string? Month, double TotalHours);

public sealed record TopAbsenteeDto(
    long? StudentId,
    string? StudentCode,
    string? FullName,
    string? Section,
    double TotalHours);

public sealed record StudentAbsenceSummaryDto(
    long? StudentId,
    string? StudentCode,
    string? FullName,
    string? FamilyName,
    string? Section,
    double TotalHours,
    double JustifiedHours,
    double UnjustifiedHours);

public sealed record SkippedRowDto(string? StudentCode, string? SchoolYear);

/// <summary>Ports saveBulk/replaceByYear result shapes (incl. INCOMPLETE_COVERAGE guard fields).</summary>
public sealed record BulkAbsenceResultDto(
    bool Success,
    int Count,
    int Deleted,
    int SkippedOtherCycle,
    IReadOnlyList<SkippedRowDto> SkippedRows,
    string? Code = null,
    string? Error = null,
    IReadOnlyList<string>? MissingMonths = null,
    IReadOnlyList<string>? MissingKeys = null);
