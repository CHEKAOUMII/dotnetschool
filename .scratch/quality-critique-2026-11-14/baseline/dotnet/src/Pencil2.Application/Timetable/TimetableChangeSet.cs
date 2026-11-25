namespace Pencil2.Application.Timetable;

/// <summary>
/// Represents an atomic set of proposed timetable mutations to be validated and applied together.
/// </summary>
public sealed record TimetableChangeSet
{
    public TimetableOperationKind Kind { get; }
    public string ResourceLabel { get; }
    public string Description { get; }
    public IReadOnlyList<TimetableActivity> ActivitiesToAdd { get; }
    public IReadOnlyList<TimetableActivity> ActivitiesToUpdate { get; }
    public IReadOnlyList<string> ActivityIdsToRemove { get; }
    public IReadOnlyList<TimetableGradeSyncIntent> GradeSyncIntentsToAdd { get; }
    public IReadOnlyList<TimetableGradeSyncIntent> GradeSyncIntentsToRemove { get; }

    public TimetableChangeSet(
        TimetableOperationKind kind,
        string resourceLabel,
        string description,
        IReadOnlyList<TimetableActivity>? activitiesToAdd = null,
        IReadOnlyList<TimetableActivity>? activitiesToUpdate = null,
        IReadOnlyList<string>? activityIdsToRemove = null,
        IReadOnlyList<TimetableGradeSyncIntent>? gradeSyncIntentsToAdd = null,
        IReadOnlyList<TimetableGradeSyncIntent>? gradeSyncIntentsToRemove = null)
    {
        Kind = kind;
        ResourceLabel = (resourceLabel ?? string.Empty).Trim();
        Description = (description ?? string.Empty).Trim();
        ActivitiesToAdd = activitiesToAdd ?? [];
        ActivitiesToUpdate = activitiesToUpdate ?? [];
        ActivityIdsToRemove = activityIdsToRemove ?? [];
        GradeSyncIntentsToAdd = gradeSyncIntentsToAdd ?? [];
        GradeSyncIntentsToRemove = gradeSyncIntentsToRemove ?? [];
    }

    /// <summary>
    /// Gets all activity IDs affected by this change set (added, updated, or removed).
    /// </summary>
    public IReadOnlyList<string> GetAffectedActivityIds()
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (string id in ActivityIdsToRemove)
        {
            if (!string.IsNullOrWhiteSpace(id))
            {
                set.Add(id);
            }
        }
        foreach (TimetableActivity a in ActivitiesToUpdate)
        {
            if (!string.IsNullOrWhiteSpace(a.Id))
            {
                set.Add(a.Id);
            }
        }
        foreach (TimetableActivity a in ActivitiesToAdd)
        {
            if (!string.IsNullOrWhiteSpace(a.Id))
            {
                set.Add(a.Id);
            }
        }
        return set.ToList();
    }

    public static TimetableChangeSet AddLesson(
        TimetableActivity activity,
        string? resourceLabel = null,
        string? description = null) =>
        new(
            kind: TimetableOperationKind.AddLesson,
            resourceLabel: resourceLabel ?? activity.Teacher?.GetSafeDisplayName() ?? activity.TeacherKey,
            description: description ?? $"Add lesson {activity.Subject.SubjectName} for {activity.TeacherKey} on {activity.Span.Day} {activity.Span.StartSlot}",
            activitiesToAdd: [activity]);

    public static TimetableChangeSet EditLesson(
        TimetableActivity before,
        TimetableActivity after,
        string? resourceLabel = null,
        string? description = null) =>
        new(
            kind: TimetableOperationKind.EditLesson,
            resourceLabel: resourceLabel ?? after.Teacher?.GetSafeDisplayName() ?? after.TeacherKey,
            description: description ?? $"Edit lesson {after.Subject.SubjectName} for {after.TeacherKey} on {after.Span.Day} {after.Span.StartSlot}",
            activitiesToUpdate: [after]);

    public static TimetableChangeSet DeleteLesson(
        TimetableActivity activity,
        string? resourceLabel = null,
        string? description = null) =>
        new(
            kind: TimetableOperationKind.DeleteLesson,
            resourceLabel: resourceLabel ?? activity.Teacher?.GetSafeDisplayName() ?? activity.TeacherKey,
            description: description ?? $"Delete lesson {activity.Subject.SubjectName} for {activity.TeacherKey} on {activity.Span.Day} {activity.Span.StartSlot}",
            activityIdsToRemove: [activity.Id]);

    public static TimetableChangeSet MoveLesson(
        TimetableActivity before,
        TimetableActivity after,
        string? resourceLabel = null,
        string? description = null) =>
        new(
            kind: TimetableOperationKind.MoveLesson,
            resourceLabel: resourceLabel ?? after.Teacher?.GetSafeDisplayName() ?? after.TeacherKey,
            description: description ?? $"Move lesson from {before.Span.Day} {before.Span.StartSlot} to {after.Span.Day} {after.Span.StartSlot}",
            activitiesToUpdate: [after]);

    public static TimetableChangeSet ClearLessons(
        IReadOnlyList<TimetableActivity> activities,
        string? resourceLabel = null,
        string? description = null) =>
        new(
            kind: TimetableOperationKind.ClearLessons,
            resourceLabel: resourceLabel ?? "Multiple",
            description: description ?? $"Clear {activities.Count} lessons",
            activityIdsToRemove: activities.Select(a => a.Id).ToList());

    public static TimetableChangeSet Redistribution(
        IReadOnlyList<TimetableActivity> beforeActivities,
        IReadOnlyList<TimetableActivity> afterActivities,
        IReadOnlyList<TimetableGradeSyncIntent>? gradeIntents = null,
        string? resourceLabel = null,
        string? description = null) =>
        new(
            kind: TimetableOperationKind.RedistributionBatch,
            resourceLabel: resourceLabel ?? "Redistribution",
            description: description ?? $"Redistribute {afterActivities.Count} lessons",
            activitiesToUpdate: afterActivities,
            gradeSyncIntentsToAdd: gradeIntents);
}
