// Task 17 page contracts: the exams sub-VMs load through guarded commands
// with failure-to-sink and busy reset.
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Common.Session;
using Pencil2.App.Exams;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.Application.Exams;
using Xunit;

namespace Pencil2.App.Tests.Exams;

public sealed class ExamsViewModelTests
{
    private sealed class FakeExamScheduleService : IExamScheduleService
    {
        public List<ExamSession> Sessions { get; } = [];
        public List<ProctorInvitation> Invitations { get; } = [];
        public bool ThrowOnRead { get; set; }

        public Task<IReadOnlyList<ExamSession>> GetSessionsAsync(
            string cycleCode, string schoolYear, CancellationToken ct = default) =>
            ThrowOnRead
                ? throw new InvalidOperationException("exams store down")
                : Task.FromResult<IReadOnlyList<ExamSession>>(Sessions);

        public Task<ExamSession> CreateSessionAsync(
            ExamSession session, long actorUserId, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task AssignRoomsAsync(
            int sessionId, IReadOnlyList<RoomAssignment> assignments, long actorUserId,
            CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task<IReadOnlyList<ProctorInvitation>> GetInvitationsAsync(
            int sessionId, CancellationToken ct = default) =>
            ThrowOnRead
                ? throw new InvalidOperationException("exams store down")
                : Task.FromResult<IReadOnlyList<ProctorInvitation>>(Invitations);
    }

    private static ExamSession Session(int id, DateOnly date, TimeOnly startsAt) => new(
        id, "c-prim", "Session " + id, date, startsAt, startsAt.AddHours(2),
        ExamSessionKind.Written, "Math", "TC");

    private sealed class FakeSchoolYearProvider(string? activeYear = "2026/2027") : ISchoolYearProvider
    {
        public string? ActiveYear { get; set; } = activeYear;
        public event Action<string>? ActiveYearChanged;

        public Task<string?> GetActiveAsync(CancellationToken ct = default) =>
            Task.FromResult(ActiveYear);

        public Task<IReadOnlyList<string>> ListAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>([ActiveYear ?? "2026/2027"]);

        public Task SetActiveAsync(string schoolYear, CancellationToken ct = default)
        {
            ActiveYear = schoolYear;
            ActiveYearChanged?.Invoke(schoolYear);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task RoomsActivationSeedsTheSessionSchoolYearFromTheProvider()
    {
        FakeExamScheduleService service = new();
        FakeSchoolYearProvider provider = new("2026/2027");
        ExamsRoomsViewModel vm = new(service, new RecordingErrorSink(), provider);

        await vm.ActivateAsync();

        Assert.Equal("2026/2027", vm.SchoolYear);
    }

    [Fact]
    public async Task ScheduleLoadCommandLoadsSessionsOrderedByDateAndStart()
    {
        FakeExamScheduleService service = new();
        service.Sessions.Add(Session(2, new DateOnly(2025, 6, 2), new TimeOnly(8, 0)));
        service.Sessions.Add(Session(1, new DateOnly(2025, 6, 1), new TimeOnly(10, 0)));
        RecordingErrorSink sink = new();
        ExamsScheduleViewModel vm = new(service, sink)
        {
            CycleCode = "c-prim",
            SchoolYear = "2025/2026",
        };

        await ((IAsyncRelayCommand)vm.LoadCommand).ExecuteAsync(null);

        Assert.Equal([1, 2], vm.Sessions.Select(s => s.Id));
        Assert.False(vm.IsBusy);
        Assert.Empty(sink.Reported);
    }

    [Fact]
    public async Task ScheduleLoadCommandReportsFailuresToTheErrorSink()
    {
        FakeExamScheduleService service = new() { ThrowOnRead = true };
        RecordingErrorSink sink = new();
        ExamsScheduleViewModel vm = new(service, sink);

        await ((IAsyncRelayCommand)vm.LoadCommand).ExecuteAsync(null);

        Assert.Single(sink.Reported);
        Assert.IsType<InvalidOperationException>(sink.Reported[0]);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task RoomsLoadCommandLoadsInvitationsForTheSelectedSession()
    {
        FakeExamScheduleService service = new();
        service.Invitations.Add(new ProctorInvitation(9, 3, "Karim", 12, DateTimeOffset.UtcNow, false));
        ExamsRoomsViewModel vm = new(service, new RecordingErrorSink());
        Assert.False(vm.LoadCommand.CanExecute(null));

        vm.SelectedSession = Session(9, new DateOnly(2025, 6, 1), new TimeOnly(8, 0));
        Assert.True(vm.LoadCommand.CanExecute(null));

        await ((IAsyncRelayCommand)vm.LoadCommand).ExecuteAsync(null);

        Assert.Single(vm.Invitations);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task ProctorsComputeCommandFillsRowsAndReportsCompletion()
    {
        ProctorsViewModel vm = new(new RecordingErrorSink());
        vm.Needs.Add(new ProctorNeed(1, 12, 1));
        vm.Candidates.Add(new ProctorCandidate(3, "T3", "Karim"));

        await ((IAsyncRelayCommand)vm.ComputeCommand).ExecuteAsync(null);

        Assert.Single(vm.Rows);
        Assert.Equal("Proctors_Complete", vm.StatusKey);
        Assert.Empty(vm.Unfilled);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task ProctorsComputeCommandReportsPartialCoverage()
    {
        ProctorsViewModel vm = new(new RecordingErrorSink());
        vm.Needs.Add(new ProctorNeed(1, 12, 2));
        vm.Candidates.Add(new ProctorCandidate(3, "T3", "Karim"));

        await ((IAsyncRelayCommand)vm.ComputeCommand).ExecuteAsync(null);

        Assert.Equal("Proctors_Partial", vm.StatusKey);
        Assert.NotEmpty(vm.Unfilled);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task ScheduleIsEmptyTracksLoadedSessions()
    {
        FakeExamScheduleService service = new();
        ExamsScheduleViewModel vm = new(service, new RecordingErrorSink())
        {
            CycleCode = "c-prim",
            SchoolYear = "2025/2026",
        };
        Assert.True(vm.IsEmpty);

        service.Sessions.Add(Session(1, new DateOnly(2025, 6, 1), new TimeOnly(10, 0)));
        await ((IAsyncRelayCommand)vm.LoadCommand).ExecuteAsync(null);
        Assert.False(vm.IsEmpty);

        service.Sessions.Clear();
        await ((IAsyncRelayCommand)vm.LoadCommand).ExecuteAsync(null);
        Assert.True(vm.IsEmpty);
    }

    [Fact]
    public async Task RoomsIsEmptyTracksLoadedInvitations()
    {
        FakeExamScheduleService service = new();
        ExamsRoomsViewModel vm = new(service, new RecordingErrorSink());
        Assert.True(vm.IsEmpty);

        vm.SelectedSession = Session(9, new DateOnly(2025, 6, 1), new TimeOnly(8, 0));
        await ((IAsyncRelayCommand)vm.LoadCommand).ExecuteAsync(null);
        Assert.True(vm.IsEmpty);

        service.Invitations.Add(new ProctorInvitation(9, 3, "Karim", 12, DateTimeOffset.UtcNow, false));
        await ((IAsyncRelayCommand)vm.LoadCommand).ExecuteAsync(null);
        Assert.False(vm.IsEmpty);

        service.Invitations.Clear();
        await ((IAsyncRelayCommand)vm.LoadCommand).ExecuteAsync(null);
        Assert.True(vm.IsEmpty);
    }

    [Fact]
    public async Task ProctorsIsEmptyTracksComputedRows()
    {
        ProctorsViewModel vm = new(new RecordingErrorSink());
        Assert.True(vm.IsEmpty);

        await ((IAsyncRelayCommand)vm.ComputeCommand).ExecuteAsync(null);
        Assert.True(vm.IsEmpty);
        Assert.Equal("Proctors_NotComputed", vm.StatusKey);

        vm.Needs.Add(new ProctorNeed(1, 12, 1));
        vm.Candidates.Add(new ProctorCandidate(3, "T3", "Karim"));
        await ((IAsyncRelayCommand)vm.ComputeCommand).ExecuteAsync(null);
        Assert.False(vm.IsEmpty);
    }

    [Fact]
    public async Task ScheduleLoadCommandRaisesIsEmptyNotification()
    {
        FakeExamScheduleService service = new();
        ExamsScheduleViewModel vm = new(service, new RecordingErrorSink())
        {
            CycleCode = "c-prim",
            SchoolYear = "2025/2026",
        };
        List<string?> changed = [];
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        await ((IAsyncRelayCommand)vm.LoadCommand).ExecuteAsync(null);

        Assert.Contains(nameof(vm.IsEmpty), changed);
    }
}
