namespace Pencil2.Application.Timetable;

/// <summary>
/// Session-level provider and coordinator for the active timetable workspace.
/// Ensures a single shared workspace instance across tabs and pages for the active (SchoolYear, CycleCode).
/// Coordinates dirty-state guards for navigation, page switches, closing, and import replacement.
/// </summary>
public interface ITimetableWorkspaceSession
{
    ITimetableWorkspace? CurrentWorkspace { get; }
    string? CurrentSchoolYear { get; }
    string? CurrentCycleCode { get; }
    TimetableSaveResult? LastExitSaveFailure => null;

    bool HasActiveWorkspace => CurrentWorkspace is not null;
    bool IsDirty => CurrentWorkspace?.IsDirty == true;

    /// <summary>
    /// Returns the active workspace if it matches (schoolYear, cycleCode); otherwise creates and initializes a new one.
    /// </summary>
    ITimetableWorkspace GetOrCreateWorkspace(
        string schoolYear,
        string cycleCode,
        TimetableDocument baseline,
        int revision,
        string generationId,
        TimetableValidationPolicy? policy = null,
        OtherCycleOccupancy? otherCycles = null);

    /// <summary>
    /// Asynchronously retrieves the active workspace or loads it from persistence for (schoolYear, cycleCode).
    /// </summary>
    Task<ITimetableWorkspace> GetOrLoadWorkspaceAsync(
        string schoolYear,
        string cycleCode,
        CancellationToken ct = default);

    /// <summary>
    /// Resets the current active workspace (e.g. after import replacement or logout).
    /// </summary>
    void ResetWorkspace(string? schoolYear = null, string? cycleCode = null);

    /// <summary>
    /// Notifies the session that saved timetable data for a given school year and cycle has been modified
    /// (e.g. by import or mapping commit). If a clean workspace is active for that destination, it is
    /// reset so the new data will be reloaded on next access. If a dirty draft exists, it remains protected
    /// while older concurrency tokens will cause conflicting saves to be rejected as stale.
    /// Also updates other-cycle occupancy if a workspace for another cycle of the same school year is active.
    /// </summary>
    void NotifyExternalModification(string schoolYear, string cycleCode);

    /// <summary>
    /// Asynchronously notifies the session that saved timetable data has been modified.
    /// </summary>
    Task NotifyExternalModificationAsync(string schoolYear, string cycleCode, CancellationToken ct = default);

    /// <summary>
    /// Checks whether the target page ID represents an internal timetable page (timetable tabs or redistribution)
    /// which shares the draft without prompting.
    /// </summary>
    bool IsInternalDestination(string? pageId);

    /// <summary>
    /// Coordinates workspace exit: if workspace is clean, returns true immediately.
    /// Otherwise invokes <paramref name="promptChoice"/> to query Save / Discard / Stay.
    /// If user chooses Save: attempts save; if save fails, aborts navigation.
    /// If user chooses Discard: cancels changes, allows navigation.
    /// If user chooses Stay: aborts navigation.
    /// </summary>
    Task<bool> HandleExitAsync(Func<Task<WorkspaceExitChoice>> promptChoice, CancellationToken ct = default);

    /// <summary>
    /// Coordinates workspace exit with an explicit choice.
    /// </summary>
    Task<bool> HandleExitAsync(WorkspaceExitChoice choice, CancellationToken ct = default);
}
