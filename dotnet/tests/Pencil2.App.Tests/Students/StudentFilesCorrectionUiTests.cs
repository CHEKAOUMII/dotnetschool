using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using CommunityToolkit.Mvvm.Input;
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
    private const string HistoricalYear = "2024/2025";
    private const string CurrentYear = "2025/2026";
    private const string FutureYear = "2026/2027";
    private const string Cycle = "qualifiant";

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2025, 11, 5, 12, 0, 0, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class Session(string year, string cycle, string role = Roles.Directeur)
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
                    null,
                    null,
                    null,
                    null,
                    StudentFileCorrection.FingerprintAbsent(10, schoolYear, cycleCode, docKey)));
        }

        public Task<IReadOnlyList<string>> ListPersistedDocKeysAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default)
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
        public Task<int> UpdateFieldsAsync(
            long id, string cycleCode, IReadOnlyDictionary<string, object?> fields, DateTime? expectedUpdatedAt, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<int> SoftDeleteByIdAsync(long id, string cycleCode, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<int> SoftDeleteByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<int> CountTotalAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<IReadOnlyList<(string? Gender, int Count)>> CountByGenderAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<IReadOnlyList<(string? Section, int Count)>> CountBySectionAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<IReadOnlyList<(string Section, string? Level)>> ListSectionLevelsAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<IReadOnlyList<string>> ListSchoolYearsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>([]);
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
        public Harness(string year = HistoricalYear, string role = Roles.Directeur, string cycle = Cycle)
        {
            Clock = new FixedClock();
            Actor = new Session(year, cycle, role);
            Repo = new FakeStudentRepository();
            Queries = new StudentQueryService(Repo, Actor);
            Store = new FakeCorrectionStore();
            Commands = new StudentCommandService(
                Repo,
                Actor,
                new DummyUnitOfWork(),
                clock: Clock,
                fileCorrections: Store);
            Messages = new Messages();
            Prompts = new StubPrompts();
            Errors = new RecordingErrorSink();
            Corrections = new CorrectionExecution(Actor, Clock);

            Student student1 = new()
            {
                Id = 10,
                Code = "S123",
                FullName = "Ahmed Alaoui",
                FamilyName = "Alaoui",
                BirthDate = new DateOnly(2008, 5, 15),
                BirthPlace = "Rabat",
                Gender = "M",
                Section = "1BAC-1",
                Level = "1BAC",
                SchoolName = "Lycee",
                SchoolYear = year,
                Status = StudentStatus.Active,
                RegistrationType = "Normal",
                CycleCode = cycle,
            };
            Dictionary<string, bool> docs1 = new(StringComparer.Ordinal)
            {
                ["bac_cert"] = false,
                ["cin_copy"] = true,
            };
            Repo.Rows.Add(new StudentFileRow(StudentMapper.ToDto(student1), docs1, docs1.Count));

            Student student2 = new()
            {
                Id = 20,
                Code = "S124",
                FullName = "Fatima Benali",
                FamilyName = "Benali",
                BirthDate = new DateOnly(2008, 6, 20),
                BirthPlace = "Casablanca",
                Gender = "F",
                Section = "1BAC-1",
                Level = "1BAC",
                SchoolName = "Lycee",
                SchoolYear = year,
                Status = StudentStatus.Active,
                RegistrationType = "Normal",
                CycleCode = cycle,
            };
            Dictionary<string, bool> docs2 = new(StringComparer.Ordinal)
            {
                ["bac_cert"] = true,
            };
            Repo.Rows.Add(new StudentFileRow(StudentMapper.ToDto(student2), docs2, docs2.Count));

            var seededRow = new StudentFile
            {
                Id = 101,
                StudentId = 10,
                DocKey = "bac_cert",
                IsPresent = false,
                SchoolYear = year,
                CycleCode = cycle,
                CreatedAt = new DateTime(2024, 9, 1, 8, 0, 0, DateTimeKind.Utc),
                UpdatedAt = new DateTime(2024, 10, 1, 8, 0, 0, DateTimeKind.Utc),
            };

            Store.Snapshot = new StudentFileCorrectionSnapshot(
                10,
                "S123",
                "Ahmed Alaoui",
                year,
                cycle,
                "bac_cert",
                Exists: true,
                101,
                false,
                seededRow.CreatedAt,
                seededRow.UpdatedAt,
                StudentFileCorrection.Fingerprint(seededRow));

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
    public async Task DocumentSelectionModesAreMutuallyExclusiveAndInvalidateOpenCorrection()
    {
        using var h = new Harness();
        await h.Vm.LoadAsync();
        h.Vm.SelectedStudentRow = h.Vm.Rows[0];

        // 1. Select existing key from ComboBox
        h.Vm.SelectedDocKey = "bac_cert";
        Assert.Equal("bac_cert", h.Vm.EffectiveDocKey);
        Assert.Null(h.Vm.NewDocKeyInput);

        // 2. Typing into NewDocKeyInput clears SelectedDocKey
        h.Vm.NewDocKeyInput = "custom_document";
        Assert.Null(h.Vm.SelectedDocKey);
        Assert.Equal("custom_document", h.Vm.EffectiveDocKey);

        // 3. Selecting from ComboBox again clears NewDocKeyInput
        h.Vm.SelectedDocKey = "cin_copy";
        Assert.Null(h.Vm.NewDocKeyInput);
        Assert.Equal("cin_copy", h.Vm.EffectiveDocKey);
    }

    [Fact]
    public async Task ChangingDocumentModeInvalidatesOpenCorrectionImmediately()
    {
        using var h = new Harness();
        await h.OpenAsync();

        Assert.NotNull(h.Vm.CorrectionEditor);
        Assert.True(h.Vm.HasCorrectionEditor);

        // Switching to new document input invalidates open editor
        h.Vm.NewDocKeyInput = "new_doc";
        Assert.Null(h.Vm.CorrectionEditor);
        Assert.False(h.Vm.HasCorrectionEditor);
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
        Assert.True(editor.ProposedIsPresent); // default proposal flips

        await Assert.IsAssignableFrom<IAsyncRelayCommand>(editor.ConfirmCommand).ExecuteAsync(null);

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
        h.Vm.NewDocKeyInput = "medical_cert";

        Assert.Equal("medical_cert", h.Vm.EffectiveDocKey);
        Assert.True(h.Vm.CanCorrectHistoricalFile);

        await h.Vm.BeginHistoricalCorrectionCommand.ExecuteAsync(null);

        Assert.NotNull(h.Vm.CorrectionEditor);
        StudentFileCorrectionEditorViewModel editor = h.Vm.CorrectionEditor;
        Assert.False(editor.Snapshot.Exists);
        Assert.Equal("medical_cert", editor.Snapshot.DocKey);
        Assert.True(editor.ProposedIsPresent);

        await Assert.IsAssignableFrom<IAsyncRelayCommand>(editor.ConfirmCommand).ExecuteAsync(null);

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
            1, "S1", "Name", HistoricalYear, Cycle, "bac_cert", Exists: true, 10, false, DateTime.UtcNow, DateTime.UtcNow, "hash1");
        var editorAbsent = new StudentFileCorrectionEditorViewModel(new RecordingErrorSink(), existingAbsent, () => Task.CompletedTask, () => { });
        editorAbsent.ProposedIsPresent = true;
        string diff1 = editorAbsent.DescribeChanges();
        Assert.Contains("مسلمة (حاضرة)", diff1);

        var existingPresent = new StudentFileCorrectionSnapshot(
            1, "S1", "Name", HistoricalYear, Cycle, "bac_cert", Exists: true, 10, true, DateTime.UtcNow, DateTime.UtcNow, "hash2");
        var editorPresent = new StudentFileCorrectionEditorViewModel(new RecordingErrorSink(), existingPresent, () => Task.CompletedTask, () => { });
        editorPresent.ProposedIsPresent = false;
        string diff2 = editorPresent.DescribeChanges();
        Assert.Contains("غير مسلمة (غائبة)", diff2);

        var unrecorded = new StudentFileCorrectionSnapshot(
            1, "S1", "Name", HistoricalYear, Cycle, "new_doc", Exists: false, null, null, null, null, "hash3");
        var editorUnrecorded = new StudentFileCorrectionEditorViewModel(new RecordingErrorSink(), unrecorded, () => Task.CompletedTask, () => { });
        editorUnrecorded.ProposedIsPresent = true;
        string diff3 = editorUnrecorded.DescribeChanges();
        Assert.Contains("إضافة وثيقة جديدة", diff3);
    }

    [Fact]
    public async Task StudentIdDriftDuringDialogInvalidatesCorrection()
    {
        using var h = new Harness();
        await h.OpenAsync();

        Assert.NotNull(h.Vm.CorrectionEditor);

        h.Messages.DuringDialog = () =>
        {
            // Student selection changes to student 20 during the prompt
            h.Vm.SelectedStudentRow = h.Vm.Rows[1];
        };

        await Assert.IsAssignableFrom<IAsyncRelayCommand>(h.Vm.CorrectionEditor!.ConfirmCommand).ExecuteAsync(null);

        Assert.Equal(0, h.Store.Writes);
        Assert.Null(h.Vm.CorrectionEditor);
        Assert.Contains("تغير سياق التصحيح", h.Vm.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MandatoryReasonEnforcedAndBlankReasonRefused()
    {
        using var h = new Harness();
        await h.OpenAsync();

        h.Vm.CorrectionEditor!.ProposedIsPresent = true;

        // User submits blank reason in confirm dialog
        h.Messages.Answer = new ConfirmResult(true, "   ", false);

        await Assert.IsAssignableFrom<IAsyncRelayCommand>(h.Vm.CorrectionEditor!.ConfirmCommand).ExecuteAsync(null);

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

        await Assert.IsAssignableFrom<IAsyncRelayCommand>(h.Vm.CorrectionEditor!.ConfirmCommand).ExecuteAsync(null);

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
    public async Task DisposingThePageClosesTheEditorAndStopsSessionInvalidation()
    {
        var h = new Harness();
        try
        {
            await h.OpenAsync();
            Assert.NotNull(h.Vm.CorrectionEditor);

            h.Vm.Dispose();

            Assert.Null(h.Vm.CorrectionEditor);
            Assert.False(h.Vm.HasCorrectionEditor);
            Assert.False(h.Vm.CanCorrectHistoricalFile);
            h.Actor.ChangeStamp(new CorrectionSessionStamp(1, 2, HistoricalYear));
            Assert.Null(h.Vm.CorrectionEditor);
            Assert.Equal(0, h.Store.Writes);
        }
        finally
        {
            h.Dispose();
        }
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

        await Assert.IsAssignableFrom<IAsyncRelayCommand>(h.Vm.CorrectionEditor!.ConfirmCommand).ExecuteAsync(null);

        Assert.Equal(0, h.Store.Writes);
        Assert.Null(h.Vm.CorrectionEditor);
        Assert.Contains("تغير سياق التصحيح", h.Vm.StatusMessage, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(HistoricalYear, Roles.Specialiste, Cycle, false)]
    [InlineData(HistoricalYear, Roles.Censeur, Cycle, false)]
    [InlineData(HistoricalYear, Roles.Directeur, "collegial", false)]
    [InlineData(CurrentYear, Roles.Directeur, Cycle, false)]
    [InlineData(FutureYear, Roles.Directeur, Cycle, false)]
    [InlineData(HistoricalYear, Roles.Directeur, Cycle, true)]
    public async Task CanCorrectHistoricalFileGuardsPermissionsAndYears(
        string year, string role, string cycle, bool expected)
    {
        using var h = new Harness(year: year, role: role);
        await h.Vm.LoadAsync();
        h.Actor.ChangeActor(new ActorContext(7, cycle, new HashSet<string> { role }));
        h.Vm.SelectedStudentRow = h.Vm.Rows[0];
        h.Vm.SelectedDocKey = "bac_cert";

        Assert.Equal(expected, h.Vm.CanCorrectHistoricalFile);
    }

    [Fact]
    public async Task RenderedHistoricalViewVirtualizesRowsAndBindsCorrectionControls()
    {
        await WpfTestApp.Run(async () =>
        {
            using var h = new Harness();
            StudentFileRow template = h.Repo.Rows[0];
            for (int i = h.Repo.Rows.Count; i < 250; i++)
            {
                h.Repo.Rows.Add(template with { Student = template.Student with { Id = 100 + i, Code = $"S{i:0000}" } });
            }
            await h.Vm.LoadAsync();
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
                Assert.Equal(250, grid.Items.Count);
                Assert.IsType<DataGridRow>(grid.ItemContainerGenerator.ContainerFromIndex(0));
                Assert.Null(grid.ItemContainerGenerator.ContainerFromIndex(grid.Items.Count - 1));

                StudentFileRow lastRow = h.Vm.Rows[^1];
                grid.ScrollIntoView(lastRow);
                window.UpdateLayout();
                Assert.IsType<DataGridRow>(grid.ItemContainerGenerator.ContainerFromItem(lastRow));
                grid.SelectedItem = lastRow;
                window.UpdateLayout();

                Assert.True(grid.IsReadOnly);
                Assert.Same(lastRow, h.Vm.SelectedStudentRow);

                ComboBox docCombo = Assert.Single(
                    Descendants(view).OfType<ComboBox>(),
                    c => AutomationProperties.GetName(c) == "قائمة الوثائق المسجلة");

                TextBox newDocBox = Assert.Single(
                    Descendants(view).OfType<TextBox>(),
                    t => AutomationProperties.GetName(t) == "إدخال وثيقة جديدة");

                Button correctionButton = Assert.Single(
                    Descendants(view).OfType<Button>(),
                    candidate => AutomationProperties.GetName(candidate) == "تصحيح استثنائي للملف");

                Assert.Same(h.Vm.BeginHistoricalCorrectionCommand, correctionButton.Command);

                // Test UI two-way mutual exclusivity and rendered toolbar button CanExecute/IsEnabled
                docCombo.SelectedItem = "bac_cert";
                window.UpdateLayout();
                Assert.Equal("bac_cert", h.Vm.SelectedDocKey);
                Assert.Null(h.Vm.NewDocKeyInput);
                Assert.True(h.Vm.CanCorrectHistoricalFile);
                Assert.Null(correctionButton.CommandParameter);
                Assert.True(correctionButton.Command.CanExecute(correctionButton.CommandParameter));
                Assert.True(correctionButton.IsEnabled);

                newDocBox.Text = "national_card";
                window.UpdateLayout();
                Assert.Equal("national_card", h.Vm.NewDocKeyInput);
                Assert.Null(h.Vm.SelectedDocKey);
                Assert.True(h.Vm.CanCorrectHistoricalFile);
                Assert.Null(correctionButton.CommandParameter);
                Assert.True(correctionButton.Command.CanExecute(correctionButton.CommandParameter));
                Assert.True(correctionButton.IsEnabled);

                // When neither doc key nor input is provided, button cannot execute
                newDocBox.Text = string.Empty;
                window.UpdateLayout();
                Assert.False(h.Vm.CanCorrectHistoricalFile);
                Assert.False(correctionButton.Command.CanExecute(correctionButton.CommandParameter));
                Assert.False(correctionButton.IsEnabled);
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
