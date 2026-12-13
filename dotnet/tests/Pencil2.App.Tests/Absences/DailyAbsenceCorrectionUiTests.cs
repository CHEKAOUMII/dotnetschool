using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.App.Absences;
using Pencil2.App.Absences.Views;
using Pencil2.App.Common.Errors;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.App.Tests.TestSupport;
using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Common;
using Pencil2.UI.Behaviors;
using Xunit;

namespace Pencil2.App.Tests.Absences;

[Collection(WpfUiCollectionDefinition.Name)]
public sealed class DailyAbsenceCorrectionUiTests
{
    private const string Year = "2025/2026";
    private const string Cycle = "C";
    private static readonly DateOnly Date = new(2026, 6, 15);

    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 11, 5, 12, 0, 0, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class Session : ICorrectionSession, ICorrectionSessionEvents
    {
        public ActorContext Current { get; private set; } =
            new(7, Cycle, new HashSet<string> { Roles.Directeur });
        public CorrectionSessionStamp CorrectionStamp { get; private set; } = new(1, 1, Year);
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

        /// <summary>Changes the stamp without notifying; the VM must still compare the captured context.</summary>
        public void ChangeStampQuietly(CorrectionSessionStamp stamp) => CorrectionStamp = stamp;
    }

    private sealed class CorrectionStore : IAbsenceCorrectionStore
    {
        public int Writes { get; private set; }
        public AbsenceCorrectionRequest? Saved { get; private set; }

        public Task<AbsenceCorrectionSnapshot?> ReadSnapshotAsync(
            long studentId, string schoolYear, string cycleCode, DateOnly absenceDate, CancellationToken ct = default) =>
            Task.FromResult<AbsenceCorrectionSnapshot?>(new AbsenceCorrectionSnapshot(
                studentId, "S1", "تلميذ تجريبي", "S1", schoolYear, cycleCode, absenceDate,
                null, [], [], [], "snapshot-hash"));

        public Task CorrectAsync(AbsenceCorrectionRequest request, CancellationToken ct = default)
        {
            Assert.NotNull(ConfirmedCorrection.Current);
            Assert.True(ConfirmedCorrection.Current.Matches(AbsenceCorrection.For(request)));
            Writes++;
            Saved = request;
            return Task.CompletedTask;
        }
    }

    private sealed class Messages : IMessageService
    {
        public ConfirmResult Answer { get; set; } = new(true, "سبب موثق", false);
        public Action? DuringDialog { get; set; }
        public ConfirmRequest? Request { get; private set; }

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
        public Harness()
        {
            Session = new Session();
            Store = new CorrectionStore();
            Messages = new Messages();
            Clock clock = new();
            var guard = new AcademicWriteGuard(Session,
                Pencil2.Application.Calendar.PermissiveSchoolYearCalendarSnapshot.Instance, clock);
            var service = new AbsenceService(new EmptyRepository(), new StudentResolver(), new Unit(), Session,
                clock, new ConfiguredHolidayProvider(), guard, Store);
            Vm = new DailyAbsencesViewModel(service, new RecordingErrorSink(), cycleCode: Cycle,
                timeProvider: clock, guard: guard, messages: Messages, correctionSession: Session,
                corrections: new CorrectionExecution(Session, clock));
            Vm.SchoolYear = Year;
            Vm.Date = Date;
            Vm.SelectedSection = "S1";
            SettleRefresh();
            AddStudent(1, "S1", "تلميذ تجريبي");
        }

        public Session Session { get; }
        public CorrectionStore Store { get; }
        public Messages Messages { get; }
        public DailyAbsencesViewModel Vm { get; }

        public void SettleRefresh()
        {
            Task? execution = Vm.RefreshCommand.ExecutionTask;
            if (execution is not null)
            {
                execution.GetAwaiter().GetResult();
            }
        }

        public DailyAbsenceStudentRow AddStudent(long id, string code, string name)
        {
            DailyAbsenceStudentRow row = new() { StudentId = id, StudentCode = code, FullName = name };
            foreach (string slotKey in DailyAbsencesViewModel.SlotKeys)
            {
                row.Slots.Add(new DailySlotCell
                {
                    SlotKey = slotKey,
                    AccessibleName = $"{name} – {slotKey}",
                });
            }
            Vm.Students.Add(row);
            Vm.SelectedCorrectionStudent = row;
            return row;
        }

        public async Task OpenAsync()
        {
            await Vm.BeginAbsenceCorrectionCommand.ExecuteAsync(null);
            Assert.NotNull(Vm.CorrectionEditor);
        }

        public void Dispose() => Vm.Dispose();
    }

    [Fact]
    public async Task SelectedHistoricalStudentCanConfirmAnExactMissedDayWithMonthlyWarning()
    {
        using Harness harness = new();
        await harness.OpenAsync();
        harness.Vm.CorrectionEditor!.IsFullDay = true;
        await harness.Vm.ConfirmAbsenceCorrectionCommand.ExecuteAsync(null);

        AbsenceCorrectionRequest saved = Assert.IsType<AbsenceCorrectionRequest>(harness.Store.Saved);
        Assert.Equal(1, harness.Store.Writes);
        Assert.Equal(Year, saved.SchoolYear);
        Assert.Equal(Cycle, saved.CycleCode);
        Assert.Equal(Date, saved.AbsenceDate);
        Assert.Equal(new AbsenceDayCorrectionProposal(true, string.Empty, 0, AbsenceType.Unjustified, null), saved.ProposedDay);
        Assert.Equal("سبب موثق", saved.Reason);
        Assert.True(harness.Messages.Request!.RequireInput);
        Assert.Contains("يوم كامل", harness.Messages.Request.Detail, StringComparison.Ordinal);
        Assert.Contains("1 يوم/0 ساعة", harness.Messages.Request.Detail, StringComparison.Ordinal);
        Assert.Null(harness.Vm.CorrectionEditor);
    }

    [Theory]
    [InlineData(false, "سبب موثق", false)]
    [InlineData(true, " ", false)]
    [InlineData(true, "سبب موثق", true)]
    public async Task CancelBlankReasonOrChangedSessionDoesNotWrite(bool confirmed, string reason, bool changeContext)
    {
        using Harness harness = new();
        harness.Messages.Answer = new(confirmed, reason, !confirmed);
        if (changeContext)
        {
            harness.Messages.DuringDialog = () =>
                harness.Session.ChangeStampQuietly(new CorrectionSessionStamp(1, 2, Year));
        }
        await harness.OpenAsync();
        harness.Vm.CorrectionEditor!.IsFullDay = true;
        await harness.Vm.ConfirmAbsenceCorrectionCommand.ExecuteAsync(null);

        Assert.Equal(0, harness.Store.Writes);
        if (!confirmed || changeContext)
        {
            Assert.Null(harness.Vm.CorrectionEditor);
        }
        else
        {
            Assert.NotNull(harness.Vm.CorrectionEditor);
            Assert.Contains("سبب التصحيح مطلوب", harness.Vm.StatusMessage, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task ContextAwayAndBackBeforeConfirmInvalidatesTheOpeningEditor()
    {
        using Harness harness = new();
        await harness.OpenAsync();

        harness.Session.ChangeStamp(new CorrectionSessionStamp(1, 2, Year));
        Assert.Null(harness.Vm.CorrectionEditor);
        harness.Session.ChangeStamp(new CorrectionSessionStamp(1, 1, Year));
        await harness.Vm.ConfirmAbsenceCorrectionCommand.ExecuteAsync(null);

        Assert.Equal(0, harness.Store.Writes);
        Assert.Null(harness.Vm.CorrectionEditor);
    }

    [Fact]
    public async Task SameIdLoginOrRoleChangeBeforeConfirmInvalidatesTheOpeningEditor()
    {
        using Harness harness = new();
        await harness.OpenAsync();

        harness.Session.ChangeStamp(new CorrectionSessionStamp(2, 1, Year));
        Assert.Null(harness.Vm.CorrectionEditor);
        await harness.Vm.ConfirmAbsenceCorrectionCommand.ExecuteAsync(null);
        Assert.Equal(0, harness.Store.Writes);

        await harness.OpenAsync();
        harness.Session.ChangeActor(new ActorContext(7, Cycle, new HashSet<string> { Roles.Censeur }));
        Assert.Null(harness.Vm.CorrectionEditor);
        await harness.Vm.ConfirmAbsenceCorrectionCommand.ExecuteAsync(null);
        Assert.Equal(0, harness.Store.Writes);
    }

    [Fact]
    public async Task SessionChangeDuringDialogInvalidatesBeforeWriting()
    {
        using Harness harness = new();
        await harness.OpenAsync();
        harness.Vm.CorrectionEditor!.IsFullDay = true;
        harness.Messages.DuringDialog = () =>
            harness.Session.ChangeStamp(new CorrectionSessionStamp(1, 2, Year));

        await harness.Vm.ConfirmAbsenceCorrectionCommand.ExecuteAsync(null);

        Assert.Equal(0, harness.Store.Writes);
        Assert.Null(harness.Vm.CorrectionEditor);
    }

    [Fact]
    public async Task ChangedDateSectionOrSelectedStudentClosesEditorWithoutWriting()
    {
        using Harness harness = new();
        await harness.OpenAsync();
        harness.Vm.Date = Date.AddDays(1);
        harness.SettleRefresh();
        Assert.False(harness.Vm.CanCorrectAbsence);
        Assert.Null(harness.Vm.CorrectionEditor);

        harness.Vm.Date = Date;
        harness.SettleRefresh();
        harness.AddStudent(1, "S1", "تلميذ تجريبي");
        await harness.OpenAsync();
        harness.Vm.SelectedSection = "S2";
        harness.SettleRefresh();
        Assert.Null(harness.Vm.CorrectionEditor);

        harness.Vm.SelectedSection = "S1";
        harness.SettleRefresh();
        harness.AddStudent(1, "S1", "تلميذ تجريبي");
        await harness.OpenAsync();
        harness.AddStudent(2, "S2", "تلميذ ثانٍ");
        Assert.True(harness.Vm.CanCorrectAbsence);
        Assert.Null(harness.Vm.CorrectionEditor);

        await harness.Vm.ConfirmAbsenceCorrectionCommand.ExecuteAsync(null);
        Assert.Equal(0, harness.Store.Writes);
    }

    [Fact]
    public async Task ReloadOrDisposeInvalidatesTheOpenEditorWithoutWriting()
    {
        using Harness harness = new();
        await harness.OpenAsync();
        await harness.Vm.RefreshCommand.ExecuteAsync(null);
        Assert.Null(harness.Vm.CorrectionEditor);

        harness.AddStudent(1, "S1", "تلميذ تجريبي");
        await harness.OpenAsync();
        harness.Vm.Dispose();
        Assert.Null(harness.Vm.CorrectionEditor);
        harness.Session.ChangeStamp(new CorrectionSessionStamp(1, 2, Year));
        await harness.Vm.ConfirmAbsenceCorrectionCommand.ExecuteAsync(null);
        Assert.Equal(0, harness.Store.Writes);
    }

    [Fact]
    public void InvalidDateIsExposedBesideTheDatePickerAsAssertiveFeedback()
    {
        WpfTestApp.Run(() =>
        {
            using Harness harness = new();
            var view = new DailyAbsencesView { DataContext = harness.Vm };
            var window = new Window
            {
                Content = view, Width = 1280, Height = 800, ShowInTaskbar = false,
                ShowActivated = false, Left = -10000, Top = -10000,
            };
            try
            {
                window.Show();
                harness.Vm.SelectedDate = null;
                window.UpdateLayout();

                var picker = Assert.IsType<DatePicker>(view.FindName("AbsenceDatePicker"));
                Assert.Equal(harness.Vm.DateValidationError, AutomationProperties.GetHelpText(picker));
                var error = Assert.Single(FindVisualChildren<Pencil2.UI.Controls.InfoBar>(view),
                    bar => bar.IsVisible && bar.Message == harness.Vm.DateValidationError);
                Assert.Equal(AutomationLiveSetting.Assertive, AutomationProperties.GetLiveSetting(error));
                Assert.False(harness.Vm.SaveCommand.CanExecute(null));
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void RenderedHistoricalViewDisablesOrdinaryEntryButKeepsSelectionAndCorrectionAction()
    {
        WpfTestApp.Run(() =>
        {
            using Harness harness = new();
            Assert.True(harness.Vm.IsReadOnly);
            DailyAbsenceStudentRow firstStudent = harness.Vm.Students[0];
            DailyAbsenceStudentRow secondStudent = harness.AddStudent(2, "S2", "تلميذ ثانٍ");
            firstStudent.Slots[1].IsTimetableActive = false;
            secondStudent.Slots[1].IsTimetableActive = false;
            secondStudent.Slots[1].IsChecked = true;
            var view = new DailyAbsencesView { DataContext = harness.Vm };
            var window = new Window
            {
                Content = view,
                Width = 1280,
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
                DataGrid grid = Assert.Single(FindVisualChildren<DataGrid>(view));
                grid.EnableRowVirtualization = false;
                grid.SelectedItem = harness.Vm.Students[1];
                window.UpdateLayout();

                Assert.True(grid.IsReadOnly);
                Assert.Equal(FlowDirection.RightToLeft, grid.FlowDirection);
                Assert.Equal(3, grid.FrozenColumnCount);
                Assert.Equal("الرقم", grid.Columns[0].Header);
                Assert.Same(harness.Vm.Students[1], grid.SelectedItem);
                Assert.Same(harness.Vm.Students[1], harness.Vm.SelectedCorrectionStudent);

                List<ComboBox> typeControls = FindVisualChildren<ComboBox>(grid)
                    .Where(candidate => AutomationProperties.GetName(candidate) == "نوع الغياب")
                    .ToList();
                Assert.Equal(2, typeControls.Count);
                Assert.All(typeControls, control => Assert.False(control.IsEnabled));
                List<CheckBox> fullDayControls = FindVisualChildren<CheckBox>(grid)
                    .Where(candidate => (AutomationProperties.GetName(candidate) ?? string.Empty)
                        .Contains("غياب يوم كامل", StringComparison.Ordinal))
                    .ToList();
                Assert.Equal(2, fullDayControls.Count);
                Assert.All(fullDayControls, control => Assert.False(control.IsEnabled));
                List<CheckBox> slotControls = FindVisualChildren<CheckBox>(grid)
                    .Where(candidate => (AutomationProperties.GetName(candidate) ?? string.Empty)
                        .Contains("8-9", StringComparison.Ordinal))
                    .ToList();
                Assert.Equal(2, slotControls.Count);
                Assert.All(slotControls, control => Assert.False(control.IsEnabled));

                TextBlock unscheduled = Assert.Single(FindVisualChildren<TextBlock>(grid),
                    label => label.Name == "NoScheduledClass" && label.IsVisible);
                Assert.Contains(firstStudent.Slots[1].AccessibleName, AutomationProperties.GetName(unscheduled));

                CheckBox savedMark = Assert.Single(FindVisualChildren<CheckBox>(grid),
                    candidate => candidate.IsVisible
                        && AutomationProperties.GetName(candidate) == secondStudent.Slots[1].AccessibleName);
                Assert.True(savedMark.IsChecked);
                Assert.Equal(1, RovingGridBehavior.GetColumnIndex(savedMark));
                Assert.Equal(1, SlotRangeBehavior.GetColumnIndex(savedMark));

                Button correction = Assert.Single(FindVisualChildren<Button>(view),
                    candidate => AutomationProperties.GetName(candidate) == "تصحيح غياب تلميذ في يوم سابق");
                Assert.True(correction.IsEnabled);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void ProductionCompositionReachesTheAbsenceCorrectionEditor()
    {
        using var host = new TestHost();
        using var page = (DailyAbsencesViewModel)PageViewModelFactory.Create(
            host.Services, typeof(DailyAbsencesViewModel));
        Assert.NotNull(host.Services.GetRequiredService<IAbsenceCorrectionStore>());
        Assert.NotNull(host.Services.GetRequiredService<ICorrectionSession>());
        Assert.NotNull(host.Services.GetRequiredService<CorrectionExecution>());
        Assert.NotNull(page.BeginAbsenceCorrectionCommand);
        Assert.NotNull(page.ConfirmAbsenceCorrectionCommand);
        Assert.Null(page.CorrectionEditor);
    }

    [Fact]
    public async Task CorrectionEditorEnforcesMutualExclusionAndRejectsEmptyProposalCleanly()
    {
        using Harness harness = new();
        await harness.OpenAsync();
        AbsenceCorrectionEditor editor = Assert.IsType<AbsenceCorrectionEditor>(harness.Vm.CorrectionEditor);

        editor.Slots[0].Selected = true;
        editor.IsFullDay = true;
        Assert.False(editor.ClearDay);
        Assert.False(editor.CanEditSlots);

        editor.ClearDay = true;
        Assert.False(editor.IsFullDay);
        Assert.False(editor.Slots[0].Selected);
        Assert.False(editor.CanEditDetails);

        editor.ClearDay = false;
        Assert.False(editor.IsProposalValid);

        await harness.Vm.ConfirmAbsenceCorrectionCommand.ExecuteAsync(null);
        Assert.Null(harness.Messages.Request);
        Assert.Equal(0, harness.Store.Writes);
        Assert.False(string.IsNullOrWhiteSpace(harness.Vm.StatusMessage));
    }

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject root) where T : DependencyObject
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            if (child is T match)
            {
                yield return match;
            }

            if (child is Visual childVisual)
            {
                foreach (T nested in FindVisualChildren<T>(childVisual))
                {
                    yield return nested;
                }
            }
        }
    }

    private sealed class Unit : IUnitOfWork
    {
        public Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default) => work(ct);
        public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct = default) => work(ct);
    }

    private sealed class StudentResolver : IAbsenceStudentResolver
    {
        public Task<AbsenceStudentOwner?> ResolveAsync(string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<AbsenceStudentOwner?>(new AbsenceStudentOwner(1, studentCode, cycleCode, false));
        public Task<IReadOnlyList<AbsenceStudentOwner?>> ResolveManyAsync(IReadOnlyList<(string StudentCode, string SchoolYear)> keys,
            string cycleCode, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<AbsenceStudentOwner?>>(
                keys.Select(key => (AbsenceStudentOwner?)new AbsenceStudentOwner(1, key.StudentCode, cycleCode, false)).ToArray());
        public Task<AbsenceStudentOwner?> FindByIdAsync(long id, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<AbsenceStudentOwner?>(new AbsenceStudentOwner(id, "S1", cycleCode, false));
    }

    private sealed class EmptyRepository : IAbsenceRepository
    {
        public Task<IReadOnlyList<AbsenceDto>> ListByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<AbsenceDto>>([]);
        public Task<IReadOnlyList<AbsenceDto>> GetByStudentIdAsync(long studentId, string schoolYear, string cycleCode, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<AbsenceDto>>([]);
        public Task<IReadOnlyList<AbsenceDto>> GetByStudentCodeAsync(string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<AbsenceDto>>([]);
        public Task<IReadOnlyList<AbsenceDto>> GetBySectionAsync(string section, string schoolYear, string cycleCode, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<AbsenceDto>>([]);
        public Task<int> UpsertAsync(Absence row, CancellationToken ct = default) => Task.FromResult(0);
        public Task<int> DeleteByIdAsync(long id, string cycleCode, CancellationToken ct = default) => Task.FromResult(0);
        public Task<int> DeleteByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => Task.FromResult(0);
        public Task<AbsenceStatsDto> GetStatsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => Task.FromResult(new AbsenceStatsDto(0, [], [], []));
        public Task<IReadOnlyList<StudentAbsenceSummaryDto>> GetSummaryByStudentAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<StudentAbsenceSummaryDto>>([]);
        public Task<IReadOnlyList<(string StudentCode, string Month, string AbsenceType)>> DistinctKeysByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<(string, string, string)>>([]);
    }
}
