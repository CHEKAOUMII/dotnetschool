using Pencil2.App.Services;
using Pencil2.App.Timetable;
using Pencil2.App.Navigation;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.Timetable;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Teachers;
using Xunit;

namespace Pencil2.App.Tests.Timetable;

public sealed class TimetableExitDialogHelperTests
{
    private readonly TimetableValidator _validator = new();
    private static SubjectIdentity MathSubject => new("MATH", "الرياضيات");

    [Theory]
    [InlineData(0, WorkspaceExitChoice.Save)]
    [InlineData(1, WorkspaceExitChoice.Discard)]
    [InlineData(2, WorkspaceExitChoice.Stay)]
    [InlineData(-1, WorkspaceExitChoice.Stay)] // Dismissed/cancelled defaults to Stay
    public async Task PromptExitChoiceMapsButtonIndicesToChoices(int buttonIndex, WorkspaceExitChoice expected)
    {
        var messages = new FakeMessageService { ActionReturnIndex = buttonIndex };
        var localizer = new ResxLocalizer();

        var choice = await TimetableExitDialogHelper.PromptExitChoiceAsync(messages, localizer);

        Assert.Equal(expected, choice);
        Assert.NotNull(messages.LastActionRequest);
        Assert.Equal(3, messages.LastActionRequest.Buttons.Count);
    }

    [Fact]
    public async Task ConfirmExitWithDialogReturnsTrueImmediatelyWhenClean()
    {
        var messages = new FakeMessageService();
        var localizer = new ResxLocalizer();
        var session = new TimetableWorkspaceSession(_validator, new FakeSaveService(), new FakeDataStore());
        session.GetOrCreateWorkspace("2025/2026", CycleCodes.Qualifiant, new TimetableDocument(), 1, "gen-1");

        bool canExit = await TimetableExitDialogHelper.ConfirmExitWithDialogAsync(session, messages, localizer);

        Assert.True(canExit);
        Assert.Null(messages.LastActionRequest); // No dialog shown when clean
    }

    [Fact]
    public async Task ConfirmExitWithDialogExecutesSaveChoice()
    {
        var saveService = new FakeSaveService { Result = TimetableSaveResult.Saved(2, "gen-2") };
        var session = new TimetableWorkspaceSession(_validator, saveService, new FakeDataStore());
        var ws = session.GetOrCreateWorkspace("2025/2026", CycleCodes.Qualifiant, new TimetableDocument(), 1, "gen-1");

        // Mutate draft
        var span = TimetableSpan.Create("الاثنين", DayPeriod.Morning, "H1", 2);
        ws.ApplyChangeSet(TimetableChangeSet.AddLesson(new TimetableActivity("act-1", "T1", MathSubject, "C1", RoomIdentity.Create("R1"), span)));
        Assert.True(session.IsDirty);

        var messages = new FakeMessageService { ActionReturnIndex = 0 }; // 0 = Save
        var localizer = new ResxLocalizer();

        bool canExit = await TimetableExitDialogHelper.ConfirmExitWithDialogAsync(session, messages, localizer);

        Assert.True(canExit);
        Assert.False(session.IsDirty);
    }

    [Fact]
    public async Task ConfirmExitWithDialogExecutesDiscardChoice()
    {
        var saveService = new FakeSaveService();
        var session = new TimetableWorkspaceSession(_validator, saveService, new FakeDataStore());
        var ws = session.GetOrCreateWorkspace("2025/2026", CycleCodes.Qualifiant, new TimetableDocument(), 1, "gen-1");

        var span = TimetableSpan.Create("الاثنين", DayPeriod.Morning, "H1", 2);
        ws.ApplyChangeSet(TimetableChangeSet.AddLesson(new TimetableActivity("act-1", "T1", MathSubject, "C1", RoomIdentity.Create("R1"), span)));
        Assert.True(session.IsDirty);

        var messages = new FakeMessageService { ActionReturnIndex = 1 }; // 1 = Discard
        var localizer = new ResxLocalizer();

        bool canExit = await TimetableExitDialogHelper.ConfirmExitWithDialogAsync(session, messages, localizer);

        Assert.True(canExit);
        Assert.False(session.IsDirty);
        Assert.Empty(ws.DraftDocument.Activities);
    }

    [Fact]
    public async Task ConfirmExitWithDialogExecutesStayChoice()
    {
        var saveService = new FakeSaveService();
        var session = new TimetableWorkspaceSession(_validator, saveService, new FakeDataStore());
        var ws = session.GetOrCreateWorkspace("2025/2026", CycleCodes.Qualifiant, new TimetableDocument(), 1, "gen-1");

        var span = TimetableSpan.Create("الاثنين", DayPeriod.Morning, "H1", 2);
        ws.ApplyChangeSet(TimetableChangeSet.AddLesson(new TimetableActivity("act-1", "T1", MathSubject, "C1", RoomIdentity.Create("R1"), span)));
        Assert.True(session.IsDirty);

        var messages = new FakeMessageService { ActionReturnIndex = 2 }; // 2 = Stay
        var localizer = new ResxLocalizer();

        bool canExit = await TimetableExitDialogHelper.ConfirmExitWithDialogAsync(session, messages, localizer);

        Assert.False(canExit);
        Assert.True(session.IsDirty);
        Assert.Single(ws.DraftDocument.Activities);
    }

    [Theory]
    [InlineData(0, true, false)]
    [InlineData(1, true, false)]
    [InlineData(2, false, true)]
    public async Task NavigationUsesThreeWayGuardForWorkspaceExits(int choice, bool canLeave, bool dirty)
    {
        var session = new TimetableWorkspaceSession(_validator, new FakeSaveService(), new FakeDataStore());
        ITimetableWorkspace workspace = session.GetOrCreateWorkspace("2026/2027", CycleCodes.Qualifiant, new TimetableDocument(), 1, "generation");
        workspace.AddLesson(new TimetableActivity("lesson", "T1", MathSubject, "C1", RoomIdentity.Unassigned,
            TimetableSpan.Create(TimetableDays.Monday, DayPeriod.Morning, "H1", 1)));
        var messages = new FakeMessageService { ActionReturnIndex = choice };
        var navigation = new NavigationService(messages, new ResxLocalizer(), session);
        navigation.RegisterFactory("timetable", () => new object());
        await navigation.NavigateAsync("timetable");

        Assert.True(await navigation.CanNavigateToAsync("timetable-redistribution"));
        Assert.Null(messages.LastActionRequest);
        Assert.Equal(canLeave, await navigation.CanNavigateToAsync("settings-imports"));
        Assert.Equal(dirty, session.IsDirty);
        Assert.NotNull(messages.LastActionRequest);
    }

    [Fact]
    public async Task FailedNavigationSaveRetainsTheDraftAndBlocksDestinationChanges()
    {
        var saver = new FakeSaveService { Result = TimetableSaveResult.StaleRevision() };
        var session = new TimetableWorkspaceSession(_validator, saver, new FakeDataStore());
        ITimetableWorkspace workspace = session.GetOrCreateWorkspace("2026/2027", CycleCodes.Qualifiant, new TimetableDocument(), 1, "generation");
        workspace.AddLesson(new TimetableActivity("lesson", "T1", MathSubject, "C1", RoomIdentity.Unassigned,
            TimetableSpan.Create(TimetableDays.Monday, DayPeriod.Morning, "H1", 1)));
        var navigation = new NavigationService(new FakeMessageService { ActionReturnIndex = 0 }, new ResxLocalizer(), session);

        Assert.False(await navigation.CanLeaveAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.GetOrLoadWorkspaceAsync("2027/2028", CycleCodes.Qualifiant));
        Assert.True(session.IsDirty);
        Assert.Single(workspace.DraftDocument.Activities);
    }

    private sealed class FakeMessageService : IMessageService
    {
        public int ActionReturnIndex { get; set; }
        public ActionRequest? LastActionRequest { get; private set; }

        public Task<int> ActionAsync(ActionRequest request, CancellationToken ct = default)
        {
            LastActionRequest = request;
            return Task.FromResult(ActionReturnIndex);
        }

        public Task<ConfirmResult> ConfirmAsync(ConfirmRequest request, CancellationToken ct = default) =>
            Task.FromResult(new ConfirmResult(true, null, false));

        public void Toast(string message, MessageSeverity severity = MessageSeverity.Info) { }
        public ILoadingHandle Loading(string message) => throw new NotImplementedException();
        public void ReportValidation(IEnumerable<FieldValidation> issues) { }
        public event EventHandler<(string Message, MessageSeverity Severity)>? ToastRaised { add { } remove { } }
        public event EventHandler<IReadOnlyList<FieldValidation>>? ValidationReported { add { } remove { } }
    }

    private sealed class FakeSaveService : ITimetableSaveService
    {
        public TimetableSaveResult Result { get; set; } = TimetableSaveResult.Saved(1, "gen-1");
        public Task<TimetableSaveResult> SaveAsync(TimetableSaveRequest request, CancellationToken ct = default) =>
            Task.FromResult(Result);
    }

    private sealed class FakeDataStore : ITimetableDataStore
    {
        public Task<TimetableDataRow?> GetAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<TimetableDataRow?>(null);

        public Task<IReadOnlyList<TimetableDataRow>> ListByYearAsync(string schoolYear, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<TimetableDataRow>>([]);

        public Task UpsertAsync(string schoolYear, string cycleCode, string json, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task DeleteAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.CompletedTask;
    }
}
