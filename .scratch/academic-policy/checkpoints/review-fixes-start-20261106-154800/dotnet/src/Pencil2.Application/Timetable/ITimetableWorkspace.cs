using Pencil2.Application.Auth;

namespace Pencil2.Application.Timetable;

/// <summary>
/// Event arguments for changes to the active working timetable draft.
/// </summary>
public sealed class TimetableDraftChangedEventArgs : EventArgs
{
    public TimetableDocument DraftDocument { get; }
    public TimetableValidationResult ValidationResult { get; }
    public bool IsDirty { get; }
    public TimetableOperation? LastOperation { get; }

    public TimetableDraftChangedEventArgs(
        TimetableDocument draftDocument,
        TimetableValidationResult validationResult,
        bool isDirty,
        TimetableOperation? lastOperation = null)
    {
        DraftDocument = draftDocument;
        ValidationResult = validationResult;
        IsDirty = isDirty;
        LastOperation = lastOperation;
    }
}

/// <summary>
/// Manages the active timetable working draft for a specific school year and cycle.
/// Maintains baseline, working draft, live projections, validation, Undo/Redo history,
/// grade synchronization intents, and session change reports.
/// </summary>
public interface ITimetableWorkspace
{
    string SchoolYear { get; }
    string CycleCode { get; }

    TimetableDocument BaselineDocument { get; }
    TimetableDocument DraftDocument { get; }
    int CurrentRevision { get; }
    string CurrentGenerationId { get; }
    TimetableValidationPolicy Policy { get; }
    OtherCycleOccupancy OtherCycles { get; }
    TimetableValidationResult ValidationResult { get; }

    bool IsSaving => false;
    bool IsDirty { get; }
    bool CanUndo { get; }
    bool CanRedo { get; }

    IReadOnlyList<TimetableOperation> PendingOperations { get; }
    IReadOnlyList<TimetableOperation> CommittedOperations { get; }
    IReadOnlyList<TimetableGradeSyncIntent> GradeSyncIntents { get; }

    event EventHandler<TimetableDraftChangedEventArgs>? DraftChanged;

    void Initialize(
        TimetableDocument baseline,
        int revision,
        string generationId,
        TimetableValidationPolicy? policy = null,
        OtherCycleOccupancy? otherCycles = null);

    void UpdatePolicy(TimetableValidationPolicy policy);
    void UpdateSchoolPolicy(TimetableValidationPolicy policy) => throw new NotSupportedException();
    void UpdateOtherCycles(OtherCycleOccupancy otherCycles);

    TimetableApplyResult ApplyChangeSet(TimetableChangeSet changeSet);
    bool Undo();
    bool Redo();
    void CancelChanges();

    TimetableMovePreviewResult PreviewMove(
        TimetableActivity activity,
        string targetDay,
        DayPeriod targetPeriod,
        string targetStartSlot);

    TimetableApplyResult MoveActivity(
        TimetableActivity activity,
        string targetDay,
        DayPeriod targetPeriod,
        string targetStartSlot);

    TimetableApplyResult AddLesson(TimetableActivity activity);
    TimetableApplyResult EditLesson(TimetableActivity before, TimetableActivity after);
    TimetableApplyResult DeleteLesson(TimetableActivity activity);
    TimetableApplyResult ClearLessons(IEnumerable<TimetableActivity> activities);
    TimetableApplyResult ClearSelectedSlots(string teacherKey, IEnumerable<(string Day, DayPeriod Period, string SlotKey)> slots);

    IReadOnlyList<string> GetKnownRooms();
    IReadOnlyList<string> GetKnownClasses();

    void RecordGradeSyncIntent(TimetableGradeSyncIntent intent);
    bool RemoveGradeSyncIntent(string intentId);

    Task<TimetableSaveResult> SaveAsync(
        ITimetableSaveService saveService,
        string? operationSummary = null,
        ITimetableSaveParticipant? participant = null,
        CancellationToken ct = default);

    Task<TimetableSaveResult> SaveAsync(
        ITimetableSaveService saveService,
        ActorContext? actor,
        string? operationSummary = null,
        CancellationToken ct = default);

    IReadOnlyList<TimetableActivity> GetTeacherLessons(string teacherKey);
    IReadOnlyList<TimetableActivity> GetClassLessons(string className);
    IReadOnlyList<TimetableActivity> GetRoomLessons(string room);

    IReadOnlyList<TimetableWorkspaceChangeReport> GetChangeReport();
}
