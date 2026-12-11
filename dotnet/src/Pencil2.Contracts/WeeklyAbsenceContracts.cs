using Pencil2.Domain.Absences;

namespace Pencil2.Contracts;

public sealed record WeeklyAbsenceSectionOption(string Section, string? Level);
public sealed record WeeklyAbsenceStudent(string Code, string FullName);
public sealed record WeeklyLegacyAbsenceMark(string StudentCode, DateOnly Date, AbsenceType Type);
public sealed record WeeklyDailyAbsenceMark(string StudentCode, DateOnly Date, AbsenceType Type, bool IsFullDay, string Slots);
public sealed record WeeklyAbsenceCatalogResponse(
    string SchoolYear, string CycleCode, IReadOnlyList<WeeklyAbsenceSectionOption> Sections);
public sealed record WeeklyAbsenceSectionResponse(
    string SchoolYear, string CycleCode, string Section, DateOnly WeekStart,
    IReadOnlyList<WeeklyAbsenceStudent> Students, IReadOnlyList<WeeklyDailyAbsenceMark> Days,
    IReadOnlyList<WeeklyLegacyAbsenceMark> LegacyMarks);

public sealed record AnnualAbsenceMutationResponse(int AffectedCount);

public sealed record AnnualAbsenceDeleteYearRequest(string SchoolYear);
