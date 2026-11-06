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
