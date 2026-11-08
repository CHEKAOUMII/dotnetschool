namespace Pencil2.Application.Timetable;

/// <summary>
/// Request payload for saving a timetable document through the guarded save boundary.
/// </summary>
public sealed record TimetableSaveRequest(
    string SchoolYear,
    string CycleCode,
    TimetableDocument Document,
    int? ExpectedRevision = null,
    string? ExpectedGenerationId = null,
    TimetableValidationPolicy? Policy = null,
    string? PolicyJson = null,
    bool IsRedistribution = false,
    string? ChangeSummary = null,
    ITimetableSaveParticipant? Participant = null,
    IReadOnlyList<TimetableGradeSyncIntent>? GradeSyncIntents = null,
    bool UpdateSchoolPolicy = false,
    OtherCycleOccupancy? BaselineOtherCycles = null);
