using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.App.Common;
using Pencil2.App.Common.Errors;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Students;
using Pencil2.App.Students.Views;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.App.Tests.TestSupport;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Data;
using Pencil2.Application.Students;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;
using Pencil2.Domain.Students;
using Xunit;

namespace Pencil2.App.Tests.Students;

[Collection(WpfUiCollectionDefinition.Name)]
public sealed class StudentFilesCorrectionUiTests
{
    private const string HistoricalYear = "2025/2026";
    private const string CurrentYear = "2026/2027";
    private const string FutureYear = "2027/2028";
    private const string Cycle = "qualifiant";

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 11, 5, 12, 0, 0, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class Session(string year, string cycle, string role = Roles.Admin)
        : ICorrectionSession, ICorrectionSessionEvents, IActorProvider
    {
        public ActorContext Current { get; set; } = new(7, cycle, new HashSet<string> { role });
        public CorrectionSessionStamp CorrectionStamp { get; set; } = new(1, 1, year);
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

        public void ChangeStampQuietly(CorrectionSessionStamp stamp) => CorrectionStamp = stamp;
    }

    private sealed class StubPrompts : IUserPrompts
    {
        public Task<bool> ConfirmAsync(string title, string message, CancellationToken ct = default) => Task.FromResult(true);
        public void Toast(string message, bool isError = false) { }
    }

    private sealed class DummyUnitOfWork : IUnitOfWork
    {
        public Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default) => work(ct);
        public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct = default) => work(ct);
    }

    private sealed class FakeCorrectionStore : IStudentFileCorrectionStore
    {
        public StudentFileCorrectionSnapshot? Snapshot { get; set; }
        public List<StudentFileCorrectionRequest> SavedRequests { get; } = [];
        public int Writes => SavedRequests.Count;
        public Action? OnRead { get; set; }

        public Task<StudentFileCorrectionSnapshot?> ReadSnapshotAsync(
            string studentCode, string schoolYear, string cycleCode, string docKey, CancellationToken ct = default)
        {
            OnRead?.Invoke();
            if (Snapshot is not null && Snapshot.DocKey == docKey)
            {
                return Task.FromResult<StudentFileCorrectionSnapshot?>(Snapshot);
            }
            return Task.FromResult<StudentFileCorrectionSnapshot?>(
                new StudentFileCorrectionSnapshot(
                    10,
                    studentCode,
                    "Ahmed Alaoui",
                    schoolYear,
                    cycleCode,
                    docKey,
                    Exists: false,
                    IsPresent: false,
                    UpdatedAt: null,
                    StateHash: StudentFileCorrection.FingerprintAbsent(studentCode, schoolYear, cycleCode, docKey)));
        }

        public Task<IReadOnlyList<string>> ListPersistedDocKeysAsync(
            string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            return Task.FromResult<IReadOnlyList<string>>(new List<string> { "bac_cert", "cin_copy" });
        }

        public Task CorrectAsync(StudentFileCorrectionRequest request, CancellationToken ct = default)
        {
            Assert.NotNull(ConfirmedCorrection.Current);
            Assert.True(ConfirmedCorrection.Current.Matches(StudentFileCorrection.For(request, request.CycleCode)));
            SavedRequests.Add(request);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeStudentRepository : IStudentRepository
    {
        public List<StudentFileRow> Rows { get; } = [];

        public Task<IReadOnlyList<StudentFileRow>> ListFilesByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<StudentFileRow>>(Rows);

        public Task<(IReadOnlyList<Student> Rows, int Total)> ListPagedAsync(
            string schoolYear, string cycleCode, int pageSize, int offset, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<IReadOnlyList<Student>> ListByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<IReadOnlyList<Student>> GetActiveCodesAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<Student?> GetByCodeAsync(
            string code, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<Student?> GetByIdAsync(long id, string cycleCode, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<IReadOnlyList<Student>> SearchAsync(
            string schoolYear, string cycleCode, string name, string className, string code, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<long> InsertAsync(Student student, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<BulkUpsertResult> UpsertBulkAsync(
            IReadOnlyList<StudentBulkUpsert> items, string cycleCode, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<int> UpdateFieldsAsync(
            long id, string cycleCode, IReadOnlyDictionary<string, object?> fields, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<int> SoftDeleteByIdAsync(long id, string cycleCode, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<int> SoftDeleteByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<StudentsByStatusResult> GetByStatusAsync(
            string schoolYear, string cycleCode, string status, string section, string searchTerm, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<int> UpdateStatusBulkAsync(
            IReadOnlyList<(long StudentId, string Status)> items, string cycleCode, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<IReadOnlyList<CodeIndexEntry>> ListCodeIndexAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<IReadOnlyDictionary<string, string>> ListCodeCyclesAsync(
            string schoolYear, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<bool> ExistsInAnyCycleAsync(
            string studentCode, string schoolYear, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<IReadOnlyList<StudentMovementRow>> ListMovementsAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<MovementStats> GetMovementStatsAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task InsertMovementAsync(StudentMovement movement, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<int> UpdateSectionAsync(
            long id, string cycleCode, string section, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<int> UpdateStatusAsync(
            long id, string cycleCode, StudentStatus status, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task SetDocumentStatusAsync(
            string studentCode, string schoolYear, string cycleCode, string docKey, bool isPresent, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<FilesBulkResult> UpsertFilesBulkAsync(
            IReadOnlyList<FileUpsertItem> items, string cycleCode, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private sealed class Messages : IMessageService
    {
        public ConfirmRequest? Request { get; private set; }
        public ConfirmResult Answer { get; set; } = new(true, "Verified administrative correction", false);
        public Action? DuringDialog { get; set; }

        public Task<ConfirmResult> ConfirmAsync(ConfirmRequest request, CancellationToken ct = default)
        {
            Request = request;
            DuringDialog?.Invoke();
            return Task.FromResult(Answer);
        }

        public void Toast(string message, MessageSeverity severity = MessageSeverity.Info) { }
        public ILoadingHandle Loading(string message) => throw new NotSupportedException();
        public Task<int> ActionAsync(ActionRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public void ReportValidation(IEnumerable<FieldValidation> issues) { }
        public event EventHandler<(string Message, MessageSeverity Severity)>? ToastRaised { add { } remove { } }
        public event EventHandler<IReadOnlyList<FieldValidation>>? ValidationReported { add { } remove { } }
    }

    private sealed class Harness : IDisposable
    {
        public Harness(string year = HistoricalYear, string role = Roles.Admin, string cycle = Cycle)
        {
            Clock = new FixedClock();
            Actor = new Session(year, cycle, role);
            Repo = new FakeStudentRepository();
            Queries = new StudentQueryService(Repo, Actor);
            Commands = new StudentCommandService(Repo, Actor, new DummyUnitOfWork(), clock: Clock);
            Store = new FakeCorrectionStore();
            Messages = new Messages();
            Prompts = new StubPrompts();
            Errors = new RecordingErrorSink();
            Corrections = new CorrectionExecution(Actor, Clock);

            StudentDto student = new(
                10, "S123", "Ahmed Alaoui", "Alaoui", "2008-05-15", "Rabat", "M", "1BAC-1", "1BAC", "Lycee", year, "Active", "Normal", cycle);
            Dictionary<string, bool> docs = new(StringComparer.Ordinal)
            {
                ["bac_cert"] = false,
                ["cin_copy"] = true,
            };
            Repo.Rows.Add(new StudentFileRow(student, docs, docs.Count));

            DateTime seededUpdatedAt = new(2025, 11, 4, 10, 0, 0, DateTimeKind.Utc);
            Store.Snapshot = new StudentFileCorrectionSnapshot(
                10,
                "S123",
                "Ahmed Alaoui",
                year,
                cycle,
                "bac_cert",
                Exists: true,
                IsPresent: false,
                UpdatedAt: seededUpdatedAt,
                StateHash: StudentFileCorrection.Fingerprint(
                    10, "S123", "Ahmed Alaoui", year, cycle, "bac_cert", Exists: true, IsPresent: false, UpdatedAt: seededUpdatedAt));

            Vm = new StudentFilesViewModel(
                Queries,
                Commands,
                Prompts,
                Errors,
                correctionStore: Store,
                correctionSession: Actor,
                corrections: Corrections,
                messages: Messages,
                clock: Clock)
            {
                SchoolYear = year,
            };
        }

        public FixedClock Clock { get; }
        public Session Actor { get; }
        public FakeStudentRepository Repo { get; }
        public StudentQueryService Queries { get; }
        public StudentCommandService Commands { get; }
        public FakeCorrectionStore Store { get; }
        public Messages Messages { get; }
        public StubPrompts Prompts { get; }
        public RecordingErrorSink Errors { get; }
        public CorrectionExecution Corrections { get; }
        public StudentFilesViewModel Vm { get; }

        public async Task OpenAsync(string docKey = "bac_cert")
        {
            await Vm.LoadAsync();
            Vm.SelectedStudentRow = Vm.Rows[0];
            Vm.SelectedDocKey = docKey;
            await Vm.BeginHistoricalCorrectionCommand.ExecuteAsync(null);
        }

        public void Dispose() => Vm.Dispose();
    }

    [Fact]
    public async Task SelectedHistoricalRowUsesConfirmedSnapshotAndExactProposedCell()
    {
        using var h = new Harness();
        await h.OpenAsync();

        Assert.NotNull(h.Vm.CorrectionEditor);
        Assert.True(h.Vm.HasCorrectionEditor);

        StudentFileCorrectionEditorViewModel editor = h.Vm.CorrectionEditor;
        Assert.Equal("S123", editor.Snapshot.StudentCode);
        Assert.Equal("bac_cert", editor.Snapshot.DocKey);
        Assert.False(editor.Snapshot.IsPresent);
        Assert.False(editor.ProposedIsPresent);

        // Propose changing absent -> present
        editor.ProposedIsPresent = true;

        await editor.ConfirmCommand.ExecuteAsync(null);

        StudentFileCorrectionRequest saved = Assert.Single(h.Store.SavedRequests);
        Assert.Equal(10, saved.StudentId);
        Assert.Equal("S123", saved.StudentCode);
        Assert.Equal(HistoricalYear, saved.SchoolYear);
        Assert.Equal(Cycle, saved.CycleCode);
        Assert.Equal("bac_cert", saved.DocKey);
        Assert.True(saved.ProposedIsPresent);
        Assert.Equal("Verified administrative correction", saved.Reason);
        Assert.Equal(editor.Snapshot.StateHash, saved.ExpectedStateHash);

        Assert.NotNull(h.Messages.Request);
        Assert.True(h.Messages.Request.RequireInput);
        Assert.Equal(ConfirmType.Warning, h.Messages.Request.Type);
        Assert.Contains(HistoricalYear, h.Messages.Request.Message, StringComparison.Ordinal);
        Assert.Contains("S123", h.Messages.Request.Message, StringComparison.Ordinal);
        Assert.Contains("bac_cert", h.Messages.Request.Message, StringComparison.Ordinal);
        Assert.Contains("الآثار النظامية", h.Messages.Request.Detail, StringComparison.Ordinal);

        Assert.Null(h.Vm.CorrectionEditor);
        Assert.False(h.Vm.HasCorrectionEditor);
        Assert.Contains("تم تصحيح وثيقة ملف التلميذ", h.Vm.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task UnrecordedDocKeyInputAllowsAddingHistoricalCell()
    {
        using var h = new Harness();
        await h.Vm.LoadAsync();
        h.Vm.SelectedStudentRow = h.Vm.Rows[0];
        h.Vm.SelectedDocKey = null;
        h.Vm.NewDocKeyInput = "medical_cert";

        Assert.Equal("medical_cert", h.Vm.EffectiveDocKey);
        Assert.True(h.Vm.CanCorrectHistoricalFile);

        await h.Vm.BeginHistoricalCorrectionCommand.ExecuteAsync(null);

        Assert.NotNull(h.Vm.CorrectionEditor);
        StudentFileCorrectionEditorViewModel editor = h.Vm.CorrectionEditor;
        Assert.False(editor.Snapshot.Exists);
        Assert.False(editor.Snapshot.IsPresent);
        Assert.Equal("medical_cert", editor.Snapshot.DocKey);

        // For non-existing cell, propose is_present = true
        editor.ProposedIsPresent = true;
        await editor.ConfirmCommand.ExecuteAsync(null);

        StudentFileCorrectionRequest saved = Assert.Single(h.Store.SavedRequests);
        Assert.Equal("medical_cert", saved.DocKey);
        Assert.True(saved.ProposedIsPresent);
        Assert.Null(saved.ExpectedUpdatedAt);
        Assert.Equal(editor.Snapshot.StateHash, saved.ExpectedStateHash);
    }

    [Fact]
    public void EditorDescribeChangesGeneratesAccurateArabicDiffText()
    {
        var existingAbsent = new StudentFileCorrectionSnapshot(
            1, "S1", "Name", HistoricalYear, Cycle, "bac_cert", Exists: true, IsPresent: false, UpdatedAt: DateTime.UtcNow, StateHash: "hash1");
        var editorAbsent = new StudentFileCorrectionEditorViewModel(existingAbsent, () => Task.CompletedTask, () => { });
        editorAbsent.ProposedIsPresent = true;
        string diff1 = editorAbsent.DescribeChanges();
        Assert.Contains("مستلمة (حاضرة)", diff1);

        var existingPresent = new StudentFileCorrectionSnapshot(
            1, "S1", "Name", HistoricalYear, Cycle, "bac_cert", Exists: true, IsPresent: true, UpdatedAt: DateTime.UtcNow, StateHash: "hash2");
        var editorPresent = new StudentFileCorrectionEditorViewModel(existingPresent, () => Task.CompletedTask, () => { });
        editorPresent.ProposedIsPresent = false;
        string diff2 = editorPresent.DescribeChanges();
        Assert.Contains("غير مستلمة (غائبة)", diff2);

        var unrecorded = new StudentFileCorrectionSnapshot(
            1, "S1", "Name", HistoricalYear, Cycle, "new_doc", Exists: false, IsPresent: false, UpdatedAt: null, StateHash: "hash3");
        var editorUnrecorded = new StudentFileCorrectionEditorViewModel(unrecorded, () => Task.CompletedTask, () => { });
        editorUnrecorded.ProposedIsPresent = true;
        string diff3 = editorUnrecorded.DescribeChanges();
        Assert.Contains("إضافة خلية جديدة", diff3);
    }

    [Fact]
    public async Task MandatoryReasonEnforcedAndBlankReasonRefused()
    {
        using var h = new Harness();
        await h.OpenAsync();

        h.Vm.CorrectionEditor!.ProposedIsPresent = true;

        // User submits blank reason in confirm dialog
        h.Messages.Answer = new ConfirmResult(true, "   ", false);

        await h.Vm.CorrectionEditor.ConfirmCommand.ExecuteAsync(null);

        Assert.Equal(0, h.Store.Writes);
        Assert.NotNull(h.Vm.CorrectionEditor);
        Assert.Contains("سبب التصحيح مطلوب", h.Vm.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DialogCancellationLeavesDataUnchanged()
    {
        using var h = new Harness();
        await h.OpenAsync();

        h.Vm.CorrectionEditor!.ProposedIsPresent = true;

        // User clicks cancel in confirm dialog
        h.Messages.Answer = new ConfirmResult(false, null, false);

        await h.Vm.CorrectionEditor.ConfirmCommand.ExecuteAsync(null);

        Assert.Equal(0, h.Store.Writes);
        Assert.Null(h.Vm.CorrectionEditor);
    }

    [Fact]
    public async Task CancelCorrectionClosesEditorWithoutWriting()
    {
        using var h = new Harness();
        await h.OpenAsync();

        Assert.NotNull(h.Vm.CorrectionEditor);
        h.Vm.CancelCorrectionCommand.Execute(null);

        Assert.Null(h.Vm.CorrectionEditor);
        Assert.Equal(0, h.Store.Writes);
    }

    [Fact]
    public async Task SessionContextDriftDuringDialogInvalidatesCorrection()
    {
        using var h = new Harness();
        await h.OpenAsync();

        h.Vm.CorrectionEditor!.ProposedIsPresent = true;

        h.Messages.DuringDialog = () =>
        {
            // Stamp advances during dialog
            h.Actor.ChangeStamp(new CorrectionSessionStamp(1, 2, HistoricalYear));
        };

        await h.Vm.CorrectionEditor.ConfirmCommand.ExecuteAsync(null);

        Assert.Equal(0, h.Store.Writes);
        Assert.Null(h.Vm.CorrectionEditor);
        Assert.Contains("تغير سياق التصحيح", h.Vm.StatusMessage, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(HistoricalYear, Roles.Viewer, Cycle, false)]
    [InlineData(HistoricalYear, Roles.Teacher, Cycle, false)]
    [InlineData(HistoricalYear, Roles.Admin, "collegial", false)]
    [InlineData(CurrentYear, Roles.Admin, Cycle, false)]
    [InlineData(FutureYear, Roles.Admin, Cycle, false)]
    [InlineData(HistoricalYear, Roles.Admin, Cycle, true)]
    public void CanCorrectHistoricalFileGuardsPermissionsAndYears(
        string year, string role, string cycle, bool expected)
    {
        using var h = new Harness(year: year, role: role, cycle: cycle);
        h.Vm.Rows = h.Repo.Rows;
        h.Vm.SelectedStudentRow = h.Repo.Rows[0];
        h.Vm.SelectedDocKey = "bac_cert";

        Assert.Equal(expected, h.Vm.CanCorrectHistoricalFile);
    }

    [Fact]
    public void RenderedHistoricalViewBindsSelectionAndCorrectionControls()
    {
        WpfTestApp.Run(() =>
        {
            using var h = new Harness();
            h.Vm.Rows = h.Repo.Rows;
            var view = new StudentFilesView { DataContext = h.Vm };
            var window = new Window
            {
                Content = view,
                Width = 1200,
                Height = 800,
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

                DataGrid grid = Assert.Single(Descendants(view).OfType<DataGrid>());
                grid.EnableRowVirtualization = false;
                grid.SelectedItem = h.Vm.Rows[0];
                window.UpdateLayout();

                Assert.True(grid.IsReadOnly);
                Assert.Same(h.Vm.Rows[0], h.Vm.SelectedStudentRow);

                Button correctionButton = Assert.Single(
                    Descendants(view).OfType<Button>(),
                    candidate => AutomationProperties.GetName(candidate) == "تصحيح استثنائي للملف");

                Assert.Same(h.Vm.BeginHistoricalCorrectionCommand, correctionButton.Command);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void AddStudentFileCorrectionsCompositionRegistersStore()
    {
        var services = new ServiceCollection();
        services.AddStudentFileCorrections();

        ServiceDescriptor? descriptor = services.FirstOrDefault(d => d.ServiceType == typeof(IStudentFileCorrectionStore));
        Assert.NotNull(descriptor);
        Assert.Equal(ServiceLifetime.Transient, descriptor.Lifetime);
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
}
