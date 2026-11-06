namespace Pencil2.Application.Timetable;

/// <summary>
/// Result of evaluating a candidate timetable move before applying it.
/// Captures whether the move is safe, target span, conflicting activities,
/// blocking reasons, and warning diagnostics without mutating the working draft.
/// </summary>
public sealed record TimetableMovePreviewResult
{
    public bool IsAllowed { get; init; }
    public TimetableSpan? TargetSpan { get; init; }
    public TimetableActivity? TargetActivity { get; init; }
    public IReadOnlyList<string> BlockingReasons { get; init; } = [];
    public IReadOnlyList<string> WarningReasons { get; init; } = [];
    public IReadOnlyList<TimetableViolation> Violations { get; init; } = [];
    public IReadOnlyList<TimetableValidationDiagnostic> Diagnostics { get; init; } = [];
    public IReadOnlyList<TimetableActivity> ConflictingActivities { get; init; } = [];

    public string? ErrorMessage => BlockingReasons.Count > 0 ? string.Join("; ", BlockingReasons) : null;

    public static TimetableMovePreviewResult Blocked(string reason, TimetableSpan? targetSpan = null) =>
        new()
        {
            IsAllowed = false,
            TargetSpan = targetSpan,
            BlockingReasons = [reason]
        };

    public static TimetableMovePreviewResult Blocked(
        TimetableSpan? targetSpan,
        TimetableActivity? targetActivity,
        IReadOnlyList<string> blockingReasons,
        IReadOnlyList<string>? warningReasons = null,
        IReadOnlyList<TimetableViolation>? violations = null,
        IReadOnlyList<TimetableValidationDiagnostic>? diagnostics = null,
        IReadOnlyList<TimetableActivity>? conflictingActivities = null) =>
        new()
        {
            IsAllowed = false,
            TargetSpan = targetSpan,
            TargetActivity = targetActivity,
            BlockingReasons = blockingReasons ?? [],
            WarningReasons = warningReasons ?? [],
            Violations = violations ?? [],
            Diagnostics = diagnostics ?? [],
            ConflictingActivities = conflictingActivities ?? []
        };

    public static TimetableMovePreviewResult Allowed(
        TimetableSpan targetSpan,
        TimetableActivity targetActivity,
        IReadOnlyList<string>? warningReasons = null,
        IReadOnlyList<TimetableViolation>? violations = null,
        IReadOnlyList<TimetableValidationDiagnostic>? diagnostics = null,
        IReadOnlyList<TimetableActivity>? conflictingActivities = null) =>
        new()
        {
            IsAllowed = true,
            TargetSpan = targetSpan,
            TargetActivity = targetActivity,
            WarningReasons = warningReasons ?? [],
            Violations = violations ?? [],
            Diagnostics = diagnostics ?? [],
            ConflictingActivities = conflictingActivities ?? []
        };
}
