namespace Pencil2.Application.Timetable;

/// <summary>
/// Represents an applied timetable mutation recorded in session history.
/// </summary>
public sealed record TimetableOperation(
    string Id,
    TimetableOperationKind Kind,
    string ResourceLabel,
    string Description,
    DateTimeOffset Timestamp,
    IReadOnlyList<string> AffectedActivityIds,
    IReadOnlyList<TimetableActivity> BeforeActivities,
    IReadOnlyList<TimetableActivity> AfterActivities)
{
    public static TimetableOperation Create(
        TimetableOperationKind kind,
        string resourceLabel,
        string description,
        IReadOnlyList<string> affectedActivityIds,
        IReadOnlyList<TimetableActivity> beforeActivities,
        IReadOnlyList<TimetableActivity> afterActivities) =>
        new(
            Guid.NewGuid().ToString("N"),
            kind,
            resourceLabel,
            description,
            DateTimeOffset.UtcNow,
            affectedActivityIds ?? [],
            beforeActivities ?? [],
            afterActivities ?? []);
}
