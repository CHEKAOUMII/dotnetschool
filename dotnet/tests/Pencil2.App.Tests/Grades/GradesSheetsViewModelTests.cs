using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Grades;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Windows.Controls;
using System.Windows.Data;
using Pencil2.Contracts.Client;
using Pencil2.App.InputProtection;
using Pencil2.Contracts;
using Pencil2.App.Navigation;
using Pencil2.App.Services.Pilot;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.Application.Grades;
using Pencil2.Application.ImportCenter;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Application.Students;
using Pencil2.App.Services;
using Pencil2.Application.Auth;
using Pencil2.Domain.Students;
using Xunit;

namespace Pencil2.App.Tests.Grades;

/// <summary>M14: a sheet is saved as one atomic batch with audit attribution.</summary>
public sealed class GradesSheetsViewModelTests
{
    [Fact]
    public async Task ActivationLoadsSessionScopeAndNotifiesItsBoundFilter()
    {
        var context = new SessionContext();
        context.SignIn(new SessionUser(1, "admin", null, "admin"));
        var session = new AppSession(context);
        await session.InitializeAfterLoginAsync();
        await session.SetActiveSchoolYearAsync("2026/2027");
        using var vm = new GradesSheetsViewModel(
            new GradeService(new RecordingGradeStore(), TestActorProvider.Admin()), new RecordingErrorSink(),
            schoolYears: session, cycles: session);
        List<string?> changed = [];
        vm.PropertyChanged += (_, args) => changed.Add(args.PropertyName);

        await vm.ActivateAsync();

        Assert.Equal("2026/2027", vm.Filter.SchoolYear);
        Assert.Equal(CycleCodes.Collegial, vm.Filter.CycleCode);
        Assert.Contains(nameof(vm.Filter), changed);
    }

    [Fact]
    public async Task GradesImportNavigatesToTypedCardLocallyAndIsDeniedInPilotWithoutBootstrap()
    {
        var navigation = new RecordingNavigation();
        using var local = new GradesSheetsViewModel(
            new GradeService(new RecordingGradeStore(), TestActorProvider.Admin()), new RecordingErrorSink(),
            navigation: navigation);
        Assert.True(local.OpenImportCommand.CanExecute(null));
        await ((IAsyncRelayCommand)local.OpenImportCommand).ExecuteAsync(null);
        Assert.Equal("settings-imports", navigation.LastPageId);
        Assert.Equal(ImportKind.Grades, navigation.LastParameter);

        // Pilot mode without a bootstrap (no Supported/Allowed/ImportWrite grant) fails closed.
        using var pilotSession = new PilotSessionState(
            new ServerPilotOptions(Enabled: true, BaseUrl: "https://staging.example.test/"),
            new SessionContext());
        using var pilot = new GradesSheetsViewModel(
            new GradeService(new RecordingGradeStore(), TestActorProvider.Admin()), new RecordingErrorSink(),
            navigation: navigation, pilotSession: pilotSession);
        Assert.False(pilot.OpenImportCommand.CanExecute(null));
    }

    [Fact]
    public async Task RealtimeReadCannotReplaceGradeTextEditedWhileTheReadIsPending()
    {
        var original = new GradePage { Total = 1, Rows = [Record(1)] };
        var store = new RecordingGradeStore { Page = original };
        using var vm = ViewModel(store);
        await vm.LoadAsync();
        var row = Assert.Single(vm.Rows);
        vm.SelectedRow = row;

        var incoming = new TaskCompletionSource<GradePage>(TaskCreationOptions.RunContinuationsAsynchronously);
        store.DelayedRead = incoming.Task;
        Task<bool> read = vm.ReconcileRealtimeAsync(() => true, default);
        Assert.False(read.IsCompleted);
        row.GradeText = "17";
        incoming.SetResult(new GradePage { Total = 0, Rows = [] });

        Assert.False(await read);
        Assert.Same(row, Assert.Single(vm.Rows));
        Assert.Same(row, vm.SelectedRow);
        Assert.Equal("17", row.GradeText);
        Assert.True(vm.IsDirty);
        Assert.Empty(store.Batches);
    }

    [Fact]
    public async Task CleanRealtimeReadKeepsScopeAndDoesNotSelectAnotherGradeWhenOneDisappears()
    {
        var store = new RecordingGradeStore { Page = new GradePage { Total = 1, Rows = [Record(1)] } };
        using var vm = ViewModel(store);
        await vm.LoadAsync();
        vm.SelectedRow = Assert.Single(vm.Rows);
        store.Page = new GradePage { Total = 1, Rows = [Record(2)] };

        Assert.True(await vm.ReconcileRealtimeAsync(() => true, default));
        Assert.Equal(2, Assert.Single(vm.Rows).Id);
        Assert.Null(vm.SelectedRow);
        Assert.Equal("1A", vm.Filter.ClassName);
        Assert.False(vm.IsDirty);
    }

    private sealed class RecordingNavigation : INavigationService
    {
        public string? CurrentPageId => "grades-sheets";
        public object? CurrentViewModel => null;
        public IReadOnlyCollection<string> RegisteredPageIds => ["grades-sheets", "settings-imports"];
        public string? LastPageId { get; private set; }
        public object? LastParameter { get; private set; }
        public event EventHandler<string>? Navigated;

        public void RegisterFactory(string pageId, Func<object> viewModelFactory) { }
        public Task<bool> CanLeaveAsync(CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> NavigateAsync(string pageId, CancellationToken ct = default)
        {
            LastPageId = pageId;
            LastParameter = null;
            Navigated?.Invoke(this, pageId);
            return Task.FromResult(true);
        }
        public Task<bool> NavigateAsync(string pageId, object? parameter, CancellationToken ct = default)
        {
            LastPageId = pageId;
            LastParameter = parameter;
            Navigated?.Invoke(this, pageId);
            return Task.FromResult(true);
        }
    }

    private sealed class RecordingGradeStore : IGradeStore
    {
        public List<(IReadOnlyList<GradeRecord> Records, string? Actor)> Batches { get; } = new();
        public Exception? Failure { get; init; }
        public TaskCompletionSource<IReadOnlyList<GradeWriteResult>>? Delayed { get; set; }
        public GradePage Page { get; set; } = new();
        public Task<GradePage>? DelayedRead { get; set; }
        public IReadOnlyList<GradeWriteResult>? ResultsToReturn { get; set; }

        public Task<GradePage> ListAsync(GradeFilter filter, CancellationToken ct = default) =>
            DelayedRead?.WaitAsync(ct) ?? Task.FromResult(Page);

        public Task<IReadOnlyList<GradeRecord>> ListByStudentAsync(
            string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<GradeRecord>>(Array.Empty<GradeRecord>());

        public Task<IReadOnlyList<GradeRecord>> ListByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<GradeRecord>>(Array.Empty<GradeRecord>());

        public Task<IReadOnlyList<GradeRecord>> ListZeroGradesAsync(
            GradeFilter filter, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<GradeRecord>>(Array.Empty<GradeRecord>());

        public Task SaveAsync(GradeRecord record, string? actor, CancellationToken ct = default) =>
            throw new InvalidOperationException("the sheet must save through SaveManyAsync");

        public Task SaveManyAsync(
            IReadOnlyList<GradeRecord> records, string? actor, CancellationToken ct = default)
        {
            if (Failure is not null)
            {
                throw Failure;
            }

            Batches.Add((records, actor));
            return Task.CompletedTask;
        }

        public async Task<IReadOnlyList<GradeWriteResult>> SaveManyWithResultsAsync(
            IReadOnlyList<GradeRecord> records, string? actor, CancellationToken ct = default)
        {
            if (Delayed is not null)
            {
                Batches.Add((records, actor));
                return await Delayed.Task;
            }
            if (ResultsToReturn is not null)
            {
                Batches.Add((records, actor));
                return ResultsToReturn;
            }

            await SaveManyAsync(records, actor, ct).ConfigureAwait(false);
            return Array.Empty<GradeWriteResult>();
        }

        public Task DeleteAsync(int id, string? actor, string? reason, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed class FakeStudentRepo : IStudentRepository
    {
        public List<Student> Students { get; } = [];
        public int ListByYearCalls { get; private set; }
        public List<string[]> DisplayNameRequests { get; } = [];
        public int ListSectionLevelsCalls { get; private set; }

        public Task<IReadOnlyList<Student>> ListByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            ListByYearCalls++;
            return Task.FromResult<IReadOnlyList<Student>>(Students);
        }

        public Task<(IReadOnlyList<Student> Rows, int Total)> ListPagedAsync(string schoolYear, string cycleCode, int pageSize, int offset, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<Student>> GetActiveCodesAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<Student>>(Students);

        public Task<Student?> GetByCodeAsync(string code, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task<IReadOnlyList<(string Code, string Name)>> ListDisplayNamesAsync(
            IReadOnlyCollection<string> codes, string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            DisplayNameRequests.Add(codes.ToArray());
            var requested = new HashSet<string>(codes, StringComparer.OrdinalIgnoreCase);
            return Task.FromResult<IReadOnlyList<(string Code, string Name)>>(Students
                .Where(student => student.SchoolYear == schoolYear && student.CycleCode == cycleCode
                    && student.ArchivedAt is null && requested.Contains(student.Code))
                .Select(student => (student.Code, student.FullName))
                .ToArray());
        }

        public Task<Student?> GetByIdAsync(long id, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<Student>> SearchAsync(string schoolYear, string cycleCode, string name, string className, string code, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<long> InsertAsync(Student student, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<BulkUpsertResult> UpsertBulkAsync(IReadOnlyList<StudentBulkUpsert> items, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> UpdateFieldsAsync(long id, string cycleCode, IReadOnlyDictionary<string, object?> fields, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> SoftDeleteByIdAsync(long id, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> SoftDeleteByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<StudentsByStatusResult> GetByStatusAsync(string schoolYear, string cycleCode, string status, string section, string searchTerm, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> UpdateStatusBulkAsync(IReadOnlyList<(long StudentId, string Status)> items, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<CodeIndexEntry>> ListCodeIndexAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyDictionary<string, string>> ListCodeCyclesAsync(string schoolYear, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<StudentMovementRow>> ListMovementsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<MovementStats> GetMovementStatsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<bool> ExistsInAnyCycleAsync(string studentCode, string schoolYear, CancellationToken ct = default) => throw new NotImplementedException();
        public Task InsertMovementAsync(StudentMovement movement, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> UpdateSectionAsync(long id, string cycleCode, string section, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> UpdateStatusAsync(long id, string cycleCode, StudentStatus status, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<StudentFileRow>> ListFilesByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task SetDocumentStatusAsync(string studentCode, string schoolYear, string cycleCode, string docKey, bool isPresent, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<FilesBulkResult> UpsertFilesBulkAsync(IReadOnlyList<FileUpsertItem> items, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> CountTotalAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<(string? Gender, int Count)>> CountByGenderAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<(string? Section, int Count)>> CountBySectionAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<(string Section, string? Level)>> ListSectionLevelsAsync(string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            ListSectionLevelsCalls++;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var rows = new List<(string Section, string? Level)>();
            foreach (Student student in Students)
            {
                string section = student.Section?.Trim() ?? string.Empty;
                if (student.ArchivedAt is null && section.Length > 0
                    && string.Equals(student.SchoolYear, schoolYear, StringComparison.Ordinal)
                    && string.Equals(student.CycleCode, cycleCode, StringComparison.Ordinal)
                    && seen.Add(section))
                {
                    rows.Add((section, student.Level));
                }
            }

            return Task.FromResult<IReadOnlyList<(string Section, string? Level)>>(rows);
        }
        public Task<IReadOnlyList<string>> ListSchoolYearsAsync(CancellationToken ct = default) => throw new NotImplementedException();
    }

    private sealed class FakeMessages : IMessageService
    {
        public bool ConfirmAnswer { get; set; } = true;
        public int ConfirmCalls { get; private set; }
        public ConfirmRequest? LastRequest { get; private set; }

        public Task<ConfirmResult> ConfirmAsync(ConfirmRequest request, CancellationToken ct = default)
        {
            ConfirmCalls++;
            LastRequest = request;
            return Task.FromResult(new ConfirmResult(ConfirmAnswer, null, false));
        }

        public void Toast(string message, MessageSeverity severity = MessageSeverity.Info) { }
        public ILoadingHandle Loading(string message) => throw new NotImplementedException();
        public ActionRequest? Conflict { get; private set; }
        public Task<int> ActionAsync(ActionRequest request, CancellationToken ct = default)
        {
            Conflict = request;
            return Task.FromResult(1);
        }
        public void ReportValidation(IEnumerable<FieldValidation> issues) { }
        public event EventHandler<(string Message, MessageSeverity Severity)>? ToastRaised { add { } remove { } }
        public event EventHandler<IReadOnlyList<FieldValidation>>? ValidationReported { add { } remove { } }
    }

    private static GradesSheetsViewModel ViewModel(
        IGradeStore store,
        ICommandErrorSink? errors = null,
        IStudentRepository? students = null,
        IMessageService? messages = null, PilotSessionState? pilot = null)
    {
        var viewModel = new GradesSheetsViewModel(
            new GradeService(store, TestActorProvider.Admin(), clock: new AcademicYear2025Clock()),
            errors ?? new RecordingErrorSink(),
            null,
            students,
            messages, pilotSession: pilot);
        viewModel.Filter.SchoolYear = "2025/2026";
        viewModel.Filter.CycleCode = CycleCodes.Collegial;
        viewModel.Filter.ClassName = "1A";
        viewModel.Filter.Subject = "MATH";
        viewModel.Filter.Semester = "1";
        viewModel.SectionOptions.Add(new GradesLookupOption("1A", "القسم 1A", null, "1A"));
        viewModel.SubjectOptions.Add(new GradesLookupOption("MATH", "الرياضيات", null, "MATH"));
        return viewModel;
    }

    private static GradeRowViewModel Row(int id, string code, double? grade = 15) => new()
    {
        Id = id,
        StudentCode = code,
        Subject = "Math",
        Grade = grade,
    };

    private static GradeRecord Record(int id) => new()
    {
        Id = id,
        SchoolYear = "2025/2026",
        CycleCode = CycleCodes.Collegial,
        StudentCode = "S0001",
        Subject = "Math",
        Grade = 15,
    };

    private sealed class SyntheticDraftServer : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("/api/v1/drafts/access", request.RequestUri?.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new DraftAccessResponse(1, "synthetic", "school", new byte[32], DraftOutcome.Unknown)),
            });
        }
    }

    private static PilotSessionState SignIn(HttpClient http, string directory)
    {
        var uri = http.BaseAddress!;
        var session = new PilotSessionState(new ServerPilotOptions(Enabled: true, BaseUrl: uri.AbsoluteUri),
            new SessionContext(), _ => new Pencil2HttpPilotClient(http)) { DraftDirectory = directory };
        session.CompleteLoginAsync(uri, new(Guid.NewGuid().ToString("N"), DateTimeOffset.UtcNow.AddHours(1),
            new(1, "synthetic", null, Roles.Directeur, false, [CycleCodes.Collegial], "2025/2026", 1)));
        session.SyncDestination(CycleCodes.Collegial, "2025/2026");
        return session;
    }

    [Fact]
    public async Task DraftSurvivesAbruptTerminationWithUncommittedGradeText()
    {
        using var http = new HttpClient(new SyntheticDraftServer()) { BaseAddress = new Uri("https://grades.example.test/") };
        var store = new RecordingGradeStore { Page = new() { Rows = [Record(1)], Total = 1 } };
        await InputProtection.AbruptEditorExit.VerifyAsync<GradesSheetsViewModelTests>(
            nameof(DraftSurvivesAbruptTerminationWithUncommittedGradeText), async (directory, ready) =>
            {
                using var pilot = SignIn(http, directory);
                using var editor = ViewModel(store, messages: new InputProtection.DraftTests.Dialogs(), pilot: pilot);
                await editor.LoadAsync();
                var written = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                editor.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(editor.DraftStatus) && editor.DraftStatus?.StartsWith(
                        "مسودة على هذا الجهاز", StringComparison.Ordinal) == true) { written.TrySetResult(); }
                };
                var cell = new TextBox { DataContext = Assert.Single(editor.Rows) };
                cell.SetBinding(TextBox.TextProperty, new Binding("GradeText") { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
                cell.SetCurrentValue(TextBox.TextProperty, "16,");
                await written.Task.WaitAsync(TimeSpan.FromSeconds(12));
                Assert.Equal("16,", cell.Text);
                Assert.Empty(store.Batches);
                await ready();
                GC.KeepAlive(cell);
            }, async directory =>
            {
                using var pilot = SignIn(http, directory);
                using var next = ViewModel(store, messages: new InputProtection.DraftTests.Dialogs(), pilot: pilot);
                await next.LoadAsync();
                Assert.True(next.IsDirty);
                Assert.Equal("16,", Assert.Single(next.Rows).GradeText);
                Assert.True(next.Rows[0].HasParseError);
                Assert.Empty(store.Batches);
            });
    }

    [Fact]
    public async Task DelayedGradeBatchAcknowledgesOnlyTheSubmittedVersions()
    {
        var store = new RecordingGradeStore { Page = new() { Rows = [Record(1), Record(2)], Total = 2 },
            Delayed = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        using var vm = ViewModel(store);
        await vm.LoadAsync();
        vm.Rows[0].GradeText = "12";
        Task save = vm.SaveAsync();
        vm.Rows[0].GradeText = "17,";
        vm.Rows[1].GradeText = "16";
        var stamp = DateTime.UtcNow;
        store.Delayed.SetResult([new(1, "update", 15, null, 12, null, stamp)]);
        await save;
        Assert.True(vm.IsDirty);
        Assert.All(vm.Rows, row => Assert.True(row.IsDirty));
        Assert.Equal("17,", vm.Rows[0].GradeText);
        Assert.Equal(stamp, vm.Rows[0].OriginalUpdatedAt);
        await vm.SaveAsync();
        Assert.Single(store.Batches);
        store.Delayed = null;
        vm.Rows[0].GradeText = "17,5";
        await vm.SaveAsync();
        Assert.Equal(2, store.Batches.Count);
        Assert.Equal(17.5, store.Batches[1].Records[0].Grade);
        Assert.Equal(stamp, store.Batches[1].Records[0].ExpectedUpdatedAt);
        Assert.False(vm.IsDirty);
    }

    [Fact]
    public async Task LostGradeResponseRetriesOnlyTheFrozenBatchThenSavesNewEditsSeparately()
    {
        var store = new RecordingGradeStore { Page = new() { Rows = [Record(1), Record(2)], Total = 2 },
            Delayed = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        using var vm = ViewModel(store);
        await vm.LoadAsync();
        vm.Rows[0].GradeText = "12";
        Task send = vm.SaveAsync();
        store.Delayed.SetException(new HttpRequestException("simulated transport failure"));
        await send;
        Assert.True(vm.IsDirty);
        vm.Rows[0].GradeText = "14,5";
        vm.Rows[1].GradeText = "11";
        store.Delayed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task retry = vm.SaveAsync();
        var stamp = DateTime.UtcNow;
        store.Delayed.SetResult([new(1, "update", 15, null, 12, null, stamp)]);
        await retry;
        Assert.Equal(2, store.Batches.Count);
        Assert.All(store.Batches, batch => Assert.Equal(12, Assert.Single(batch.Records).Grade));
        Assert.True(vm.IsDirty);
        Assert.Equal("14,5", vm.Rows[0].GradeText);
        store.Delayed = null;
        await vm.SaveAsync();
        Assert.Equal(3, store.Batches.Count);
        var latest = store.Batches[2].Records;
        Assert.Equal(14.5, latest[0].Grade);
        Assert.Equal(stamp, latest[0].ExpectedUpdatedAt);
        Assert.Equal(11, latest[1].Grade);
        Assert.False(vm.IsDirty);
    }

    [Fact]
    public async Task DraftConflictOffersThreeValuesAndPreservesOtherCellsForReview()
    {
        var dialogs = new FakeMessages();
        var first = Record(1);
        first.UpdatedAt = DateTime.UtcNow.AddHours(-1);
        var store = new RecordingGradeStore { Page = new() { Rows = [first, Record(2)], Total = 2 } };
        using var old = ViewModel(store);
        await old.LoadAsync();
        old.Rows[0].GradeText = "17";
        old.Rows[1].GradeText = "13,";
        var cells = old.CaptureCells();
        first.UpdatedAt = DateTime.UtcNow;
        first.Grade = 12;
        using var fresh = ViewModel(store, messages: dialogs);
        await fresh.LoadAsync();
        Assert.True(await fresh.RestoreCellsAsync(new(1, 1, DateTimeOffset.UtcNow, cells, null), DraftOutcome.Unknown, default));
        Assert.Contains("15", dialogs.Conflict!.Message);
        Assert.Contains("12", dialogs.Conflict.Message);
        Assert.Contains("17", dialogs.Conflict.Message);
        Assert.Equal(17, fresh.Rows[0].Grade);
        Assert.Equal("13,", fresh.Rows[1].GradeText);
        Assert.True(fresh.Rows[1].HasParseError);
        Assert.Equal(first.UpdatedAt, fresh.Rows[0].OriginalUpdatedAt);
        Assert.Empty(store.Batches);
    }

    [Fact]
    public async Task SaveWritesOneBatchWithTheCurrentActor()
    {
        var store = new RecordingGradeStore();
        GradesSheetsViewModel viewModel = ViewModel(store);
        viewModel.Rows.Add(Row(1, "S0001"));
        viewModel.Rows.Add(Row(2, "S0002", 12));

        await viewModel.SaveAsync();

        var batch = Assert.Single(store.Batches);
        Assert.Equal(2, batch.Records.Count);
        Assert.Equal("1", batch.Actor);
        Assert.Equal("2 نتيجة محفوظة", viewModel.StatusMessage);
        Assert.False(viewModel.IsBusy);
    }

    [Fact]
    public async Task InvalidRowPreventsAnyWrite()
    {
        var store = new RecordingGradeStore();
        GradesSheetsViewModel viewModel = ViewModel(store);
        viewModel.Rows.Add(Row(1, "S0001"));
        viewModel.Rows.Add(Row(2, "S0002", grade: 25));

        await viewModel.SaveAsync();

        Assert.Empty(store.Batches);
        Assert.NotNull(viewModel.StatusMessage);
        Assert.False(viewModel.IsBusy);
    }

    [Fact]
    public async Task StoreFailureIsReportedWithoutASuccessMessage()
    {
        var store = new RecordingGradeStore { Failure = new InvalidOperationException("db down") };
        GradesSheetsViewModel viewModel = ViewModel(store);
        viewModel.Rows.Add(Row(1, "S0001"));

        await viewModel.SaveAsync();

        Assert.Empty(store.Batches);
        Assert.Equal("db down", viewModel.StatusMessage);
        Assert.False(viewModel.IsBusy);
    }

    [Fact]
    public async Task LoadCarriesTheOpenedRevisionIntoTheSaveBatch()
    {
        var stamp = new DateTime(2025, 9, 1, 8, 0, 0, DateTimeKind.Utc);
        GradeRecord loaded = Record(1);
        loaded.UpdatedAt = stamp;
        var store = new RecordingGradeStore
        {
            Page = new GradePage { Total = 1, Rows = [loaded] },
        };
        GradesSheetsViewModel viewModel = ViewModel(store);

        await viewModel.LoadAsync();
        GradeRowViewModel row = Assert.Single(viewModel.Rows);
        Assert.Equal(stamp, row.OriginalUpdatedAt);

        row.Grade = 18;
        await viewModel.SaveAsync();

        GradeRecord saved = Assert.Single(Assert.Single(store.Batches).Records);
        Assert.Equal(stamp, saved.ExpectedUpdatedAt);
        Assert.False(saved.ExpectAbsent);
    }

    [Fact]
    public async Task SuccessfulSaveRefreshesTheRowRevisionFromTheWriteResult()
    {
        var openedStamp = new DateTime(2025, 9, 1, 8, 0, 0, DateTimeKind.Utc);
        var savedStamp = new DateTime(2025, 9, 1, 9, 30, 0, DateTimeKind.Utc);
        var savedStamp2 = new DateTime(2025, 9, 1, 10, 15, 0, DateTimeKind.Utc);
        GradeRecord loaded = Record(1);
        loaded.UpdatedAt = openedStamp;
        var store = new RecordingGradeStore
        {
            Page = new GradePage { Total = 1, Rows = [loaded] },
            ResultsToReturn =
            [
                new GradeWriteResult(1, GradeImportChangeActions.Update, 15, null, 18, null, savedStamp),
            ],
        };
        GradesSheetsViewModel viewModel = ViewModel(store);
        await viewModel.LoadAsync();
        GradeRowViewModel row = Assert.Single(viewModel.Rows);

        row.Grade = 18;
        await viewModel.SaveAsync();

        Assert.False(row.IsDirty);
        Assert.Equal(savedStamp, row.OriginalUpdatedAt);

        // A second edit in the same session must send the refreshed revision,
        // not the stamp from when the sheet was opened.
        store.ResultsToReturn =
        [
            new GradeWriteResult(1, GradeImportChangeActions.Update, 18, null, 19, null, savedStamp2),
        ];
        row.Grade = 19;
        await viewModel.SaveAsync();

        GradeRecord secondSave = Assert.Single(store.Batches[^1].Records);
        Assert.Equal(savedStamp, secondSave.ExpectedUpdatedAt);
        Assert.Equal(savedStamp2, row.OriginalUpdatedAt);
    }

    [Fact]
    public async Task ConcurrentChangeShowsArabicReloadGuidanceAndKeepsEditsDirty()
    {
        var store = new RecordingGradeStore
        {
            Failure = new BusinessRuleException(
                "تم تعديل سجل النقطة في جلسة أخرى؛ يرجى إعادة التحميل.",
                "CONCURRENT_CHANGE"),
            Page = new GradePage { Total = 1, Rows = [Record(1)] },
        };
        GradesSheetsViewModel viewModel = ViewModel(store);
        await viewModel.LoadAsync();
        GradeRowViewModel row = Assert.Single(viewModel.Rows);

        row.Grade = 18;
        await viewModel.SaveAsync();

        Assert.Equal(
            "تم تعديل سجل النقطة في جلسة أخرى؛ أعد تحميل كشف النقط ثم حاول مجدداً.",
            viewModel.StatusMessage);
        Assert.True(row.IsDirty);
        Assert.True(viewModel.IsDirty);
    }

    [Fact]
    public async Task EmptySheetDoesNotCallTheStore()
    {
        var store = new RecordingGradeStore();
        GradesSheetsViewModel viewModel = ViewModel(store);

        await viewModel.SaveAsync();

        Assert.Empty(store.Batches);
        Assert.Equal("لا توجد درجات للحفظ", viewModel.StatusMessage);
    }

    [Fact]
    public void IsEmptyStartsTrue()
    {
        GradesSheetsViewModel viewModel = ViewModel(new RecordingGradeStore());

        Assert.True(viewModel.IsEmpty);
    }

    [Fact]
    public async Task LoadingOneRecordMakesIsEmptyFalse()
    {
        var store = new RecordingGradeStore
        {
            Page = new GradePage { Total = 1, Rows = [Record(1)] },
        };
        GradesSheetsViewModel viewModel = ViewModel(store);

        await viewModel.LoadAsync();

        Assert.False(viewModel.IsEmpty);
    }

    [Fact]
    public async Task LoadingAnEmptyPageMakesIsEmptyTrueAgain()
    {
        var store = new RecordingGradeStore
        {
            Page = new GradePage { Total = 1, Rows = [Record(1)] },
        };
        GradesSheetsViewModel viewModel = ViewModel(store);
        await viewModel.LoadAsync();
        Assert.False(viewModel.IsEmpty);

        store.Page = new GradePage();
        await viewModel.LoadAsync();

        Assert.True(viewModel.IsEmpty);
    }

    [Fact]
    public async Task LoadingRaisesPropertyChangedForIsEmpty()
    {
        var store = new RecordingGradeStore
        {
            Page = new GradePage { Total = 1, Rows = [Record(1)] },
        };
        GradesSheetsViewModel viewModel = ViewModel(store);
        var raised = new List<string?>();
        bool? isEmptyWhenRaised = null;
        viewModel.PropertyChanged += (_, e) =>
        {
            raised.Add(e.PropertyName);
            if (e.PropertyName == nameof(GradesSheetsViewModel.IsEmpty))
            {
                isEmptyWhenRaised = viewModel.IsEmpty;
            }
        };

        await ((IAsyncRelayCommand)viewModel.LoadCommand).ExecuteAsync(null);

        Assert.Contains(nameof(GradesSheetsViewModel.IsEmpty), raised);
        Assert.False(isEmptyWhenRaised ?? true);
    }

    [Fact]
    public async Task EditingOneRowSavesOnlyDirtyRowAndUntouchedRowsAreNotOverwritten()
    {
        var store = new RecordingGradeStore();
        GradesSheetsViewModel viewModel = ViewModel(store);
        var row1 = Row(1, "S0001", 10);
        var row2 = Row(2, "S0002", 12);
        row1.MarkClean();
        row2.MarkClean();
        viewModel.Rows.Add(row1);
        viewModel.Rows.Add(row2);

        // Edit row 1 only
        row1.Grade = 15;
        Assert.True(row1.IsDirty);
        Assert.False(row2.IsDirty);

        await viewModel.SaveAsync();

        var batch = Assert.Single(store.Batches);
        var saved = Assert.Single(batch.Records);
        Assert.Equal("S0001", saved.StudentCode);
        Assert.Equal(15, saved.Grade);
        Assert.Equal("1 نتيجة محفوظة", viewModel.StatusMessage);
        Assert.False(row1.IsDirty);
        Assert.False(viewModel.IsDirty);
    }

    [Fact]
    public async Task SavingASecondTimeWithoutEditsIsNoOp()
    {
        var store = new RecordingGradeStore();
        GradesSheetsViewModel viewModel = ViewModel(store);
        var row1 = Row(1, "S0001", 10);
        viewModel.Rows.Add(row1);

        await viewModel.SaveAsync();
        Assert.Single(store.Batches);
        Assert.False(row1.IsDirty);
        Assert.False(viewModel.IsDirty);

        // Second save without edits
        await viewModel.SaveAsync();
        Assert.Single(store.Batches);
        Assert.Equal("لا توجد تغييرات للحفظ", viewModel.StatusMessage);
    }

    [Fact]
    public async Task StoreExceptionRoutesThroughCommandErrorSink()
    {
        var expectedEx = new InvalidOperationException("db failed");
        var store = new RecordingGradeStore { Failure = expectedEx };
        var errorSink = new RecordingErrorSink();
        GradesSheetsViewModel viewModel = ViewModel(store, errorSink);
        viewModel.Rows.Add(Row(1, "S0001", 14));

        await viewModel.SaveAsync();

        Assert.Empty(store.Batches);
        Assert.Contains(expectedEx, errorSink.Described);
        Assert.Equal(expectedEx.Message, viewModel.StatusMessage);
    }

    [Fact]
    public async Task LoadedRowsCarryStudentNamesAndStartClean()
    {
        var store = new RecordingGradeStore
        {
            Page = new GradePage { Total = 1, Rows = [Record(1)] },
        };
        var students = new FakeStudentRepo();
        students.Students.Add(new Student
        {
            Code = "S0001",
            FullName = "أحمد المنصوري",
            SchoolYear = "2025/2026",
            CycleCode = CycleCodes.Collegial,
        });

        GradesSheetsViewModel viewModel = ViewModel(store, students: students);

        await viewModel.LoadAsync();

        var row = Assert.Single(viewModel.Rows);
        Assert.Equal("أحمد المنصوري", row.StudentName);
        Assert.False(row.IsDirty);
        Assert.False(viewModel.IsDirty);
    }

    [Fact]
    public async Task LoadResolvesPageNamesByCodeWithoutLoadingWholeRoster()
    {
        static GradeRecord GradeRow(int id, string code) => new()
        {
            Id = id,
            SchoolYear = "2025/2026",
            CycleCode = CycleCodes.Collegial,
            StudentCode = code,
            Subject = "Math",
            Grade = 15,
        };
        var store = new RecordingGradeStore
        {
            Page = new GradePage
            {
                Total = 4,
                Rows = [GradeRow(1, "S0001"), GradeRow(2, "S0002"), GradeRow(3, "s0001"), GradeRow(4, "S9999")],
            },
        };
        var students = new FakeStudentRepo();
        students.Students.Add(new Student
        {
            Code = "S0001",
            FullName = "أحمد المنصوري",
            SchoolYear = "2025/2026",
            CycleCode = CycleCodes.Collegial,
        });
        students.Students.Add(new Student
        {
            Code = "S0002",
            FullName = "اسم مؤرشف لا يظهر",
            SchoolYear = "2025/2026",
            CycleCode = CycleCodes.Collegial,
            ArchivedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
        });
        students.Students.Add(new Student
        {
            Code = "S7777",
            FullName = "تلميذ خارج الصفحة",
            SchoolYear = "2025/2026",
            CycleCode = CycleCodes.Collegial,
        });

        GradesSheetsViewModel viewModel = ViewModel(store, students: students);
        await viewModel.LoadAsync();

        Assert.Equal(
            ["أحمد المنصوري", string.Empty, "أحمد المنصوري", string.Empty],
            viewModel.Rows.Select(row => row.StudentName).ToArray());
        Assert.All(viewModel.Rows, row => Assert.False(row.IsDirty));
        Assert.Equal(0, students.ListByYearCalls);
        Assert.Equal(["S0001", "S0002", "S9999"], Assert.Single(students.DisplayNameRequests));
    }

    [Fact]
    public async Task RefreshFilterOptionsUsesDistinctSectionLevelsWithoutRoster()
    {
        // Phase 3 (page-data-loading-plan): section options come from the
        // distinct section/level projection, not a full-roster read. Archived
        // students contribute no section, matching the previous roster read.
        var students = new FakeStudentRepo();
        students.Students.Add(new Student
        {
            Code = "S1", FullName = "أ", Section = "1A",
            SchoolYear = "2025/2026", CycleCode = CycleCodes.Collegial,
        });
        students.Students.Add(new Student
        {
            Code = "S2", FullName = "ب", Section = "2A",
            SchoolYear = "2025/2026", CycleCode = CycleCodes.Collegial,
        });
        students.Students.Add(new Student
        {
            Code = "S3", FullName = "ج", Section = "3A",
            SchoolYear = "2025/2026", CycleCode = CycleCodes.Collegial,
            ArchivedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
        });

        GradesSheetsViewModel viewModel = ViewModel(new RecordingGradeStore(), students: students);
        await viewModel.RefreshFilterOptionsAsync();

        Assert.Equal(["1A", "2A"], viewModel.SectionOptions.Select(option => option.Code).ToArray());
        Assert.Equal(0, students.ListByYearCalls);
        Assert.Equal(1, students.ListSectionLevelsCalls);
    }

    [Fact]
    public void EditingRowMarksPageDirty()
    {
        GradesSheetsViewModel viewModel = ViewModel(new RecordingGradeStore());
        var row = new GradeRowViewModel(() => viewModel.MarkDirty());
        viewModel.Rows.Add(row);
        viewModel.ClearDirty();
        Assert.False(viewModel.IsDirty);

        row.Grade = 17;
        Assert.True(row.IsDirty);
        Assert.True(viewModel.IsDirty);
    }

    [Fact]
    public async Task ReloadingWhenDirtyPromptsConfirmationAndCancellingAbortsReload()
    {
        var store = new RecordingGradeStore
        {
            Page = new GradePage { Total = 1, Rows = [Record(1)] },
        };
        var messages = new FakeMessages { ConfirmAnswer = false };
        GradesSheetsViewModel viewModel = ViewModel(store, messages: messages);
        await viewModel.LoadAsync();
        Assert.Single(viewModel.Rows);

        // Edit row to make page dirty
        viewModel.Rows[0].Grade = 19;
        Assert.True(viewModel.Rows[0].IsDirty);
        viewModel.MarkDirty();

        store.Page = new GradePage { Total = 0, Rows = [] };

        // Attempt reload, cancelled
        await viewModel.LoadAsync();

        Assert.Equal(1, messages.ConfirmCalls);
        // Rows not cleared because reload cancelled
        Assert.Single(viewModel.Rows);
        Assert.Equal(19, viewModel.Rows[0].Grade);

        // Allow confirm
        messages.ConfirmAnswer = true;
        await viewModel.LoadAsync();
        Assert.Equal(2, messages.ConfirmCalls);
        Assert.Empty(viewModel.Rows);
        Assert.False(viewModel.IsDirty);
    }
}
