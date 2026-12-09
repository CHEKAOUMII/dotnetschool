using System.Text.Json.Serialization;

namespace Pencil2.Contracts;

/// <summary>Student header row shown on the daily absences screen.</summary>
public sealed record DailyAbsenceStudentDto(
    long StudentId,
    string Code,
    string FullName,
    string? Section,
    string Status);

/// <summary>Single daily absence entry aligned with <c>AbsenceDay</c> and <c>AbsenceType</c>.</summary>
public sealed record DailyAbsenceRowDto(
    string StudentCode,
    string AbsenceType,
    double Hours,
    bool IsFullDay,
    string? SlotKey = null,
    string? Justification = null,
    string? Note = null);

/// <summary>Lesson slot status entry aligned with <c>ClassSessionStatus</c>.</summary>
public sealed record DailySessionStatusDto(
    string SlotKey,
    string Status,
    string? Note = null);

/// <summary>Combined daily absences screen payload for a section and date.</summary>
public sealed record DailyAbsencesScreenResponse(
    string SchoolYear,
    string CycleCode,
    string Section,
    DateOnly AbsenceDate,
    bool IsHoliday,
    string? HolidayName,
    IReadOnlyList<DailyAbsenceStudentDto> Students,
    IReadOnlyList<DailyAbsenceRowDto> AbsenceDays,
    IReadOnlyList<DailySessionStatusDto> SessionStatuses);

/// <summary>Save payload for daily absences and optional lesson session statuses.</summary>
public sealed record SaveDailyAbsencesRequest(
    string SchoolYear,
    string Section,
    DateOnly AbsenceDate,
    IReadOnlyList<DailyAbsenceRowDto> DayRows,
    IReadOnlyList<string> DeleteStudentCodes,
    IReadOnlyList<DailySessionStatusDto>? SessionStatuses = null,
    ConfirmedCorrectionEnvelope? ConfirmedCorrection = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? CycleCode = null);

/// <summary>Result returned after saving daily absences.</summary>
public sealed record SaveDailyAbsencesResponse(
    int SavedCount,
    string OperationId,
    long ConfigVersion);

/// <summary>Aggregated absence analytics response aligned with <c>AbsenceAnalyticsDto</c>.</summary>
public sealed record AbsenceAnalyticsResponse(
    int TotalRecords,
    double TotalHours,
    double TotalDays,
    IReadOnlyList<double> StudentHourTotals)
{
    public AbsenceAnalyticsDetailsDto? Details { get; init; }
}

public sealed record AbsenceAnalyticsDetailsDto(
    IReadOnlyList<AbsenceAnalyticsSectionDto> BySection,
    IReadOnlyList<AbsenceAnalyticsMonthDto> ByMonth,
    IReadOnlyList<AbsenceAnalyticsStudentDto> TopAbsentees);

public sealed record AbsenceAnalyticsSectionDto(string? Section, double TotalHours, int StudentsCount);

public sealed record AbsenceAnalyticsMonthDto(string? Month, double TotalHours);

public sealed record AbsenceAnalyticsStudentDto(
    long? StudentId,
    string? StudentCode,
    string? FullName,
    string? Section,
    double TotalHours);

public sealed record HistoricalAbsenceDayProposalDto(
    bool IsFullDay,
    string Slots,
    double Hours,
    string AbsenceType,
    string? Reason);

public sealed record HistoricalAbsenceMonthlyImpactDto(
    string AbsenceType,
    double OldHours,
    double OldDays,
    double NewHours,
    double NewDays);

public sealed record HistoricalAbsenceDayStateDto(
    long Id, long? StudentId, DateOnly AbsenceDate, bool IsFullDay, string Slots,
    double Hours, string AbsenceType, string? Reason, string Source, DateTime CreatedAt);

public sealed record HistoricalAbsenceMonthlyStateDto(
    long Id, long? StudentId, DateOnly? AbsenceDate, string Month, string AbsenceType,
    double Hours, double Days, DateTime CreatedAt);

public sealed record HistoricalAbsenceSnapshotDto(
    long StudentId, string StudentCode, string StudentName, string Section,
    string SchoolYear, string CycleCode, DateOnly AbsenceDate,
    HistoricalAbsenceDayStateDto? Day, IReadOnlyList<HistoricalAbsenceDayStateDto> MonthDayRows,
    IReadOnlyList<HistoricalAbsenceMonthlyStateDto> MonthlyRows, string StateHash);

public sealed record HistoricalAbsenceCorrectRequest(
    long StudentId,
    string StudentCode,
    string SchoolYear,
    string Section,
    DateOnly AbsenceDate,
    long? ExpectedDayId,
    string ExpectedStateHash,
    IReadOnlyList<HistoricalAbsenceMonthlyImpactDto> ExpectedImpact,
    HistoricalAbsenceDayProposalDto? ProposedDay,
    ConfirmedCorrectionEnvelope ConfirmedCorrection);

public sealed record HistoricalAbsenceCorrectResponse(
    string OperationId,
    long ConfigVersion);
