namespace Pencil2.Application.Timetable;

public sealed record TimetableValidationContext(
    TimetableDocument? Baseline,
    OtherCycleOccupancy OtherCycles,
    TimetableValidationPolicy Policy,
    OtherCycleOccupancy BaselineOtherCycles);
