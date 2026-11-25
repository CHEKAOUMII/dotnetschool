using Pencil2.Application.Auth;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.Timetable;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Teachers;
using Xunit;

namespace Pencil2.Application.Tests.Timetable;

public sealed class TimetableWorkspaceTests
{
    private const string Year = "2025/2026";
    private const string Cycle = CycleCodes.Qualifiant;

    private readonly TimetableValidator _validator = new();
    private static SubjectIdentity MathSubject => new("MATH", "الرياضيات");
    private static SubjectIdentity PhysicsSubject => new("PHYS", "الفيزياء");

    private TimetableWorkspace CreateWorkspace(TimetableDocument? baseline = null)
    {
        var doc = baseline ?? new TimetableDocument { Version = TimetableDocument.CurrentVersion };
        var ws = new TimetableWorkspace(_validator, Year, Cycle);
        ws.Initialize(doc, revision: 1, generationId: "gen-1");
        return ws;
    }

    [Fact]
    public void ChangeAppliedThroughWorkspaceUpdatesProjectionsImmediately()
    {
        var ws = CreateWorkspace();
        var span = TimetableSpan.Create("الاثنين", DayPeriod.Morning, "H1", 2);
        var act = new TimetableActivity(
            id: "act-1",
            teacherKey: "teacher-t1",
            subject: MathSubject,
            studentsLabel: "2BAC-1",
            room: RoomIdentity.Create("Salle 5"),
            span: span);

        var changeSet = TimetableChangeSet.AddLesson(act);
        var result = ws.ApplyChangeSet(changeSet);

        Assert.True(result.Success);
        Assert.True(ws.IsDirty);
        Assert.True(ws.CanUndo);
        Assert.False(ws.CanRedo);

        // Teacher projection
        var teacherLessons = ws.GetTeacherLessons("teacher-t1");
        Assert.Single(teacherLessons);
        Assert.Equal("act-1", teacherLessons[0].Id);

        // Class projection
        var classLessons = ws.GetClassLessons("2BAC-1");
        Assert.Single(classLessons);
        Assert.Equal("act-1", classLessons[0].Id);

        // Room projection (exact and normalized)
        var roomLessons = ws.GetRoomLessons("Salle 5");
        Assert.Single(roomLessons);
        Assert.Equal("act-1", roomLessons[0].Id);

        var roomLessonsNormalized = ws.GetRoomLessons("  salle   5  ");
        Assert.Single(roomLessonsNormalized);
        Assert.Equal("act-1", roomLessonsNormalized[0].Id);
    }

    [Fact]
    public void ProjectionsSurviveSimulatedPageAndTabSwitches()
    {
        var dataStore = new FakeTimetableDataStore();
        var saveService = new FakeTimetableSaveService();
        var session = new TimetableWorkspaceSession(_validator, saveService, dataStore);

        var baseline = new TimetableDocument { Version = TimetableDocument.CurrentVersion };
        var ws = session.GetOrCreateWorkspace(Year, Cycle, baseline, revision: 1, generationId: "gen-1");

        // Apply a change on Timetable page (Teacher tab)
        var span = TimetableSpan.Create("الثلاثاء", DayPeriod.Morning, "H1", 2);
        var act = new TimetableActivity("act-switch", "T-Alpha", PhysicsSubject, "1BAC-2", RoomIdentity.Create("Lab-1"), span);
        ws.ApplyChangeSet(TimetableChangeSet.AddLesson(act));

        // 1. Simulate Tab switch to Students Tab: query class projection
        var sameWorkspaceTab2 = session.GetOrCreateWorkspace(Year, Cycle, baseline, revision: 1, generationId: "gen-1");
        Assert.Same(ws, sameWorkspaceTab2);
        var classLessons = sameWorkspaceTab2.GetClassLessons("1BAC-2");
        Assert.Single(classLessons);
        Assert.Equal("act-switch", classLessons[0].Id);

        // 2. Simulate Tab switch to Rooms Tab: query room projection
        var sameWorkspaceTab3 = session.GetOrCreateWorkspace(Year, Cycle, baseline, revision: 1, generationId: "gen-1");
        Assert.Same(ws, sameWorkspaceTab3);
        var roomLessons = sameWorkspaceTab3.GetRoomLessons("Lab-1");
        Assert.Single(roomLessons);

        // 3. Simulate Navigation to Redistribution Page: shared workspace retains working draft
        var redistributionWorkspace = session.GetOrCreateWorkspace(Year, Cycle, baseline, revision: 1, generationId: "gen-1");
        Assert.Same(ws, redistributionWorkspace);
        Assert.True(redistributionWorkspace.IsDirty);
        Assert.Single(redistributionWorkspace.DraftDocument.Activities);

        // 4. Return to Timetable Page: still dirty and retains exact state
        var returnedWorkspace = session.GetOrCreateWorkspace(Year, Cycle, baseline, revision: 1, generationId: "gen-1");
        Assert.Same(ws, returnedWorkspace);
        Assert.True(returnedWorkspace.IsDirty);
        Assert.Equal("act-switch", returnedWorkspace.DraftDocument.Activities[0].Id);
    }

    [Fact]
    public void UndoRestoresExactPreviousDocumentAndPendingGradeIntentState()
    {
        var span1 = TimetableSpan.Create("الاثنين", DayPeriod.Morning, "H1", 2);
        var baseAct = new TimetableActivity("base-1", "T1", MathSubject, "2BAC-1", RoomIdentity.Create("R1"), span1);
        var baseline = new TimetableDocument
        {
            Version = TimetableDocument.CurrentVersion,
            Activities = [baseAct]
        };

        var ws = CreateWorkspace(baseline);
        Assert.False(ws.CanUndo);

        // Apply a redistribution edit that adds a grade sync intent
        var span2 = TimetableSpan.Create("الاثنين", DayPeriod.Afternoon, "H1", 2);
        var newAct = new TimetableActivity("new-2", "T2", MathSubject, "2BAC-1", RoomIdentity.Create("R2"), span2);
        var gradeIntent = TimetableGradeSyncIntent.Create("2BAC-1", "MATH", "T1", "T2", [1, 2], recordsCount: 35);

        var changeSet = new TimetableChangeSet(
            kind: TimetableOperationKind.RedistributionBatch,
            resourceLabel: "2BAC-1",
            description: "Redistribute 2BAC-1 Math from T1 to T2",
            activitiesToAdd: [newAct],
            gradeSyncIntentsToAdd: [gradeIntent]);

        ws.ApplyChangeSet(changeSet);

        Assert.Equal(2, ws.DraftDocument.Activities.Count);
        Assert.Single(ws.GradeSyncIntents);
        Assert.True(ws.CanUndo);

        // Undo
        bool undoSuccess = ws.Undo();
        Assert.True(undoSuccess);

        // Draft document should be restored to exact baseline state
        Assert.Single(ws.DraftDocument.Activities);
        Assert.Equal("base-1", ws.DraftDocument.Activities[0].Id);

        // Grade sync intent should be removed
        Assert.Empty(ws.GradeSyncIntents);

        // Dirty flag should return to false since we are back at baseline
        Assert.False(ws.IsDirty);
        Assert.False(ws.CanUndo);
        Assert.True(ws.CanRedo);
    }

    [Fact]
    public void RedoReappliesStateAndNewEditInvalidatesRedo()
    {
        var ws = CreateWorkspace();
        var span1 = TimetableSpan.Create("الاثنين", DayPeriod.Morning, "H1", 2);
        var act1 = new TimetableActivity("act-1", "T1", MathSubject, "2BAC-1", RoomIdentity.Create("R1"), span1);

        ws.ApplyChangeSet(TimetableChangeSet.AddLesson(act1));
        Assert.Single(ws.DraftDocument.Activities);

        // Undo
        ws.Undo();
        Assert.Empty(ws.DraftDocument.Activities);
        Assert.True(ws.CanRedo);

        // Redo reapplies state
        bool redoSuccess = ws.Redo();
        Assert.True(redoSuccess);
        Assert.Single(ws.DraftDocument.Activities);
        Assert.Equal("act-1", ws.DraftDocument.Activities[0].Id);
        Assert.False(ws.CanRedo);
        Assert.True(ws.CanUndo);

        // Undo again
        ws.Undo();
        Assert.True(ws.CanRedo);

        // Apply a new edit: must invalidate Redo stack!
        var span2 = TimetableSpan.Create("الأربعاء", DayPeriod.Morning, "H1", 2);
        var act2 = new TimetableActivity("act-2", "T2", PhysicsSubject, "1BAC-1", RoomIdentity.Create("R2"), span2);
        ws.ApplyChangeSet(TimetableChangeSet.AddLesson(act2));

        Assert.False(ws.CanRedo);
        Assert.Single(ws.DraftDocument.Activities);
        Assert.Equal("act-2", ws.DraftDocument.Activities[0].Id);
    }

    [Fact]
    public void RejectedCandidateLeavesDraftAndUndoStackCompletelyUnmutated()
    {
        var span1 = TimetableSpan.Create("الاثنين", DayPeriod.Morning, "H1", 2);
        var baseAct = new TimetableActivity("act-1", "T1", MathSubject, "2BAC-1", RoomIdentity.Create("R1"), span1);
        var baseline = new TimetableDocument
        {
            Version = TimetableDocument.CurrentVersion,
            Activities = [baseAct]
        };

        var ws = CreateWorkspace(baseline);
        Assert.False(ws.IsDirty);
        Assert.False(ws.CanUndo);

        // Propose a change that creates a direct teacher double booking (T1 already busy on Monday morning H1)
        var collidingAct = new TimetableActivity("act-bad", "T1", PhysicsSubject, "1BAC-1", RoomIdentity.Create("R2"), span1);
        var badChangeSet = TimetableChangeSet.AddLesson(collidingAct);

        var result = ws.ApplyChangeSet(badChangeSet);

        // Must reject without mutating draft or history
        Assert.False(result.Success);
        Assert.False(result.ValidationResult.IsValid);
        Assert.True(result.ValidationResult.HasBlockingViolations);

        Assert.Single(ws.DraftDocument.Activities);
        Assert.Equal("act-1", ws.DraftDocument.Activities[0].Id);
        Assert.False(ws.IsDirty);
        Assert.False(ws.CanUndo);
        Assert.False(ws.CanRedo);
        Assert.Empty(ws.PendingOperations);
    }

    [Fact]
    public void CancelChangesRestoresBaselineDocumentResetsDirtyFlagAndClearsPendingOperationsAndIntents()
    {
        var span1 = TimetableSpan.Create("الاثنين", DayPeriod.Morning, "H1", 2);
        var baseAct = new TimetableActivity("act-1", "T1", MathSubject, "2BAC-1", RoomIdentity.Create("R1"), span1);
        var baseline = new TimetableDocument
        {
            Version = TimetableDocument.CurrentVersion,
            Activities = [baseAct]
        };

        var ws = CreateWorkspace(baseline);

        // Add an activity
        var span2 = TimetableSpan.Create("الثلاثاء", DayPeriod.Morning, "H1", 2);
        var act2 = new TimetableActivity("act-2", "T2", PhysicsSubject, "1BAC-1", RoomIdentity.Create("R2"), span2);
        ws.ApplyChangeSet(TimetableChangeSet.AddLesson(act2));

        // Record a grade sync intent
        ws.RecordGradeSyncIntent(TimetableGradeSyncIntent.Create("1BAC-1", "PHYS", "T1", "T2", [1], 25));

        Assert.True(ws.IsDirty);
        Assert.Equal(2, ws.DraftDocument.Activities.Count);
        Assert.Single(ws.GradeSyncIntents);
        Assert.Equal(2, ws.PendingOperations.Count); // 1 lesson + 1 grade intent

        // Cancel changes
        ws.CancelChanges();

        Assert.False(ws.IsDirty);
        Assert.Single(ws.DraftDocument.Activities);
        Assert.Equal("act-1", ws.DraftDocument.Activities[0].Id);
        Assert.Empty(ws.GradeSyncIntents);
        Assert.Empty(ws.PendingOperations);
        Assert.False(ws.CanUndo);
        Assert.False(ws.CanRedo);
    }

    [Fact]
    public async Task SaveSuccessUpdatesBaselineClearsUndoStackTransfersPendingToCommittedAndMarksClean()
    {
        var ws = CreateWorkspace();
        var span = TimetableSpan.Create("الاثنين", DayPeriod.Morning, "H1", 2);
        var act = new TimetableActivity("act-save", "T1", MathSubject, "2BAC-1", RoomIdentity.Create("R1"), span);
        ws.ApplyChangeSet(TimetableChangeSet.AddLesson(act));

        Assert.True(ws.IsDirty);
        Assert.True(ws.CanUndo);
        Assert.Single(ws.PendingOperations);
        Assert.Empty(ws.CommittedOperations);

        var saveService = new FakeTimetableSaveService
        {
            ResultToReturn = TimetableSaveResult.Saved(revision: 5, generationId: "gen-new-5")
        };

        var saveResult = await ws.SaveAsync(saveService);

        Assert.True(saveResult.Success);
        Assert.Equal(5, ws.CurrentRevision);
        Assert.Equal("gen-new-5", ws.CurrentGenerationId);
        Assert.False(ws.IsDirty);
        Assert.False(ws.CanUndo); // Undo stack cleared at save checkpoint
        Assert.False(ws.CanRedo);
        Assert.Empty(ws.PendingOperations);
        Assert.Single(ws.CommittedOperations);
        Assert.Single(ws.BaselineDocument.Activities);
        Assert.Equal("act-save", ws.BaselineDocument.Activities[0].Id);
    }

    [Fact]
    public async Task SaveFailurePreservesWorkingDraftUndoStackAndDirtyState()
    {
        var ws = CreateWorkspace();
        var span = TimetableSpan.Create("الاثنين", DayPeriod.Morning, "H1", 2);
        var act = new TimetableActivity("act-save", "T1", MathSubject, "2BAC-1", RoomIdentity.Create("R1"), span);
        ws.ApplyChangeSet(TimetableChangeSet.AddLesson(act));

        var saveService = new FakeTimetableSaveService
        {
            ResultToReturn = TimetableSaveResult.ConcurrencyConflict("Revision mismatch.")
        };

        var saveResult = await ws.SaveAsync(saveService);

        Assert.False(saveResult.Success);
        Assert.Equal(TimetableSaveStatus.ConcurrencyConflict, saveResult.Status);

        // Draft and history preserved intact
        Assert.True(ws.IsDirty);
        Assert.True(ws.CanUndo);
        Assert.Single(ws.PendingOperations);
        Assert.Empty(ws.CommittedOperations);
        Assert.Single(ws.DraftDocument.Activities);
        Assert.Empty(ws.BaselineDocument.Activities);
    }

    [Fact]
    public void StableResourceBindingSelectingAnotherTeacherDoesNotCrossContaminateCommands()
    {
        var spanA = TimetableSpan.Create("الاثنين", DayPeriod.Morning, "H1", 2);
        var actA = new TimetableActivity("act-A", "Teacher-A", MathSubject, "2BAC-1", RoomIdentity.Create("R1"), spanA);

        var spanB = TimetableSpan.Create("الاثنين", DayPeriod.Morning, "H3", 2);
        var actB = new TimetableActivity("act-B", "Teacher-B", PhysicsSubject, "1BAC-1", RoomIdentity.Create("R2"), spanB);

        var baseline = new TimetableDocument
        {
            Version = TimetableDocument.CurrentVersion,
            Activities = [actA, actB]
        };

        var ws = CreateWorkspace(baseline);

        // Command is prepared explicitly for Teacher-A (e.g. moving actA to Tuesday)
        var newSpanA = TimetableSpan.Create("الثلاثاء", DayPeriod.Morning, "H1", 2);
        var updatedActA = actA.WithSpan(newSpanA);
        var commandForTeacherA = TimetableChangeSet.MoveLesson(actA, updatedActA);

        // In the UI, the active/selected teacher is switched to Teacher-B
        string uiSelectedTeacher = "Teacher-B";
        Assert.Equal("Teacher-B", uiSelectedTeacher);

        // Execute command targeting Teacher-A
        ws.ApplyChangeSet(commandForTeacherA);

        // Teacher-A's lesson was moved
        var teacherALessons = ws.GetTeacherLessons("Teacher-A");
        Assert.Single(teacherALessons);
        Assert.Equal("الثلاثاء", teacherALessons[0].Span.Day);

        // Teacher-B's lessons were NOT modified or cross-contaminated
        var teacherBLessons = ws.GetTeacherLessons("Teacher-B");
        Assert.Single(teacherBLessons);
        Assert.Equal("الاثنين", teacherBLessons[0].Span.Day);
        Assert.Equal("H3", teacherBLessons[0].Span.StartSlot);
    }

    [Fact]
    public async Task DirtyNavigationGuardSaveChoice()
    {
        var saveService = new FakeTimetableSaveService
        {
            ResultToReturn = TimetableSaveResult.Saved(2, "gen-2")
        };
        var session = new TimetableWorkspaceSession(_validator, saveService, new FakeTimetableDataStore());
        var ws = session.GetOrCreateWorkspace(Year, Cycle, new TimetableDocument(), 1, "gen-1");

        // Mutate draft to make it dirty
        var span = TimetableSpan.Create("الاثنين", DayPeriod.Morning, "H1", 2);
        ws.ApplyChangeSet(TimetableChangeSet.AddLesson(new TimetableActivity("act-1", "T1", MathSubject, "C1", RoomIdentity.Create("R1"), span)));
        Assert.True(session.IsDirty);

        // 1. Save choice with successful save allows navigation
        bool canLeaveSuccess = await session.HandleExitAsync(() => Task.FromResult(WorkspaceExitChoice.Save));
        Assert.True(canLeaveSuccess);
        Assert.False(session.IsDirty);

        // 2. Save choice with failing save aborts navigation
        ws.ApplyChangeSet(TimetableChangeSet.AddLesson(new TimetableActivity("act-2", "T2", PhysicsSubject, "C2", RoomIdentity.Create("R2"), span)));
        Assert.True(session.IsDirty);

        saveService.ResultToReturn = TimetableSaveResult.ConcurrencyConflict("Stale");
        bool canLeaveFailure = await session.HandleExitAsync(() => Task.FromResult(WorkspaceExitChoice.Save));
        Assert.False(canLeaveFailure); // Navigation aborted!
        Assert.True(session.IsDirty); // Work preserved!
    }

    [Fact]
    public async Task DirtyNavigationGuardDiscardChoice()
    {
        var saveService = new FakeTimetableSaveService();
        var session = new TimetableWorkspaceSession(_validator, saveService, new FakeTimetableDataStore());
        var ws = session.GetOrCreateWorkspace(Year, Cycle, new TimetableDocument(), 1, "gen-1");

        var span = TimetableSpan.Create("الاثنين", DayPeriod.Morning, "H1", 2);
        ws.ApplyChangeSet(TimetableChangeSet.AddLesson(new TimetableActivity("act-1", "T1", MathSubject, "C1", RoomIdentity.Create("R1"), span)));
        Assert.True(session.IsDirty);

        // Discard cancels changes and allows navigation
        bool canLeave = await session.HandleExitAsync(() => Task.FromResult(WorkspaceExitChoice.Discard));
        Assert.True(canLeave);
        Assert.False(session.IsDirty);
        Assert.Empty(ws.DraftDocument.Activities);
    }

    [Fact]
    public async Task DirtyNavigationGuardStayChoice()
    {
        var saveService = new FakeTimetableSaveService();
        var session = new TimetableWorkspaceSession(_validator, saveService, new FakeTimetableDataStore());
        var ws = session.GetOrCreateWorkspace(Year, Cycle, new TimetableDocument(), 1, "gen-1");

        var span = TimetableSpan.Create("الاثنين", DayPeriod.Morning, "H1", 2);
        ws.ApplyChangeSet(TimetableChangeSet.AddLesson(new TimetableActivity("act-1", "T1", MathSubject, "C1", RoomIdentity.Create("R1"), span)));
        Assert.True(session.IsDirty);

        // Stay aborts navigation and retains draft
        bool canLeave = await session.HandleExitAsync(() => Task.FromResult(WorkspaceExitChoice.Stay));
        Assert.False(canLeave);
        Assert.True(session.IsDirty);
        Assert.Single(ws.DraftDocument.Activities);
    }

    [Fact]
    public async Task CleanWorkspaceAllowsExitWithoutPrompt()
    {
        var saveService = new FakeTimetableSaveService();
        var session = new TimetableWorkspaceSession(_validator, saveService, new FakeTimetableDataStore());
        session.GetOrCreateWorkspace(Year, Cycle, new TimetableDocument(), 1, "gen-1");

        bool promptCalled = false;
        bool canLeave = await session.HandleExitAsync(() =>
        {
            promptCalled = true;
            return Task.FromResult(WorkspaceExitChoice.Stay);
        });

        Assert.True(canLeave);
        Assert.False(promptCalled);
    }

    [Fact]
    public void IsInternalDestinationIdentifiesTimetablePages()
    {
        var session = new TimetableWorkspaceSession(_validator, new FakeTimetableSaveService(), new FakeTimetableDataStore());

        Assert.True(session.IsInternalDestination("timetable"));
        Assert.True(session.IsInternalDestination("timetable-teachers"));
        Assert.True(session.IsInternalDestination("timetable-students"));
        Assert.True(session.IsInternalDestination("timetable-rooms"));
        Assert.True(session.IsInternalDestination("timetable-redistribution"));
        Assert.True(session.IsInternalDestination("redistribution"));

        Assert.False(session.IsInternalDestination("students-list"));
        Assert.False(session.IsInternalDestination("settings-imports"));
        Assert.False(session.IsInternalDestination("grades-sheets"));
        Assert.False(session.IsInternalDestination(null));
        Assert.False(session.IsInternalDestination(""));
    }

    [Fact]
    public async Task ExternalModificationWhileSavingOrOnReadErrorNeverFaultsOrLeaksRawMessage()
    {
        var pendingSave = new BlockingTimetableSaveService();
        var failingStore = new FailingListTimetableDataStore();
        var session = new TimetableWorkspaceSession(_validator, pendingSave, failingStore);
        ITimetableWorkspace ws = session.GetOrCreateWorkspace(Year, Cycle, new TimetableDocument(), 1, "gen-1");

        // 1. When ListByYearAsync throws IOException, diagnostic uses clean Arabic without raw exception message
        await session.NotifyExternalModificationAsync(Year, CycleCodes.Collegial);
        TimetableValidationDiagnostic diag = Assert.Single(ws.OtherCycles.IncompleteCheckDiagnostics);
        Assert.Equal("OTHER_CYCLE_REFRESH_FAILED", diag.Code);
        Assert.Equal("تعذر التحقق من جداول الأسلاك الأخرى بسبب خطأ في القراءة.", diag.Message);
        Assert.DoesNotContain("raw-disk-io-error", diag.Message, StringComparison.OrdinalIgnoreCase);

        // 2. While workspace IsSaving is true, NotifyExternalModificationAsync does not throw InvalidOperationException
        failingStore.ThrowOnList = false;
        Task<TimetableSaveResult> inFlight = ws.SaveAsync(pendingSave);
        Assert.True(ws.IsSaving);

        await session.NotifyExternalModificationAsync(Year, CycleCodes.Collegial);

        pendingSave.Completion.SetResult(TimetableSaveResult.Saved(2, "gen-1"));
        await inFlight;
    }

    [Fact]
    public void ChangeReportRecordsCommittedAndPendingOperationsWithSlotsAndResources()
    {
        var ws = CreateWorkspace();
        var span = TimetableSpan.Create("الخميس", DayPeriod.Afternoon, "H1", 2);
        var act = new TimetableActivity("act-rep", "T-Report", MathSubject, "TCSF-1", RoomIdentity.Create("R-10"), span);

        ws.ApplyChangeSet(TimetableChangeSet.AddLesson(act));

        var reports = ws.GetChangeReport();
        Assert.Single(reports);

        var report = reports[0];
        Assert.Equal(TimetableChangeState.Pending, report.State);
        Assert.Equal(TimetableOperationKind.AddLesson, report.OperationKind);
        Assert.Equal("الخميس", report.Day);
        Assert.Equal(DayPeriod.Afternoon, report.Period);
        Assert.Contains("H1", report.SlotSummary);
        Assert.Equal("T-Report", report.ResourceLabel);
    }

    [Theory]
    [InlineData(ViolationSeverity.Warning)]
    [InlineData(ViolationSeverity.Blocking)]
    public void MovePreviewMatchesFullValidationWithAliasesGroupsAndUnrelatedPendingWarnings(ViolationSeverity gapSeverity)
    {
        TimetableActivity Lesson(string id, string key, int teacherId, string students, string room, string day, string slot) =>
            new(id, key, MathSubject, students, RoomIdentity.Create(room), TimetableSpan.Create(day, DayPeriod.Morning, slot),
                teacher: new TeacherIdentity(key, teacherId, key));
        var source = Lesson("source", "T1", 1, "C1:G1", "R1", TimetableDays.Monday, "H2");
        var baseline = new TimetableDocument
        {
            Activities = [source,
                Lesson("alias", "T1-alias", 1, "C2", "R2", TimetableDays.Monday, "H4"),
                new TimetableActivity("case-alias", "t1", MathSubject, "C2-alias", RoomIdentity.Create("R3"),
                    TimetableSpan.Create(TimetableDays.Wednesday, DayPeriod.Morning, "H4")),
                Lesson("whole-class", "T2", 2, "C1", "R2", TimetableDays.Tuesday, "H1"),
                Lesson("parallel-group", "T3", 3, "C1:G2", "R3", TimetableDays.Tuesday, "H3"),
                Lesson("room-start", "T4", 4, "C3", "R1", TimetableDays.Wednesday, "H1"),
                Lesson("gap-filler", "T4", 4, "C3", "R2", TimetableDays.Wednesday, "H2"),
                Lesson("room-end", "T4", 4, "C3", "R1", TimetableDays.Wednesday, "H3")],
        };
        var policy = new TimetableValidationPolicy(internalGapSeverity: gapSeverity);
        var workspace = new TimetableWorkspace(_validator, Year, Cycle);
        workspace.Initialize(baseline, 1, "generation", policy);
        Assert.True(workspace.AddLesson(Lesson("pending", "T5", 5, "C4", "R1", TimetableDays.Wednesday, "H1")).Success);

        foreach (string day in TimetableDays.StandardDays)
        {
            foreach (DayPeriod period in new[] { DayPeriod.Morning, DayPeriod.Afternoon })
            {
                foreach (string slot in new[] { "H1", "H2", "H3", "H4" })
                {
                    var candidate = workspace.DraftDocument.Clone();
                    candidate.Activities = candidate.Activities.Select(activity => activity.Id == source.Id
                        ? source.WithSpan(TimetableSpan.Create(day, period, slot)) : activity).ToArray();
                    var expected = _validator.Validate(candidate, baseline, policy: policy);
                    var preview = workspace.PreviewMove(source, day, period, slot);
                    Assert.Equal(expected.IsValid, preview.IsAllowed);
                    Assert.Equal(expected.Violations.Select(v => (v.Fingerprint, v.Severity, v.IsBaseline, v.IsWorsened)).OrderBy(v => v.Fingerprint),
                        preview.Violations.Select(v => (v.Fingerprint, v.Severity, v.IsBaseline, v.IsWorsened)).OrderBy(v => v.Fingerprint));
                }
            }
        }
    }

    private sealed class FakeTimetableSaveService : ITimetableSaveService
    {
        public TimetableSaveResult ResultToReturn { get; set; } = TimetableSaveResult.Saved(1, "gen-1");
        public TimetableSaveRequest? LastRequest { get; private set; }

        public Task<TimetableSaveResult> SaveAsync(TimetableSaveRequest request, CancellationToken ct = default)
        {
            LastRequest = request;
            return Task.FromResult(ResultToReturn);
        }
    }

    private sealed class FakeTimetableDataStore : ITimetableDataStore
    {
        private readonly Dictionary<(string, string), TimetableDataRow> _rows = new();

        public Task<TimetableDataRow?> GetAsync(string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            _rows.TryGetValue((schoolYear, cycleCode), out var row);
            return Task.FromResult(row);
        }

        public Task<IReadOnlyList<TimetableDataRow>> ListByYearAsync(string schoolYear, CancellationToken ct = default)
        {
            var list = _rows.Values.Where(r => r.SchoolYear == schoolYear).ToList();
            return Task.FromResult<IReadOnlyList<TimetableDataRow>>(list);
        }

        public Task UpsertAsync(string schoolYear, string cycleCode, string json, CancellationToken ct = default)
        {
            _rows[(schoolYear, cycleCode)] = new TimetableDataRow
            {
                SchoolYear = schoolYear,
                CycleCode = cycleCode,
                DataJson = json,
                Revision = 1,
                GenerationId = Guid.NewGuid().ToString("N"),
                UpdatedAt = DateTime.UtcNow
            };
            return Task.CompletedTask;
        }

        public Task UpsertAsync(string schoolYear, string cycleCode, string json, int? expectedRevision, string? expectedGenerationId = null, string? policyJson = null, string? newGenerationId = null, CancellationToken ct = default)
        {
            return UpsertAsync(schoolYear, cycleCode, json, ct);
        }

        public Task DeleteAsync(string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            _rows.Remove((schoolYear, cycleCode));
            return Task.CompletedTask;
        }
    }

    private sealed class BlockingTimetableSaveService : ITimetableSaveService
    {
        public TaskCompletionSource<TimetableSaveResult> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<TimetableSaveResult> SaveAsync(TimetableSaveRequest request, CancellationToken ct = default) => Completion.Task;
    }

    private sealed class FailingListTimetableDataStore : ITimetableDataStore
    {
        public bool ThrowOnList { get; set; } = true;

        public Task<TimetableDataRow?> GetAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<TimetableDataRow?>(null);

        public Task<IReadOnlyList<TimetableDataRow>> ListByYearAsync(string schoolYear, CancellationToken ct = default) =>
            ThrowOnList
                ? throw new System.IO.IOException("raw-disk-io-error")
                : Task.FromResult<IReadOnlyList<TimetableDataRow>>([]);

        public Task UpsertAsync(string schoolYear, string cycleCode, string json, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task DeleteAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.CompletedTask;
    }
}
