namespace Pencil2.Application.Timetable;

/// <summary>
/// Authoritative validation service for timetable schedules.
/// Validates manual edits, moves, redistribution batches, and document saves.
/// </summary>
public interface ITimetableValidator
{
    TimetableValidationResult Validate(TimetableDocument candidate, TimetableValidationContext context) =>
        Validate(candidate, context.Baseline, context.OtherCycles, context.Policy);

    /// <summary>
    /// Validates a candidate timetable document against baseline snapshot, other-cycle occupancy, and school policy.
    /// Pure and idempotent; never mutates candidate or baseline documents.
    /// </summary>
    TimetableValidationResult Validate(
        TimetableDocument candidate,
        TimetableDocument? baseline = null,
        OtherCycleOccupancy? otherCycles = null,
        TimetableValidationPolicy? policy = null);
}
