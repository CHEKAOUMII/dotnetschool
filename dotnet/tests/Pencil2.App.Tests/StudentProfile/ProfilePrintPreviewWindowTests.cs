using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Services;
using Pencil2.App.StudentProfile;
using Pencil2.App.StudentProfile.Views;
using Pencil2.App.Tests.TestSupport;
using Pencil2.Application.Auth;
using Pencil2.Application.Grading;
using Pencil2.Application.Grades;
using Pencil2.Application.Issuance;
using Pencil2.Application.Profile;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.StageRules;
using Pencil2.Application.StageRules.Packages;
using Pencil2.Application.Students;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Issuance;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Xunit;

namespace Pencil2.App.Tests.StudentProfile;

/// <summary>
/// Exercises the real preview window, the real FlowDocumentPageViewer subclass,
/// the طباعة button and the routed print command, using a fake external printer
/// as the only boundary. No real OS print dialog is ever shown.
/// </summary>
[Collection(WpfUiCollectionDefinition.Name)]
public sealed class ProfilePrintPreviewWindowTests
{
    private sealed class CollectingSink : ILogEventSink
    {
        public List<LogEvent> Events { get; } = new();

        public void Emit(LogEvent logEvent) => Events.Add(logEvent);
    }

    private const string FixedErrorId = "TESTID01";

    // Real production sink over the real resx localizer: assertions below check
    // the localized safe text plus reference, and the logged full exception.
    private static (CommandErrorSink Sink, CollectingSink Logs, ResxLocalizer Localizer) CreateErrorSink()
    {
        var localizer = new ResxLocalizer();
        var messages = new WpfMessageService(localizer);
        var logs = new CollectingSink();
        var logger = new LoggerConfiguration().WriteTo.Sink(logs).CreateLogger();
        var sink = new CommandErrorSink(messages, localizer, () => FixedErrorId, logger);
        return (sink, logs, localizer);
    }

    private static StudentProfilePrintCoordinator CreateCoordinator(
        ICalculationIssuanceStore store,
        IActorProvider actor,
        IProfilePrinterAdapter printer,
        ISchoolYearProvider years,
        CommandErrorSink? errorSink = null) =>
        new(store, actor, printer, errorSink ?? CreateErrorSink().Sink, years);

    private static StudentProfileDto CreateSeededProfile(
        string code = "M42",
        string year = "2025/2026",
        double generalAvg = 15.25)
    {
        StudentDto student = new(
            1, code, "تلميذ تجريبي", null, null, "", null, "A", "1",
            "مدرسة النجاح", year, "active", "new", CycleCodes.Qualifiant);

        CalculationPolicy policy = new(
            RuleSetId: 10,
            Revision: 2,
            CycleCode: CycleCodes.Qualifiant,
            Algorithm: "default",
            EffectiveFrom: new DateOnly(2025, 9, 1),
            EffectiveTo: new DateOnly(2026, 6, 30),
            SourceKind: "official",
            MemoRef: "MEMO-01",
            IsLegacy: false,
            Grading: RulePackageDefaults.Grading(),
            ReferenceDate: new DateOnly(2026, 6, 30));

        ResultMetadata metadata = new(
            Status: "complete",
            OfficialExportBlocked: false,
            MissingCoefficients: [],
            Code: null,
            Policy: policy,
            ReferenceDate: new DateOnly(2026, 6, 30));

        StudentAveragesResult averages = new(
            Term1: 14.5,
            Term2: 16.0,
            General: generalAvg,
            Incomplete: false,
            Metadata: metadata);

        Dictionary<string, double> subjectAverages = new()
        {
            ["الرياضيات"] = 17.0,
            ["الفيزياء"] = 15.5,
            ["الفلسفة"] = 13.0,
        };

        CalculationReferenceDateSelection selection = new(
            Date: new DateOnly(2026, 6, 30),
            SourceKind: "explicit",
            LabelAr: "تاريخ محدد",
            IsExplicit: true,
            IsHistoricalDefault: false);

        return new StudentProfileDto(
            Student: student,
            IdentityAvailable: true,
            Averages: averages,
            Subjects: [],
            SubjectAverages: subjectAverages,
            GradesAvailable: true,
            RulesAvailable: true,
            Preliminary: false,
            JustifiedHours: 2,
            UnjustifiedHours: 3,
            AbsenceMonths: [],
            AbsencesAvailable: true,
            History: [],
            HistoryAvailable: true,
            ReferenceDate: selection);
    }

    private static readonly IReadOnlyDictionary<string, string> SensitiveTabs = new Dictionary<string, string>
    {
        ["guidance"] = "{\"notes\":\"ملاحظات توجيه\"}",
        ["health"] = "{\"health_notes\":\"ملاحظة صحية سرية جدا\"}",
    };

    private sealed class InMemoryIssuanceStore : ICalculationIssuanceStore
    {
        private readonly List<CalculationIssuanceRecord> _records = [];
        private int _nextId = 1;

        public bool ShouldThrowOnPrepare { get; set; }
        public bool ShouldThrowOnMarkSubmitted { get; set; }
        /// <summary>Behaves like a real EF call that observes the token it is given.</summary>
        public bool ThrowOnMarkSubmittedCancelledToken { get; set; }
        public List<CalculationIssuanceRecord> Records => _records;

        /// <summary>When set, preparation awaits this gate before persisting (simulates a slow DB round trip).</summary>
        public Func<Task>? PreparationGate { get; set; }

        public Action? PreparationStarting { get; set; }

        public async Task<CalculationIssuanceRecord> PrepareAsync(CalculationIssuanceRecord record, CancellationToken ct = default)
        {
            PreparationStarting?.Invoke();
            if (PreparationGate is not null)
            {
                await PreparationGate().ConfigureAwait(true);
            }

            if (ShouldThrowOnPrepare)
            {
                throw new InvalidOperationException("DB connection dropped during preparation");
            }

            record.Id = _nextId++;
            _records.Add(record);
            return record;
        }

        public Task MarkSubmittedAsync(int id, string? destination = null, CancellationToken ct = default)
        {
            if (ShouldThrowOnMarkSubmitted)
            {
                throw new InvalidOperationException("DB locked during submission commit");
            }

            if (ThrowOnMarkSubmittedCancelledToken && ct.IsCancellationRequested)
            {
                throw new OperationCanceledException(ct);
            }

            CalculationIssuanceRecord? rec = _records.FirstOrDefault(r => r.Id == id);
            if (rec is not null)
            {
                rec.Status = CalculationIssuanceStatus.Submitted;
                rec.SubmittedAt = DateTime.UtcNow;
                rec.Destination = destination;
            }

            return Task.CompletedTask;
        }

        public Task MarkCancelledAsync(int id, CancellationToken ct = default)
        {
            CalculationIssuanceRecord? rec = _records.FirstOrDefault(r => r.Id == id);
            if (rec is not null)
            {
                rec.Status = CalculationIssuanceStatus.Cancelled;
            }

            return Task.CompletedTask;
        }

        public Task MarkFailedAsync(int id, string failureReason, CancellationToken ct = default)
        {
            CalculationIssuanceRecord? rec = _records.FirstOrDefault(r => r.Id == id);
            if (rec is not null)
            {
                rec.Status = CalculationIssuanceStatus.Failed;
                rec.FailureReason = failureReason;
            }

            return Task.CompletedTask;
        }

        public Task<CalculationIssuanceRecord?> GetByIdAsync(int id, CancellationToken ct = default) =>
            Task.FromResult(_records.FirstOrDefault(r => r.Id == id));

        public Task<CalculationIssuanceRecord?> GetByKeyAsync(string issuanceKey, CancellationToken ct = default) =>
            Task.FromResult(_records.FirstOrDefault(r => r.IssuanceKey == issuanceKey));

        public Task<IReadOnlyList<CalculationIssuanceRecord>> ListByStudentAsync(string studentCode, string? documentSchoolYear = null, CancellationToken ct = default)
        {
            IEnumerable<CalculationIssuanceRecord> query = _records.Where(r => r.StudentCode == studentCode);
            if (!string.IsNullOrWhiteSpace(documentSchoolYear))
            {
                query = query.Where(r => r.DocumentSchoolYear == documentSchoolYear);
            }

            return Task.FromResult<IReadOnlyList<CalculationIssuanceRecord>>(query.OrderByDescending(r => r.PreparedAt).ToList());
        }

        public Task<CalculationIssuanceRecord?> AuthorizedGetByIdAsync(int id, ActorContext? actor, string? expectedCycleCode = null, CancellationToken ct = default) =>
            AuthorizedGetAsync(_records.FirstOrDefault(r => r.Id == id), actor, expectedCycleCode);

        public Task<CalculationIssuanceRecord?> AuthorizedGetByKeyAsync(string issuanceKey, ActorContext? actor, string? expectedCycleCode = null, CancellationToken ct = default) =>
            AuthorizedGetAsync(_records.FirstOrDefault(r => r.IssuanceKey == issuanceKey), actor, expectedCycleCode);

        public Task<IReadOnlyList<CalculationIssuanceRecord>> AuthorizedListByStudentAsync(string studentCode, ActorContext? actor, string? documentSchoolYear = null, CancellationToken ct = default)
        {
            if (actor is null)
            {
                return Task.FromResult<IReadOnlyList<CalculationIssuanceRecord>>([]);
            }

            IEnumerable<CalculationIssuanceRecord> query = _records.Where(r =>
                r.StudentCode == studentCode && string.Equals(r.CycleCode, actor.CycleCode, StringComparison.Ordinal));
            if (!string.IsNullOrWhiteSpace(documentSchoolYear))
            {
                query = query.Where(r => r.DocumentSchoolYear == documentSchoolYear);
            }

            return Task.FromResult<IReadOnlyList<CalculationIssuanceRecord>>(query.OrderByDescending(r => r.PreparedAt).ToList());
        }

        public Task<CalculationIssuanceRecord> AuthorizedPrepareAsync(CalculationIssuanceRecord record, ActorContext? actor, CancellationToken ct = default)
        {
            if (actor is null)
            {
                throw new InvalidOperationException("An authenticated actor is required to write issuance evidence.");
            }

            if (!string.Equals(actor.CycleCode, record.CycleCode, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("The issuance cycle does not match the actor cycle.");
            }

            return PrepareAsync(record, ct);
        }

        public Task AuthorizedMarkSubmittedAsync(int id, string? destination, ActorContext? actor, CancellationToken ct = default) =>
            MarkSubmittedAsync(id, destination, ct);

        public Task AuthorizedMarkCancelledAsync(int id, ActorContext? actor, CancellationToken ct = default) =>
            MarkCancelledAsync(id, ct);

        public Task AuthorizedMarkFailedAsync(int id, string failureReason, ActorContext? actor, CancellationToken ct = default) =>
            MarkFailedAsync(id, failureReason, ct);

        private static Task<CalculationIssuanceRecord?> AuthorizedGetAsync(CalculationIssuanceRecord? record, ActorContext? actor, string? expectedCycleCode)
        {
            if (actor is null || record is null || !string.Equals(record.CycleCode, actor.CycleCode, StringComparison.Ordinal))
            {
                return Task.FromResult<CalculationIssuanceRecord?>(null);
            }

            if (!string.IsNullOrWhiteSpace(expectedCycleCode)
                && !string.Equals(expectedCycleCode, record.CycleCode, StringComparison.Ordinal))
            {
                return Task.FromResult<CalculationIssuanceRecord?>(null);
            }

            return Task.FromResult<CalculationIssuanceRecord?>(record);
        }
    }

    private sealed class FakeActorProvider(long userId, string cycleCode, string username = "teacher1") : IActorProvider
    {
        public ActorContext Current { get; set; } = new(userId, cycleCode, new HashSet<string> { Roles.Admin }, username);
    }

    private sealed class FakeSchoolYearProvider(string currentYear = "2025/2026") : ISchoolYearProvider
    {
        public Task<IReadOnlyList<string>> ListAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>(new[] { currentYear });

        public Task<string?> GetActiveAsync(CancellationToken ct = default) =>
            Task.FromResult<string?>(currentYear);

        public Task SetActiveAsync(string schoolYear, CancellationToken ct = default) => Task.CompletedTask;

        public event Action<string>? ActiveYearChanged
        {
            add { }
            remove { }
        }
    }

    private sealed class FakePrinterAdapter : IProfilePrinterAdapter
    {
        public bool DialogConfirmed { get; set; } = true;
        public string DialogDestination { get; set; } = "Office_LaserJet";
        public Action? PrintDocumentHook { get; set; }
        public int ShowPrintDialogCallCount { get; private set; }
        public bool PrintDocumentCalled { get; private set; }
        public string? PrintedDocumentText { get; private set; }
        public string? PrintedDescription { get; private set; }

        public PrintDialogResult ShowPrintDialog()
        {
            ShowPrintDialogCallCount++;
            return new PrintDialogResult(DialogConfirmed, DialogDestination);
        }

        public void PrintDocument(FlowDocument document, string description, PrintDialogResult dialogResult)
        {
            PrintDocumentCalled = true;
            PrintedDescription = description;
            PrintedDocumentText = new TextRange(document.ContentStart, document.ContentEnd).Text;
            PrintDocumentHook?.Invoke();
        }
    }

    private sealed class ThrowingCoordinator(Exception failure) : IStudentProfilePrintCoordinator
    {
        public Task<ProfilePrintSubmissionResult> ExecutePrintSubmissionAsync(
            FlowDocument document, StudentProfilePrintRequest request, ProfilePrintContext capturedContext, CancellationToken ct = default) =>
            throw failure;

        public Task<ProfilePrintSubmissionResult> ExecutePrintSubmissionAsync(
            FlowDocument document, StudentProfilePrintRequest request, ProfilePrintPreviewFrame frame, CancellationToken ct = default) =>
            throw failure;
    }

    private static (FlowDocument Document, ProfilePrintPreviewFrame Frame) CreatePreparedPreview(
        StudentProfilePrintRequest request,
        IActorProvider actor,
        ISchoolYearProvider years)
    {
        ProfilePrintPreviewFrame frame = ProfilePrintPreviewFrame.Capture(request, actor, years, request.SchoolYear);
        FlowDocument document = WpfTestApp.Run(() =>
            StudentProfilePrintService.BuildDocumentFromFrozen(frame.Frozen!, SchoolIdentity.Defaults));
        return (document, frame);
    }

    private static StudentProfilePrintRequest CreateRequest(StudentProfileDto? profile = null, bool blank = false) =>
        new(profile ?? CreateSeededProfile(), "2025/2026", SensitiveTabs, null, null, blank);

    private static ProfilePrintPreviewController CreateController(
        (FlowDocument Document, ProfilePrintPreviewFrame Frame) preview,
        StudentProfilePrintRequest request,
        IStudentProfilePrintCoordinator? coordinator,
        IActorProvider actor,
        ICalculationIssuanceStore? issuanceStore,
        List<(string Title, string Message)> feedback,
        CommandErrorSink? errorSink = null,
        CancellationToken callerCt = default)
    {
        ProfilePrintPreviewController controller = new(preview.Document, request, preview.Frame, coordinator, issuanceStore, actor,
            errorSink ?? CreateErrorSink().Sink,
            (title, message) => feedback.Add((title, message)), callerCt);
        controller.Window.ShowInTaskbar = false;
        controller.Window.ShowActivated = false;
        controller.Window.WindowStartupLocation = WindowStartupLocation.Manual;
        controller.Window.Left = -10000;
        controller.Window.Top = -10000;
        return controller;
    }

    private static void CloseAndDispose(ProfilePrintPreviewController controller)
    {
        WpfTestApp.Run(() =>
        {
            if (controller.Window.IsVisible)
            {
                controller.Window.Close();
            }
        });
        controller.Dispose();
    }

    private static Task? FirePrintAndReturnSubmission(ProfilePrintPreviewController controller)
    {
        WpfTestApp.Run(() => ApplicationCommands.Print.Execute(null, controller.Viewer));
        return controller.LastSubmission;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ClosedOrDisposedPreviewIgnoresLatePrintRequests(bool disposeFirst)
    {
        WpfTestApp.Run(() =>
        {
            InMemoryIssuanceStore store = new();
            FakeActorProvider actor = new(42, CycleCodes.Qualifiant);
            FakeSchoolYearProvider years = new("2025/2026");
            FakePrinterAdapter printer = new();
            StudentProfilePrintCoordinator coordinator = CreateCoordinator(store, actor, printer, years);
            StudentProfilePrintRequest request = CreateRequest();
            var preview = CreatePreparedPreview(request, actor, years);
            List<(string Title, string Message)> feedback = [];
            ProfilePrintPreviewController controller = CreateController(preview, request, coordinator, actor, store, feedback);
            try
            {
                controller.Window.Show();
                if (disposeFirst)
                {
                    controller.Dispose();
                }
                controller.Window.Close();
                controller.Viewer.Print();
                ApplicationCommands.Print.Execute(null, controller.Viewer);
                Assert.Null(controller.LastSubmission);
                Assert.Empty(store.Records);
                Assert.False(printer.PrintDocumentCalled);
                Assert.Empty(feedback);
            }
            finally
            {
                controller.Dispose();
            }
        });
    }

    [Fact]
    public async Task RoutedCtrlPCommandUsesTheRecordedPathAndSubmitsTheExactPreparedKey()
    {
        InMemoryIssuanceStore store = new();
        FakeActorProvider actor = new(42, CycleCodes.Qualifiant, "teacher42");
        FakeSchoolYearProvider years = new("2025/2026");
        FakePrinterAdapter printer = new();
        StudentProfilePrintCoordinator coordinator = CreateCoordinator(store, actor, printer, years);
        StudentProfilePrintRequest request = CreateRequest();
        List<(string Title, string Message)> feedback = [];
        (FlowDocument Document, ProfilePrintPreviewFrame Frame) preview = CreatePreparedPreview(request, actor, years);
        ProfilePrintPreviewController controller = WpfTestApp.Run(() =>
        {
            ProfilePrintPreviewController created = CreateController(preview, request, coordinator, actor, store, feedback);
            created.Window.Show();
            return created;
        });
        try
        {
            Task? submission = FirePrintAndReturnSubmission(controller);
            Assert.NotNull(submission);
            await submission.WaitAsync(TimeSpan.FromSeconds(10));

            CalculationIssuanceRecord record = Assert.Single(store.Records);
            Assert.Equal(CalculationIssuanceStatus.Submitted, record.Status);
            Assert.Equal(1, printer.ShowPrintDialogCallCount);
            Assert.True(printer.PrintDocumentCalled);
            Assert.Contains(record.IssuanceKey, printer.PrintedDocumentText, StringComparison.Ordinal);
            Assert.DoesNotContain("قيد التجهيز", printer.PrintedDocumentText, StringComparison.Ordinal);
            Assert.StartsWith("تم الإرسال للطابعة (", WpfTestApp.Run(() => controller.PrintButton.Content?.ToString()), StringComparison.Ordinal);
            Assert.False(WpfTestApp.Run(() => controller.PrintButton.IsEnabled));
            Assert.Empty(feedback);
        }
        finally
        {
            CloseAndDispose(controller);
        }
    }

    [Fact]
    public async Task PublicViewerPrintEntryPointUsesTheSameRecordedPath()
    {
        InMemoryIssuanceStore store = new();
        FakeActorProvider actor = new(42, CycleCodes.Qualifiant, "teacher42");
        FakeSchoolYearProvider years = new("2025/2026");
        FakePrinterAdapter printer = new();
        StudentProfilePrintCoordinator coordinator = CreateCoordinator(store, actor, printer, years);
        StudentProfilePrintRequest request = CreateRequest();
        List<(string Title, string Message)> feedback = [];
        (FlowDocument Document, ProfilePrintPreviewFrame Frame) preview = CreatePreparedPreview(request, actor, years);
        ProfilePrintPreviewController controller = WpfTestApp.Run(() =>
        {
            ProfilePrintPreviewController created = CreateController(preview, request, coordinator, actor, store, feedback);
            created.Window.Show();
            return created;
        });
        try
        {
            WpfTestApp.Run(() => controller.Viewer.Print());
            Task? submission = controller.LastSubmission;
            Assert.NotNull(submission);
            await submission.WaitAsync(TimeSpan.FromSeconds(10));

            CalculationIssuanceRecord record = Assert.Single(store.Records);
            Assert.Equal(CalculationIssuanceStatus.Submitted, record.Status);
            Assert.Equal(1, printer.ShowPrintDialogCallCount);
            Assert.Contains(record.IssuanceKey, printer.PrintedDocumentText, StringComparison.Ordinal);
        }
        finally
        {
            CloseAndDispose(controller);
        }
    }

    [Fact]
    public async Task InFlightDuplicateRequestsFromButtonAndCommandSubmitExactlyOnce()
    {
        InMemoryIssuanceStore store = new();
        TaskCompletionSource preparationGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource preparationStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        store.PreparationGate = () =>
        {
            preparationStarted.SetResult();
            return preparationGate.Task;
        };
        FakeActorProvider actor = new(42, CycleCodes.Qualifiant, "teacher42");
        FakeSchoolYearProvider years = new("2025/2026");
        FakePrinterAdapter printer = new();
        StudentProfilePrintCoordinator coordinator = CreateCoordinator(store, actor, printer, years);
        StudentProfilePrintRequest request = CreateRequest();
        List<(string Title, string Message)> feedback = [];
        (FlowDocument Document, ProfilePrintPreviewFrame Frame) preview = CreatePreparedPreview(request, actor, years);
        ProfilePrintPreviewController controller = WpfTestApp.Run(() =>
        {
            ProfilePrintPreviewController created = CreateController(preview, request, coordinator, actor, store, feedback);
            created.Window.Show();
            return created;
        });
        try
        {
            WpfTestApp.Run(() => controller.PrintButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)));
            Task? first = controller.LastSubmission;
            Assert.NotNull(first);
            await preparationStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));

            // Duplicate routes while the first submission is in flight: all ignored.
            WpfTestApp.Run(() => controller.PrintButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)));
            WpfTestApp.Run(() => ApplicationCommands.Print.Execute(null, controller.Viewer));
            WpfTestApp.Run(() => controller.Viewer.Print());

            preparationGate.SetResult();
            await first.WaitAsync(TimeSpan.FromSeconds(10));
            if (controller.LastSubmission is { } trailing && !trailing.IsCompleted)
            {
                await trailing.WaitAsync(TimeSpan.FromSeconds(10));
            }

            CalculationIssuanceRecord record = Assert.Single(store.Records);
            Assert.Equal(CalculationIssuanceStatus.Submitted, record.Status);
            Assert.Equal(1, printer.ShowPrintDialogCallCount);
            Assert.True(printer.PrintDocumentCalled);
        }
        finally
        {
            CloseAndDispose(controller);
        }
    }

    [Fact]
    public async Task ClosingThePreviewDuringDeferredPreparationPreventsHandoffAndCancelsRecord()
    {
        InMemoryIssuanceStore store = new();
        TaskCompletionSource preparationGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource preparationStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        store.PreparationGate = () =>
        {
            preparationStarted.SetResult();
            return preparationGate.Task;
        };
        FakeActorProvider actor = new(42, CycleCodes.Qualifiant, "teacher42");
        FakeSchoolYearProvider years = new("2025/2026");
        FakePrinterAdapter printer = new();
        StudentProfilePrintCoordinator coordinator = CreateCoordinator(store, actor, printer, years);
        StudentProfilePrintRequest request = CreateRequest();
        List<(string Title, string Message)> feedback = [];
        (FlowDocument Document, ProfilePrintPreviewFrame Frame) preview = CreatePreparedPreview(request, actor, years);
        ProfilePrintPreviewController controller = WpfTestApp.Run(() =>
        {
            ProfilePrintPreviewController created = CreateController(preview, request, coordinator, actor, store, feedback);
            created.Window.Show();
            return created;
        });
        try
        {
            WpfTestApp.Run(() => controller.PrintButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)));
            Task? submission = controller.LastSubmission;
            Assert.NotNull(submission);
            await preparationStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));

            // Close the preview while preparation is still awaited.
            WpfTestApp.Run(() => controller.Window.Close());
            preparationGate.SetResult();
            await submission.WaitAsync(TimeSpan.FromSeconds(10));

            Assert.Equal(0, printer.ShowPrintDialogCallCount);
            Assert.False(printer.PrintDocumentCalled);
            CalculationIssuanceRecord record = Assert.Single(store.Records);
            Assert.Equal(CalculationIssuanceStatus.Cancelled, record.Status);
            // No feedback may be raised from a closed preview.
            Assert.Empty(feedback);
        }
        finally
        {
            CloseAndDispose(controller);
        }
    }

    [Fact]
    public async Task CallerCancellationDuringDeferredPreparationPreventsHandoffAndCancelsRecord()
    {
        InMemoryIssuanceStore store = new();
        TaskCompletionSource preparationGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource preparationStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        store.PreparationGate = () =>
        {
            preparationStarted.SetResult();
            return preparationGate.Task;
        };
        using CancellationTokenSource callerCts = new();
        FakeActorProvider actor = new(42, CycleCodes.Qualifiant, "teacher42");
        FakeSchoolYearProvider years = new("2025/2026");
        FakePrinterAdapter printer = new();
        StudentProfilePrintCoordinator coordinator = CreateCoordinator(store, actor, printer, years);
        StudentProfilePrintRequest request = CreateRequest();
        List<(string Title, string Message)> feedback = [];
        (FlowDocument Document, ProfilePrintPreviewFrame Frame) preview = CreatePreparedPreview(request, actor, years);
        ProfilePrintPreviewController controller = WpfTestApp.Run(() =>
        {
            ProfilePrintPreviewController created = CreateController(preview, request, coordinator, actor, store, feedback, callerCt: callerCts.Token);
            created.Window.Show();
            return created;
        });
        try
        {
            WpfTestApp.Run(() => controller.PrintButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)));
            Task? submission = controller.LastSubmission;
            Assert.NotNull(submission);
            await preparationStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));

            callerCts.Cancel();
            preparationGate.SetResult();
            await submission.WaitAsync(TimeSpan.FromSeconds(10));

            Assert.Equal(0, printer.ShowPrintDialogCallCount);
            Assert.False(printer.PrintDocumentCalled);
            CalculationIssuanceRecord record = Assert.Single(store.Records);
            Assert.Equal(CalculationIssuanceStatus.Cancelled, record.Status);
            Assert.Contains(feedback, entry => entry.Message.Contains("إلغاء", StringComparison.Ordinal));
        }
        finally
        {
            CloseAndDispose(controller);
        }
    }

    [Fact]
    public async Task ClosingAfterTheSpoolWithDbFailureKeepsPreparedEvidenceAndRaisesNoFeedback()
    {
        InMemoryIssuanceStore store = new() { ShouldThrowOnMarkSubmitted = true };
        FakeActorProvider actor = new(42, CycleCodes.Qualifiant, "teacher42");
        FakeSchoolYearProvider years = new("2025/2026");
        FakePrinterAdapter printer = new();
        List<(string Title, string Message)> feedback = [];
        StudentProfilePrintCoordinator coordinator = CreateCoordinator(store, actor, printer, years);
        StudentProfilePrintRequest request = CreateRequest();
        (FlowDocument Document, ProfilePrintPreviewFrame Frame) preview = CreatePreparedPreview(request, actor, years);
        ProfilePrintPreviewController? controller = null;
        WpfTestApp.Run(() =>
        {
            controller = CreateController(preview, request, coordinator, actor, store, feedback);
            printer.PrintDocumentHook = () => controller.Window.Close();
            controller.Window.Show();
        });
        try
        {
            WpfTestApp.Run(() => ApplicationCommands.Print.Execute(null, controller!.Viewer));
            Task? submission = controller!.LastSubmission;
            Assert.NotNull(submission);
            await submission.WaitAsync(TimeSpan.FromSeconds(10));

            // The document reached the spooler before the DB mark failed; the
            // window then closed. The stored record must stay truthfully Prepared.
            CalculationIssuanceRecord record = Assert.Single(store.Records);
            Assert.Equal(CalculationIssuanceStatus.Prepared, record.Status);
            Assert.True(printer.PrintDocumentCalled);
            Assert.Empty(feedback);
        }
        finally
        {
            CloseAndDispose(controller!);
        }
    }

    [Fact]
    public async Task ClosingAfterTheSpoolWithSuccessKeepsTheSubmittedRecord()
    {
        InMemoryIssuanceStore store = new();
        FakeActorProvider actor = new(42, CycleCodes.Qualifiant, "teacher42");
        FakeSchoolYearProvider years = new("2025/2026");
        FakePrinterAdapter printer = new();
        List<(string Title, string Message)> feedback = [];
        StudentProfilePrintCoordinator coordinator = CreateCoordinator(store, actor, printer, years);
        StudentProfilePrintRequest request = CreateRequest();
        (FlowDocument Document, ProfilePrintPreviewFrame Frame) preview = CreatePreparedPreview(request, actor, years);
        ProfilePrintPreviewController? controller = null;
        WpfTestApp.Run(() =>
        {
            controller = CreateController(preview, request, coordinator, actor, store, feedback);
            printer.PrintDocumentHook = () => controller.Window.Close();
            controller.Window.Show();
        });
        try
        {
            WpfTestApp.Run(() => ApplicationCommands.Print.Execute(null, controller!.Viewer));
            Task? submission = controller!.LastSubmission;
            Assert.NotNull(submission);
            await submission.WaitAsync(TimeSpan.FromSeconds(10));

            CalculationIssuanceRecord record = Assert.Single(store.Records);
            Assert.Equal(CalculationIssuanceStatus.Submitted, record.Status);
            Assert.Equal("Office_LaserJet", record.Destination);
            Assert.Empty(feedback);
        }
        finally
        {
            CloseAndDispose(controller!);
        }
    }

    [Fact]
    public async Task PreviewCancelledDuringHandoffStillFinalizesTheSubmittedRecord()
    {
        // The store observes its cancellation token like a real EF call. Closing
        // the preview during the spooler handoff cancels the preview lifetime
        // token, but that must not cancel recording the completed handoff.
        InMemoryIssuanceStore store = new() { ThrowOnMarkSubmittedCancelledToken = true };
        FakeActorProvider actor = new(42, CycleCodes.Qualifiant, "teacher42");
        FakeSchoolYearProvider years = new("2025/2026");
        FakePrinterAdapter printer = new();
        List<(string Title, string Message)> feedback = [];
        StudentProfilePrintCoordinator coordinator = CreateCoordinator(store, actor, printer, years);
        StudentProfilePrintRequest request = CreateRequest();
        (FlowDocument Document, ProfilePrintPreviewFrame Frame) preview = CreatePreparedPreview(request, actor, years);
        ProfilePrintPreviewController? controller = null;
        WpfTestApp.Run(() =>
        {
            controller = CreateController(preview, request, coordinator, actor, store, feedback);
            printer.PrintDocumentHook = () => controller.Window.Close();
            controller.Window.Show();
        });
        try
        {
            WpfTestApp.Run(() => ApplicationCommands.Print.Execute(null, controller!.Viewer));
            Task? submission = controller!.LastSubmission;
            Assert.NotNull(submission);
            await submission.WaitAsync(TimeSpan.FromSeconds(10));

            CalculationIssuanceRecord record = Assert.Single(store.Records);
            Assert.Equal(CalculationIssuanceStatus.Submitted, record.Status);
            Assert.Equal("Office_LaserJet", record.Destination);
            Assert.NotNull(record.SubmittedAt);
            Assert.True(printer.PrintDocumentCalled);
            // No feedback is raised from a preview that is already closed.
            Assert.Empty(feedback);
        }
        finally
        {
            CloseAndDispose(controller!);
        }
    }

    [Fact]
    public async Task StaleActorThroughTheRoutedCommandIsRefusedBeforeAnyDialog()
    {
        InMemoryIssuanceStore store = new();
        FakeActorProvider actor = new(42, CycleCodes.Qualifiant, "teacher42");
        FakeSchoolYearProvider years = new("2025/2026");
        FakePrinterAdapter printer = new();
        StudentProfilePrintCoordinator coordinator = CreateCoordinator(store, actor, printer, years);
        StudentProfilePrintRequest request = CreateRequest();
        List<(string Title, string Message)> feedback = [];
        (FlowDocument Document, ProfilePrintPreviewFrame Frame) preview = CreatePreparedPreview(request, actor, years);
        ProfilePrintPreviewController controller = WpfTestApp.Run(() =>
        {
            ProfilePrintPreviewController created = CreateController(preview, request, coordinator, actor, store, feedback);
            created.Window.Show();
            return created;
        });
        try
        {
            WpfTestApp.Run(() => actor.Current = actor.Current with { UserId = 99 });
            WpfTestApp.Run(() => ApplicationCommands.Print.Execute(null, controller.Viewer));
            Task? submission = controller.LastSubmission;
            Assert.NotNull(submission);
            await submission.WaitAsync(TimeSpan.FromSeconds(10));

            Assert.Equal(0, printer.ShowPrintDialogCallCount);
            Assert.False(printer.PrintDocumentCalled);
            Assert.Empty(store.Records);
            Assert.Contains(feedback, entry => entry.Message.Contains("تغير المستخدم", StringComparison.Ordinal));
            Assert.True(WpfTestApp.Run(() => controller.PrintButton.IsEnabled));
        }
        finally
        {
            CloseAndDispose(controller);
        }
    }

    [Fact]
    public async Task PostSubmitDatabaseFailureThroughButtonRouteKeepsPreparedEvidenceAndShowsUncertainty()
    {
        InMemoryIssuanceStore store = new() { ShouldThrowOnMarkSubmitted = true };
        FakeActorProvider actor = new(42, CycleCodes.Qualifiant, "teacher42");
        FakeSchoolYearProvider years = new("2025/2026");
        FakePrinterAdapter printer = new();
        StudentProfilePrintCoordinator coordinator = CreateCoordinator(store, actor, printer, years);
        StudentProfilePrintRequest request = CreateRequest();
        List<(string Title, string Message)> feedback = [];
        (FlowDocument Document, ProfilePrintPreviewFrame Frame) preview = CreatePreparedPreview(request, actor, years);
        ProfilePrintPreviewController controller = WpfTestApp.Run(() =>
        {
            ProfilePrintPreviewController created = CreateController(preview, request, coordinator, actor, store, feedback);
            created.Window.Show();
            return created;
        });
        try
        {
            WpfTestApp.Run(() => controller.PrintButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)));
            Task? submission = controller.LastSubmission;
            Assert.NotNull(submission);
            await submission.WaitAsync(TimeSpan.FromSeconds(10));

            CalculationIssuanceRecord record = Assert.Single(store.Records);
            Assert.Equal(CalculationIssuanceStatus.Prepared, record.Status);
            Assert.True(printer.PrintDocumentCalled);
            (string Title, string Message) warning = Assert.Single(feedback);
            Assert.Equal("تنبيه تأكيد التسجيل", warning.Title);
            Assert.Contains("تعذر تأكيد", warning.Message, StringComparison.Ordinal);
            Assert.Contains(record.IssuanceKey, WpfTestApp.Run(() => controller.PrintButton.Content?.ToString()), StringComparison.Ordinal);
            Assert.False(WpfTestApp.Run(() => controller.PrintButton.IsEnabled));
        }
        finally
        {
            CloseAndDispose(controller);
        }
    }

    [Fact]
    public async Task MissingCoordinatorDisablesPrintingWithoutAnyUnmanagedFallback()
    {
        FakeActorProvider actor = new(42, CycleCodes.Qualifiant, "teacher42");
        FakeSchoolYearProvider years = new("2025/2026");
        StudentProfilePrintRequest request = CreateRequest();
        List<(string Title, string Message)> feedback = [];
        (FlowDocument Document, ProfilePrintPreviewFrame Frame) preview = CreatePreparedPreview(request, actor, years);
        ProfilePrintPreviewController controller = WpfTestApp.Run(() =>
        {
            // No coordinator: the production boundary is unavailable.
            ProfilePrintPreviewController created = CreateController(preview, request, coordinator: null, actor: actor, issuanceStore: null, feedback);
            created.Window.Show();
            return created;
        });
        try
        {
            WpfTestApp.Run(() => ApplicationCommands.Print.Execute(null, controller.Viewer));
            Task? submission = controller.LastSubmission;
            Assert.NotNull(submission);
            await submission.WaitAsync(TimeSpan.FromSeconds(10));

            (string Title, string Message) warning = Assert.Single(feedback);
            Assert.Equal("تنبيه الطباعة", warning.Title);
            Assert.Contains("تعذر إجراء الطباعة", warning.Message, StringComparison.Ordinal);
            Assert.True(WpfTestApp.Run(() => controller.PrintButton.IsEnabled));
        }
        finally
        {
            CloseAndDispose(controller);
        }
    }

    [Fact]
    public async Task FailedPreparationReenablesTheButtonAndReportsFailure()
    {
        InMemoryIssuanceStore store = new() { ShouldThrowOnPrepare = true };
        FakeActorProvider actor = new(42, CycleCodes.Qualifiant, "teacher42");
        FakeSchoolYearProvider years = new("2025/2026");
        FakePrinterAdapter printer = new();
        StudentProfilePrintCoordinator coordinator = CreateCoordinator(store, actor, printer, years);
        StudentProfilePrintRequest request = CreateRequest();
        List<(string Title, string Message)> feedback = [];
        (FlowDocument Document, ProfilePrintPreviewFrame Frame) preview = CreatePreparedPreview(request, actor, years);
        ProfilePrintPreviewController controller = WpfTestApp.Run(() =>
        {
            ProfilePrintPreviewController created = CreateController(preview, request, coordinator, actor, store, feedback);
            created.Window.Show();
            return created;
        });
        try
        {
            WpfTestApp.Run(() => ApplicationCommands.Print.Execute(null, controller.Viewer));
            Task? submission = controller.LastSubmission;
            Assert.NotNull(submission);
            await submission.WaitAsync(TimeSpan.FromSeconds(10));

            Assert.Equal(0, printer.ShowPrintDialogCallCount);
            Assert.False(printer.PrintDocumentCalled);
            Assert.Empty(store.Records);
            (string Title, string Message) warning = Assert.Single(feedback);
            Assert.Contains("فشل حفظ تجهيز سجل الإصدار", warning.Message, StringComparison.Ordinal);
            Assert.True(WpfTestApp.Run(() => controller.PrintButton.IsEnabled));
        }
        finally
        {
            CloseAndDispose(controller);
        }
    }

    [Fact]
    public async Task BlankTemplatePrintsThroughTheRecordedRouteAndStoresNoIssuance()
    {
        InMemoryIssuanceStore store = new();
        FakeActorProvider actor = new(1, CycleCodes.Collegial, "collegial1");
        FakeSchoolYearProvider years = new("2025/2026");
        FakePrinterAdapter printer = new();
        StudentProfilePrintCoordinator coordinator = CreateCoordinator(store, actor, printer, years);
        StudentProfilePrintRequest request = CreateRequest(blank: true);
        List<(string Title, string Message)> feedback = [];
        (FlowDocument Document, ProfilePrintPreviewFrame Frame) preview = CreatePreparedPreview(request, actor, years);
        ProfilePrintPreviewController controller = WpfTestApp.Run(() =>
        {
            ProfilePrintPreviewController created = CreateController(preview, request, coordinator, actor, store, feedback);
            created.Window.Show();
            return created;
        });
        try
        {
            WpfTestApp.Run(() => ApplicationCommands.Print.Execute(null, controller.Viewer));
            Task? submission = controller.LastSubmission;
            Assert.NotNull(submission);
            await submission.WaitAsync(TimeSpan.FromSeconds(10));

            Assert.Empty(store.Records);
            Assert.True(printer.PrintDocumentCalled);
            Assert.Equal("بطاقة تتبع فارغة", printer.PrintedDescription);
            Assert.Empty(feedback);
        }
        finally
        {
            CloseAndDispose(controller);
        }
    }

    [Fact]
    public async Task HistoricalLegacyPreviewPrintsWithItsRecordedPolicyIdentity()
    {
        InMemoryIssuanceStore store = new();
        FakeActorProvider actor = new(42, CycleCodes.Qualifiant, "teacher42");
        FakeSchoolYearProvider years = new("2025/2026");
        FakePrinterAdapter printer = new();
        StudentProfilePrintCoordinator coordinator = CreateCoordinator(store, actor, printer, years);
        StudentProfileDto profile = CreateSeededProfile();
        ResultMetadata metadata = profile.Averages!.Metadata with
        {
            Policy = profile.Averages.Metadata.Policy! with { IsLegacy = true },
        };
        profile = profile with { Averages = profile.Averages with { Metadata = metadata } };
        StudentProfilePrintRequest request = CreateRequest(profile);
        List<(string Title, string Message)> feedback = [];
        (FlowDocument Document, ProfilePrintPreviewFrame Frame) preview = CreatePreparedPreview(request, actor, years);
        ProfilePrintPreviewController controller = WpfTestApp.Run(() =>
        {
            ProfilePrintPreviewController created = CreateController(preview, request, coordinator, actor, store, feedback);
            created.Window.Show();
            return created;
        });
        try
        {
            WpfTestApp.Run(() => ApplicationCommands.Print.Execute(null, controller.Viewer));
            Task? submission = controller.LastSubmission;
            Assert.NotNull(submission);
            await submission.WaitAsync(TimeSpan.FromSeconds(10));

            CalculationIssuanceRecord record = Assert.Single(store.Records);
            Assert.True(record.IsLegacy);
            Assert.Equal(10, record.RuleSetId);
            Assert.Contains(record.IssuanceKey, printer.PrintedDocumentText, StringComparison.Ordinal);
        }
        finally
        {
            CloseAndDispose(controller);
        }
    }

    [Fact]
    public async Task MissingPolicyPreviewRemainsProvisionalThroughTheRecordedRoute()
    {
        InMemoryIssuanceStore store = new();
        FakeActorProvider actor = new(42, CycleCodes.Qualifiant, "teacher42");
        FakeSchoolYearProvider years = new("2025/2026");
        FakePrinterAdapter printer = new();
        StudentProfilePrintCoordinator coordinator = CreateCoordinator(store, actor, printer, years);
        StudentProfileDto profile = CreateSeededProfile() with { Averages = null, RulesAvailable = false, Preliminary = true };
        StudentProfilePrintRequest request = CreateRequest(profile);
        List<(string Title, string Message)> feedback = [];
        (FlowDocument Document, ProfilePrintPreviewFrame Frame) preview = CreatePreparedPreview(request, actor, years);
        ProfilePrintPreviewController controller = WpfTestApp.Run(() =>
        {
            ProfilePrintPreviewController created = CreateController(preview, request, coordinator, actor, store, feedback);
            created.Window.Show();
            return created;
        });
        try
        {
            WpfTestApp.Run(() => ApplicationCommands.Print.Execute(null, controller.Viewer));
            Task? submission = controller.LastSubmission;
            Assert.NotNull(submission);
            await submission.WaitAsync(TimeSpan.FromSeconds(10));

            CalculationIssuanceRecord record = Assert.Single(store.Records);
            Assert.True(record.IsProvisional);
            Assert.Null(record.RuleSetId);
            Assert.Null(record.Algorithm);
            Assert.Contains(record.IssuanceKey, printer.PrintedDocumentText, StringComparison.Ordinal);
        }
        finally
        {
            CloseAndDispose(controller);
        }
    }

    private static CalculationIssuanceRecord VerifiedRecord(int id, string key, DateTime preparedAt)
    {
        AcademicGradingSnapshot snapshot = new(
            DocumentSchoolYear: "2024/2025",
            DataSchoolYear: "2024/2025",
            CycleCode: CycleCodes.Qualifiant,
            StudentCode: "ST_HIST_1",
            StudentName: "التلميذ المرجعي",
            RuleSetId: 5,
            RuleRevision: 1,
            Algorithm: "default",
            ReferenceDate: "2025-07-31",
            ReferenceDateSource: "year_end_default",
            ReferenceDateLabel: "31/07/2025 (افتراضي)",
            GeneralAverage: 16.5,
            Term1Average: 16.0,
            Term2Average: 17.0,
            SubjectCount: 1,
            SubjectAverages: new Dictionary<string, double> { ["الرياضيات"] = 18.0 },
            PassingText: "ناجح",
            Mention: "حسن جدا",
            IsBlank: false,
            IsLegacy: false,
            Incomplete: false,
            OfficialExportBlocked: false,
            MetadataStatus: "complete",
            MetadataCode: null);
        (string json, string hash) = AcademicGradingSnapshot.SerializeAndHash(snapshot);

        return new CalculationIssuanceRecord
        {
            Id = id,
            IssuanceKey = key,
            DocumentSchoolYear = "2024/2025",
            DataSchoolYear = "2024/2025",
            CycleCode = CycleCodes.Qualifiant,
            StudentCode = "ST_HIST_1",
            StudentName = "التلميذ المرجعي",
            GeneralAverage = 16.5,
            Term1Average = 16.0,
            Term2Average = 17.0,
            RuleSetId = 5,
            RuleRevision = 1,
            Algorithm = "default",
            ReferenceDate = new DateOnly(2025, 7, 31),
            ReferenceDateSource = "year_end_default",
            ReferenceDateLabel = "31/07/2025 (افتراضي)",
            PassingText = "ناجح",
            Mention = "حسن جدا",
            Status = CalculationIssuanceStatus.Submitted,
            Destination = "Office_LaserJet",
            GradingSnapshotJson = json,
            GradingSnapshotHash = hash,
            ActorUserId = "1",
            ActorName = "admin",
            PreparedAt = preparedAt,
        };
    }

    [Fact]
    public void HistoryDialogHidesAcademicEvidenceForCorruptSelectionAndShowsVerifiedSelection()
    {
        InMemoryIssuanceStore store = new();
        CalculationIssuanceRecord verified = VerifiedRecord(1, "ISS-VALID-0001", new DateTime(2025, 7, 31, 9, 0, 0, DateTimeKind.Utc));
        CalculationIssuanceRecord corrupt = VerifiedRecord(2, "ISS-CORRUPT-02", new DateTime(2025, 8, 1, 9, 0, 0, DateTimeKind.Utc));
        // Corrupt only the hash so the newest auto-selected record is unverifiable.
        corrupt.GradingSnapshotHash = new string('0', 64);
        store.Records.Add(verified);
        store.Records.Add(corrupt);
        FakeActorProvider actor = new(7, CycleCodes.Qualifiant, "history-reader");

        WpfTestApp.Run(() =>
        {
            StudentProfileIssuanceHistoryViewModel viewModel = new(store, CreateErrorSink().Sink, "ST_HIST_1", "2024/2025", "التلميذ المرجعي", actor: actor);
            viewModel.LoadAsync().GetAwaiter().GetResult();
            Assert.Same(corrupt, viewModel.SelectedRecord);

            StudentProfileIssuanceHistoryDialog dialog = new() { DataContext = viewModel, ShowInTaskbar = false, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000, Top = -10000 };
            try
            {
                dialog.Show();
                dialog.UpdateLayout();
                StackPanel panel = Assert.IsType<StackPanel>(dialog.FindName("VerifiedEvidencePanel"));
                Assert.Equal(Visibility.Collapsed, panel.Visibility);
                Assert.False(viewModel.IsSnapshotVerified);
                Assert.NotNull(viewModel.SnapshotErrorMessage);

                viewModel.SelectedRecord = verified;
                dialog.UpdateLayout();
                Assert.Equal(Visibility.Visible, panel.Visibility);
                Assert.True(viewModel.IsSnapshotVerified);
                Assert.Null(viewModel.SnapshotErrorMessage);

                viewModel.SelectedRecord = corrupt;
                dialog.UpdateLayout();
                Assert.Equal(Visibility.Collapsed, panel.Visibility);
                Assert.False(viewModel.IsSnapshotVerified);
            }
            finally
            {
                dialog.Close();
            }
        });
    }

    [Fact]
    public async Task EscapedCoordinatorFailureShowsSafeTextAndReenablesButton()
    {
        InMemoryIssuanceStore store = new();
        FakeActorProvider actor = new(42, CycleCodes.Qualifiant, "teacher42");
        FakeSchoolYearProvider years = new("2025/2026");
        (CommandErrorSink sink, CollectingSink logs, ResxLocalizer localizer) = CreateErrorSink();
        var throwing = new ThrowingCoordinator(new InvalidOperationException("SECRET_TECHNICAL_PREVIEW_DETAIL"));
        StudentProfilePrintRequest request = CreateRequest();
        List<(string Title, string Message)> feedback = [];
        (FlowDocument Document, ProfilePrintPreviewFrame Frame) preview = CreatePreparedPreview(request, actor, years);
        ProfilePrintPreviewController controller = WpfTestApp.Run(() =>
        {
            ProfilePrintPreviewController created = CreateController(preview, request, throwing, actor, store, feedback, errorSink: sink);
            created.Window.Show();
            return created;
        });
        try
        {
            Task? submission = FirePrintAndReturnSubmission(controller);
            Assert.NotNull(submission);
            await submission.WaitAsync(TimeSpan.FromSeconds(10));

            Assert.Empty(store.Records);
            (string Title, string Message) warning = Assert.Single(feedback);
            Assert.Equal("تنبيه الطباعة", warning.Title);
            Assert.DoesNotContain("SECRET_TECHNICAL_PREVIEW_DETAIL", warning.Message, StringComparison.Ordinal);
            Assert.Contains(localizer.GetString("ErrorUnexpected"), warning.Message, StringComparison.Ordinal);
            Assert.Contains(FixedErrorId, warning.Message, StringComparison.Ordinal);
            Assert.True(WpfTestApp.Run(() => controller.PrintButton.IsEnabled));

            LogEvent logged = Assert.Single(logs.Events);
            Assert.Equal(LogEventLevel.Error, logged.Level);
            Assert.Contains("SECRET_TECHNICAL_PREVIEW_DETAIL", logged.Exception!.Message, StringComparison.Ordinal);
        }
        finally
        {
            CloseAndDispose(controller);
        }
    }
}
