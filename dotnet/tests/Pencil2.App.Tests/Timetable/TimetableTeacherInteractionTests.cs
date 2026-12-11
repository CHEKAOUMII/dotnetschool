using Pencil2.App.Services;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.App.Timetable;
using Pencil2.Application.Timetable;
using Xunit;

namespace Pencil2.App.Tests.Timetable;

public sealed class TimetableTeacherInteractionTests
{
    [Fact]
    public void EditingRoomPreservesMappedGroupsAndSourceIdentity()
    {
        var activity = new TimetableActivity("mapped", "T1",
            new SubjectIdentity("MATH", "Math"), "source:G1 + other:G2", RoomIdentity.Create("R1"),
            TimetableSpan.Create(TimetableDays.Monday, DayPeriod.Morning, "H1", 1),
            studentGroups: [new StudentGroupReference("CANONICAL", "G1", "source:G1"),
                new StudentGroupReference("SECOND", "G2", "other:G2")],
            sourceMetadata: ActivitySourceMetadata.FromFet("joint-12", null));
        var workspace = new TimetableWorkspace(new TimetableValidator(), "2026/2027", "qualifiant");
        workspace.Initialize(new TimetableDocument { Activities = [activity] }, 1, "generation");
        var editor = new TimetableTeacherEditViewModel(workspace, "T1", existingActivity: activity);
        editor.IsNewRoom = true;
        editor.NewRoomLabel = "R2";

        editor.SaveCommand.Execute(null);

        Assert.Empty(editor.ValidationErrors);
        TimetableActivity saved = Assert.Single(workspace.DraftDocument.Activities);
        Assert.Equal(activity.StudentGroups, saved.StudentGroups);
        Assert.Equal("joint-12", saved.SourceMetadata.SourceActivityId);
        Assert.Equal("R2", saved.Room.OriginalLabel);
    }

    [Fact]
    public void MovingContinuationPreviewsWithoutMutationAndCommitsOneUndoUnit()
    {
        TimetableWorkspace workspace = CreateWorkspace();
        using TimetableTeacherTabViewModel tab = new(workspace, canWrite: true);
        tab.SelectedTeacher = workspace.DraftDocument.ResolveTeacher("T1");
        tab.IsEditMode = true;
        tab.SelectCell(tab.GetCell(TimetableDays.Monday, DayPeriod.Morning, "H2")!);
        Assert.True(tab.StartMoveCommand.CanExecute(null));
        tab.StartMoveCommand.Execute(null);

        Assert.True(tab.HoverMoveTarget(TimetableDays.Tuesday, DayPeriod.Morning, "H2")?.IsAllowed);
        Assert.False(workspace.IsDirty);
        Assert.Equal(TimetableDays.Monday, workspace.GetTeacherLessons("T1")[0].Span.Day);
        Assert.True(tab.ConfirmMoveCommand.CanExecute(null));
        tab.ConfirmMoveCommand.Execute(null);

        Assert.False(tab.IsMoving);
        Assert.Equal("H2", workspace.GetTeacherLessons("T1")[0].Span.StartSlot);
        Assert.Equal(2, workspace.GetTeacherLessons("T1")[0].Span.Duration);
        Assert.Single(workspace.PendingOperations);
        Assert.True(workspace.Undo());
        Assert.Equal(TimetableDays.Monday, workspace.GetTeacherLessons("T1")[0].Span.Day);
    }

    [Fact]
    public void InvalidMoveAndCancelledPreviewRetainTheDraft()
    {
        TimetableWorkspace workspace = CreateWorkspace();
        using TimetableTeacherTabViewModel tab = new(workspace, canWrite: true);
        tab.SelectedTeacher = workspace.DraftDocument.ResolveTeacher("T1");
        tab.IsEditMode = true;
        tab.StartMove(tab.GetCell(TimetableDays.Monday, DayPeriod.Morning, "H1")!);
        Assert.False(tab.HoverMoveTarget(TimetableDays.Tuesday, DayPeriod.Morning, "H4")?.IsAllowed);
        Assert.False(tab.ConfirmMoveCommand.CanExecute(null));
        tab.CancelMoveCommand.Execute(null);
        Assert.False(tab.IsMoving);
        Assert.False(workspace.IsDirty);
        Assert.Empty(workspace.PendingOperations);
    }

    [Fact]
    public void RepeatedHoverOverTheSameSlotRaisesNoFurtherChanges()
    {
        TimetableWorkspace workspace = CreateWorkspace();
        using TimetableTeacherTabViewModel tab = new(workspace, canWrite: true) { IsEditMode = true };
        tab.StartDrag(workspace.GetTeacherLessons("T1")[0]);
        TimetableMovePreviewResult first = tab.HoverMoveTarget(TimetableDays.Tuesday, DayPeriod.Morning, "H4")!;
        List<string?> changes = [];
        tab.PropertyChanged += (_, e) => changes.Add(e.PropertyName);

        TimetableMovePreviewResult second = tab.HoverMoveTarget(TimetableDays.Tuesday, DayPeriod.Morning, "H4")!;

        Assert.Same(first, second);
        Assert.Empty(changes);
    }

    [Fact]
    public void RejectedDragKeepsItsReasonAfterNativeCleanupWithoutChangingTheDraft()
    {
        TimetableWorkspace workspace = CreateWorkspace();
        using TimetableTeacherTabViewModel tab = new(workspace, canWrite: true) { IsEditMode = true };
        TimetableActivity source = workspace.GetTeacherLessons("T1")[0];
        tab.StartDrag(source);
        TimetableMovePreviewResult preview = tab.HoverMoveTarget(TimetableDays.Tuesday, DayPeriod.Morning, "H4")!;
        Assert.False(preview.IsAllowed);

        tab.RecordDragRelease();
        tab.LeaveDragTarget();
        tab.FinishDrag();

        Assert.True(tab.HasDragRejection);
        Assert.Contains(preview.ErrorMessage!, tab.DragRejectionMessage);
        Assert.False(tab.IsDragging);
        Assert.False(tab.IsMoving);
        Assert.All(tab.GridCells, cell => Assert.Null(cell.CanAcceptMove));
        Assert.False(workspace.IsDirty);
        Assert.Empty(workspace.PendingOperations);
        Assert.Equal(source.Span, workspace.GetTeacherLessons("T1")[0].Span);

        tab.StartDrag(source);
        Assert.False(tab.HasDragRejection);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CancelledDragDoesNotShowTheLastHoveredRejection(bool escapePressed)
    {
        TimetableWorkspace workspace = CreateWorkspace();
        using TimetableTeacherTabViewModel tab = new(workspace, canWrite: true) { IsEditMode = true };
        tab.StartDrag(workspace.GetTeacherLessons("T1")[0]);
        Assert.False(tab.HoverMoveTarget(TimetableDays.Tuesday, DayPeriod.Morning, "H4")!.IsAllowed);

        if (escapePressed)
        {
            tab.CancelMove();
        }
        else
        {
            tab.LeaveDragTarget();
            tab.RecordDragRelease();
        }
        tab.FinishDrag();

        Assert.False(tab.HasDragRejection);
        Assert.Null(tab.DragRejectionMessage);
        Assert.False(tab.IsMoving);
        Assert.False(workspace.IsDirty);
    }

    [Fact]
    public void ReadOnlyTeacherTabCannotEnterEditModeOrChangeLessons()
    {
        TimetableWorkspace workspace = CreateWorkspace();
        using TimetableTeacherTabViewModel tab = new(workspace, canWrite: false);
        tab.IsEditMode = true;
        tab.SelectCell(Assert.IsType<TimetableGridCellViewModel>(tab.GetCell(TimetableDays.Monday, DayPeriod.Morning, "H1")));

        Assert.False(tab.IsEditMode);
        Assert.False(tab.ToggleEditModeCommand.CanExecute(null));
        Assert.False(tab.OpenAddLessonCommand.CanExecute(null));
        Assert.False(tab.ClearSelectedLessonsCommand.CanExecute(null));
        Assert.False(tab.DeleteLesson(workspace.DraftDocument.Activities[0]));
        Assert.False(workspace.IsDirty);
        Assert.Equal(2, workspace.DraftDocument.Activities.Count);
    }

    [Fact]
    public void ClearingSelectedContinuationRemovesWholeActivityAndUndoRestoresIt()
    {
        TimetableWorkspace workspace = CreateWorkspace();
        using TimetableTeacherTabViewModel tab = new(workspace, canWrite: true);
        tab.SelectedTeacher = workspace.DraftDocument.ResolveTeacher("T1");
        tab.IsEditMode = true;
        Assert.False(tab.CanClearSelectedLessons);

        TimetableGridCellViewModel continuation = Assert.IsType<TimetableGridCellViewModel>(
            tab.GetCell(TimetableDays.Monday, DayPeriod.Morning, "H2"));
        tab.SelectCell(continuation);
        Assert.True(tab.ClearSelectedLessonsCommand.CanExecute(null));
        tab.ClearSelectedLessonsCommand.Execute(null);

        Assert.Empty(workspace.GetTeacherLessons("T1"));
        Assert.Single(workspace.GetTeacherLessons("T2"));
        Assert.False(tab.CanClearSelectedLessons);
        Assert.False(tab.ClearSelectedLessonsCommand.CanExecute(null));
        Assert.True(workspace.Undo());
        Assert.Equal(2, Assert.Single(workspace.GetTeacherLessons("T1")).Span.Duration);
        Assert.NotNull(continuation.Lesson);
    }

    [Fact]
    public void DialogAddAndEditUseTheSelectedTeacherAndRefreshTheLiveGrid()
    {
        TimetableWorkspace workspace = CreateWorkspace();
        using TimetableTeacherTabViewModel tab = new(workspace, canWrite: true);
        tab.SelectedTeacher = workspace.DraftDocument.ResolveTeacher("T2");
        tab.IsEditMode = true;
        tab.DialogOpener = editor =>
        {
            editor.CustomSubjectName = "Physics";
            editor.CustomStudentsLabel = "C2";
            editor.SelectedRoom = "R2";
            editor.SaveCommand.Execute(null);
            Assert.Empty(editor.ValidationErrors);
            return true;
        };
        TimetableGridCellViewModel target = Assert.IsType<TimetableGridCellViewModel>(
            tab.GetCell(TimetableDays.Tuesday, DayPeriod.Morning, "H1"));

        Assert.True(tab.OpenAddLessonDialog(target));
        TimetableActivity added = Assert.Single(workspace.GetTeacherLessons("T2"), a => a.Span.Day == TimetableDays.Tuesday);
        Assert.Equal("Physics", target.Lesson?.Subject.SubjectName);
        tab.DialogOpener = editor =>
        {
            editor.IsNewRoom = true;
            editor.NewRoomLabel = "R3";
            editor.SaveCommand.Execute(null);
            Assert.Empty(editor.ValidationErrors);
            return true;
        };

        Assert.True(tab.OpenEditLessonDialog(added));
        Assert.Equal("R3", target.Lesson?.Room.OriginalLabel);
        Assert.Equal("R1", Assert.Single(workspace.GetTeacherLessons("T1")).Room.OriginalLabel);
        Assert.True(workspace.IsDirty);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RoomCheckToggleRevalidatesPendingMoveAcrossItsWholeDuration(bool bookingInOtherCycle)
    {
        var source = new TimetableActivity("moving", "T1", new SubjectIdentity("MATH", "Math"),
            "C1", RoomIdentity.Create("R1"),
            TimetableSpan.Create(TimetableDays.Monday, DayPeriod.Morning, "H1", 2),
            teacher: new TeacherIdentity("T1", 1, "Teacher 1"));
        var booking = new TimetableActivity("booking", "T2", source.Subject, "C2", source.Room,
            TimetableSpan.Create(TimetableDays.Tuesday, DayPeriod.Morning, "H3", 1),
            teacher: new TeacherIdentity("T2", 2, "Teacher 2"));
        var document = new TimetableDocument { Activities = bookingInOtherCycle ? [source] : [source, booking] };
        OtherCycleOccupancy otherCycles = bookingInOtherCycle
            ? OtherCycleOccupancy.FromDocuments([("COLLEGIAL", new TimetableDocument { Activities = [booking] })])
            : OtherCycleOccupancy.Empty;
        TimetableWorkspace workspace = new(new TimetableValidator(), "2026/2027", "QUALIFIANT");
        workspace.Initialize(document, 1, "generation", otherCycles: otherCycles);
        using TimetableTeacherTabViewModel tab = new(workspace, canWrite: true) { IsEditMode = true };
        tab.StartMove(source);
        Assert.True(tab.HoverMoveTarget(TimetableDays.Tuesday, DayPeriod.Morning, "H2")?.IsAllowed);

        workspace.UpdatePolicy(workspace.Policy with { StrictRooms = true });

        Assert.False(tab.MovePreview?.IsAllowed);
        Assert.Contains(tab.MovePreview!.Violations, violation => violation.Kind == TimetableViolationKind.RoomOverlap
            && violation.SlotKey == "H3" && violation.Severity == ViolationSeverity.Blocking);
        Assert.False(tab.ConfirmMoveCommand.CanExecute(null));
        Assert.False(tab.ConfirmMove(TimetableDays.Tuesday, DayPeriod.Morning, "H2")?.Success);
        Assert.False(workspace.IsDirty);

        workspace.UpdatePolicy(workspace.Policy with { StrictRooms = false });

        Assert.True(tab.CanConfirmMove);
        Assert.Contains(tab.MovePreview!.Violations, violation => violation.Kind == TimetableViolationKind.RoomOverlap
            && violation.Severity == ViolationSeverity.Warning);
        tab.ConfirmMoveCommand.Execute(null);
        TimetableActivity moved = Assert.Single(workspace.GetTeacherLessons("T1"));
        Assert.Equal(TimetableDays.Tuesday, moved.Span.Day);
        Assert.Equal("H2", moved.Span.StartSlot);
        Assert.Equal(2, moved.Span.Duration);
    }

    [Fact]
    public void DragPreviewDoesNotFloodTheBannerWithOtherLessonsRoomWarnings()
    {
        var source = new TimetableActivity("moving", "T1", new SubjectIdentity("MATH", "Math"),
            "C1", RoomIdentity.Create("R1"),
            TimetableSpan.Create(TimetableDays.Monday, DayPeriod.Morning, "H1", 1),
            teacher: new TeacherIdentity("T1", 1, "Teacher 1"));
        TimetableActivity[] unrelated = Enumerable.Range(2, 40).Select(index =>
            new TimetableActivity($"unrelated-{index}", $"T{index}", source.Subject, $"C{index}",
                RoomIdentity.Create($"R{index}"), source.Span,
                teacher: new TeacherIdentity($"T{index}", index, $"Teacher {index}"))).ToArray();
        var otherDocument = new TimetableDocument
        {
            Activities = unrelated.Select(lesson => new TimetableActivity($"other-{lesson.Id}",
                $"other-{lesson.TeacherKey}", source.Subject, $"other-{lesson.StudentsLabel}",
                lesson.Room, lesson.Span,
                teacher: new TeacherIdentity($"other-{lesson.TeacherKey}", 1000 + lesson.Teacher!.TeacherId, "Other teacher"))).ToArray(),
        };
        TimetableWorkspace workspace = new(new TimetableValidator(), "2026/2027", "QUALIFIANT");
        workspace.Initialize(new TimetableDocument { Activities = [source, .. unrelated.Take(20)] },
            1, "generation", otherCycles: OtherCycleOccupancy.FromDocuments([("COLLEGIAL", otherDocument)]));
        foreach (TimetableActivity lesson in unrelated.Skip(20))
        {
            Assert.True(workspace.AddLesson(lesson).Success);
        }
        using TimetableTeacherTabViewModel tab = new(workspace, canWrite: true) { IsEditMode = true };
        tab.StartMove(source);

        TimetableMovePreviewResult preview = tab.HoverMoveTarget(TimetableDays.Tuesday, DayPeriod.Morning, "H1")!;

        Assert.True(preview.IsAllowed);
        Assert.Equal(unrelated.Length, preview.Violations.Count(violation => violation.Kind == TimetableViolationKind.RoomOverlap));
        Assert.Empty(preview.WarningReasons);
        Assert.True(tab.MoveStatusMessage!.Length < 200, "Dragging must leave the grid visible below a compact move banner.");
    }

    [Fact]
    public void ManyRelevantRoomWarningsStayOutsideTheMoveStatusLine()
    {
        TimetableWorkspace workspace = CreateWorkspace();
        OtherCycleRoomSlot[] bookings = Enumerable.Range(1, 40).Select(index => new OtherCycleRoomSlot(
            $"cycle-{index}", TimetableDays.Tuesday, DayPeriod.Morning, "H1", "r1", "R1")).ToArray();
        workspace.UpdateOtherCycles(new OtherCycleOccupancy([], bookings));
        using TimetableTeacherTabViewModel tab = new(workspace, canWrite: true) { IsEditMode = true };
        tab.StartMove(workspace.GetTeacherLessons("T1")[0]);

        TimetableMovePreviewResult preview = tab.HoverMoveTarget(TimetableDays.Tuesday, DayPeriod.Morning, "H1")!;

        Assert.True(preview.IsAllowed);
        Assert.Equal(bookings.Length, preview.WarningReasons.Count);
        Assert.True(tab.MoveStatusMessage!.Length < 200, "Warning details must not expand the move status line.");
        Assert.DoesNotContain(preview.WarningReasons[0], tab.MoveStatusMessage);
    }

    [Fact]
    public void DragColorsOnlyEmptyDestinationsAndHonorsClassRoomAndDuration()
    {
        var source = new TimetableActivity("source", "T1", new SubjectIdentity("MATH", "Math"),
            "C1", RoomIdentity.Create("R1"), TimetableSpan.Create(TimetableDays.Monday, DayPeriod.Morning, "H1", 2));
        var teacherBusy = new TimetableActivity("teacher-busy", "T1", source.Subject, "C2", RoomIdentity.Create("R2"),
            TimetableSpan.Create(TimetableDays.Tuesday, DayPeriod.Morning, "H3", 1));
        var classBusy = new TimetableActivity("class-busy", "T2", source.Subject, "C1", RoomIdentity.Create("R2"),
            TimetableSpan.Create(TimetableDays.Wednesday, DayPeriod.Morning, "H3", 1));
        var roomBusy = new TimetableActivity("room-busy", "T3", source.Subject, "C3", source.Room,
            TimetableSpan.Create(TimetableDays.Thursday, DayPeriod.Morning, "H3", 1));
        TimetableWorkspace workspace = new(new TimetableValidator());
        workspace.Initialize(new TimetableDocument { Activities = [source, teacherBusy, classBusy, roomBusy] }, 1, "generation");
        using TimetableTeacherTabViewModel tab = new(workspace, canWrite: true) { IsEditMode = true };

        tab.StartDrag(source);

        Assert.True(tab.IsDragging);
        Assert.False(tab.ShowMoveBanner);
        Assert.Null(tab.GetCell(TimetableDays.Monday, DayPeriod.Morning, "H1")!.CanAcceptMove);
        Assert.Null(tab.GetCell(TimetableDays.Tuesday, DayPeriod.Morning, "H3")!.CanAcceptMove);
        Assert.False(tab.GetCell(TimetableDays.Tuesday, DayPeriod.Morning, "H2")!.CanAcceptMove);
        Assert.False(tab.GetCell(TimetableDays.Wednesday, DayPeriod.Morning, "H2")!.CanAcceptMove);
        Assert.False(tab.GetCell(TimetableDays.Friday, DayPeriod.Morning, "H4")!.CanAcceptMove);
        Assert.True(tab.GetCell(TimetableDays.Friday, DayPeriod.Morning, "H1")!.CanAcceptMove);
        Assert.True(tab.GetCell(TimetableDays.Thursday, DayPeriod.Morning, "H2")!.CanAcceptMove);

        workspace.UpdatePolicy(workspace.Policy with { StrictRooms = true });

        Assert.False(tab.GetCell(TimetableDays.Thursday, DayPeriod.Morning, "H2")!.CanAcceptMove);
        Assert.False(tab.ConfirmMove(TimetableDays.Tuesday, DayPeriod.Morning, "H3")?.Success);
        Assert.False(workspace.IsDirty);
        Assert.True(tab.ConfirmMove(TimetableDays.Friday, DayPeriod.Morning, "H1")?.Success);
        tab.FinishDrag();
        Assert.False(tab.HasDragRejection);
        Assert.False(tab.IsMoving);
        Assert.All(tab.GridCells, cell => Assert.Null(cell.CanAcceptMove));
        Assert.Single(workspace.PendingOperations);
        Assert.True(workspace.Undo());
        Assert.Equal(TimetableDays.Monday, workspace.GetTeacherLessons("T1").Single(a => a.Id == source.Id).Span.Day);
    }

    [Fact]
    public void MovingSelfOverlappingTwoSlotActivitySucceedsAndUndoesAsOneEdit()
    {
        SubjectIdentity subject = new("MATH", "Math");
        var movingLesson = new TimetableActivity("lesson-h2", "T1", subject, "C1", RoomIdentity.Create("R1"),
            TimetableSpan.Create(TimetableDays.Monday, DayPeriod.Morning, "H2", 2),
            teacher: new TeacherIdentity("T1", 1, "Teacher 1"));
        TimetableDocument doc = new() { Activities = [movingLesson] };
        TimetableWorkspace workspace = new(new TimetableValidator(), "2026/2027", "QUALIFIANT");
        workspace.Initialize(doc, 1, "test-generation");

        using TimetableTeacherTabViewModel tab = new(workspace, canWrite: true);
        tab.SelectedTeacher = workspace.DraftDocument.ResolveTeacher("T1");
        tab.IsEditMode = true;

        TimetableGridCellViewModel cellH2 = tab.GetCell(TimetableDays.Monday, DayPeriod.Morning, "H2")!;
        tab.SelectCell(cellH2);
        Assert.True(tab.StartMoveCommand.CanExecute(null));
        tab.StartMoveCommand.Execute(null);

        // Target H1: span is Monday H1-H2 (duration 2). Slot H2 was occupied by movingLesson itself.
        TimetableMovePreviewResult? preview = tab.HoverMoveTarget(TimetableDays.Monday, DayPeriod.Morning, "H1");
        Assert.NotNull(preview);
        Assert.True(preview.IsAllowed);
        Assert.True(tab.GetCell(TimetableDays.Monday, DayPeriod.Morning, "H1")!.CanAcceptMove);
        Assert.True(tab.ConfirmMoveCommand.CanExecute(null));
        tab.ConfirmMoveCommand.Execute(null);

        Assert.False(tab.IsMoving);
        Assert.True(workspace.IsDirty);
        TimetableActivity moved = Assert.Single(workspace.GetTeacherLessons("T1"));
        Assert.Equal(TimetableDays.Monday, moved.Span.Day);
        Assert.Equal("H1", moved.Span.StartSlot);
        Assert.Equal(2, moved.Span.Duration);
        Assert.Single(workspace.PendingOperations);

        Assert.True(workspace.Undo());
        TimetableActivity undone = Assert.Single(workspace.GetTeacherLessons("T1"));
        Assert.Equal("H2", undone.Span.StartSlot);
        Assert.Equal(2, undone.Span.Duration);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TargetSpanOccupiedByAnotherActivityRejectsMove(bool mixedOccupancy)
    {
        SubjectIdentity subject = new("MATH", "Math");
        var movingLesson = new TimetableActivity("moving", "T1", subject, "C1", RoomIdentity.Create("R1"),
            TimetableSpan.Create(TimetableDays.Monday, DayPeriod.Morning, mixedOccupancy ? "H2" : "H3", 2),
            teacher: new TeacherIdentity("T1", 1, "Teacher 1"));
        var otherLesson = new TimetableActivity("other", "T1", subject, "C2", RoomIdentity.Create("R2"),
            TimetableSpan.Create(TimetableDays.Monday, DayPeriod.Morning, "H2", 1),
            teacher: new TeacherIdentity("T1", 1, "Teacher 1"));

        TimetableDocument doc = new() { Activities = [movingLesson, otherLesson] };
        TimetableWorkspace workspace = new(new TimetableValidator(), "2026/2027", "QUALIFIANT");
        workspace.Initialize(doc, 1, "test-generation");

        using TimetableTeacherTabViewModel tab = new(workspace, canWrite: true);
        tab.SelectedTeacher = workspace.DraftDocument.ResolveTeacher("T1");
        tab.IsEditMode = true;

        tab.StartMove(movingLesson);

        // Attempt move to Monday H1 (span H1-H2). Slot H1 is empty, but H2 has otherLesson (either alone or mixed with movingLesson).
        TimetableMovePreviewResult? preview = tab.HoverMoveTarget(TimetableDays.Monday, DayPeriod.Morning, "H1");
        Assert.NotNull(preview);
        Assert.False(preview.IsAllowed);
        Assert.Contains("تحتاج الحصة إلى خانات فارغة متتالية طوال مدتها", preview.ErrorMessage!);
        Assert.False(tab.ConfirmMoveCommand.CanExecute(null));
        Assert.False(workspace.IsDirty);
        Assert.Empty(workspace.PendingOperations);
    }

    [Fact]
    public void DeleteCommandRequiresDangerConfirmationWhenMessageServiceIsProvided()
    {
        TimetableWorkspace workspace = CreateWorkspace();
        TimetableActivity activity = workspace.DraftDocument.Activities[0];
        var messages = new RecordingConfirmMessageService { ConfirmReturn = false };
        bool? closedWith = null;
        var editor = new TimetableTeacherEditViewModel(
            workspace,
            "T1",
            existingActivity: activity,
            messages: messages);
        editor.RequestClose += ok => closedWith = ok;

        // 1. Declining confirmation keeps lesson intact
        editor.DeleteCommand.Execute(null);
        Assert.NotNull(messages.LastConfirm);
        Assert.Equal(ConfirmType.Danger, messages.LastConfirm.Type);
        Assert.Equal("حذف الحصة", messages.LastConfirm.ConfirmText);
        Assert.Null(closedWith);
        Assert.Equal(2, workspace.DraftDocument.Activities.Count);

        // 2. Accepting confirmation deletes lesson and closes dialog
        messages.ConfirmReturn = true;
        editor.DeleteCommand.Execute(null);
        Assert.Equal(true, closedWith);
        Assert.Single(workspace.DraftDocument.Activities);
    }

    [Fact]
    public void StaleSelectedActivityDoesNotThrowOnStartMoveAndGuardedCommandsRouteExceptionsToSink()
    {
        TimetableWorkspace workspace = CreateWorkspace();
        var sink = new RecordingErrorSink();
        using TimetableTeacherTabViewModel tab = new(workspace, canWrite: true, errorSink: sink);
        tab.SelectedTeacher = workspace.DraftDocument.ResolveTeacher("T1");
        tab.IsEditMode = true;

        TimetableActivity lesson = workspace.GetTeacherLessons("T1")[0];
        tab.SelectActivity(lesson);
        Assert.True(tab.StartMoveCommand.CanExecute(null));

        // Remove activity directly from workspace without clearing tab selection first
        workspace.DeleteLesson(lesson);
        tab.StartMoveCommand.Execute(null);

        Assert.False(tab.IsMoving);
        Assert.Empty(sink.Reported);

        // Unexpected failure inside DialogOpener routes through guarded command to errorSink
        tab.DialogOpener = _ => throw new InvalidOperationException("dialog boom");
        tab.OpenAddLessonCommand.Execute(null);
        Assert.Single(sink.Reported);
        Assert.IsType<InvalidOperationException>(sink.Reported[0]);
    }

    [Fact]
    public async Task DeleteCommandDoesNotBlockOnPendingConfirmationAndPreventsRepeatedDeletes()
    {
        TimetableWorkspace workspace = CreateWorkspace();
        TimetableActivity activity = workspace.DraftDocument.Activities[0];
        var pendingConfirm = new TaskCompletionSource<ConfirmResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var messages = new PendingConfirmMessageService(_ => pendingConfirm.Task);
        List<bool> closedEvents = [];
        var sink = new RecordingErrorSink();
        var editor = new TimetableTeacherEditViewModel(
            workspace,
            "T1",
            existingActivity: activity,
            errorSink: sink,
            messages: messages);
        editor.RequestClose += ok => closedEvents.Add(ok);

        // Starting delete returns immediately without blocking on an incomplete confirmation task
        editor.DeleteCommand.Execute(null);
        Task? pendingExecution = editor.DeleteCommand.ExecutionTask;
        Assert.NotNull(pendingExecution);
        Assert.False(pendingExecution.IsCompleted);
        Assert.Equal(1, messages.ConfirmCalls);
        Assert.False(editor.DeleteCommand.CanExecute(null));
        Assert.False(editor.SaveCommand.CanExecute(null));
        Assert.Equal(2, workspace.DraftDocument.Activities.Count);
        Assert.Empty(closedEvents);

        // Repeated invocations while confirmation is pending must not re-open confirmation
        editor.DeleteCommand.Execute(null);
        await editor.DeleteCommand.ExecuteAsync(null);
        Assert.Equal(1, messages.ConfirmCalls);

        // Completing confirmation deletes the lesson once and closes the editor
        pendingConfirm.SetResult(new ConfirmResult(true, null, false));
        await pendingExecution;

        Assert.Single(workspace.DraftDocument.Activities);
        Assert.Equal([true], closedEvents);
        Assert.False(editor.DeleteCommand.CanExecute(null));
        Assert.False(editor.SaveCommand.CanExecute(null));
        Assert.Empty(sink.Reported);

        // Repeated invocations after deletion must remain no-ops
        editor.DeleteCommand.Execute(null);
        await editor.DeleteCommand.ExecuteAsync(null);
        Assert.Equal(1, messages.ConfirmCalls);
        Assert.Equal([true], closedEvents);
    }

    [Fact]
    public async Task CancelingEditorWhileDeleteConfirmationIsPendingCancelsTokenAndPreventsDeletion()
    {
        TimetableWorkspace workspace = CreateWorkspace();
        TimetableActivity activity = workspace.DraftDocument.Activities[0];
        var pendingConfirm = new TaskCompletionSource<ConfirmResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken observedToken = default;
        var messages = new PendingConfirmMessageService(ct =>
        {
            observedToken = ct;
            return pendingConfirm.Task;
        });
        List<bool> closedEvents = [];
        var sink = new RecordingErrorSink();
        var editor = new TimetableTeacherEditViewModel(
            workspace,
            "T1",
            existingActivity: activity,
            errorSink: sink,
            messages: messages);
        editor.RequestClose += ok => closedEvents.Add(ok);

        editor.DeleteCommand.Execute(null);
        Task? pendingExecution = editor.DeleteCommand.ExecutionTask;
        Assert.NotNull(pendingExecution);
        Assert.False(pendingExecution.IsCompleted);
        Assert.False(observedToken.IsCancellationRequested);

        editor.CancelCommand.Execute(null);
        Assert.Equal([false], closedEvents);
        Assert.True(observedToken.IsCancellationRequested);
        Assert.False(editor.DeleteCommand.CanExecute(null));
        Assert.False(editor.SaveCommand.CanExecute(null));

        // Even if a service ignores cancellation and resolves Confirmed=true late, the lesson must stay intact
        pendingConfirm.SetResult(new ConfirmResult(true, null, false));
        await pendingExecution;

        Assert.Equal(2, workspace.DraftDocument.Activities.Count);
        Assert.Equal([false], closedEvents);
        Assert.Empty(sink.Reported);
    }

    [Fact]
    public async Task DeleteCommandRetainsSyncConfirmDelegateAndRoutesAsyncConfirmationErrorsToSink()
    {
        TimetableWorkspace workspace = CreateWorkspace();
        TimetableActivity activity = workspace.DraftDocument.Activities[0];
        bool allowSyncDelete = false;
        int syncCalls = 0;
        var unusedMessages = new RecordingConfirmMessageService { ConfirmReturn = true };
        List<bool> closedEvents = [];
        var editorWithSyncDelegate = new TimetableTeacherEditViewModel(
            workspace,
            "T1",
            existingActivity: activity,
            messages: unusedMessages,
            confirmDelete: () =>
            {
                syncCalls++;
                return allowSyncDelete;
            });
        editorWithSyncDelegate.RequestClose += ok => closedEvents.Add(ok);

        // Sync delegate declining keeps the lesson and leaves DeleteCommand executable
        editorWithSyncDelegate.DeleteCommand.Execute(null);
        Assert.Equal(1, syncCalls);
        Assert.Null(unusedMessages.LastConfirm);
        Assert.Equal(2, workspace.DraftDocument.Activities.Count);
        Assert.Empty(closedEvents);
        Assert.True(editorWithSyncDelegate.DeleteCommand.CanExecute(null));

        // Sync delegate accepting deletes once and prevents repeated deletes
        allowSyncDelete = true;
        editorWithSyncDelegate.DeleteCommand.Execute(null);
        Assert.Equal(2, syncCalls);
        Assert.Single(workspace.DraftDocument.Activities);
        Assert.Equal([true], closedEvents);
        Assert.False(editorWithSyncDelegate.DeleteCommand.CanExecute(null));
        editorWithSyncDelegate.DeleteCommand.Execute(null);
        Assert.Equal(2, syncCalls);

        // Async confirmation failures route to ICommandErrorSink and leave DeleteCommand re-executable
        TimetableWorkspace errorWorkspace = CreateWorkspace();
        TimetableActivity remainingActivity = errorWorkspace.DraftDocument.Activities[0];
        var sink = new RecordingErrorSink();
        bool throwCancel = true;
        var failingMessages = new PendingConfirmMessageService(_ => throwCancel
            ? Task.FromCanceled<ConfirmResult>(new CancellationToken(canceled: true))
            : Task.FromException<ConfirmResult>(new InvalidOperationException("confirm boom")));
        var editorWithErrorSink = new TimetableTeacherEditViewModel(
            errorWorkspace,
            "T1",
            existingActivity: remainingActivity,
            errorSink: sink,
            messages: failingMessages);

        await editorWithErrorSink.DeleteCommand.ExecuteAsync(null);
        Assert.Empty(sink.Reported);
        Assert.Equal(2, errorWorkspace.DraftDocument.Activities.Count);
        Assert.True(editorWithErrorSink.DeleteCommand.CanExecute(null));

        throwCancel = false;
        await editorWithErrorSink.DeleteCommand.ExecuteAsync(null);
        Assert.Single(sink.Reported);
        Assert.IsType<InvalidOperationException>(sink.Reported[0]);
        Assert.Equal(2, errorWorkspace.DraftDocument.Activities.Count);
        Assert.True(editorWithErrorSink.DeleteCommand.CanExecute(null));
    }

    private sealed class PendingConfirmMessageService(Func<CancellationToken, Task<ConfirmResult>> confirm) : IMessageService
    {
        public int ConfirmCalls { get; private set; }
        public event EventHandler<(string Message, MessageSeverity Severity)>? ToastRaised { add { } remove { } }
        public event EventHandler<IReadOnlyList<FieldValidation>>? ValidationReported { add { } remove { } }
        public void Toast(string message, MessageSeverity severity = MessageSeverity.Info) { }
        public ILoadingHandle Loading(string message) => throw new NotSupportedException();
        public Task<int> ActionAsync(ActionRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public void ReportValidation(IEnumerable<FieldValidation> issues) { }

        public Task<ConfirmResult> ConfirmAsync(ConfirmRequest request, CancellationToken ct = default)
        {
            ConfirmCalls++;
            return confirm(ct);
        }
    }

    private sealed class RecordingConfirmMessageService : IMessageService
    {
        public bool ConfirmReturn { get; set; }
        public ConfirmRequest? LastConfirm { get; private set; }
        public event EventHandler<(string Message, MessageSeverity Severity)>? ToastRaised { add { } remove { } }
        public event EventHandler<IReadOnlyList<FieldValidation>>? ValidationReported { add { } remove { } }
        public void Toast(string message, MessageSeverity severity = MessageSeverity.Info) { }
        public ILoadingHandle Loading(string message) => throw new NotSupportedException();
        public Task<int> ActionAsync(ActionRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public void ReportValidation(IEnumerable<FieldValidation> issues) { }

        public Task<ConfirmResult> ConfirmAsync(ConfirmRequest request, CancellationToken ct = default)
        {
            LastConfirm = request;
            return Task.FromResult(new ConfirmResult(ConfirmReturn, null, !ConfirmReturn));
        }
    }

    private static TimetableWorkspace CreateWorkspace()
    {
        SubjectIdentity subject = new("MATH", "Math");
        TimetableDocument baseline = new()
        {
            Activities =
            [
                new TimetableActivity("lesson-1", "T1", subject, "C1", RoomIdentity.Create("R1"),
                    TimetableSpan.Create(TimetableDays.Monday, DayPeriod.Morning, "H1", 2)),
                new TimetableActivity("lesson-2", "T2", subject, "C2", RoomIdentity.Create("R2"),
                    TimetableSpan.Create(TimetableDays.Monday, DayPeriod.Morning, "H3", 1)),
            ],
        };
        TimetableWorkspace workspace = new(new TimetableValidator(), "2026/2027", "QUALIFIANT");
        workspace.Initialize(baseline, 1, "test-generation");
        return workspace;
    }
}
