using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Pencil2.App.Common.Documents;
using Pencil2.App.Common.Session;
using Pencil2.App.Grades;
using Pencil2.App.Grades.Documents;
using Pencil2.App.Grades.Views;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.App.Tests.TestSupport;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Grades;
using Pencil2.Application.StageRules;
using Pencil2.Domain.Grades;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.UI.Controls;
using Xunit;

namespace Pencil2.App.Tests.Grades;

[Collection(WpfUiCollectionDefinition.Name)]
public sealed class ExamPaperTrackingViewModelTests
{
    private const string SchoolYear = "2025/2026";
    private const string Cycle = CycleCodes.Collegial;

    [Fact]
    public async Task LoadUpdatesKpisDynamicColumnsRecordsReceiptAndCorrectsWithReason()
    {
        var repo = new FakeRepo();
        var rules = new FakeRules(
        [
            new ExamCountRuleRow { Id = 1, RuleSetId = 1, CycleCode = Cycle, LevelCode = "1AC", SubjectCode = "FR", ExamCount = 6 },
        ]);
        var clock = new AcademicYear2025Clock();
        var actor = new FixedActor(Roles.Directeur);
        var guard = new AcademicWriteGuard(actor, new OpenCalendar(), clock);
        var service = new ExamPaperTrackingService(repo, rules, actor, guard);
        var nav = new FakeNavigation();
        var printer = new RecordingPrintService();

        using var vm = new ExamPaperTrackingViewModel(
            service,
            new RecordingErrorSink(),
            navigation: nav,
            printer: printer,
            clock: clock);

        vm.SchoolYear = SchoolYear;
        vm.CycleCode = Cycle;
        bool refreshEnabledAfterNotification = false;
        bool printEnabledAfterNotification = false;
        vm.LoadCommand.CanExecuteChanged += (_, _) => refreshEnabledAfterNotification = vm.LoadCommand.CanExecute(null);
        vm.PrintFilteredCommand.CanExecuteChanged += (_, _) => printEnabledAfterNotification = vm.PrintFilteredCommand.CanExecute(null);
        await vm.LoadAsync();

        Assert.True(refreshEnabledAfterNotification);
        Assert.True(printEnabledAfterNotification);
        Assert.Equal(6, vm.MaxExamColumns);
        Assert.Equal(6, vm.ExpectedCount);
        Assert.Equal(0, vm.ReceivedCount);
        Assert.Equal(6, vm.PendingCount);
        Assert.False(vm.IsReadOnly);

        ExamPaperCellViewModel exam1 = vm.Rows[0].Exam1!;
        await vm.CellActionCommand.ExecuteAsync(exam1);

        Assert.Equal(1, vm.ReceivedCount);
        Assert.Equal(5, vm.PendingCount);
        Assert.Equal(ExamPaperCellStatus.Received, vm.Rows[0].Exam1!.Status);

        // Open correction panel by clicking received cell
        await vm.CellActionCommand.ExecuteAsync(vm.Rows[0].Exam1!);
        Assert.True(vm.HasSelectedCellForCorrection);
        Assert.False(vm.CanSubmitCorrection);

        vm.CorrectionReason = "تصحيح سجل الفرض الأول";
        Assert.True(vm.CanSubmitCorrection);

        await vm.SubmitCorrectionCommand.ExecuteAsync(null);
        Assert.False(vm.HasSelectedCellForCorrection);
        Assert.Equal(0, vm.ReceivedCount);
        Assert.Equal(6, vm.PendingCount);

        // Print pending & filtered
        await vm.PrintFilteredCommand.ExecuteAsync(null);
        await vm.PrintPendingCommand.ExecuteAsync(null);
        Assert.Equal(2, printer.Captured.Count);
        Assert.Equal(ExamPaperTrackingReportMode.FilteredAll, printer.Captured[0].ReportMode);
        Assert.Equal(ExamPaperTrackingReportMode.PendingOnly, printer.Captured[1].ReportMode);
        Assert.Equal(SchoolYear, printer.Captured[0].DocumentSchoolYear);

        // Navigate to exam count settings
        await vm.OpenExamCountSettingsCommand.ExecuteAsync(null);
        Assert.Equal("settings-defaults", nav.LastPageId);
    }

    [Fact]
    public void FilteredPdfPreviewButtonLivesInPageHeaderWithPendingListContextMenu()
    {
        var rules = new FakeRules([]);
        var clock = new AcademicYear2025Clock();
        var actor = new FixedActor(Roles.Directeur);
        var guard = new AcademicWriteGuard(actor, new OpenCalendar(), clock);
        var service = new ExamPaperTrackingService(new FakeRepo(), rules, actor, guard);

        using var vm = new ExamPaperTrackingViewModel(
            service,
            new RecordingErrorSink(),
            clock: clock);

        WpfTestApp.Run(() =>
        {
            var view = new ExamPaperTrackingView { DataContext = vm };
            view.Measure(new Size(1280, 800));
            view.Arrange(new Rect(0, 0, 1280, 800));
            view.UpdateLayout();

            // Exactly one filtered-PDF action, bound to the filtered (not selected-row) command.
            Button preview = Assert.Single(
                Descendants(view).OfType<Button>(),
                button => AutomationProperties.GetName(button) == "معاينة كشف تتبع الفروض");
            Assert.Same(vm.PreviewPdfFilteredCommand, preview.Command);
            Assert.Equal("معاينة PDF", preview.Content as string);

            // Header placement: inside PageScaffold actions, not in the body/StateView content.
            List<DependencyObject> ancestors = Ancestors(preview);
            Assert.Contains(ancestors, ancestor => ancestor is PageScaffold);
            Assert.DoesNotContain(ancestors, ancestor => ancestor is StateView);

            // Pending-list preview stays on the same button's context menu.
            Assert.NotNull(preview.ContextMenu);
            MenuItem pendingItem = Assert.Single(
                preview.ContextMenu.Items.OfType<MenuItem>(),
                item => item.Header as string == "معاينة الفروض المنتظرة");
            Assert.Equal(nameof(vm.PreviewPdfPendingCommand),
                BindingOperations.GetBinding(pendingItem, MenuItem.CommandProperty)?.Path.Path);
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

    private static List<DependencyObject> Ancestors(DependencyObject node)
    {
        var ancestors = new List<DependencyObject>();
        for (DependencyObject? parent = VisualTreeHelper.GetParent(node); parent is not null; parent = VisualTreeHelper.GetParent(parent))
        {
            ancestors.Add(parent);
        }

        return ancestors;
    }

    [Fact]
    public async Task CenseurCanReadButCannotRecordReceiptsForClosedYear()
    {
        var actor = new FixedActor(Roles.Censeur);
        var clock = new AcademicYear2025Clock();
        var guard = new AcademicWriteGuard(actor, new ClosedCalendar(), clock);
        var service = new ExamPaperTrackingService(new FakeRepo(), new FakeRules([]), actor, guard);
        using var vm = new ExamPaperTrackingViewModel(service, new RecordingErrorSink(), clock: clock);
        vm.SchoolYear = SchoolYear;
        vm.CycleCode = Cycle;

        await vm.LoadAsync();

        Assert.True(vm.IsReadOnly);
        Assert.False(vm.CanWrite);
        Assert.False(string.IsNullOrWhiteSpace(vm.ReadOnlyReason));
    }

    [Fact]
    public async Task SpecialisteCannotLoadExamTracking()
    {
        var repo = new FakeRepo();
        var rules = new FakeRules(
        [
            new ExamCountRuleRow { Id = 1, RuleSetId = 1, CycleCode = Cycle, LevelCode = "1AC", SubjectCode = "FR", ExamCount = 4 },
        ]);
        var clock = new AcademicYear2025Clock();
        var actor = new FixedActor(Roles.Specialiste);
        var guard = new AcademicWriteGuard(actor, new OpenCalendar(), clock);
        var service = new ExamPaperTrackingService(repo, rules, actor, guard);

        using var vm = new ExamPaperTrackingViewModel(service, new RecordingErrorSink(), clock: clock);
        vm.SchoolYear = SchoolYear;
        vm.CycleCode = Cycle;
        var denied = await Assert.ThrowsAsync<AuthorizationException>(() => vm.LoadAsync());
        Assert.Equal(AuthorizationErrorCodes.Forbidden, denied.Code);
    }

    [Fact]
    public async Task OpenExamCountSettingsDeniedForCenseurAndAllowedForDirecteurWithRealRouter()
    {
        await VerifySettingsNavigationAsync(Roles.Censeur, shouldNavigate: false);
        await VerifySettingsNavigationAsync(Roles.Directeur, shouldNavigate: true);
    }

    private static async Task VerifySettingsNavigationAsync(
        string role,
        bool shouldNavigate)
    {
        var actor = new FixedActor(role);
        var guard = new AcademicWriteGuard(
            actor,
            new OpenCalendar(),
            new AcademicYear2025Clock());
        var service = new ExamPaperTrackingService(
            new FakeRepo(),
            new FakeRules([]),
            actor,
            guard);
        var messages = new RouterMessages();
        var navigation = new NavigationService(
            messages,
            new ResxLocalizer(),
            new PageRegistry(),
            FakeModuleAvailability.AllAvailable(),
            actor);
        int settingsFactoryCalls = 0;
        ExamPaperTrackingViewModel viewModel = null!;
        navigation.RegisterFactory("exam-paper-tracking", () => viewModel);
        navigation.RegisterFactory("settings-defaults", () =>
        {
            settingsFactoryCalls++;
            return new object();
        });
        viewModel = new ExamPaperTrackingViewModel(
            service,
            new RecordingErrorSink(),
            navigation: navigation,
            clock: new AcademicYear2025Clock());

        try
        {
            Assert.True(await navigation.NavigateAsync("exam-paper-tracking"));
            await viewModel.OpenExamCountSettingsCommand.ExecuteAsync(null);

            Assert.Equal(
                shouldNavigate ? "settings-defaults" : "exam-paper-tracking",
                navigation.CurrentPageId);
            Assert.Equal(shouldNavigate ? 1 : 0, settingsFactoryCalls);
            Assert.Equal(
                shouldNavigate ? 0 : 1,
                messages.Toasts.Count(toast =>
                    toast.Message == new ResxLocalizer().GetString("Nav.AccessDenied")
                    && toast.Severity == MessageSeverity.Warning));
        }
        finally
        {
            viewModel.Dispose();
        }
    }

    [Fact]
    public async Task CorrectingDriftedOrOrphanedReceivedReceiptTargetsRevertedToPendingAndYearSwitchClearsSelection()
    {
        var repo = new FakeRepo();
        // Record a receipt for Exam 3 when rule had 3 exams, then shrink rule to 2 exams -> Exam 3 becomes MissingData while DB Status == Received
        await repo.RecordReceiptAsync(new RecordExamPaperReceiptCommand(
            SchoolYear, Cycle, "1", "1AC-1", "1AC", "FR", "اللغة الفرنسية", 10, 1, "الأستاذة مريم",
            ExamNumber: 3, ExpectedExamCount: 3, ActorUserId: 1, ActorUserName: "tester", ExpectedUpdatedAt: null));

        var rules = new FakeRules(
        [
            new ExamCountRuleRow { Id = 1, RuleSetId = 1, CycleCode = Cycle, LevelCode = "1AC", SubjectCode = "FR", ExamCount = 2 },
        ]);
        var clock = new AcademicYear2025Clock();
        var actor = new FixedActor(Roles.Directeur);
        var guard = new AcademicWriteGuard(actor, new OpenCalendar(), clock);
        var service = new ExamPaperTrackingService(repo, rules, actor, guard);
        var years = new FakeSchoolYearProvider(SchoolYear);
        var cycles = new FakeCycleProvider(Cycle);

        using var vm = new ExamPaperTrackingViewModel(
            service,
            new RecordingErrorSink(),
            schoolYears: years,
            cycles: cycles,
            clock: clock);

        await vm.ActivateAsync();

        ExamPaperCellViewModel driftedExam3 = vm.Rows[0].Exam3!;
        Assert.Equal(ExamPaperCellStatus.MissingData, driftedExam3.Status);
        Assert.True(driftedExam3.IsPersistedReceived);
        Assert.True(driftedExam3.CanCorrect);

        await vm.CellActionCommand.ExecuteAsync(driftedExam3);
        Assert.True(vm.HasSelectedCellForCorrection);
        Assert.Equal(ExamPaperReceiptStatus.RevertedToPending, vm.SelectedCellForCorrection!.TargetCorrectionStatus);
        Assert.Equal("تصحيح إلى: في الانتظار", vm.SelectedCellForCorrection.TargetCorrectionLabel);

        vm.CorrectionReason = "تصحيح فرض تاريخي بعد تقليص العدد";
        await vm.SubmitCorrectionAsync();
        Assert.False(vm.HasSelectedCellForCorrection);
        Assert.Equal(ExamPaperCellStatus.NotRequired, vm.Rows[0].Exam3!.Status);

        // Record & select Exam 1 in 2025/2026 to open correction panel, then switch school year -> clears panel & reloads 2026/2027
        await vm.CellActionCommand.ExecuteAsync(vm.Rows[0].Exam1!);
        await vm.CellActionCommand.ExecuteAsync(vm.Rows[0].Exam1!);
        Assert.True(vm.HasSelectedCellForCorrection);

        vm.SelectedSemester = "2";
        await vm.LoadCommand.ExecutionTask!;
        Assert.False(vm.HasSelectedCellForCorrection);
        Assert.Equal(0, vm.ReceivedCount);

        vm.SelectedSemester = "1";
        await vm.LoadCommand.ExecutionTask!;
        await vm.CellActionCommand.ExecuteAsync(vm.Rows[0].Exam1!);
        Assert.True(vm.HasSelectedCellForCorrection);

        await years.SetActiveAsync("2026/2027");
        await vm.WaitForContextReloadAsync();
        Assert.False(vm.HasSelectedCellForCorrection);
        Assert.Equal("2026/2027", vm.SchoolYear);
        Assert.Equal(2, vm.PendingCount);
        Assert.Equal(0, vm.ReceivedCount);
    }

    private sealed class FakeSchoolYearProvider(string activeYear) : ISchoolYearProvider
    {
        private string _active = activeYear;
        public event Action<string>? ActiveYearChanged;
        public Task<IReadOnlyList<string>> ListAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<string>>([_active]);
        public Task<string?> GetActiveAsync(CancellationToken ct = default) => Task.FromResult<string?>(_active);
        public Task SetActiveAsync(string schoolYear, CancellationToken ct = default)
        {
            _active = schoolYear;
            ActiveYearChanged?.Invoke(schoolYear);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeCycleProvider(string activeCycle) : ICycleProvider
    {
        public Task<IReadOnlyList<(string CycleCode, string LabelAr, bool IsActive, string Capability)>> ListAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<(string, string, bool, string)>>([]);
        public Task<string?> GetActiveAsync(CancellationToken ct = default) => Task.FromResult<string?>(activeCycle);
        public Task SetActiveAsync(string cycleCode, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FixedActor(string role) : IActorProvider
    {
        public ActorContext Current => new(1, Cycle, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { role }, "tester");
    }

    private sealed class OpenCalendar : ISchoolYearCalendarSnapshot
    {
        public bool IsClosed(string schoolYear) => false;
    }

    private sealed class ClosedCalendar : ISchoolYearCalendarSnapshot
    {
        public bool IsClosed(string schoolYear) => true;
    }

    private sealed class FakeRules(IReadOnlyList<ExamCountRuleRow> examCounts) : IStageRuleSetStore
    {
        public Task<RuleSetPayload?> GetActiveAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<RuleSetPayload?>(new RuleSetPayload
            {
                RuleSet = new StageRuleSet { Id = 1, SchoolYear = schoolYear, Revision = 1, Status = RuleSetStatuses.Active },
                ExamCounts = examCounts,
            });

        public Task<RuleSetPayload?> GetForCalculationAsync(string schoolYear, string cycleCode, DateOnly referenceDate, CancellationToken ct = default) =>
            GetActiveAsync(schoolYear, cycleCode, ct);
    }

    private sealed class FakeNavigation : INavigationService
    {
        public string? CurrentPageId => "exam-paper-tracking";
        public object? CurrentViewModel => null;
        public IReadOnlyCollection<string> RegisteredPageIds => ["exam-paper-tracking", "settings-defaults"];
        public string? LastPageId { get; private set; }
        public event EventHandler<string>? Navigated;

        public void RegisterFactory(string pageId, Func<object> viewModelFactory) { }
        public Task<bool> CanLeaveAsync(CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> NavigateAsync(string pageId, CancellationToken ct = default)
        {
            LastPageId = pageId;
            Navigated?.Invoke(this, pageId);
            return Task.FromResult(true);
        }
        public Task<bool> RefreshAsync(CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> GoBackAsync(CancellationToken ct = default) => Task.FromResult(false);
    }

    private sealed class RouterMessages : IMessageService
    {
        public List<(string Message, MessageSeverity Severity)> Toasts { get; } = [];

        public void Toast(
            string message,
            MessageSeverity severity = MessageSeverity.Info) =>
            Toasts.Add((message, severity));

        public ILoadingHandle Loading(string message) =>
            throw new NotImplementedException();

        public Task<ConfirmResult> ConfirmAsync(
            ConfirmRequest request,
            CancellationToken ct = default) =>
            Task.FromResult(new ConfirmResult(true, null, false));

        public Task<int> ActionAsync(
            ActionRequest request,
            CancellationToken ct = default) =>
            Task.FromResult(-1);

        public void ReportValidation(IEnumerable<FieldValidation> issues)
        {
        }

        public event EventHandler<(string Message, MessageSeverity Severity)>? ToastRaised
        {
            add { }
            remove { }
        }

        public event EventHandler<IReadOnlyList<FieldValidation>>? ValidationReported
        {
            add { }
            remove { }
        }
    }

    private sealed class RecordingPrintService : IExamPaperTrackingPrintService
    {
        public List<ExamPaperTrackingDocumentSnapshot> Captured { get; } = [];
        public Task PrintAsync(ExamPaperTrackingDocumentSnapshot snapshot, CancellationToken ct = default)
        {
            Captured.Add(snapshot);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeRepo : IExamPaperReceiptRepository
    {
        private readonly List<ExamPaperReceipt> _receipts = [];
        private readonly List<ExamPaperReceiptEvent> _events = [];
        private int _nextId = 1;

        public Task<ExamPaperTrackingSnapshotData> LoadScopeDataAsync(string schoolYear, string cycleCode, string semester, CancellationToken ct = default)
        {
            var assignments = new List<ExamPaperTrackingAssignmentSource>
            {
                new(10, 1, "الأستاذة مريم", schoolYear, cycleCode, "1AC", "الأولى إعدادي", "1AC-1", "FR", "اللغة الفرنسية", AssignmentConfidence.Confirmed, true),
            };
            var sections = new List<ExamPaperTrackingSectionInfo>
            {
                new("1AC-1", "1AC", "الأولى إعدادي"),
            };
            var scopedReceipts = _receipts
                .Where(r => r.SchoolYear == schoolYear && r.CycleCode == cycleCode && r.Semester == semester)
                .ToList();
            var eventsMap = _events.GroupBy(e => e.ReceiptId).ToDictionary(g => g.Key, g => (IReadOnlyList<ExamPaperReceiptEvent>)g.ToList());
            return Task.FromResult(new ExamPaperTrackingSnapshotData(assignments, sections, scopedReceipts, eventsMap));
        }

        public Task<ExamPaperReceiptMutationResult> RecordReceiptAsync(RecordExamPaperReceiptCommand command, CancellationToken ct = default)
        {
            var now = new DateTime(2025, 11, 5, 12, 0, 0, DateTimeKind.Utc);
            var rec = new ExamPaperReceipt
            {
                Id = _nextId++,
                SchoolYear = command.SchoolYear,
                CycleCode = command.CycleCode,
                Semester = command.Semester,
                Section = command.Section,
                LevelCode = command.LevelCode,
                SubjectCode = command.SubjectCode,
                SubjectLabel = command.SubjectLabel,
                AssignmentId = command.AssignmentId,
                TeacherId = command.TeacherId,
                TeacherNameSnapshot = command.TeacherNameSnapshot,
                ExamNumber = command.ExamNumber,
                ExpectedExamCountAtRecord = command.ExpectedExamCount,
                Status = ExamPaperReceiptStatus.Received,
                ReceivedAt = now,
                RecordedByUserId = command.ActorUserId,
                RecordedByUserName = command.ActorUserName,
                CreatedAt = now,
                UpdatedAt = now,
            };
            _receipts.Add(rec);
            var evt = new ExamPaperReceiptEvent
            {
                Id = _nextId++,
                ReceiptId = rec.Id,
                SchoolYear = rec.SchoolYear,
                CycleCode = command.CycleCode,
                Action = ExamPaperReceiptEventActions.Recorded,
                NewStatus = ExamPaperReceiptStatus.Received,
                ActorUserId = command.ActorUserId,
                ActorUserName = command.ActorUserName,
                OccurredAt = now,
            };
            _events.Add(evt);
            return Task.FromResult(new ExamPaperReceiptMutationResult(true, false, null, null, rec, [evt]));
        }

        public Task<ExamPaperReceiptMutationResult> CorrectReceiptAsync(CorrectExamPaperReceiptCommand command, CancellationToken ct = default)
        {
            ExamPaperReceipt rec = _receipts.Single(r => r.Id == command.ReceiptId);
            var now = rec.UpdatedAt.AddMinutes(5);
            string prev = rec.Status;
            rec.Status = command.TargetStatus;
            rec.CorrectedAt = now;
            rec.CorrectedByUserId = command.ActorUserId;
            rec.CorrectedByUserName = command.ActorUserName;
            rec.CorrectionReason = command.Reason;
            rec.UpdatedAt = now;
            var evt = new ExamPaperReceiptEvent
            {
                Id = _nextId++,
                ReceiptId = rec.Id,
                SchoolYear = rec.SchoolYear,
                CycleCode = command.CycleCode,
                Action = ExamPaperReceiptEventActions.Corrected,
                PreviousStatus = prev,
                NewStatus = command.TargetStatus,
                ActorUserId = command.ActorUserId,
                ActorUserName = command.ActorUserName,
                OccurredAt = now,
                Reason = command.Reason,
            };
            _events.Add(evt);
            return Task.FromResult(new ExamPaperReceiptMutationResult(true, false, null, null, rec, [evt]));
        }
    }
}
