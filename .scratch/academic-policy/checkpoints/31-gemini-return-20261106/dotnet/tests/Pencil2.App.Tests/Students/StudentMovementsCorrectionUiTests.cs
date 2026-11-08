using System.Globalization;
using Pencil2.App.Common;
using Pencil2.App.Common.Errors;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Students;
using Pencil2.App.Tests.TestSupport;
using Pencil2.Application.Auth;
using Pencil2.Application.Students;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;
using Pencil2.Domain.Students;
using Xunit;

namespace Pencil2.App.Tests.Students;

[Collection(WpfUiCollectionDefinition.Name)]
public sealed class StudentMovementsCorrectionUiTests
{
    private const string HistoricalYear = "2024/2025";
    private const string CurrentYear = "2025/2026";
    private const string Cycle = "qualifiant";

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 11, 5, 12, 0, 0, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class Session : ICorrectionSession, ICorrectionSessionEvents, IActorProvider
    {
        public ActorContext Current { get; set; } = new(7, Cycle, new HashSet<string> { Roles.Admin });
        public CorrectionSessionStamp CorrectionStamp { get; set; } = new(1, 1, HistoricalYear);
        public event Action? ContextChanged;

        public void ChangeActor(ActorContext actor)
        {
            Current = actor;
            ContextChanged?.Invoke();
        }

        public void ChangeStamp(CorrectionSessionStamp stamp)
        {
            CorrectionStamp = stamp;
            ContextChanged?.Invoke();
        }
    }

    private sealed class StubPrompts : IUserPrompts
    {
        public Task<bool> ConfirmAsync(string title, string message, CancellationToken ct = default) => Task.FromResult(true);
        public void Toast(string message, bool isError = false) { }
    }

    private sealed class FakeErrorSink : ICommandErrorSink
    {
        public List<Exception> Errors { get; } = new();
        public void Report(Exception exception) => Errors.Add(exception);
        public UserError Describe(Exception exception) => new("Error", exception.Message);
    }

    private sealed class FakeMessages : IMessageService
    {
        public ConfirmResult Result { get; set; } = new(true, "Authorized correction reason");
        public Task<ConfirmResult> ConfirmAsync(ConfirmRequest request, CancellationToken ct = default) =>
            Task.FromResult(Result);
        public Task AlertAsync(AlertRequest request, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FakeMovementCorrectionStore : IStudentMovementCorrectionStore
    {
        public StudentMovementCorrectionSnapshot? Snapshot { get; set; }
        public List<string> Sections { get; set; } = new() { "1BAC-1", "1BAC-2" };
        public List<StudentMovementCorrectionRequest> CorrectedRequests { get; } = new();

        public Task<StudentMovementCorrectionSnapshot?> ReadSnapshotAsync(int movementId, CancellationToken ct = default) =>
            Task.FromResult(Snapshot);

        public Task<IReadOnlyList<string>> ListCanonicalSectionsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>(Sections);

        public Task CorrectAsync(StudentMovementCorrectionRequest request, CancellationToken ct = default)
        {
            CorrectedRequests.Add(request);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeWriteGuard : IAcademicWriteGuard
    {
        public AcademicWriteDecision Require(AcademicWriteIntent intent) => AcademicWriteDecision.Allowed;
        public Task EnsureWritableAsync(string schoolYear, Capability? capability = null, CancellationToken ct = default) => Task.CompletedTask;
    }

    [Fact]
    public void Gating_DisablesAddCommand_InHistoricalYear()
    {
        var clock = new FixedClock();
        var errors = new FakeErrorSink();
        var prompts = new StubPrompts();

        var vm = new StudentMovementsViewModel(
            queries: null!, commands: null!, prompts: prompts, errors: errors, schoolYears: null, clock: clock)
        {
            SchoolYear = HistoricalYear,
        };

        Assert.True(vm.IsHistoricalYear);
        Assert.False(vm.CanAddMovement);
        Assert.False(vm.AddCommand.CanExecute(null));
    }

    [Fact]
    public void Gating_EnablesCorrectionButton_WhenRowSelectedInHistoricalYear()
    {
        var clock = new FixedClock();
        var errors = new FakeErrorSink();
        var prompts = new StubPrompts();
        var session = new Session();

        var vm = new StudentMovementsViewModel(
            queries: null!, commands: null!, prompts: prompts, errors: errors, schoolYears: null, clock: clock)
        {
            SchoolYear = HistoricalYear,
        };

        vm.InitializeCorrection(
            movementCorrectionService: null,
            correctionSession: session,
            corrections: null,
            messages: null,
            clock: clock);

        Assert.False(vm.CanCorrectHistoricalMovement);

        vm.SelectedRow = new StudentMovementRow(
            Id: 10,
            StudentId: 42,
            StudentCode: "C123",
            StudentFullName: "Test Student",
            MovementType: "arrival",
            FromSection: null,
            ToSection: "1BAC-1",
            MovementDate: "2024-09-10",
            Notes: null,
            SchoolYear: HistoricalYear);

        Assert.True(vm.HasSelectedMovement);
        Assert.True(vm.CanCorrectHistoricalMovement);
    }

    [Fact]
    public void Editor_RequiresExplicitEnrollmentReview_BeforeConfirmEnabled()
    {
        var snapshot = new StudentMovementCorrectionSnapshot(
            MovementId: 10,
            StudentId: 42,
            StudentCode: "C123",
            StudentFullName: "Test Student",
            SchoolYear: HistoricalYear,
            CycleCode: Cycle,
            MovementType: MovementType.Arrival,
            FromSection: null,
            ToSection: "1BAC-1",
            MovementDate: new DateOnly(2024, 9, 10),
            Notes: "Note",
            MovementUpdatedAt: null,
            StudentSection: "1BAC-1",
            StudentStatus: StudentStatus.Active,
            StudentUpdatedAt: null,
            IsLatestMovement: true,
            TimelineHash: "THASH",
            MovementStateHash: "MHASH",
            StudentStateHash: "SHASH");

        bool confirmed = false;
        var editor = new StudentMovementCorrectionEditorViewModel(
            snapshot,
            new[] { "1BAC-1", "1BAC-2" },
            () => { confirmed = true; return Task.CompletedTask; },
            () => { });

        // Without changes and without review
        Assert.False(editor.CanConfirm);
        Assert.NotNull(editor.ValidationError);

        // Make a change: propose internal transfer to 1BAC-2
        editor.ProposedMovementType = MovementType.Internal;
        editor.ProposedToSection = "1BAC-2";
        editor.ProposedStudentSection = "1BAC-2";

        // Change made, but enrollment not explicitly confirmed yet
        Assert.False(editor.EnrollmentExplicitlyReviewed);
        Assert.False(editor.CanConfirm);
        Assert.Contains("يجب التأشير على مراجعة واعتماد قسم ووضعية التلميذ صراحةً", editor.ValidationError);

        // Explicitly confirm enrollment
        editor.EnrollmentExplicitlyReviewed = true;
        Assert.True(editor.CanConfirm);
        Assert.Null(editor.ValidationError);
    }

    [Fact]
    public async Task ViewModel_ExecutesCorrection_WithPrepareAndModalReason()
    {
        var clock = new FixedClock();
        var errors = new FakeErrorSink();
        var prompts = new StubPrompts();
        var session = new Session();
        var store = new FakeMovementCorrectionStore();
        var guard = new FakeWriteGuard();
        var service = new StudentMovementCorrectionService(store, guard, session, clock);
        var corrections = new CorrectionExecution(session, clock);
        var messages = new FakeMessages();

        store.Snapshot = new StudentMovementCorrectionSnapshot(
            MovementId: 10,
            StudentId: 42,
            StudentCode: "C123",
            StudentFullName: "Test Student",
            SchoolYear: HistoricalYear,
            CycleCode: Cycle,
            MovementType: MovementType.Arrival,
            FromSection: null,
            ToSection: "1BAC-1",
            MovementDate: new DateOnly(2024, 9, 10),
            Notes: "Note",
            MovementUpdatedAt: null,
            StudentSection: "1BAC-1",
            StudentStatus: StudentStatus.Active,
            StudentUpdatedAt: null,
            IsLatestMovement: true,
            TimelineHash: "THASH",
            MovementStateHash: "MHASH",
            StudentStateHash: "SHASH");

        var vm = new StudentMovementsViewModel(
            queries: null!, commands: null!, prompts: prompts, errors: errors, schoolYears: null, clock: clock)
        {
            SchoolYear = HistoricalYear,
        };

        vm.InitializeCorrection(service, session, corrections, messages, clock);

        vm.SelectedRow = new StudentMovementRow(
            Id: 10, StudentId: 42, StudentCode: "C123", StudentFullName: "Test Student",
            MovementType: "arrival", FromSection: null, ToSection: "1BAC-1",
            MovementDate: "2024-09-10", Notes: null, SchoolYear: HistoricalYear);

        await vm.BeginHistoricalCorrectionCommand.ExecuteAsync(null);

        Assert.True(vm.IsCorrecting);
        Assert.NotNull(vm.Editor);

        // Edit
        vm.Editor.ProposedMovementType = MovementType.Internal;
        vm.Editor.ProposedToSection = "1BAC-2";
        vm.Editor.ProposedStudentSection = "1BAC-2";
        vm.Editor.EnrollmentExplicitlyReviewed = true;

        await vm.Editor.ConfirmCommand.ExecuteAsync(null);

        Assert.Single(store.CorrectedRequests);
        StudentMovementCorrectionRequest saved = store.CorrectedRequests[0];
        Assert.Equal(MovementType.Internal, saved.ProposedMovementType);
        Assert.Equal("1BAC-2", saved.ProposedStudentSection);
        Assert.Equal("Authorized correction reason", saved.Reason);
        Assert.False(vm.IsCorrecting);
    }
}
