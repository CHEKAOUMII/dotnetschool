using Pencil2.Application.Timetable;
using Xunit;

namespace Pencil2.Application.Tests.Timetable;

public sealed class TimetableWorkspaceSaveSafetyTests
{
    [Fact]
    public async Task SchoolRulesShareUndoCancelAndExplicitSaveBoundary()
    {
        var workspace = new TimetableWorkspace(new TimetableValidator(), "2025/2026", "QUALIFIANT");
        workspace.Initialize(new TimetableDocument(), 1, "initial");
        workspace.UpdateSchoolPolicy(workspace.Policy with { MaxDailyPeriodsPerClass = 6 });
        Assert.True(workspace.IsDirty);
        Assert.True(workspace.Undo());
        Assert.Equal(7, workspace.Policy.MaxDailyPeriodsPerClass);
        Assert.False(workspace.IsDirty);
        Assert.True(workspace.Redo());
        Assert.Equal(6, workspace.Policy.MaxDailyPeriodsPerClass);
        var boundary = new PendingSave();
        var save = workspace.SaveAsync(boundary);
        Assert.True(boundary.Request!.UpdateSchoolPolicy);
        Assert.Equal(6, boundary.Request.Policy!.MaxDailyPeriodsPerClass);
        boundary.Completion.SetResult(TimetableSaveResult.Saved(2, "initial"));
        await save;
        workspace.UpdateSchoolPolicy(workspace.Policy with { MaxDailyPeriodsPerClass = 5 });
        workspace.CancelChanges();
        Assert.Equal(6, workspace.Policy.MaxDailyPeriodsPerClass);
    }

    [Fact]
    public async Task PendingSaveRejectsChangesAndCommitsOnlyItsSnapshot()
    {
        var workspace = CreateDirtyWorkspace();
        var boundary = new PendingSave();
        var save = workspace.SaveAsync(boundary);
        Assert.True(workspace.IsSaving);
        Assert.Throws<InvalidOperationException>(() => workspace.CancelChanges());
        Assert.Throws<InvalidOperationException>(() => workspace.Undo());
        Assert.Throws<InvalidOperationException>(() => workspace.ApplyChangeSet(TimetableChangeSet.AddLesson(Activity("second"))));
        await Assert.ThrowsAsync<InvalidOperationException>(() => workspace.SaveAsync(boundary));
        boundary.Completion.SetResult(TimetableSaveResult.Saved(2, "next"));
        Assert.True((await save).Success);
        Assert.False(workspace.IsSaving);
        Assert.False(workspace.IsDirty);
        Assert.Equal("first", Assert.Single(boundary.Request!.Document.Activities).Id);
        Assert.Equal("first", Assert.Single(workspace.BaselineDocument.Activities).Id);
        Assert.Equal(2, workspace.CommittedOperations.Count);
        Assert.Empty(workspace.GradeSyncIntents);
        Assert.False(workspace.CanUndo);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedOrCancelledSavePreservesDraftAndReleasesWorkspace(bool cancel)
    {
        var workspace = CreateDirtyWorkspace();
        var boundary = new PendingSave();
        var save = workspace.SaveAsync(boundary);
        if (cancel) { boundary.Completion.SetCanceled(); }
        else { boundary.Completion.SetResult(TimetableSaveResult.ConcurrencyConflict("stale")); }
        if (cancel) { await Assert.ThrowsAnyAsync<OperationCanceledException>(() => save); }
        else { Assert.False((await save).Success); }
        Assert.False(workspace.IsSaving);
        Assert.True(workspace.IsDirty);
        Assert.Single(workspace.DraftDocument.Activities);
        Assert.Single(workspace.GradeSyncIntents);
        Assert.Equal(2, workspace.PendingOperations.Count);
        Assert.True(workspace.Undo());
    }

    private static TimetableWorkspace CreateDirtyWorkspace()
    {
        var workspace = new TimetableWorkspace(new TimetableValidator(), "2025/2026", "QUALIFIANT");
        workspace.Initialize(new TimetableDocument(), 1, "initial");
        Assert.True(workspace.ApplyChangeSet(TimetableChangeSet.AddLesson(Activity("first"))).Success);
        workspace.RecordGradeSyncIntent(TimetableGradeSyncIntent.Create("C1", "MATH", "T1", "T2", [1], 1));
        return workspace;
    }

    private static TimetableActivity Activity(string id) => new(id, "T1", new SubjectIdentity("MATH", "Math"), "C1", RoomIdentity.Create("R1"), TimetableSpan.Create("الاثنين", DayPeriod.Morning, "H1", 1));

    private sealed class PendingSave : ITimetableSaveService
    {
        public TaskCompletionSource<TimetableSaveResult> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TimetableSaveRequest? Request { get; private set; }
        public Task<TimetableSaveResult> SaveAsync(TimetableSaveRequest request, CancellationToken ct = default)
        {
            Request = request;
            return Completion.Task;
        }
    }
}
