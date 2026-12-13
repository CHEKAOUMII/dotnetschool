using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.App.Common;
using Pencil2.App.Common.Errors;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Common.Session;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Students;
using Pencil2.App.Students.Views;
using Pencil2.App.Tests.TestSupport;
using Pencil2.Application.Auth;
using Pencil2.Application.Data;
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

    private static readonly string[] CanonicalSections = ["1BAC-1", "1BAC-2"];

    private sealed class FixedSchoolYearProvider(string year = HistoricalYear) : ISchoolYearProvider
    {
        public event Action<string>? ActiveYearChanged { add { } remove { } }

        public Task<IReadOnlyList<string>> ListAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>([year]);

        public Task<string?> GetActiveAsync(CancellationToken ct = default) =>
            Task.FromResult<string?>(year);

        public Task SetActiveAsync(string schoolYear, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 11, 5, 12, 0, 0, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class Session : ICorrectionSession, ICorrectionSessionEvents, IActorProvider
    {
        public ActorContext Current { get; set; } = new(7, Cycle, new HashSet<string> { Roles.Directeur });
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
        public UserError Describe(Exception exception) => new(
            ErrorKind.Unexpected, exception.Message, MessageSeverity.Error, null, string.Empty);
    }

    private sealed class FakeMessages : IMessageService
    {
        public ConfirmResult Result { get; set; } = new(true, "Authorized correction reason", false);
        public Action? OnConfirming { get; set; }

        public Task<ConfirmResult> ConfirmAsync(ConfirmRequest request, CancellationToken ct = default)
        {
            OnConfirming?.Invoke();
            return Task.FromResult(Result);
        }

        public void Toast(string message, MessageSeverity severity = MessageSeverity.Info) { }
        public ILoadingHandle Loading(string message) => throw new NotSupportedException();
        public Task<int> ActionAsync(ActionRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public void ReportValidation(IEnumerable<FieldValidation> issues) { }
        public event EventHandler<(string Message, MessageSeverity Severity)>? ToastRaised { add { } remove { } }
        public event EventHandler<IReadOnlyList<FieldValidation>>? ValidationReported { add { } remove { } }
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
        public AcademicWriteDecision Evaluate(AcademicWriteIntent intent) => AcademicWriteDecision.Allowed;
        public string Require(AcademicWriteIntent intent) => Cycle;
        public Task EnsureWritableAsync(string schoolYear, Capability? capability = null, CancellationToken ct = default) => Task.CompletedTask;
    }

    [Fact]
    public void GatingDisablesAddCommandInHistoricalYear()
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
    public void GatingEnablesCorrectionButtonWhenRowSelectedInHistoricalYear()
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
    public async Task EditorRequiresExplicitEnrollmentReviewBeforeConfirmEnabled()
    {
        var snapshot = CreateSnapshot();

        bool confirmed = false;
        var editor = new StudentMovementCorrectionEditorViewModel(
            new FakeErrorSink(),
            snapshot,
            CanonicalSections,
            () => { confirmed = true; return Task.CompletedTask; },
            () => { });

        Assert.False(editor.CanConfirm);
        Assert.NotNull(editor.ValidationError);

        // Propose internal transfer to 1BAC-2
        editor.ProposedMovementType = MovementType.Internal;
        editor.ProposedToSection = "1BAC-2";
        editor.ProposedStudentSection = "1BAC-2";

        // Change made, but enrollment not explicitly reviewed yet
        Assert.False(editor.EnrollmentExplicitlyReviewed);
        Assert.False(editor.CanConfirm);
        Assert.Contains("يجب التأشير على مراجعة واعتماد قسم ووضعية التلميذ صراحةً", editor.ValidationError);

        // Explicitly confirm enrollment
        editor.EnrollmentExplicitlyReviewed = true;
        Assert.True(editor.CanConfirm);
        Assert.Null(editor.ValidationError);

        Assert.False(confirmed);
        await Assert.IsAssignableFrom<IAsyncRelayCommand>(editor.ConfirmCommand).ExecuteAsync(null);
        Assert.True(confirmed);
    }

    [Fact]
    public async Task ViewModelExecutesCorrectionWithPrepareAndModalReason()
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

        store.Snapshot = CreateSnapshot();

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

    [Fact]
    public async Task ConfirmCorrectionRejectsMidDialogApprovalRevocation()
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

        store.Snapshot = CreateSnapshot();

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

        vm.Editor!.ProposedMovementType = MovementType.Internal;
        vm.Editor.ProposedToSection = "1BAC-2";
        vm.Editor.ProposedStudentSection = "1BAC-2";
        vm.Editor.EnrollmentExplicitlyReviewed = true;

        // While modal is active, user unchecks explicit enrollment review
        messages.OnConfirming = () =>
        {
            vm.Editor.EnrollmentExplicitlyReviewed = false;
        };

        await vm.Editor.ConfirmCommand.ExecuteAsync(null);

        Assert.Empty(store.CorrectedRequests); // NOT executed!
        Assert.False(vm.IsCorrecting);
        Assert.Contains("تم إلغاء إقرار مراجعة التمدرس أثناء نافذة التأكيد", vm.StatusMessage);
    }

    [Fact]
    public async Task ConfirmCorrectionRejectsMidDialogProposalModification()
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

        store.Snapshot = CreateSnapshot();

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

        vm.Editor!.ProposedNotes = "First proposal note";
        vm.Editor.EnrollmentExplicitlyReviewed = true;

        // While modal is active, user modifies proposed notes
        messages.OnConfirming = () =>
        {
            vm.Editor.ProposedNotes = "Modified note while confirm was open";
        };

        await vm.Editor.ConfirmCommand.ExecuteAsync(null);

        Assert.Empty(store.CorrectedRequests); // NOT executed!
        Assert.False(vm.IsCorrecting);
        Assert.Contains("تم تعديل بيانات الحركة أو التمدرس أثناء نافذة التأكيد", vm.StatusMessage);
    }

    [Fact]
    public async Task CancelCorrectionResetsEditorAndStatus()
    {
        var clock = new FixedClock();
        var errors = new FakeErrorSink();
        var prompts = new StubPrompts();
        var session = new Session();
        var store = new FakeMovementCorrectionStore { Snapshot = CreateSnapshot() };
        var guard = new FakeWriteGuard();
        var service = new StudentMovementCorrectionService(store, guard, session, clock);
        var corrections = new CorrectionExecution(session, clock);
        var messages = new FakeMessages();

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

        vm.CancelCorrectionCommand.Execute(null);

        Assert.False(vm.IsCorrecting);
        Assert.Null(vm.Editor);
        Assert.Null(vm.StatusMessage);
    }

    [Fact]
    public async Task ProductionCompositionCreatesViewModelAndEnablesCorrectionWithoutManualInitialization()
    {
        var clock = new FixedClock();
        var errors = new FakeErrorSink();
        var prompts = new StubPrompts();
        var session = new Session();
        var store = new FakeMovementCorrectionStore { Snapshot = CreateSnapshot() };
        var guard = new FakeWriteGuard();
        var corrections = new CorrectionExecution(session, clock);
        var messages = new FakeMessages();

        using ServiceProvider sp = CreateProductionServices(clock, errors, prompts, session, store, guard, corrections, messages);

        // Instantiate through PageViewModelFactory (the production page route)
        var vm = (StudentMovementsViewModel)PageViewModelFactory.Create(sp, typeof(StudentMovementsViewModel));
        vm.SchoolYear = HistoricalYear;

        // 1. Verify ordinary adds disabled in historical year
        Assert.True(vm.IsHistoricalYear);
        Assert.False(vm.CanAddMovement);
        Assert.False(vm.AddCommand.CanExecute(null));

        // 2. Before row selection, correction cannot execute
        Assert.False(vm.HasSelectedMovement);
        Assert.False(vm.CanCorrectHistoricalMovement);
        Assert.False(vm.BeginHistoricalCorrectionCommand.CanExecute(null));

        // 3. Select eligible latest movement row (NO manual InitializeCorrection call!)
        vm.SelectedRow = new StudentMovementRow(
            Id: 10, StudentId: 42, StudentCode: "C123", StudentFullName: "Test Student",
            MovementType: "arrival", FromSection: null, ToSection: "1BAC-1",
            MovementDate: "2024-09-10", Notes: null, SchoolYear: HistoricalYear);

        Assert.True(vm.HasSelectedMovement);
        Assert.True(vm.CanCorrectHistoricalMovement);
        Assert.True(vm.BeginHistoricalCorrectionCommand.CanExecute(null));

        // 4. Executing correction opens the editor
        await vm.BeginHistoricalCorrectionCommand.ExecuteAsync(null);
        Assert.True(vm.IsCorrecting);
        Assert.NotNull(vm.Editor);

        // 5. Freeze proposal and confirm
        vm.Editor.ProposedMovementType = MovementType.Internal;
        vm.Editor.ProposedToSection = "1BAC-2";
        vm.Editor.ProposedStudentSection = "1BAC-2";
        vm.Editor.EnrollmentExplicitlyReviewed = true;

        await vm.Editor.ConfirmCommand.ExecuteAsync(null);

        Assert.Single(store.CorrectedRequests);
        Assert.Equal("Authorized correction reason", store.CorrectedRequests[0].Reason);
        Assert.False(vm.IsCorrecting);
        Assert.Null(vm.Editor);
        Assert.Empty(errors.Errors);
    }

    [Fact]
    public async Task ProductionCompositionSessionEventsInvalidateCorrectionState()
    {
        var clock = new FixedClock();
        var errors = new FakeErrorSink();
        var prompts = new StubPrompts();
        var session = new Session();
        var store = new FakeMovementCorrectionStore { Snapshot = CreateSnapshot() };
        var guard = new FakeWriteGuard();
        var corrections = new CorrectionExecution(session, clock);
        var messages = new FakeMessages();

        using ServiceProvider sp = CreateProductionServices(clock, errors, prompts, session, store, guard, corrections, messages);
        var vm = (StudentMovementsViewModel)PageViewModelFactory.Create(sp, typeof(StudentMovementsViewModel));
        vm.SchoolYear = HistoricalYear;

        vm.SelectedRow = new StudentMovementRow(
            Id: 10, StudentId: 42, StudentCode: "C123", StudentFullName: "Test Student",
            MovementType: "arrival", FromSection: null, ToSection: "1BAC-1",
            MovementDate: "2024-09-10", Notes: null, SchoolYear: HistoricalYear);

        await vm.BeginHistoricalCorrectionCommand.ExecuteAsync(null);
        Assert.True(vm.IsCorrecting);
        Assert.NotNull(vm.Editor);

        // Changing session stamp raises ContextChanged -> cancels correction
        session.ChangeStamp(new CorrectionSessionStamp(1, 2, HistoricalYear));
        Assert.False(vm.IsCorrecting);
        Assert.Null(vm.Editor);
        Assert.Empty(errors.Errors);
    }

    [Fact]
    public void RenderedHistoricalViewBindsToolbarCorrectionButtonAndEnablesOnlyForEligibleSelection()
    {
        WpfTestApp.Run(() =>
        {
            var clock = new FixedClock();
            var errors = new FakeErrorSink();
            var prompts = new StubPrompts();
            var session = new Session();
            var store = new FakeMovementCorrectionStore { Snapshot = CreateSnapshot() };
            var guard = new FakeWriteGuard();
            var corrections = new CorrectionExecution(session, clock);
            var messages = new FakeMessages();

            using ServiceProvider sp = CreateProductionServices(clock, errors, prompts, session, store, guard, corrections, messages);
            var vm = (StudentMovementsViewModel)PageViewModelFactory.Create(sp, typeof(StudentMovementsViewModel));
            vm.SchoolYear = HistoricalYear;

            var view = new StudentMovementsView { DataContext = vm };
            var window = new Window
            {
                Content = view,
                Width = 1000,
                Height = 700,
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -10000,
                Top = -10000,
            };

            try
            {
                window.Show();
                window.UpdateLayout();

                Button toolbarBtn = Assert.Single(
                    Descendants(view).OfType<Button>(),
                    b => AutomationProperties.GetName(b) == "تصحيح أحدث حركة للتلميذ المحدد");

                // Initially, no row is selected
                Assert.False(vm.CanCorrectHistoricalMovement);
                Assert.Null(toolbarBtn.CommandParameter);
                Assert.False(toolbarBtn.Command.CanExecute(toolbarBtn.CommandParameter));
                Assert.False(toolbarBtn.IsEnabled);

                // Select eligible movement row
                vm.SelectedRow = new StudentMovementRow(
                    Id: 10, StudentId: 42, StudentCode: "C123", StudentFullName: "Test Student",
                    MovementType: "arrival", FromSection: null, ToSection: "1BAC-1",
                    MovementDate: "2024-09-10", Notes: null, SchoolYear: HistoricalYear);
                window.UpdateLayout();

                Assert.True(vm.CanCorrectHistoricalMovement);
                Assert.Null(toolbarBtn.CommandParameter);
                Assert.True(toolbarBtn.Command.CanExecute(toolbarBtn.CommandParameter));
                Assert.True(toolbarBtn.IsEnabled);

                // Deselect row
                vm.SelectedRow = null;
                window.UpdateLayout();

                Assert.False(vm.CanCorrectHistoricalMovement);
                Assert.False(toolbarBtn.Command.CanExecute(toolbarBtn.CommandParameter));
                Assert.False(toolbarBtn.IsEnabled);
            }
            finally
            {
                window.Close();
            }
        });
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, index);
            yield return child;
            foreach (DependencyObject nested in Descendants(child))
            {
                yield return nested;
            }
        }
    }

    private static ServiceProvider CreateProductionServices(
        FixedClock clock,
        FakeErrorSink errors,
        StubPrompts prompts,
        Session session,
        FakeMovementCorrectionStore store,
        FakeWriteGuard guard,
        CorrectionExecution corrections,
        FakeMessages messages)
    {
        var services = new ServiceCollection();
        // Production registrations first; test-boundary overrides after, so the
        // fake store wins over EfStudentMovementCorrectionStore.
        services.AddStudentMovementCorrections();
        services.AddSingleton<IStudentRepository>(new StubStudentRepository());
        services.AddSingleton<IUnitOfWork>(new StubUnitOfWork());
        services.AddTransient<StudentQueryService>();
        services.AddTransient<StudentCommandService>();
        services.AddSingleton<IUserPrompts>(prompts);
        services.AddSingleton<ICommandErrorSink>(errors);
        services.AddSingleton<IActorProvider>(session);
        services.AddSingleton<ICorrectionSession>(session);
        services.AddSingleton<ISchoolYearProvider>(new FixedSchoolYearProvider());
        services.AddSingleton<TimeProvider>(clock);
        services.AddSingleton<IAcademicWriteGuard>(guard);
        services.AddSingleton<IStudentMovementCorrectionStore>(store);
        services.AddSingleton<IMessageService>(messages);
        services.AddSingleton(corrections);
        return services.BuildServiceProvider();
    }

    private sealed class StubUnitOfWork : IUnitOfWork
    {
        public Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default) => work(ct);
        public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct = default) => work(ct);
    }

    private sealed class StubStudentRepository : IStudentRepository
    {
        public Task<IReadOnlyList<StudentMovementRow>> ListMovementsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<StudentMovementRow>>([]);
        public Task<MovementStats> GetMovementStatsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(new MovementStats(0, 0, 0, 0));
        public Task<(IReadOnlyList<Student> Rows, int Total)> ListPagedAsync(string schoolYear, string cycleCode, int pageSize, int offset, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<Student>> ListByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<Student>> GetActiveCodesAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Student?> GetByCodeAsync(string code, string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Student?> GetByIdAsync(long id, string cycleCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<Student>> SearchAsync(string schoolYear, string cycleCode, string name, string className, string code, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<long> InsertAsync(Student student, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<BulkUpsertResult> UpsertBulkAsync(IReadOnlyList<StudentBulkUpsert> items, string cycleCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<int> UpdateFieldsAsync(long id, string cycleCode, IReadOnlyDictionary<string, object?> fields, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<int> UpdateFieldsAsync(long id, string cycleCode, IReadOnlyDictionary<string, object?> fields, DateTime? expectedUpdatedAt, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<int> SoftDeleteByIdAsync(long id, string cycleCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<int> SoftDeleteByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<StudentsByStatusResult> GetByStatusAsync(string schoolYear, string cycleCode, string status, string section, string searchTerm, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<int> UpdateStatusBulkAsync(IReadOnlyList<(long StudentId, string Status)> items, string cycleCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<CodeIndexEntry>> ListCodeIndexAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyDictionary<string, string>> ListCodeCyclesAsync(string schoolYear, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> ExistsInAnyCycleAsync(string studentCode, string schoolYear, CancellationToken ct = default) => throw new NotSupportedException();
        public Task InsertMovementAsync(StudentMovement movement, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<int> UpdateSectionAsync(long id, string cycleCode, string section, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<int> UpdateStatusAsync(long id, string cycleCode, StudentStatus status, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<StudentFileRow>> ListFilesByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SetDocumentStatusAsync(string studentCode, string schoolYear, string cycleCode, string docKey, bool isPresent, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<FilesBulkResult> UpsertFilesBulkAsync(IReadOnlyList<FileUpsertItem> items, string cycleCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<int> CountTotalAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<(string? Gender, int Count)>> CountByGenderAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<(string? Section, int Count)>> CountBySectionAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<(string Section, string? Level)>> ListSectionLevelsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<string>> ListSchoolYearsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<string>>([]);
    }

    private static StudentMovementCorrectionSnapshot CreateSnapshot() => new(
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
}
