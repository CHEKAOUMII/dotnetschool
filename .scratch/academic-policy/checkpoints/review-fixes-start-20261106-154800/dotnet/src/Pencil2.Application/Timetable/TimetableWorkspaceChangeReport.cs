namespace Pencil2.Application.Timetable;

/// <summary>
/// Status of an operation in the workspace session history.
/// </summary>
public enum TimetableChangeState
{
    Pending,
    Committed,
}

/// <summary>
/// Change report entry representing an operation and its affected resource/schedule slots
/// for session change tracking, review, and export.
/// </summary>
public sealed record TimetableWorkspaceChangeReport(
    string OperationId,
    TimetableOperationKind OperationKind,
    string ResourceLabel,
    string? Day,
    DayPeriod? Period,
    string? SlotSummary,
    TimetableChangeState State,
    DateTimeOffset Timestamp,
    string Description,
    IReadOnlyList<string> AffectedActivityIds,
    IReadOnlyList<TimetableActivity> BeforeActivities,
    IReadOnlyList<TimetableActivity> AfterActivities);
