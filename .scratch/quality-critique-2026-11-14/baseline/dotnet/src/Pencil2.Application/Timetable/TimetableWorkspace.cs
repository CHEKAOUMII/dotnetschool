using Pencil2.Application.Auth;

namespace Pencil2.Application.Timetable;

/// <summary>
/// Session-owned in-memory timetable workspace managing the active working draft,
/// Undo/Redo history, live projections, and dirty state for a specific school year and cycle.
/// </summary>
public sealed class TimetableWorkspace : ITimetableWorkspace
{
    private readonly ITimetableValidator _validator;
    private int _saving;
    private readonly Stack<UndoItem> _undoStack = new();
    private readonly Stack<UndoItem> _redoStack = new();
    private readonly List<TimetableOperation> _pendingOperations = new();
    private readonly List<TimetableOperation> _committedOperations = new();
    private List<TimetableGradeSyncIntent> _gradeSyncIntents = new();
    private OtherCycleOccupancy _baselineOtherCycles = OtherCycleOccupancy.Empty;
    private TimetableValidationPolicy _baselinePolicy = TimetableValidationPolicy.Default;
    private bool _schoolPolicyChanged;

    public string SchoolYear { get; private set; } = string.Empty;
    public string CycleCode { get; private set; } = string.Empty;

    public TimetableDocument BaselineDocument { get; private set; }
    public TimetableDocument DraftDocument { get; private set; }
    public int CurrentRevision { get; private set; }
    public string CurrentGenerationId { get; private set; } = string.Empty;
    public TimetableValidationPolicy Policy { get; private set; } = TimetableValidationPolicy.Default;
    public OtherCycleOccupancy OtherCycles { get; private set; } = OtherCycleOccupancy.Empty;
    public TimetableValidationResult ValidationResult { get; private set; } = TimetableValidationResult.Valid;

    public bool IsSaving => Volatile.Read(ref _saving) != 0;
    public bool IsDirty { get; private set; }
    public bool CanUndo => _undoStack.Count > 0;
    public bool CanRedo => _redoStack.Count > 0;

    public IReadOnlyList<TimetableOperation> PendingOperations => _pendingOperations;
    public IReadOnlyList<TimetableOperation> CommittedOperations => _committedOperations;
    public IReadOnlyList<TimetableGradeSyncIntent> GradeSyncIntents => _gradeSyncIntents;

    public event EventHandler<TimetableDraftChangedEventArgs>? DraftChanged;

    public TimetableWorkspace(
        ITimetableValidator validator,
        string schoolYear = "",
        string cycleCode = "")
    {
        _validator = validator ?? throw new ArgumentNullException(nameof(validator));
        SchoolYear = schoolYear ?? string.Empty;
        CycleCode = cycleCode ?? string.Empty;

        var emptyDoc = new TimetableDocument { Version = TimetableDocument.CurrentVersion };
        BaselineDocument = emptyDoc;
        DraftDocument = emptyDoc.Clone();
    }

    public void Initialize(
        TimetableDocument baseline,
        int revision,
        string generationId,
        TimetableValidationPolicy? policy = null,
        OtherCycleOccupancy? otherCycles = null)
    {
        ThrowIfSaving();
        ArgumentNullException.ThrowIfNull(baseline);

        BaselineDocument = baseline.Clone();
        DraftDocument = baseline.Clone();
        CurrentRevision = revision;
        CurrentGenerationId = generationId;
        Policy = policy ?? TimetableValidationPolicy.Default;
        _baselinePolicy = Policy;
        _schoolPolicyChanged = false;
        OtherCycles = otherCycles ?? OtherCycleOccupancy.Empty;
        _baselineOtherCycles = OtherCycles;

        _undoStack.Clear();
        _redoStack.Clear();
        _pendingOperations.Clear();
        _gradeSyncIntents.Clear();

        ValidationResult = ValidateDocument(DraftDocument);
        IsDirty = false;

        RaiseDraftChanged();
    }

    public void UpdatePolicy(TimetableValidationPolicy policy)
    {
        ThrowIfSaving();
        Policy = policy ?? TimetableValidationPolicy.Default;
        ValidationResult = ValidateDocument(DraftDocument);
        RaiseDraftChanged();
    }

    public void UpdateOtherCycles(OtherCycleOccupancy otherCycles)
    {
        ThrowIfSaving();
        OtherCycles = otherCycles ?? OtherCycleOccupancy.Empty;
        ValidationResult = ValidateDocument(DraftDocument);
        RaiseDraftChanged();
    }

    public void UpdateSchoolPolicy(TimetableValidationPolicy policy)
    {
        ThrowIfSaving();
        ArgumentNullException.ThrowIfNull(policy);
        if (policy == Policy)
        {
            return;
        }
        var operation = TimetableOperation.Create(TimetableOperationKind.SchoolRules,
            CycleCode, "تعديل قواعد جدول الحصص", [], [], []);
        _undoStack.Push(new UndoItem(DraftDocument, _gradeSyncIntents.ToArray(), operation, Policy, _schoolPolicyChanged));
        _redoStack.Clear();
        Policy = policy;
        _schoolPolicyChanged = true;
        _pendingOperations.Add(operation);
        IsDirty = true;
        ValidationResult = ValidateDocument(DraftDocument);
        RaiseDraftChanged(operation);
    }

    public TimetableApplyResult ApplyChangeSet(TimetableChangeSet changeSet)
    {
        ThrowIfSaving();
        ArgumentNullException.ThrowIfNull(changeSet);

        // 1. Create candidate document by applying change set to DraftDocument
        var candidate = DraftDocument.Clone();
        var activities = candidate.Activities.ToList();

        // Removals
        if (changeSet.ActivityIdsToRemove.Count > 0)
        {
            var toRemove = new HashSet<string>(changeSet.ActivityIdsToRemove, StringComparer.Ordinal);
            activities.RemoveAll(a => toRemove.Contains(a.Id));
        }

        // Updates
        if (changeSet.ActivitiesToUpdate.Count > 0)
        {
            var updateMap = changeSet.ActivitiesToUpdate.ToDictionary(a => a.Id, StringComparer.Ordinal);
            for (int i = 0; i < activities.Count; i++)
            {
                if (updateMap.TryGetValue(activities[i].Id, out var updated))
                {
                    activities[i] = updated;
                    updateMap.Remove(updated.Id);
                }
            }

            foreach (var remaining in updateMap.Values)
            {
                activities.Add(remaining);
            }
        }

        // Additions
        if (changeSet.ActivitiesToAdd.Count > 0)
        {
            activities.AddRange(changeSet.ActivitiesToAdd);
        }

        candidate.Activities = activities;
        candidate.Timetables = TimetableDocumentCodec.BuildTimetablesProjection(candidate);

        // 2. Validate candidate against baseline violations, other cycles, and policy
        var candidateValidation = ValidateDocument(candidate);

        if (!candidateValidation.IsValid)
        {
            return TimetableApplyResult.Rejected(
                candidateValidation,
                "Change set introduces new or worsened blocking timetable violations.");
        }

        // 3. Record operation details
        var affectedIds = changeSet.GetAffectedActivityIds();
        var beforeActivities = DraftDocument.Activities.Where(a => affectedIds.Contains(a.Id)).ToList();
        var afterActivities = candidate.Activities.Where(a => affectedIds.Contains(a.Id)).ToList();

        var operation = TimetableOperation.Create(
            kind: changeSet.Kind,
            resourceLabel: changeSet.ResourceLabel,
            description: changeSet.Description,
            affectedActivityIds: affectedIds,
            beforeActivities: beforeActivities,
            afterActivities: afterActivities);

        // 4. Update grade sync intents if present
        var previousGradeIntents = _gradeSyncIntents.ToList();
        var newGradeIntents = _gradeSyncIntents.ToList();

        if (changeSet.GradeSyncIntentsToRemove.Count > 0)
        {
            var removeIds = new HashSet<string>(changeSet.GradeSyncIntentsToRemove.Select(i => i.Id), StringComparer.Ordinal);
            newGradeIntents.RemoveAll(i => removeIds.Contains(i.Id));
        }

        if (changeSet.GradeSyncIntentsToAdd.Count > 0)
        {
            newGradeIntents.AddRange(changeSet.GradeSyncIntentsToAdd);
        }

        // 5. Push to Undo stack
        _undoStack.Push(new UndoItem(DraftDocument, previousGradeIntents, operation, Policy, _schoolPolicyChanged));

        // 6. New edits invalidate Redo stack
        _redoStack.Clear();

        // 7. Mutate draft and state
        DraftDocument = candidate;
        _gradeSyncIntents = newGradeIntents;
        _pendingOperations.Add(operation);
        ValidationResult = candidateValidation;
        IsDirty = true;

        RaiseDraftChanged(operation);
        return TimetableApplyResult.Applied(operation, candidateValidation);
    }

    public bool Undo()
    {
        ThrowIfSaving();
        if (_undoStack.Count == 0)
        {
            return false;
        }

        var item = _undoStack.Pop();

        // Push current state to Redo stack
        _redoStack.Push(new UndoItem(DraftDocument, _gradeSyncIntents.ToList(), item.Operation, Policy, _schoolPolicyChanged));

        // Restore previous document and grade sync intents
        DraftDocument = item.Document;
        _gradeSyncIntents = item.GradeSyncIntents.ToList();
        Policy = item.Policy;
        _schoolPolicyChanged = item.SchoolPolicyChanged;

        // Remove operation from pending operations
        if (_pendingOperations.Count > 0 && _pendingOperations[^1].Id == item.Operation.Id)
        {
            _pendingOperations.RemoveAt(_pendingOperations.Count - 1);
        }
        else
        {
            _pendingOperations.RemoveAll(o => o.Id == item.Operation.Id);
        }

        // Revalidate restored draft
        ValidationResult = ValidateDocument(DraftDocument);

        // Recompute dirty state
        IsDirty = _schoolPolicyChanged || _pendingOperations.Count > 0
            || _undoStack.Count > 0
            || _gradeSyncIntents.Count > 0
            || !AreActivitiesEqual(DraftDocument, BaselineDocument);

        RaiseDraftChanged(item.Operation);
        return true;
    }

    public bool Redo()
    {
        ThrowIfSaving();
        if (_redoStack.Count == 0)
        {
            return false;
        }

        var item = _redoStack.Pop();

        // Push current state to Undo stack
        _undoStack.Push(new UndoItem(DraftDocument, _gradeSyncIntents.ToList(), item.Operation, Policy, _schoolPolicyChanged));

        // Restore redone document and grade sync intents
        DraftDocument = item.Document;
        _gradeSyncIntents = item.GradeSyncIntents.ToList();
        Policy = item.Policy;
        _schoolPolicyChanged = item.SchoolPolicyChanged;

        // Re-add operation to pending operations
        _pendingOperations.Add(item.Operation);

        // Revalidate restored draft
        ValidationResult = ValidateDocument(DraftDocument);
        IsDirty = true;

        RaiseDraftChanged(item.Operation);
        return true;
    }

    public void CancelChanges()
    {
        ThrowIfSaving();
        DraftDocument = BaselineDocument.Clone();
        Policy = _baselinePolicy;
        _schoolPolicyChanged = false;
        _undoStack.Clear();
        _redoStack.Clear();
        _pendingOperations.Clear();
        _gradeSyncIntents.Clear();

        ValidationResult = ValidateDocument(DraftDocument);
        IsDirty = false;

        RaiseDraftChanged();
    }

    public void RecordGradeSyncIntent(TimetableGradeSyncIntent intent)
    {
        ThrowIfSaving();
        ArgumentNullException.ThrowIfNull(intent);

        var previousIntents = _gradeSyncIntents.ToList();
        var newIntents = _gradeSyncIntents.Where(i => i.Id != intent.Id).ToList();
        newIntents.Add(intent);

        var operation = TimetableOperation.Create(
            kind: TimetableOperationKind.RedistributionBatch,
            resourceLabel: intent.ClassName,
            description: $"Record grade sync intent for {intent.ClassName} / {intent.SubjectCode}",
            affectedActivityIds: [],
            beforeActivities: [],
            afterActivities: []);

        _undoStack.Push(new UndoItem(DraftDocument, previousIntents, operation, Policy, _schoolPolicyChanged));
        _redoStack.Clear();

        _gradeSyncIntents = newIntents;
        _pendingOperations.Add(operation);
        IsDirty = true;

        RaiseDraftChanged(operation);
    }

    public bool RemoveGradeSyncIntent(string intentId)
    {
        ThrowIfSaving();
        if (string.IsNullOrWhiteSpace(intentId))
        {
            return false;
        }

        var existing = _gradeSyncIntents.FirstOrDefault(i => i.Id == intentId);
        if (existing is null)
        {
            return false;
        }

        var previousIntents = _gradeSyncIntents.ToList();
        var newIntents = _gradeSyncIntents.Where(i => i.Id != intentId).ToList();

        var operation = TimetableOperation.Create(
            kind: TimetableOperationKind.RedistributionBatch,
            resourceLabel: existing.ClassName,
            description: $"Remove grade sync intent for {existing.ClassName} / {existing.SubjectCode}",
            affectedActivityIds: [],
            beforeActivities: [],
            afterActivities: []);

        _undoStack.Push(new UndoItem(DraftDocument, previousIntents, operation, Policy, _schoolPolicyChanged));
        _redoStack.Clear();

        _gradeSyncIntents = newIntents;
        _pendingOperations.Add(operation);
        IsDirty = true;

        RaiseDraftChanged(operation);
        return true;
    }

    public async Task<TimetableSaveResult> SaveAsync(
        ITimetableSaveService saveService,
        string? operationSummary = null,
        ITimetableSaveParticipant? participant = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(saveService);

        if (Interlocked.CompareExchange(ref _saving, 1, 0) != 0)
        {
            throw new InvalidOperationException("A timetable save is already in progress.");
        }

        try
        {
            RaiseDraftChanged();
            var document = DraftDocument.Clone();
            var operations = _pendingOperations.ToArray();
            var intents = _gradeSyncIntents.ToArray();
            string summary = operationSummary
                ?? (_pendingOperations.Count > 0
                    ? string.Join("; ", _pendingOperations.Select(o => o.Description).Where(d => !string.IsNullOrWhiteSpace(d)))
                    : "Timetable editor save");

            var request = new TimetableSaveRequest(
                SchoolYear: SchoolYear,
                CycleCode: CycleCode,
                Document: document,
                ExpectedRevision: CurrentRevision,
                ExpectedGenerationId: CurrentGenerationId,
                Policy: Policy,
                PolicyJson: null,
                IsRedistribution: _pendingOperations.Any(o => o.Kind == TimetableOperationKind.RedistributionBatch),
                ChangeSummary: summary,
                Participant: participant,
                GradeSyncIntents: intents,
                BaselineOtherCycles: _baselineOtherCycles,
                UpdateSchoolPolicy: _schoolPolicyChanged);

            var result = await saveService.SaveAsync(request, ct).ConfigureAwait(false);

            if (result.Success)
            {
                // 1. Update baseline to current draft
                BaselineDocument = document.Clone();
                _baselinePolicy = Policy;
                _schoolPolicyChanged = false;

                // 2. Update revision and generation ID
                if (result.CommittedRevision.HasValue)
                {
                    CurrentRevision = result.CommittedRevision.Value;
                }
                if (!string.IsNullOrWhiteSpace(result.CommittedGenerationId))
                {
                    CurrentGenerationId = result.CommittedGenerationId;
                }

                // 3. Transfer pending operations to committed operations
                _committedOperations.AddRange(operations);
                _pendingOperations.Clear();

                // 4. Clear undo/redo stacks (checkpoint: undo cannot reverse committed DB/grades)
                _undoStack.Clear();
                _redoStack.Clear();
                _gradeSyncIntents.Clear();

                // 5. Clean dirty flag
                IsDirty = false;

                // 6. Revalidate
                ValidationResult = ValidateDocument(DraftDocument);

                RaiseDraftChanged();
            }

            return result;
        }
        finally
        {
            Volatile.Write(ref _saving, 0);
            RaiseDraftChanged();
        }
    }

    private void ThrowIfSaving()
    {
        if (IsSaving)
        {
            throw new InvalidOperationException("The timetable cannot be changed while saving.");
        }
    }

    public Task<TimetableSaveResult> SaveAsync(
        ITimetableSaveService saveService,
        ActorContext? actor,
        string? operationSummary = null,
        CancellationToken ct = default)
    {
        return SaveAsync(saveService, operationSummary, null, ct);
    }

    public TimetableMovePreviewResult PreviewMove(
        TimetableActivity activity,
        string targetDay,
        DayPeriod targetPeriod,
        string targetStartSlot)
    {
        ArgumentNullException.ThrowIfNull(activity);

        var existing = DraftDocument.Activities.FirstOrDefault(a => a.Id == activity.Id) ?? activity;

        if (!TimetableSpan.TryCreate(targetDay, targetPeriod, targetStartSlot, existing.Span.Duration, out var targetSpan, out string? spanError))
        {
            return TimetableMovePreviewResult.Blocked(spanError ?? "Invalid target slot or duration.");
        }

        var candidateActivity = existing.WithSpan(targetSpan!);

        if (targetSpan == existing.Span)
        {
            return TimetableMovePreviewResult.Allowed(targetSpan!, candidateActivity);
        }

        var activities = DraftDocument.Activities.ToList();
        int index = activities.FindIndex(a => a.Id == existing.Id);
        if (index >= 0)
        {
            activities[index] = candidateActivity;
        }
        else
        {
            activities.Add(candidateActivity);
        }

        // Move validation only reads these fields (see MoveValidationScope), so a shallow candidate
        // avoids a full document clone and legacy projection rebuild for every previewed slot.
        var candidateDoc = new TimetableDocument
        {
            Activities = activities,
            TeacherMetaByKey = DraftDocument.TeacherMetaByKey,
            Teachers = DraftDocument.Teachers,
            Source = DraftDocument.Source,
        };

        var validation = ValidateMove(candidateDoc, existing);

        var conflicting = DraftDocument.Activities
            .Where(a => a.Id != existing.Id
                     && a.Span is not null
                     && a.Span.Overlaps(targetSpan!)
                     && (SharesTeacher(a, candidateActivity)
                         || a.OverlapsStudentGroups(candidateActivity)
                         || a.Room.Matches(candidateActivity.Room)))
            .ToList();

        var blocking = validation.Violations
            .Where(v => v.Severity == ViolationSeverity.Blocking && (!v.IsBaseline || v.IsWorsened))
            .Select(v => v.Message)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var currentWarningFingerprints = ValidationResult.Warnings
            .Select(v => v.Fingerprint)
            .ToHashSet(StringComparer.Ordinal);
        var warnings = validation.Violations
            .Where(v => v.Severity == ViolationSeverity.Warning
                && (v.ActivityId == existing.Id || v.ConflictingActivityId == existing.Id
                    || !currentWarningFingerprints.Contains(v.Fingerprint)))
            .Select(v => v.Message)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        if (!validation.IsValid || blocking.Count > 0)
        {
            return TimetableMovePreviewResult.Blocked(
                targetSpan,
                candidateActivity,
                blocking,
                warnings,
                validation.Violations,
                validation.Diagnostics,
                conflicting);
        }

        return TimetableMovePreviewResult.Allowed(
            targetSpan!,
            candidateActivity,
            warnings,
            validation.Violations,
            validation.Diagnostics,
            conflicting);
    }

    private TimetableValidationResult ValidateMove(TimetableDocument candidate, TimetableActivity activity)
    {
        var otherCycles = new OtherCycleOccupancy(OtherCycles.TeacherSlots, OtherCycles.RoomSlots,
            OtherCycles.IncompleteCheckDiagnostics.Concat(ValidationResult.Diagnostics.Where(d => d.IsIncompleteCheck)).Distinct(),
            OtherCycles.ActiveCycleCodes);
        var context = new TimetableValidationContext(MoveValidationScope(BaselineDocument, activity),
            otherCycles, Policy, _baselineOtherCycles);
        var scoped = _validator.Validate(MoveValidationScope(candidate, activity), context);
        var violations = ValidationResult.Violations.Where(v => !AffectsMove(v, activity))
            .Concat(scoped.Violations.Where(v => AffectsMove(v, activity))).ToArray();
        var diagnostics = ValidationResult.Diagnostics.Concat(scoped.Diagnostics).Distinct().ToArray();
        return new TimetableValidationResult(violations, diagnostics);
    }

    private static TimetableDocument MoveValidationScope(TimetableDocument document, TimetableActivity activity)
    {
        TeacherIdentity teacher = activity.Teacher ?? document.ResolveTeacher(activity.TeacherKey);
        bool SharesResources(TimetableActivity other)
        {
            TeacherIdentity otherTeacher = other.Teacher ?? document.ResolveTeacher(other.TeacherKey);
            return other.Id == activity.Id || string.Equals(other.TeacherKey, activity.TeacherKey, StringComparison.OrdinalIgnoreCase)
                || (teacher.IsResolved && otherTeacher.IsResolved && teacher.TeacherId == otherTeacher.TeacherId)
                || other.Classes.Intersect(activity.Classes, StringComparer.OrdinalIgnoreCase).Any()
                || other.Room.Matches(activity.Room);
        }
        return new TimetableDocument
        {
            Activities = document.Activities.Where(SharesResources).ToArray(),
            TeacherMetaByKey = document.TeacherMetaByKey,
            Teachers = document.Teachers,
            Source = document.Source,
        };
    }

    private static bool AffectsMove(TimetableViolation violation, TimetableActivity activity) =>
        violation.ActivityId == activity.Id || violation.ConflictingActivityId == activity.Id
        || (violation.Kind is TimetableViolationKind.InternalGap or TimetableViolationKind.MaxDailyWorkloadExceeded or TimetableViolationKind.DuplicateSubject
            && (string.Equals(violation.TeacherKey, activity.TeacherKey, StringComparison.OrdinalIgnoreCase)
                || activity.Classes.Contains(violation.ClassName ?? string.Empty, StringComparer.OrdinalIgnoreCase)));

    public TimetableApplyResult MoveActivity(
        TimetableActivity activity,
        string targetDay,
        DayPeriod targetPeriod,
        string targetStartSlot)
    {
        ArgumentNullException.ThrowIfNull(activity);

        var preview = PreviewMove(activity, targetDay, targetPeriod, targetStartSlot);
        if (!preview.IsAllowed)
        {
            return TimetableApplyResult.Rejected(
                new TimetableValidationResult(preview.Violations, preview.Diagnostics),
                preview.ErrorMessage ?? "Move is blocked.");
        }

        return ApplyChangeSet(TimetableChangeSet.MoveLesson(activity, preview.TargetActivity!));
    }

    public TimetableApplyResult AddLesson(TimetableActivity activity)
    {
        ArgumentNullException.ThrowIfNull(activity);
        return ApplyChangeSet(TimetableChangeSet.AddLesson(activity));
    }

    public TimetableApplyResult EditLesson(TimetableActivity before, TimetableActivity after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        return ApplyChangeSet(TimetableChangeSet.EditLesson(before, after));
    }

    public TimetableApplyResult DeleteLesson(TimetableActivity activity)
    {
        ArgumentNullException.ThrowIfNull(activity);
        return ApplyChangeSet(TimetableChangeSet.DeleteLesson(activity));
    }

    public TimetableApplyResult ClearLessons(IEnumerable<TimetableActivity> activities)
    {
        ArgumentNullException.ThrowIfNull(activities);
        var list = activities.DistinctBy(a => a.Id).ToList();
        if (list.Count == 0)
        {
            return TimetableApplyResult.Applied(
                TimetableOperation.Create(TimetableOperationKind.ClearLessons, "None", "No lessons to clear", [], [], []),
                ValidationResult);
        }

        return ApplyChangeSet(TimetableChangeSet.ClearLessons(list));
    }

    public TimetableApplyResult ClearSelectedSlots(string teacherKey, IEnumerable<(string Day, DayPeriod Period, string SlotKey)> slots)
    {
        ArgumentNullException.ThrowIfNull(slots);
        var teacherLessons = GetTeacherLessons(teacherKey);
        var toRemove = new HashSet<TimetableActivity>();

        foreach (var (day, period, slotKey) in slots)
        {
            string normDay = TimetableDays.TryNormalizeDay(day, out string d, out _) ? d : (day ?? string.Empty);
            foreach (var lesson in teacherLessons)
            {
                if (lesson.Span is not null
                    && string.Equals(lesson.Span.Day, normDay, StringComparison.Ordinal)
                    && lesson.Span.ContainsSlot(period, slotKey))
                {
                    toRemove.Add(lesson);
                }
            }
        }

        return ClearLessons(toRemove);
    }

    public IReadOnlyList<string> GetKnownRooms() =>
        DraftDocument.Activities
            .Select(a => a.Room.OriginalLabel)
            .Where(r => !string.IsNullOrWhiteSpace(r))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(r => r, StringComparer.OrdinalIgnoreCase)
            .ToList();

    public IReadOnlyList<string> GetKnownClasses() =>
        DraftDocument.Activities
            .SelectMany(a => a.Classes)
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(c => c, StringComparer.OrdinalIgnoreCase)
            .ToList();

    private static bool SharesTeacher(TimetableActivity a1, TimetableActivity a2)
    {
        if (string.Equals(a1.TeacherKey, a2.TeacherKey, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (a1.Teacher is not null && a2.Teacher is not null && a1.Teacher.IsResolved && a2.Teacher.IsResolved)
        {
            return a1.Teacher.TeacherId == a2.Teacher.TeacherId;
        }

        return false;
    }

    public IReadOnlyList<TimetableActivity> GetTeacherLessons(string teacherKey)
    {
        if (string.IsNullOrWhiteSpace(teacherKey))
        {
            return [];
        }

        string trimmed = teacherKey.Trim();
        return DraftDocument.Activities
            .Where(a => string.Equals(a.TeacherKey, trimmed, StringComparison.OrdinalIgnoreCase)
                     || (a.Teacher is not null && (
                         string.Equals(a.Teacher.TeacherKey, trimmed, StringComparison.OrdinalIgnoreCase)
                         || string.Equals(a.Teacher.DisplayName, trimmed, StringComparison.OrdinalIgnoreCase)
                         || string.Equals(a.Teacher.TeacherName, trimmed, StringComparison.OrdinalIgnoreCase))))
            .ToList();
    }

    public IReadOnlyList<TimetableActivity> GetClassLessons(string className)
    {
        if (string.IsNullOrWhiteSpace(className))
        {
            return [];
        }

        string trimmed = className.Trim();
        return DraftDocument.Activities
            .Where(a => a.Classes.Any(c => string.Equals(c, trimmed, StringComparison.OrdinalIgnoreCase))
                     || a.StudentGroups.Any(g => string.Equals(g.ClassName, trimmed, StringComparison.OrdinalIgnoreCase)
                                              || string.Equals(g.OriginalLabel, trimmed, StringComparison.OrdinalIgnoreCase)))
            .ToList();
    }

    public IReadOnlyList<TimetableActivity> GetRoomLessons(string room)
    {
        if (string.IsNullOrWhiteSpace(room))
        {
            return [];
        }

        string norm = RoomIdentity.NormalizeRoomKey(room);
        return DraftDocument.Activities
            .Where(a => !a.Room.IsEmpty && (
                string.Equals(a.Room.NormalizedKey, norm, StringComparison.Ordinal)
                || string.Equals(a.Room.OriginalLabel, room, StringComparison.OrdinalIgnoreCase)))
            .ToList();
    }

    public IReadOnlyList<TimetableWorkspaceChangeReport> GetChangeReport()
    {
        var reports = new List<TimetableWorkspaceChangeReport>();

        void AddOperations(IEnumerable<TimetableOperation> operations, TimetableChangeState state)
        {
            foreach (var op in operations)
            {
                var activities = op.AfterActivities.Count > 0 ? op.AfterActivities : op.BeforeActivities;

                if (activities.Count > 0)
                {
                    string day = string.Join(", ", activities.Select(a => a.Span.Day).Distinct(StringComparer.Ordinal));
                    DayPeriod? period = activities.Select(a => (DayPeriod?)a.Span.Period).Distinct().Count() == 1
                        ? activities[0].Span.Period
                        : null;
                    string slotSummary = string.Join("; ", activities.Select(a => $"{a.Span.Day} {string.Join(',', a.Span.SlotKeys)}"));

                    reports.Add(new TimetableWorkspaceChangeReport(
                        OperationId: op.Id,
                        OperationKind: op.Kind,
                        ResourceLabel: op.ResourceLabel,
                        Day: day,
                        Period: period,
                        SlotSummary: slotSummary,
                        State: state,
                        Timestamp: op.Timestamp,
                        Description: op.Description,
                        AffectedActivityIds: op.AffectedActivityIds,
                        BeforeActivities: op.BeforeActivities,
                        AfterActivities: op.AfterActivities));
                }
                else
                {
                    reports.Add(new TimetableWorkspaceChangeReport(
                        OperationId: op.Id,
                        OperationKind: op.Kind,
                        ResourceLabel: op.ResourceLabel,
                        Day: null,
                        Period: null,
                        SlotSummary: null,
                        State: state,
                        Timestamp: op.Timestamp,
                        Description: op.Description,
                        AffectedActivityIds: op.AffectedActivityIds,
                        BeforeActivities: op.BeforeActivities,
                        AfterActivities: op.AfterActivities));
                }
            }
        }

        AddOperations(_committedOperations, TimetableChangeState.Committed);
        AddOperations(_pendingOperations, TimetableChangeState.Pending);

        return reports;
    }

    private void RaiseDraftChanged(TimetableOperation? operation = null)
    {
        DraftChanged?.Invoke(this, new TimetableDraftChangedEventArgs(
            DraftDocument,
            ValidationResult,
            IsDirty,
            operation));
    }

    private TimetableValidationResult ValidateDocument(TimetableDocument document) =>
        _validator.Validate(document, new TimetableValidationContext(BaselineDocument, OtherCycles, Policy, _baselineOtherCycles));

    private static bool AreActivitiesEqual(TimetableDocument a, TimetableDocument b)
    {
        if (a.Activities.Count != b.Activities.Count)
        {
            return false;
        }

        var bMap = b.Activities.ToDictionary(x => x.Id, StringComparer.Ordinal);
        foreach (var act in a.Activities)
        {
            if (!bMap.TryGetValue(act.Id, out var bAct))
            {
                return false;
            }

            if (!string.Equals(act.TeacherKey, bAct.TeacherKey, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(act.Span.Day, bAct.Span.Day, StringComparison.Ordinal)
                || act.Span.Period != bAct.Span.Period
                || !string.Equals(act.Span.StartSlot, bAct.Span.StartSlot, StringComparison.OrdinalIgnoreCase)
                || act.Span.Duration != bAct.Span.Duration
                || !string.Equals(act.Subject.SubjectCode, bAct.Subject.SubjectCode, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(act.StudentsLabel, bAct.StudentsLabel, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(act.Room.NormalizedKey, bAct.Room.NormalizedKey, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private sealed record UndoItem(
        TimetableDocument Document,
        IReadOnlyList<TimetableGradeSyncIntent> GradeSyncIntents,
        TimetableOperation Operation,
        TimetableValidationPolicy Policy,
        bool SchoolPolicyChanged);
}
