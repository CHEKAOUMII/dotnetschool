using Microsoft.Extensions.DependencyInjection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Grades;
using Pencil2.App.Services;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.App.Tests.TestSupport;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Grades;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Xunit;

namespace Pencil2.App.Tests.Grades;

[Collection(WpfUiCollectionDefinition.Name)]
public sealed class GradeCorrectionUiTests
{
    private const string Year = "2025/2026";
    private const string Cycle = "qualifiant";
    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 11, 5, 12, 0, 0, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }
    private sealed class Session(string year, string role) : ICorrectionSession
    {
        public ActorContext Current { get; set; } = new(7, Cycle, new HashSet<string> { role });
        public CorrectionSessionStamp CorrectionStamp { get; set; } = new(1, 1, year);
    }
    private sealed class Store(string year) : IGradeStore, IGradeCorrectionStore
    {
        public GradeRecord Row { get; } = new()
        { Id = 1, StudentCode = "S1", SchoolYear = year, CycleCode = Cycle, Subject = "Math EXAM1", Grade = 10, Semester = "1" };
        public List<GradeCorrectionRequest> Corrections { get; } = [];
        public Action? OnRead { get; set; }
        public Task<GradeCorrectionSnapshot?> ReadSnapshotAsync(int gradeId, CancellationToken ct = default)
        {
            OnRead?.Invoke();
            return Task.FromResult<GradeCorrectionSnapshot?>(new(Row.Id, Row.SchoolYear, Cycle, Row.StudentCode,
                "Synthetic Student", Row.Subject, "MATH", "EXAM_1", "1", "A", Row.Grade, Row.Absence,
                new DateTime(2025, 11, 5, 0, 0, 0, DateTimeKind.Utc), "captured-state"));
        }
        public Task CorrectAsync(GradeCorrectionRequest request, CancellationToken ct = default)
        {
            Assert.NotNull(ConfirmedCorrection.Current);
            Assert.True(ConfirmedCorrection.Current.Matches(GradeCorrection.For(request, Cycle)));
            Corrections.Add(request);
            Row.Grade = request.ProposedGrade;
            Row.Absence = request.ProposedAbsence;
            return Task.CompletedTask;
        }
        public Task<GradePage> ListAsync(GradeFilter filter, CancellationToken ct = default) =>
            Task.FromResult(new GradePage { Rows = [Row], Total = 1 });
        public Task<IReadOnlyList<GradeRecord>> ListByStudentAsync(string studentCode, string schoolYear, string cycleCode,
            CancellationToken ct = default) => Task.FromResult<IReadOnlyList<GradeRecord>>([Row]);
        public Task<IReadOnlyList<GradeRecord>> ListByYearAsync(string schoolYear, string cycleCode,
            CancellationToken ct = default) => Task.FromResult<IReadOnlyList<GradeRecord>>([Row]);
        public Task<IReadOnlyList<GradeRecord>> ListZeroGradesAsync(GradeFilter filter,
            CancellationToken ct = default) => Task.FromResult<IReadOnlyList<GradeRecord>>([]);
        public Task SaveAsync(GradeRecord record, string? actor, CancellationToken ct = default) =>
            throw new InvalidOperationException("Ordinary saves are forbidden in this correction test.");
        public Task SaveManyAsync(IReadOnlyList<GradeRecord> records, string? actor, CancellationToken ct = default) =>
            throw new InvalidOperationException("Historical correction must not use bulk save.");
        public Task DeleteAsync(int id, string? actor, string? reason, CancellationToken ct = default) =>
            throw new InvalidOperationException("Correction must not delete rows.");
    }
    private sealed class Messages : IMessageService
    {
        public ConfirmRequest? Request { get; private set; }
        public ConfirmResult Answer { get; set; } = new(true, "Verified reason", false);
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
        public Harness(string year = Year, string role = Roles.Directeur)
        {
            Actor = new Session(year, role);
            Store = new Store(year);
            var guard = new AcademicWriteGuard(Actor, PermissiveSchoolYearCalendarSnapshot.Instance, new Clock());
            var service = new GradeService(Store, Actor, guard, Store, new Clock());
            Vm = new GradesSheetsViewModel(service, new RecordingErrorSink(), guard, messages: Messages,
                correctionSession: Actor, corrections: new CorrectionExecution(Actor, new Clock()), clock: new Clock());
            Vm.Filter.SchoolYear = year;
            Vm.Filter.CycleCode = Cycle;
            Vm.Filter.ClassName = "A";
            Vm.Filter.Subject = "Math EXAM1";
            Vm.Filter.Semester = "1";
        }
        public Session Actor { get; }
        public Store Store { get; }
        public Messages Messages { get; } = new();
        public GradesSheetsViewModel Vm { get; }
        public async Task OpenAsync()
        {
            await Vm.LoadAsync();
            Vm.SelectedRow = Assert.Single(Vm.Rows);
            await Vm.BeginCorrectionCommand.ExecuteAsync(null);
        }
        public void Dispose() => Vm.Dispose();
    }

    [Fact]
    public async Task ProductionCompositionAndActualGridToolbarReachTheCorrectionEditor()
    {
        using (var host = new TestHost())
        {
            using var productionPage = (GradesSheetsViewModel)Pencil2.App.Navigation.PageViewModelFactory.Create(
                host.Services, typeof(GradesSheetsViewModel));
            Assert.NotNull(host.Services.GetRequiredService<IGradeCorrectionStore>());
            Assert.NotNull(productionPage.BeginCorrectionCommand);
        }
        await WpfTestApp.Run(async () =>
        {
            using var h = new Harness();
            await h.Vm.LoadAsync();
            var view = new Pencil2.App.Grades.Views.GradesSheetsView { DataContext = h.Vm };
            view.Measure(new Size(1100, 800));
            view.Arrange(new Rect(0, 0, 1100, 800));
            view.UpdateLayout();
            DataGrid grid = Assert.Single(Descendants(view).OfType<DataGrid>());
            grid.SelectedItem = Assert.Single(grid.Items.Cast<GradeRowViewModel>());
            Assert.Same(grid.SelectedItem, h.Vm.SelectedRow);
            Button action = Assert.Single(Descendants(view).OfType<Button>(),
                button => Equals(button.Content, "تصحيح النقطة المحددة"));
            Assert.Same(h.Vm.BeginCorrectionCommand, action.Command);
            Assert.True(action.Command.CanExecute(null));
            action.Command.Execute(null);
            await h.Vm.BeginCorrectionCommand.ExecutionTask!;
            Assert.NotNull(h.Vm.CorrectionEditor);
            Assert.True(grid.IsReadOnly);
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SelectedHistoricalRowUsesConfirmedSnapshotAndExactProposedCell(bool absence)
    {
        using var h = new Harness();
        await h.OpenAsync();
        GradeCorrectionEditorViewModel editor = Assert.IsType<GradeCorrectionEditorViewModel>(h.Vm.CorrectionEditor);
        if (absence)
        {
            editor.IsJustifiedAbsence = true;
        }
        else
        {
            editor.ProposedGradeText = "16.5";
        }
        await editor.ConfirmCommand.ExecuteAsync(null);
        GradeCorrectionRequest saved = Assert.Single(h.Store.Corrections);
        Assert.Equal(10, saved.ExpectedGrade);
        Assert.Equal("captured-state", saved.ExpectedStateHash);
        Assert.Equal("MATH", saved.SubjectCode);
        Assert.Equal("EXAM_1", saved.Assessment);
        Assert.Equal("Verified reason", saved.Reason);
        Assert.Equal(absence ? null : 16.5, saved.ProposedGrade);
        Assert.Equal(absence ? "justified" : null, saved.ProposedAbsence);
        Assert.NotNull(h.Messages.Request);
        Assert.True(h.Messages.Request.RequireInput);
        Assert.Contains(Year, h.Messages.Request.Message, StringComparison.Ordinal);
        Assert.Contains("القيمة السابقة", h.Messages.Request.Detail, StringComparison.Ordinal);
        Assert.Contains("الفرض الأول", h.Messages.Request.Detail, StringComparison.Ordinal);
        Assert.Null(h.Vm.CorrectionEditor);
        Assert.False(h.Vm.CanSave);
    }

    [Theory]
    [InlineData("2025/2026", Roles.Specialiste)]
    [InlineData("2025/2026", Roles.Censeur)]
    [InlineData("2026/2027", Roles.Directeur)]
    [InlineData("2027/2028", Roles.Directeur)]
    public async Task ReadOnlyUsersAndNonHistoricalYearsCannotOpenCorrection(string year, string role)
    {
        using var h = new Harness(year, role);
        await h.OpenAsync();
        Assert.False(h.Vm.CanCorrect);
        Assert.Null(h.Vm.CorrectionEditor);
        Assert.Null(h.Messages.Request);
        Assert.Empty(h.Store.Corrections);
    }

    [Theory]
    [InlineData("not-a-grade")]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("21")]
    [InlineData("-1")]
    public async Task InvalidTextCannotSilentlySaveThePreviousValidGrade(string text)
    {
        using var h = new Harness();
        await h.OpenAsync();
        var editor = h.Vm.CorrectionEditor!;
        editor.ProposedGrade = 16;
        editor.ProposedGradeText = text;
        await editor.ConfirmCommand.ExecuteAsync(null);
        Assert.Empty(h.Store.Corrections);
        Assert.Null(h.Messages.Request);
        Assert.NotEmpty(h.Vm.StatusMessage!);
    }

    [Theory]
    [InlineData(false, "Verified reason")]
    [InlineData(true, " ")]
    public async Task CancelOrBlankReasonWritesNothing(bool confirmed, string reason)
    {
        using var h = new Harness();
        h.Messages.Answer = new(confirmed, reason, false);
        await h.OpenAsync();
        h.Vm.CorrectionEditor!.ProposedGrade = 16;
        await h.Vm.CorrectionEditor.ConfirmCommand.ExecuteAsync(null);
        Assert.Empty(h.Store.Corrections);
    }

    [Theory]
    [InlineData("context")]
    [InlineData("login")]
    [InlineData("role")]
    [InlineData("selection")]
    [InlineData("proposal")]
    [InlineData("dispose")]
    public async Task ChangesDuringDialogInvalidateTheExactConfirmation(string change)
    {
        using var h = new Harness();
        await h.OpenAsync();
        var editor = h.Vm.CorrectionEditor!;
        editor.ProposedGrade = 16;
        h.Messages.DuringDialog = () =>
        {
            switch (change)
            {
                case "context": h.Actor.CorrectionStamp = new(1, 3, Year); break;
                case "login": h.Actor.CorrectionStamp = new(2, 1, Year); break;
                case "role": h.Actor.Current = new(7, Cycle, new HashSet<string> { Roles.Specialiste }); break;
                case "selection": h.Vm.SelectedRow = null; break;
                case "proposal": editor.ProposedGrade = 18; break;
                case "dispose": h.Vm.Dispose(); break;
            }
        };
        await editor.ConfirmCommand.ExecuteAsync(null);
        Assert.Empty(h.Store.Corrections);
    }

    [Fact]
    public async Task ContextChangeDuringSnapshotLoadAndReloadInvalidateEditor()
    {
        using var h = new Harness();
        h.Store.OnRead = () => h.Actor.CorrectionStamp = new(1, 2, Year);
        await h.OpenAsync();
        Assert.Null(h.Vm.CorrectionEditor);
        h.Store.OnRead = null;
        await h.Vm.BeginCorrectionCommand.ExecuteAsync(null);
        var oldEditor = Assert.IsType<GradeCorrectionEditorViewModel>(h.Vm.CorrectionEditor);
        oldEditor.ProposedGrade = 16;
        await h.Vm.LoadAsync();
        await oldEditor.ConfirmCommand.ExecuteAsync(null);
        Assert.Empty(h.Store.Corrections);
        Assert.Null(h.Vm.CorrectionEditor);
    }
}
