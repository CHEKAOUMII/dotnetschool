using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Windows;
using System.Windows.Documents;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Common.Session;
using Pencil2.App.Services;
using Pencil2.App.StudentProfile;
using Pencil2.App.StudentProfile.Tabs;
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
using Pencil2.Contracts.Client;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Issuance;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Xunit;

namespace Pencil2.App.Tests.StudentProfile;

[Collection(WpfUiCollectionDefinition.Name)]
public sealed class StudentProfilePrintCoordinatorTests
{
    private static StudentProfileDto CreateSeededProfile(
        string code = "M42",
        string year = "2025/2026",
        double generalAvg = 15.25,
        int ruleRevision = 2,
        string algorithm = "default")
    {
        StudentDto student = new(
            1, code, "تلميذ تجريبي", null, null, "", null, "A", "1",
            "مدرسة النجاح", year, "active", "new", CycleCodes.Qualifiant);

        CalculationPolicy policy = new(
            RuleSetId: 10,
            Revision: ruleRevision,
            CycleCode: CycleCodes.Qualifiant,
            Algorithm: algorithm,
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
        ["health"] = "{\"health_notes\":\"ملاحظة صحية سرية جدا\",\"psych_notes\":\"ملاحظة نفسية خاصة\"}",
        ["economic"] = "{\"eco_status\":\"وضع اقتصادي حرج\",\"notes\":\"ملاحظة اقتصادية سرية\"}",
        ["social"] = "{\"family_status\":\"وضع أسري حساس\",\"notes\":\"ملاحظة اجتماعية سرية\"}",
        ["guidance"] = "{\"notes\":\"ملاحظات توجيه\"}",
        ["followup"] = "{\"plan_notes\":\"خطة متابعة\"}",
    };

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

    private sealed class InMemoryIssuanceStore : ICalculationIssuanceStore
    {
        private readonly List<CalculationIssuanceRecord> _records = [];
        private int _nextId = 1;

        public bool ShouldThrowOnPrepare { get; set; }
        public bool ShouldThrowOnMarkSubmitted { get; set; }
        public bool ShouldCancelOnPrepare { get; set; }
        public bool ShouldCancelOnMarkSubmitted { get; set; }
        /// <summary>Behaves like a real EF call that observes the token it is given.</summary>
        public bool ThrowOnMarkSubmittedCancelledToken { get; set; }

        public List<CalculationIssuanceRecord> Records => _records;
        public Action? PreparationStarting { get; set; }
        /// <summary>When set, preparation awaits this gate before persisting (simulates a slow DB round trip).</summary>
        public Func<Task>? PreparationGate { get; set; }

        public async Task<CalculationIssuanceRecord> PrepareAsync(CalculationIssuanceRecord record, CancellationToken ct = default)
        {
            PreparationStarting?.Invoke();
            if (PreparationGate is not null)
            {
                await PreparationGate().ConfigureAwait(true);
            }

            if (ShouldCancelOnPrepare)
            {
                throw new OperationCanceledException("Preparation response was cancelled");
            }
            if (ShouldThrowOnPrepare)
            {
                throw new InvalidOperationException("DB connection dropped during preparation");
            }

            record.Id = _nextId++;
            _records.Add(record);
            return record;
        }

        public Task<CalculationIssuanceRecord> MarkSubmittedAsync(int id, string? destination = null, CancellationToken ct = default)
        {
            if (ShouldCancelOnMarkSubmitted)
            {
                throw new OperationCanceledException("Submission confirmation was cancelled");
            }
            if (ThrowOnMarkSubmittedCancelledToken && ct.IsCancellationRequested)
            {
                throw new OperationCanceledException(ct);
            }
            if (ShouldThrowOnMarkSubmitted)
            {
                throw new InvalidOperationException("DB locked during submission commit");
            }

            CalculationIssuanceRecord rec = _records.Single(r => r.Id == id);
            rec.Status = CalculationIssuanceStatus.Submitted;
            rec.SubmittedAt = DateTime.UtcNow;
            rec.Destination = destination;
            return Task.FromResult(rec);
        }

        public Task<CalculationIssuanceRecord> MarkCancelledAsync(int id, CancellationToken ct = default)
        {
            CalculationIssuanceRecord rec = _records.Single(r => r.Id == id);
            rec.Status = CalculationIssuanceStatus.Cancelled;
            return Task.FromResult(rec);
        }

        public Task<CalculationIssuanceRecord> MarkFailedAsync(int id, string failureReason, CancellationToken ct = default)
        {
            CalculationIssuanceRecord rec = _records.Single(r => r.Id == id);
            rec.Status = CalculationIssuanceStatus.Failed;
            rec.FailureReason = failureReason;
            return Task.FromResult(rec);
        }

        public Task<CalculationIssuanceRecord?> GetByIdAsync(int id, CancellationToken ct = default)
        {
            return Task.FromResult(_records.FirstOrDefault(r => r.Id == id));
        }

        public Task<CalculationIssuanceRecord?> GetByKeyAsync(string issuanceKey, CancellationToken ct = default)
        {
            return Task.FromResult(_records.FirstOrDefault(r => r.IssuanceKey == issuanceKey));
        }

        public Task<IReadOnlyList<CalculationIssuanceRecord>> ListByStudentAsync(string studentCode, string? documentSchoolYear = null, CancellationToken ct = default)
        {
            IEnumerable<CalculationIssuanceRecord> query = _records.Where(r => r.StudentCode == studentCode);
            if (!string.IsNullOrWhiteSpace(documentSchoolYear))
            {
                query = query.Where(r => r.DocumentSchoolYear == documentSchoolYear);
            }
            return Task.FromResult<IReadOnlyList<CalculationIssuanceRecord>>(query.OrderByDescending(r => r.PreparedAt).ToList());
        }

        public Task<CalculationIssuanceRecord?> AuthorizedGetByIdAsync(int id, ActorContext? actor, string? expectedCycleCode = null, CancellationToken ct = default)
        {
            if (actor is null)
            {
                return Task.FromResult<CalculationIssuanceRecord?>(null);
            }

            CalculationIssuanceRecord? record = _records.FirstOrDefault(r => r.Id == id);
            if (record is null || !string.Equals(record.CycleCode, actor.CycleCode, StringComparison.Ordinal))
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

        public Task<CalculationIssuanceRecord?> AuthorizedGetByKeyAsync(string issuanceKey, ActorContext? actor, string? expectedCycleCode = null, CancellationToken ct = default)
        {
            if (actor is null)
            {
                return Task.FromResult<CalculationIssuanceRecord?>(null);
            }

            CalculationIssuanceRecord? record = _records.FirstOrDefault(r => r.IssuanceKey == issuanceKey);
            if (record is null || !string.Equals(record.CycleCode, actor.CycleCode, StringComparison.Ordinal))
            {
                return Task.FromResult<CalculationIssuanceRecord?>(null);
            }

            return Task.FromResult<CalculationIssuanceRecord?>(record);
        }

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

        public Task<CalculationIssuanceRecord> AuthorizedMarkSubmittedAsync(int id, string? destination, ActorContext? actor, CancellationToken ct = default)
        {
            CalculationIssuanceRecord? record = _records.FirstOrDefault(r => r.Id == id);
            if (actor is null || record is null || !string.Equals(record.CycleCode, actor.CycleCode, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("The issuance cycle does not match the actor cycle.");
            }

            return MarkSubmittedAsync(id, destination, ct);
        }

        public Task<CalculationIssuanceRecord> AuthorizedMarkCancelledAsync(int id, ActorContext? actor, CancellationToken ct = default)
        {
            CalculationIssuanceRecord? record = _records.FirstOrDefault(r => r.Id == id);
            if (actor is null || record is null || !string.Equals(record.CycleCode, actor.CycleCode, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("The issuance cycle does not match the actor cycle.");
            }

            return MarkCancelledAsync(id, ct);
        }

        public Task<CalculationIssuanceRecord> AuthorizedMarkFailedAsync(int id, string failureReason, ActorContext? actor, CancellationToken ct = default)
        {
            CalculationIssuanceRecord? record = _records.FirstOrDefault(r => r.Id == id);
            if (actor is null || record is null || !string.Equals(record.CycleCode, actor.CycleCode, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("The issuance cycle does not match the actor cycle.");
            }

            return MarkFailedAsync(id, failureReason, ct);
        }
    }

    private sealed class AuthenticatedInMemoryIssuanceStore : IAuthenticatedCalculationIssuanceStore
    {
        public CalculationIssuanceRecord? PreparedRecord { get; private set; }
        public string? ReceivedPreviewToken { get; private set; }
        public Exception? Failure { get; set; }

        public Task<CalculationIssuanceRecord> AuthorizedPrepareAsync(
            CalculationIssuanceRecord record,
            string previewToken,
            ActorContext? actor,
            CancellationToken ct = default)
        {
            if (Failure is not null)
            {
                throw Failure;
            }

            ReceivedPreviewToken = previewToken;
            PreparedRecord = record;
            record.Id = 1;
            return Task.FromResult(record);
        }
    }

    private sealed class AuthenticatedIssuanceStoreAdapter(
        IAuthenticatedCalculationIssuanceStore inner)
        : ICalculationIssuanceStore, IAuthenticatedCalculationIssuanceStore
    {
        private CalculationIssuanceRecord? _prepared;

        public async Task<CalculationIssuanceRecord> AuthorizedPrepareAsync(
            CalculationIssuanceRecord record,
            string previewToken,
            ActorContext? actor,
            CancellationToken ct = default)
        {
            _prepared = await inner.AuthorizedPrepareAsync(record, previewToken, actor, ct);
            return _prepared;
        }

        public async Task<CalculationIssuanceRecord> AuthorizedPrepareAsync(
            CalculationIssuanceRecord record,
            ActorContext? actor,
            CancellationToken ct = default)
        {
            _prepared = await inner.AuthorizedPrepareAsync(
                record,
                "legacy-adapter-token",
                actor,
                ct);
            return _prepared;
        }

        public Task<CalculationIssuanceRecord> PrepareAsync(
            CalculationIssuanceRecord record,
            CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<CalculationIssuanceRecord> MarkSubmittedAsync(
            int id,
            string? destination = null,
            CancellationToken ct = default)
        {
            _prepared!.Status = CalculationIssuanceStatus.Submitted;
            _prepared.Destination = destination;
            return Task.FromResult(_prepared);
        }

        public Task<CalculationIssuanceRecord> MarkCancelledAsync(
            int id,
            CancellationToken ct = default)
        {
            if (_prepared is not null)
            {
                _prepared.Status = CalculationIssuanceStatus.Cancelled;
            }
            return Task.FromResult(_prepared!);
        }

        public Task<CalculationIssuanceRecord> MarkFailedAsync(
            int id,
            string failureReason,
            CancellationToken ct = default)
        {
            _prepared!.Status = CalculationIssuanceStatus.Failed;
            _prepared.FailureReason = failureReason;
            return Task.FromResult(_prepared);
        }

        public Task<CalculationIssuanceRecord?> GetByIdAsync(int id, CancellationToken ct = default) =>
            Task.FromResult<CalculationIssuanceRecord?>(_prepared);

        public Task<CalculationIssuanceRecord?> GetByKeyAsync(string issuanceKey, CancellationToken ct = default) =>
            Task.FromResult<CalculationIssuanceRecord?>(_prepared);

        public Task<IReadOnlyList<CalculationIssuanceRecord>> ListByStudentAsync(
            string studentCode,
            string? documentSchoolYear = null,
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<CalculationIssuanceRecord>>([]);

        public Task<CalculationIssuanceRecord?> AuthorizedGetByIdAsync(
            int id,
            ActorContext? actor,
            string? expectedCycleCode = null,
            CancellationToken ct = default) =>
            GetByIdAsync(id, ct);

        public Task<CalculationIssuanceRecord?> AuthorizedGetByKeyAsync(
            string issuanceKey,
            ActorContext? actor,
            string? expectedCycleCode = null,
            CancellationToken ct = default) =>
            GetByKeyAsync(issuanceKey, ct);

        public Task<IReadOnlyList<CalculationIssuanceRecord>> AuthorizedListByStudentAsync(
            string studentCode,
            ActorContext? actor,
            string? documentSchoolYear = null,
            CancellationToken ct = default) =>
            ListByStudentAsync(studentCode, documentSchoolYear, ct);

        public Task<CalculationIssuanceRecord> AuthorizedMarkSubmittedAsync(
            int id,
            string? destination,
            ActorContext? actor,
            CancellationToken ct = default) =>
            MarkSubmittedAsync(id, destination, ct);

        public Task<CalculationIssuanceRecord> AuthorizedMarkCancelledAsync(
            int id,
            ActorContext? actor,
            CancellationToken ct = default) =>
            MarkCancelledAsync(id, ct);

        public Task<CalculationIssuanceRecord> AuthorizedMarkFailedAsync(
            int id,
            string failureReason,
            ActorContext? actor,
            CancellationToken ct = default) =>
            MarkFailedAsync(id, failureReason, ct);
    }

    private sealed class FakeActorProvider(long userId, string cycleCode, string username = "teacher1") : IActorProvider
    {
        public ActorContext Current { get; set; } = new(userId, cycleCode, new HashSet<string> { Roles.Specialiste }, username);
    }

    private sealed class MutableStampedActorProvider : ICorrectionSession
    {
        public ActorContext Current { get; set; } = new(42, CycleCodes.Qualifiant, new HashSet<string> { Roles.Directeur }, "teacher42");
        public CorrectionSessionStamp CorrectionStamp { get; set; } = new(1, 1, "2025/2026");
    }

    private sealed class StampedActorProvider : ICorrectionSession
    {
        public ActorContext Current { get; } = new(42, CycleCodes.Qualifiant, new HashSet<string> { Roles.Directeur });
        public CorrectionSessionStamp CorrectionStamp { get; } = new(2, 5, "2025/2026");
    }

    [Fact]
    public async Task MissingPolicyPrintRemainsProvisionalWithoutInventingAnAlgorithm()
    {
        var store = new InMemoryIssuanceStore();
        var actor = new FakeActorProvider(42, CycleCodes.Qualifiant);
        var years = new FakeSchoolYearProvider();
        var coordinator = CreateCoordinator(store, actor, new FakePrinterAdapter(), years);
        var profile = CreateSeededProfile() with { Averages = null, RulesAvailable = false, Preliminary = true };
        var request = new StudentProfilePrintRequest(profile, "2025/2026", SensitiveTabs, null, null, false);
        var (document, frame) = CreateRenderedPreview(request, actor, years);
        ProfilePrintSubmissionResult outcome = await WpfTestApp.Run(() => coordinator.ExecutePrintSubmissionAsync(document, request, frame));
        Assert.True(outcome.SubmittedToPrinter);
        var issuance = Assert.Single(store.Records);
        Assert.True(issuance.IsProvisional);
        Assert.Null(issuance.RuleSetId);
        Assert.Null(issuance.Algorithm);
        Assert.Null(AcademicGradingSnapshot.Deserialize(issuance.GradingSnapshotJson)!.Algorithm);
    }

    [Fact]
    public async Task HistoricalLegacyPreviewRemainsPrintableWithItsRecordedPolicyIdentity()
    {
        InMemoryIssuanceStore store = new();
        FakeActorProvider actor = new(42, CycleCodes.Qualifiant);
        FakeSchoolYearProvider years = new("2025/2026");
        FakePrinterAdapter printer = new();
        StudentProfilePrintCoordinator coordinator = CreateCoordinator(store, actor, printer, years);
        StudentProfileDto profile = CreateSeededProfile();
        ResultMetadata metadata = profile.Averages!.Metadata with
        {
            Policy = profile.Averages.Metadata.Policy! with { IsLegacy = true },
        };
        profile = profile with { Averages = profile.Averages with { Metadata = metadata } };
        StudentProfilePrintRequest request = new(profile, "2025/2026", SensitiveTabs, null, null, false);
        var (document, frame) = CreateRenderedPreview(request, actor, years);

        ProfilePrintSubmissionResult outcome = await WpfTestApp.Run(() =>
            coordinator.ExecutePrintSubmissionAsync(document, request, frame));

        Assert.True(outcome.SubmittedToPrinter);
        CalculationIssuanceRecord issuance = Assert.Single(store.Records);
        Assert.True(issuance.IsLegacy);
        Assert.Equal(10, issuance.RuleSetId);
        Assert.Equal(2, issuance.RuleRevision);
        Assert.Contains(issuance.IssuanceKey, printer.PrintedDocumentText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task LegacyContextWithoutGenerationProofCannotSubmitThroughARealSession()
    {
        var store = new InMemoryIssuanceStore();
        var printer = new FakePrinterAdapter();
        var coordinator = CreateCoordinator(store, new StampedActorProvider(), printer,
            new FakeSchoolYearProvider());
        var request = new StudentProfilePrintRequest(CreateSeededProfile(), "2025/2026", SensitiveTabs, null, null, false);
        FlowDocument document = WpfTestApp.Run(() => StudentProfilePrintService.BuildDocument(request, SchoolIdentity.Defaults));
        ProfilePrintSubmissionResult outcome = await WpfTestApp.Run(() => coordinator.ExecutePrintSubmissionAsync(
            document, request, new ProfilePrintContext("42", CycleCodes.Qualifiant, "2025/2026", "M42")));
        Assert.False(outcome.SubmittedToPrinter);
        Assert.NotNull(outcome.ErrorMessage);
        Assert.Empty(store.Records);
        Assert.Equal(0, printer.ShowPrintDialogCallCount);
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

    private sealed class ImmediateSchoolIdentityStore : ISchoolIdentityStore
    {
        public Task<SchoolIdentity> GetAsync(CancellationToken ct = default) => Task.FromResult(SchoolIdentity.Defaults);
        public Task SaveAsync(SchoolIdentity identity, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class FakePrinterAdapter : IProfilePrinterAdapter
    {
        public bool DialogConfirmed { get; set; } = true;
        public string? DialogDestination { get; set; } = "Office_LaserJet";
        public bool ShouldThrowOnShowDialog { get; set; }
        public bool ShouldThrowOnPrintDocument { get; set; }
        public Exception? PrintException { get; set; }
        public Action? ShowDialogHook { get; set; }
        public Action? PrintDocumentHook { get; set; }
        public bool PrintDocumentCalled { get; private set; }
        public string? PrintedDocumentText { get; private set; }
        public int ShowPrintDialogCallCount { get; private set; }

        public PrintDialogResult ShowPrintDialog()
        {
            ShowPrintDialogCallCount++;
            ShowDialogHook?.Invoke();
            if (ShouldThrowOnShowDialog)
            {
                throw new InvalidOperationException("Printer subsystem unavailable");
            }
            return new PrintDialogResult(DialogConfirmed, DialogDestination);
        }

        public void PrintDocument(FlowDocument document, string description, PrintDialogResult dialogResult)
        {
            if (PrintException is not null)
            {
                throw PrintException;
            }
            if (ShouldThrowOnPrintDocument)
            {
                throw new InvalidOperationException("Paper jam / spooler error");
            }
            PrintDocumentCalled = true;
            PrintedDocumentText = new TextRange(document.ContentStart, document.ContentEnd).Text;
            PrintDocumentHook?.Invoke();
        }
    }

    private static (FlowDocument Document, ProfilePrintPreviewFrame Frame) CreateRenderedPreview(
        StudentProfilePrintRequest request,
        IActorProvider actor,
        ISchoolYearProvider years)
    {
        ProfilePrintPreviewFrame frame = ProfilePrintPreviewFrame.Capture(request, actor, years, request.SchoolYear);
        FlowDocument document = WpfTestApp.Run(() =>
            StudentProfilePrintService.BuildDocumentFromFrozen(frame.Frozen!, SchoolIdentity.Defaults));
        return (document, frame);
    }

    [Fact]
    public async Task AuthenticatedPreviewCarriesExactTokenIntoPrepareBeforePrinterDialog()
    {
        AuthenticatedInMemoryIssuanceStore store = new();
        FakeActorProvider actor = new(42, CycleCodes.Qualifiant, "teacher42");
        FakeSchoolYearProvider years = new("2025/2026");
        FakePrinterAdapter printer = new();
        StudentProfilePrintCoordinator coordinator = CreateCoordinatorWithAuthenticatedStore(store, actor, printer, years);
        DateTimeOffset expiresAt = new(2099, 1, 1, 0, 0, 0, TimeSpan.Zero);
        StudentProfileDto profile = CreateSeededProfile() with
        {
            CalculationPreview = new CalculationPreview("preview-token-1", expiresAt),
        };
        StudentProfilePrintRequest request = new(profile, "2025/2026", SensitiveTabs, null, null, false);
        var (document, frame) = CreateRenderedPreview(request, actor, years);

        ProfilePrintSubmissionResult result = await WpfTestApp.Run(() =>
            coordinator.ExecutePrintSubmissionAsync(document, request, frame));

        Assert.True(result.SubmittedToPrinter);
        Assert.Equal("preview-token-1", frame.PreviewToken);
        Assert.Equal(expiresAt, frame.PreviewExpiresAtUtc);
        Assert.Equal(frame.PreviewToken, store.ReceivedPreviewToken);
        Assert.NotNull(store.PreparedRecord);
        Assert.Equal(1, printer.ShowPrintDialogCallCount);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("expired")]
    public async Task MissingOrExpiredAuthenticatedPreviewStopsBeforePrinter(string? state)
    {
        AuthenticatedInMemoryIssuanceStore store = new();
        FakeActorProvider actor = new(42, CycleCodes.Qualifiant, "teacher42");
        FakeSchoolYearProvider years = new("2025/2026");
        FakePrinterAdapter printer = new();
        StudentProfilePrintCoordinator coordinator = CreateCoordinatorWithAuthenticatedStore(store, actor, printer, years);
        StudentProfileDto profile = CreateSeededProfile();
        if (state is not null)
        {
            profile = profile with
            {
                CalculationPreview = new CalculationPreview(
                    "expired-token",
                    new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero)),
            };
        }
        StudentProfilePrintRequest request = new(profile, "2025/2026", SensitiveTabs, null, null, false);
        var (document, frame) = CreateRenderedPreview(request, actor, years);

        ProfilePrintSubmissionResult result = await WpfTestApp.Run(() =>
            coordinator.ExecutePrintSubmissionAsync(document, request, frame));

        Assert.False(result.SubmittedToPrinter);
        Assert.Contains("تحديث المعاينة", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Null(store.PreparedRecord);
        Assert.Equal(0, printer.ShowPrintDialogCallCount);
        Assert.False(printer.PrintDocumentCalled);
    }

    [Theory]
    [InlineData("CALCULATION_PREVIEW_EXPIRED")]
    [InlineData("CALCULATION_PREVIEW_MISMATCH")]
    public async Task ServerAuthenticatedPreviewFailureIsRecoverableBeforePrinterDialog(string errorCode)
    {
        AuthenticatedInMemoryIssuanceStore store = new()
        {
            Failure = new Pencil2ApiException(
                HttpStatusCode.Conflict,
                errorCode,
                "The preview does not match the frozen record."),
        };
        FakeActorProvider actor = new(42, CycleCodes.Qualifiant, "teacher42");
        FakeSchoolYearProvider years = new("2025/2026");
        FakePrinterAdapter printer = new();
        StudentProfilePrintCoordinator coordinator = CreateCoordinatorWithAuthenticatedStore(store, actor, printer, years);
        StudentProfileDto profile = CreateSeededProfile() with
        {
            CalculationPreview = new CalculationPreview(
                "mismatched-token",
                new DateTimeOffset(2099, 1, 1, 0, 0, 0, TimeSpan.Zero)),
        };
        StudentProfilePrintRequest request = new(profile, "2025/2026", SensitiveTabs, null, null, false);
        var (document, frame) = CreateRenderedPreview(request, actor, years);

        ProfilePrintSubmissionResult result = await WpfTestApp.Run(() =>
            coordinator.ExecutePrintSubmissionAsync(document, request, frame));

        Assert.False(result.SubmittedToPrinter);
        Assert.Contains("تحديث المعاينة", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Null(store.PreparedRecord);
        Assert.Equal(0, printer.ShowPrintDialogCallCount);
        Assert.False(printer.PrintDocumentCalled);
    }

    private static StudentProfilePrintCoordinator CreateCoordinatorWithAuthenticatedStore(
        IAuthenticatedCalculationIssuanceStore store,
        IActorProvider actor,
        IProfilePrinterAdapter printer,
        ISchoolYearProvider years) =>
        new(
            new AuthenticatedIssuanceStoreAdapter(store),
            actor,
            printer,
            CreateErrorSink().Sink,
            years);

    [Fact]
    public async Task ProductionPreviewGateIgnoresDoubleClickUntilSubmissionFinishes()
    {
        ProfilePreviewSubmissionGate gate = new();
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource finishSubmission = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<bool> firstClick = gate.TryExecuteAsync(async () =>
        {
            entered.SetResult();
            await finishSubmission.Task;
        });
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        int secondSubmissionCount = 0;
        bool acceptedSecondClick = await gate.TryExecuteAsync(() =>
        {
            Interlocked.Increment(ref secondSubmissionCount);
            return Task.CompletedTask;
        });

        Assert.False(acceptedSecondClick);
        Assert.Equal(0, secondSubmissionCount);
        finishSubmission.SetResult();
        Assert.True(await firstClick);
        Assert.True(await gate.TryExecuteAsync(() => Task.CompletedTask));
    }

    [Fact]
    public async Task ExactPrintedAcademicSnapshotMatchesPrintedValuesAndOmitsSensitiveData()
    {
        InMemoryIssuanceStore store = new();
        FakeActorProvider actor = new(42, CycleCodes.Qualifiant, "teacher42");
        FakeSchoolYearProvider years = new("2025/2026");
        FakePrinterAdapter printer = new();
        StudentProfilePrintCoordinator coordinator = CreateCoordinator(store, actor, printer, years);

        StudentProfileDto profile = CreateSeededProfile(code: "ST_M42", year: "2025/2026", generalAvg: 15.25, ruleRevision: 2);
        StudentProfilePrintRequest request = new(profile, "2025/2026", SensitiveTabs, null, null, Blank: false);
        StudentProfilePrintService previewService = new(new ImmediateSchoolIdentityStore(), actor: actor, schoolYears: years);
        var preparedPreview = await WpfTestApp.Run(() => previewService.PreparePreviewAsync(request, CancellationToken.None));
        FlowDocument document = preparedPreview.Document;
        ProfilePrintPreviewFrame frame = preparedPreview.Frame;

        ProfilePrintSubmissionResult result = await WpfTestApp.Run(() => coordinator.ExecutePrintSubmissionAsync(document, request, frame));

        Assert.True(result.SubmittedToPrinter);
        Assert.Null(result.ErrorMessage);
        Assert.NotNull(result.Issuance);
        Assert.Equal(CalculationIssuanceStatus.Submitted, result.Issuance.Status);
        Assert.Equal("Office_LaserJet", result.Issuance.Destination);
        Assert.StartsWith("ISS-2025-2026-", result.Issuance.IssuanceKey);

        // Verify stored record properties
        CalculationIssuanceRecord record = Assert.Single(store.Records);
        Assert.Equal(15.25, record.GeneralAverage);
        Assert.Equal(14.5, record.Term1Average);
        Assert.Equal(16.0, record.Term2Average);
        Assert.Equal(2, record.RuleRevision);
        Assert.Equal(10, record.RuleSetId);
        Assert.Equal("default", record.Algorithm);
        Assert.Equal("ناجح", record.PassingText);
        Assert.Equal("حسن جدا", record.Mention);
        Assert.Equal("ST_M42", record.StudentCode);
        Assert.Equal("2025/2026", record.DocumentSchoolYear);
        Assert.Equal("2025/2026", record.DataSchoolYear);
        Assert.Equal(CycleCodes.Qualifiant, record.CycleCode);
        Assert.Equal(new DateOnly(2026, 6, 30), record.ReferenceDate);
        Assert.Equal("explicit", record.ReferenceDateSource);
        Assert.Equal("30/06/2026 (تاريخ محدد)", record.ReferenceDateLabel);
        Assert.Contains(record.IssuanceKey, printer.PrintedDocumentText, StringComparison.Ordinal);
        Assert.DoesNotContain("قيد التجهيز", printer.PrintedDocumentText, StringComparison.Ordinal);
        Assert.Contains("15.25", printer.PrintedDocumentText, StringComparison.Ordinal);

        // Verify academic snapshot JSON and hash
        Assert.False(string.IsNullOrWhiteSpace(record.GradingSnapshotHash));
        Assert.Contains("\"generalAverage\":15.25", record.GradingSnapshotJson, StringComparison.Ordinal);
        Assert.Contains("\"الرياضيات\":17", record.GradingSnapshotJson, StringComparison.Ordinal);

        // Strict data minimization check: sensitive tabs and text must NOT exist in snapshot
        Assert.DoesNotContain("ملاحظة صحية سرية", record.GradingSnapshotJson, StringComparison.Ordinal);
        Assert.DoesNotContain("ملاحظة نفسية خاصة", record.GradingSnapshotJson, StringComparison.Ordinal);
        Assert.DoesNotContain("وضع اقتصادي حرج", record.GradingSnapshotJson, StringComparison.Ordinal);
        Assert.DoesNotContain("وضع أسري حساس", record.GradingSnapshotJson, StringComparison.Ordinal);
        Assert.DoesNotContain("خطة متابعة", record.GradingSnapshotJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task BlankTemplateBypassesCalculationIssuanceRecord()
    {
        InMemoryIssuanceStore store = new();
        FakeActorProvider actor = new(1, CycleCodes.Collegial);
        FakeSchoolYearProvider years = new("2025/2026");
        FakePrinterAdapter printer = new();
        StudentProfilePrintCoordinator coordinator = CreateCoordinator(store, actor, printer, years);

        StudentProfileDto profile = CreateSeededProfile();
        StudentProfilePrintRequest request = new(profile, "2025/2026", SensitiveTabs, null, null, Blank: true);
        var (document, frame) = CreateRenderedPreview(request, actor, years);

        ProfilePrintSubmissionResult result = await WpfTestApp.Run(() => coordinator.ExecutePrintSubmissionAsync(document, request, frame));

        Assert.True(result.SubmittedToPrinter);
        Assert.Null(result.Issuance); // Blank template has no calculation issuance record
        Assert.Empty(store.Records);   // No record written to store
        Assert.True(printer.PrintDocumentCalled);
    }

    [Fact]
    public async Task BlankTemplateCancelledDialogDoesNotPrint()
    {
        InMemoryIssuanceStore store = new();
        FakeActorProvider actor = new(1, CycleCodes.Collegial);
        FakeSchoolYearProvider years = new("2025/2026");
        FakePrinterAdapter printer = new() { DialogConfirmed = false };
        StudentProfilePrintCoordinator coordinator = CreateCoordinator(store, actor, printer, years);

        StudentProfileDto profile = CreateSeededProfile();
        StudentProfilePrintRequest request = new(profile, "2025/2026", SensitiveTabs, null, null, Blank: true);
        var (document, frame) = CreateRenderedPreview(request, actor, years);

        ProfilePrintSubmissionResult result = await WpfTestApp.Run(() => coordinator.ExecutePrintSubmissionAsync(document, request, frame));

        Assert.False(result.SubmittedToPrinter);
        Assert.Null(result.Issuance);
        Assert.Empty(store.Records);
        Assert.False(printer.PrintDocumentCalled);
    }

    [Fact]
    public async Task DialogCancellationRecordsCancelledStateNoSubmitted()
    {
        InMemoryIssuanceStore store = new();
        FakeActorProvider actor = new(10, CycleCodes.Qualifiant);
        FakeSchoolYearProvider years = new("2025/2026");
        FakePrinterAdapter printer = new() { DialogConfirmed = false };
        StudentProfilePrintCoordinator coordinator = CreateCoordinator(store, actor, printer, years);

        StudentProfileDto profile = CreateSeededProfile();
        StudentProfilePrintRequest request = new(profile, "2025/2026", SensitiveTabs, null, null, Blank: false);
        var (document, frame) = CreateRenderedPreview(request, actor, years);

        ProfilePrintSubmissionResult result = await WpfTestApp.Run(() => coordinator.ExecutePrintSubmissionAsync(document, request, frame));

        Assert.False(result.SubmittedToPrinter);
        Assert.NotNull(result.Issuance);
        Assert.False(printer.PrintDocumentCalled);

        // Record in store must be Cancelled, NOT Submitted
        CalculationIssuanceRecord record = Assert.Single(store.Records);
        Assert.Equal(CalculationIssuanceStatus.Cancelled, record.Status);
        Assert.Null(record.SubmittedAt);

        // The pre-submission preview must not leak the cancelled record's key.
        string text = WpfTestApp.Run(() => new TextRange(document.ContentStart, document.ContentEnd).Text);
        Assert.Contains("قيد التجهيز", text, StringComparison.Ordinal);
        Assert.DoesNotContain(record.IssuanceKey, text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PrinterExceptionRecordsFailedStateAndReturnsSafeFailure()
    {
        InMemoryIssuanceStore store = new();
        FakeActorProvider actor = new(10, CycleCodes.Qualifiant);
        FakeSchoolYearProvider years = new("2025/2026");
        FakePrinterAdapter printer = new() { ShouldThrowOnPrintDocument = true };
        (CommandErrorSink sink, CollectingSink logs, ResxLocalizer localizer) = CreateErrorSink();
        StudentProfilePrintCoordinator coordinator = CreateCoordinator(store, actor, printer, years, sink);

        StudentProfileDto profile = CreateSeededProfile();
        StudentProfilePrintRequest request = new(profile, "2025/2026", SensitiveTabs, null, null, Blank: false);
        var (document, frame) = CreateRenderedPreview(request, actor, years);

        ProfilePrintSubmissionResult result = await WpfTestApp.Run(() => coordinator.ExecutePrintSubmissionAsync(document, request, frame));

        Assert.False(result.SubmittedToPrinter);
        Assert.False(result.PostSubmitDbFailure);
        // Native technical text is withheld from the user-facing outcome; the
        // localized unexpected message plus its reference is returned instead.
        Assert.DoesNotContain("Paper jam", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(localizer.GetString("ErrorUnexpected"), result.ErrorMessage, StringComparison.Ordinal);
        Assert.Contains(FixedErrorId, result.ErrorMessage, StringComparison.Ordinal);

        CalculationIssuanceRecord record = Assert.Single(store.Records);
        Assert.Equal(CalculationIssuanceStatus.Failed, record.Status);
        Assert.DoesNotContain("Paper jam", record.FailureReason, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(FixedErrorId, record.FailureReason, StringComparison.Ordinal);

        // The full exception is preserved for diagnostics through the real sink.
        LogEvent logged = Assert.Single(logs.Events);
        Assert.Equal(LogEventLevel.Error, logged.Level);
        Assert.IsType<InvalidOperationException>(logged.Exception);
        Assert.Contains("Paper jam", logged.Exception!.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DbFailureOrCancellationBeforePreparationPreventsPrinterHandoff(bool cancel)
    {
        InMemoryIssuanceStore store = cancel
            ? new() { ShouldCancelOnPrepare = true }
            : new() { ShouldThrowOnPrepare = true };
        FakeActorProvider actor = new(10, CycleCodes.Qualifiant);
        FakeSchoolYearProvider years = new("2025/2026");
        FakePrinterAdapter printer = new();
        StudentProfilePrintCoordinator coordinator = CreateCoordinator(store, actor, printer, years);

        StudentProfileDto profile = CreateSeededProfile();
        StudentProfilePrintRequest request = new(profile, "2025/2026", SensitiveTabs, null, null, Blank: false);
        var (document, frame) = CreateRenderedPreview(request, actor, years);

        ProfilePrintSubmissionResult result = await WpfTestApp.Run(() => coordinator.ExecutePrintSubmissionAsync(document, request, frame));

        Assert.False(result.SubmittedToPrinter);
        Assert.NotNull(result.ErrorMessage);
        Assert.Equal(cancel, result.ErrorMessage.Contains("أُلغيت عملية حفظ التجهيز", StringComparison.Ordinal));
        Assert.Equal(0, printer.ShowPrintDialogCallCount);
        Assert.False(printer.PrintDocumentCalled);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PostSubmitRecordingDbFailureOrCancellationKeepsSubmissionUncertain(bool cancel)
    {
        InMemoryIssuanceStore store = cancel
            ? new() { ShouldCancelOnMarkSubmitted = true }
            : new() { ShouldThrowOnMarkSubmitted = true };
        FakeActorProvider actor = new(10, CycleCodes.Qualifiant);
        FakeSchoolYearProvider years = new("2025/2026");
        FakePrinterAdapter printer = new();
        StudentProfilePrintCoordinator coordinator = CreateCoordinator(store, actor, printer, years);

        StudentProfileDto profile = CreateSeededProfile();
        StudentProfilePrintRequest request = new(profile, "2025/2026", SensitiveTabs, null, null, Blank: false);
        var (document, frame) = CreateRenderedPreview(request, actor, years);

        ProfilePrintSubmissionResult result = await WpfTestApp.Run(() => coordinator.ExecutePrintSubmissionAsync(document, request, frame));

        // The spooler accepted the document; database confirmation remains uncertain.
        Assert.True(result.SubmittedToPrinter);
        Assert.True(result.PostSubmitDbFailure);
        Assert.Contains("تعذر تأكيد حالة الإرسال", result.ErrorMessage, StringComparison.Ordinal);

        // Preparation remains in DB with honest Prepared status, not rolled back and not pretending success
        CalculationIssuanceRecord record = Assert.Single(store.Records);
        Assert.Contains(record.IssuanceKey, printer.PrintedDocumentText, StringComparison.Ordinal);
        Assert.Equal(CalculationIssuanceStatus.Prepared, record.Status);
    }

    [Fact]
    public async Task HandoffCancellationDoesNotCancelPostHandoffFinalization()
    {
        // The store behaves like a real database call that observes its token.
        // Cancelling during the spooler handoff must not cancel finalization.
        InMemoryIssuanceStore store = new() { ThrowOnMarkSubmittedCancelledToken = true };
        FakeActorProvider actor = new(10, CycleCodes.Qualifiant);
        FakeSchoolYearProvider years = new("2025/2026");
        using CancellationTokenSource callerCts = new();
        FakePrinterAdapter printer = new() { PrintDocumentHook = callerCts.Cancel };
        StudentProfilePrintCoordinator coordinator = CreateCoordinator(store, actor, printer, years);

        StudentProfilePrintRequest request = new(CreateSeededProfile(), "2025/2026", SensitiveTabs, null, null, Blank: false);
        var (document, frame) = CreateRenderedPreview(request, actor, years);

        ProfilePrintSubmissionResult result = await WpfTestApp.Run(() =>
            coordinator.ExecutePrintSubmissionAsync(document, request, frame, callerCts.Token));

        Assert.True(result.SubmittedToPrinter);
        Assert.False(result.PostSubmitDbFailure);
        Assert.Null(result.ErrorMessage);
        CalculationIssuanceRecord record = Assert.Single(store.Records);
        Assert.Equal(CalculationIssuanceStatus.Submitted, record.Status);
        Assert.Equal("Office_LaserJet", record.Destination);
        Assert.True(printer.PrintDocumentCalled);
    }

    [Fact]
    public async Task CancellationDuringTheNativeDialogStillRefusesSpooling()
    {
        InMemoryIssuanceStore store = new();
        FakeActorProvider actor = new(10, CycleCodes.Qualifiant);
        FakeSchoolYearProvider years = new("2025/2026");
        using CancellationTokenSource callerCts = new();
        FakePrinterAdapter printer = new() { ShowDialogHook = callerCts.Cancel };
        StudentProfilePrintCoordinator coordinator = CreateCoordinator(store, actor, printer, years);

        StudentProfilePrintRequest request = new(CreateSeededProfile(), "2025/2026", SensitiveTabs, null, null, Blank: false);
        var (document, frame) = CreateRenderedPreview(request, actor, years);

        ProfilePrintSubmissionResult result = await WpfTestApp.Run(() =>
            coordinator.ExecutePrintSubmissionAsync(document, request, frame, callerCts.Token));

        Assert.False(result.SubmittedToPrinter);
        Assert.Equal(1, printer.ShowPrintDialogCallCount);
        Assert.False(printer.PrintDocumentCalled);
        CalculationIssuanceRecord record = Assert.Single(store.Records);
        Assert.Equal(CalculationIssuanceStatus.Cancelled, record.Status);
    }

    [Fact]
    public async Task StaleSessionOrActorOrCycleContextAbortsSubmission()
    {
        InMemoryIssuanceStore store = new();
        FakeActorProvider actor = new(42, CycleCodes.Qualifiant);
        FakeSchoolYearProvider years = new("2025/2026");
        FakePrinterAdapter printer = new();
        StudentProfilePrintCoordinator coordinator = CreateCoordinator(store, actor, printer, years);

        StudentProfileDto profile = CreateSeededProfile();
        StudentProfilePrintRequest request = new(profile, "2025/2026", SensitiveTabs, null, null, Blank: false);
        var (document, frame) = CreateRenderedPreview(request, actor, years);
        actor.Current = actor.Current with { UserId = 99 };

        ProfilePrintSubmissionResult result = await WpfTestApp.Run(() => coordinator.ExecutePrintSubmissionAsync(document, request, frame));

        Assert.False(result.SubmittedToPrinter);
        Assert.Contains("تغير المستخدم", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Empty(store.Records);
        Assert.Equal(0, printer.ShowPrintDialogCallCount);
        Assert.False(printer.PrintDocumentCalled);
    }

    [Fact]
    public async Task LaterPrintGetsNewIdentityAndPreservesOldEvidence()
    {
        InMemoryIssuanceStore store = new();
        FakeActorProvider actor = new(10, CycleCodes.Qualifiant);
        FakeSchoolYearProvider years = new("2025/2026");
        FakePrinterAdapter printer = new();
        StudentProfilePrintCoordinator coordinator = CreateCoordinator(store, actor, printer, years);

        StudentProfileDto profile = CreateSeededProfile();
        StudentProfilePrintRequest request = new(profile, "2025/2026", SensitiveTabs, null, null, Blank: false);
        var (document, frame) = CreateRenderedPreview(request, actor, years);

        // First print
        ProfilePrintSubmissionResult result1 = await WpfTestApp.Run(() => coordinator.ExecutePrintSubmissionAsync(document, request, frame));
        Assert.True(result1.SubmittedToPrinter);

        // Second print (later)
        ProfilePrintSubmissionResult result2 = await WpfTestApp.Run(() => coordinator.ExecutePrintSubmissionAsync(document, request, frame));
        Assert.True(result2.SubmittedToPrinter);

        Assert.Equal(2, store.Records.Count);
        Assert.NotEqual(store.Records[0].IssuanceKey, store.Records[1].IssuanceKey);
        Assert.Equal(CalculationIssuanceStatus.Submitted, store.Records[0].Status);
        Assert.Equal(CalculationIssuanceStatus.Submitted, store.Records[1].Status);
    }

    [Fact]
    public async Task SessionDriftDuringDatabasePreparationAbortsSubmissionAndCancelsRecord()
    {
        InMemoryIssuanceStore store = new();
        MutableStampedActorProvider actor = new();
        FakeSchoolYearProvider years = new("2025/2026");
        FakePrinterAdapter printer = new();
        store.PreparationStarting = () => actor.CorrectionStamp = new CorrectionSessionStamp(1, 2, "2025/2026");
        StudentProfilePrintCoordinator coordinator = CreateCoordinator(store, actor, printer, years);

        StudentProfilePrintRequest request = new(CreateSeededProfile(), "2025/2026", SensitiveTabs, null, null, Blank: false);
        var (document, frame) = CreateRenderedPreview(request, actor, years);

        ProfilePrintSubmissionResult result = await WpfTestApp.Run(() =>
            coordinator.ExecutePrintSubmissionAsync(document, request, frame));

        Assert.False(result.SubmittedToPrinter);
        Assert.Contains("تغير سياق الجلسة", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Equal(0, printer.ShowPrintDialogCallCount);
        Assert.False(printer.PrintDocumentCalled);
        CalculationIssuanceRecord record = Assert.Single(store.Records);
        Assert.Equal(CalculationIssuanceStatus.Cancelled, record.Status);
    }

    [Fact]
    public async Task SessionDriftDuringNativeDialogAbortsBeforeSubmission()
    {
        InMemoryIssuanceStore store = new();
        MutableStampedActorProvider actor = new();
        FakeSchoolYearProvider years = new("2025/2026");
        FakePrinterAdapter printer = new()
        {
            ShowDialogHook = () => actor.CorrectionStamp = new CorrectionSessionStamp(1, 2, "2025/2026"),
        };
        StudentProfilePrintCoordinator coordinator = CreateCoordinator(store, actor, printer, years);

        StudentProfilePrintRequest request = new(CreateSeededProfile(), "2025/2026", SensitiveTabs, null, null, Blank: false);
        var (document, frame) = CreateRenderedPreview(request, actor, years);

        ProfilePrintSubmissionResult result = await WpfTestApp.Run(() =>
            coordinator.ExecutePrintSubmissionAsync(document, request, frame));

        Assert.False(result.SubmittedToPrinter);
        Assert.Equal(1, printer.ShowPrintDialogCallCount);
        Assert.False(printer.PrintDocumentCalled);
        Assert.Contains("تغير سياق الجلسة", result.ErrorMessage, StringComparison.Ordinal);
        CalculationIssuanceRecord record = Assert.Single(store.Records);
        Assert.Equal(CalculationIssuanceStatus.Cancelled, record.Status);
    }

    [Fact]
    public async Task DocumentFromADifferentFrozenCaptureIsRefusedBeforePrinter()
    {
        InMemoryIssuanceStore store = new();
        FakeActorProvider actor = new(42, CycleCodes.Qualifiant);
        FakeSchoolYearProvider years = new("2025/2026");
        FakePrinterAdapter printer = new();
        StudentProfilePrintCoordinator coordinator = CreateCoordinator(store, actor, printer, years);

        StudentProfilePrintRequest request = new(CreateSeededProfile(), "2025/2026", SensitiveTabs, null, null, Blank: false);
        ProfilePrintPreviewFrame firstFrame = ProfilePrintPreviewFrame.Capture(request, actor, years, request.SchoolYear);
        ProfilePrintPreviewFrame secondFrame = ProfilePrintPreviewFrame.Capture(request, actor, years, request.SchoolYear);
        FlowDocument documentFromSecondCapture = WpfTestApp.Run(() =>
            StudentProfilePrintService.BuildDocumentFromFrozen(secondFrame.Frozen!, SchoolIdentity.Defaults));

        ProfilePrintSubmissionResult result = await WpfTestApp.Run(() =>
            coordinator.ExecutePrintSubmissionAsync(documentFromSecondCapture, request, firstFrame));

        Assert.False(result.SubmittedToPrinter);
        Assert.Contains("محتوى المعاينة الملتقطة", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Empty(store.Records);
        Assert.Equal(0, printer.ShowPrintDialogCallCount);
        Assert.False(printer.PrintDocumentCalled);
    }

    [Fact]
    public async Task ActiveSchoolYearDriftAbortsBeforePrinterAndWritesNothing()
    {
        InMemoryIssuanceStore store = new();
        FakeActorProvider actor = new(42, CycleCodes.Qualifiant);
        FakeSchoolYearProvider capturingYears = new("2025/2026");
        FakeSchoolYearProvider driftedYears = new("2026/2027");
        FakePrinterAdapter printer = new();
        StudentProfilePrintCoordinator coordinator = CreateCoordinator(store, actor, printer, driftedYears);

        StudentProfilePrintRequest request = new(CreateSeededProfile(), "2025/2026", SensitiveTabs, null, null, Blank: false);
        var (document, frame) = CreateRenderedPreview(request, actor, capturingYears);

        ProfilePrintSubmissionResult result = await WpfTestApp.Run(() =>
            coordinator.ExecutePrintSubmissionAsync(document, request, frame));

        Assert.False(result.SubmittedToPrinter);
        Assert.Contains("سنة الجلسة", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Empty(store.Records);
        Assert.Equal(0, printer.ShowPrintDialogCallCount);
        Assert.False(printer.PrintDocumentCalled);
    }

    public static IEnumerable<object[]> ForgedFrameVariants() =>
    [
        [ new Func<ProfilePrintPreviewFrame, ProfilePrintPreviewFrame>(f => f with { AcademicSnapshot = f.AcademicSnapshot! with { GeneralAverage = 99.0 } }), "بيانات التلميذ الملتقطة" ],
        [ new Func<ProfilePrintPreviewFrame, ProfilePrintPreviewFrame>(f => f with { GradingSnapshotHash = new string('0', 64) }), "بصمة بيانات المعاينة" ],
    ];

    [Theory]
    [MemberData(nameof(ForgedFrameVariants))]
    public async Task ForgedFrameAbortsBeforePrinterAndWritesNothing(
        Func<ProfilePrintPreviewFrame, ProfilePrintPreviewFrame> forge, string expectedError)
    {
        InMemoryIssuanceStore store = new();
        FakeActorProvider actor = new(42, CycleCodes.Qualifiant);
        FakeSchoolYearProvider years = new("2025/2026");
        FakePrinterAdapter printer = new();
        StudentProfilePrintCoordinator coordinator = CreateCoordinator(store, actor, printer, years);

        StudentProfilePrintRequest request = new(CreateSeededProfile(), "2025/2026", SensitiveTabs, null, null, Blank: false);
        var (document, frame) = CreateRenderedPreview(request, actor, years);
        ProfilePrintPreviewFrame forged = forge(frame);

        ProfilePrintSubmissionResult result = await WpfTestApp.Run(() =>
            coordinator.ExecutePrintSubmissionAsync(document, request, forged));

        Assert.False(result.SubmittedToPrinter);
        Assert.Contains(expectedError, result.ErrorMessage, StringComparison.Ordinal);
        Assert.Empty(store.Records);
        Assert.Equal(0, printer.ShowPrintDialogCallCount);
        Assert.False(printer.PrintDocumentCalled);
    }

    [Fact]
    public async Task PreparationDbFailureShowsSafeReferenceWithoutTechnicalTextAndNeverSpools()
    {
        InMemoryIssuanceStore store = new() { ShouldThrowOnPrepare = true };
        FakeActorProvider actor = new(10, CycleCodes.Qualifiant);
        FakeSchoolYearProvider years = new("2025/2026");
        FakePrinterAdapter printer = new();
        (CommandErrorSink sink, CollectingSink logs, ResxLocalizer localizer) = CreateErrorSink();
        StudentProfilePrintCoordinator coordinator = CreateCoordinator(store, actor, printer, years, sink);

        StudentProfilePrintRequest request = new(CreateSeededProfile(), "2025/2026", SensitiveTabs, null, null, Blank: false);
        var (document, frame) = CreateRenderedPreview(request, actor, years);

        ProfilePrintSubmissionResult result = await WpfTestApp.Run(() => coordinator.ExecutePrintSubmissionAsync(document, request, frame));

        Assert.False(result.SubmittedToPrinter);
        Assert.Contains("فشل حفظ تجهيز سجل الإصدار", result.ErrorMessage, StringComparison.Ordinal);
        Assert.DoesNotContain("DB connection dropped", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Contains(localizer.GetString("ErrorUnexpected"), result.ErrorMessage, StringComparison.Ordinal);
        Assert.Contains(FixedErrorId, result.ErrorMessage, StringComparison.Ordinal);
        Assert.Empty(store.Records);
        Assert.Equal(0, printer.ShowPrintDialogCallCount);
        Assert.False(printer.PrintDocumentCalled);

        LogEvent logged = Assert.Single(logs.Events);
        Assert.IsType<InvalidOperationException>(logged.Exception);
        Assert.Contains("DB connection dropped", logged.Exception!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PostSubmitDbFailureKeepsUncertainSubmissionWithSafeReferenceOnly()
    {
        InMemoryIssuanceStore store = new() { ShouldThrowOnMarkSubmitted = true };
        FakeActorProvider actor = new(10, CycleCodes.Qualifiant);
        FakeSchoolYearProvider years = new("2025/2026");
        FakePrinterAdapter printer = new();
        (CommandErrorSink sink, CollectingSink logs, _) = CreateErrorSink();
        StudentProfilePrintCoordinator coordinator = CreateCoordinator(store, actor, printer, years, sink);

        StudentProfilePrintRequest request = new(CreateSeededProfile(), "2025/2026", SensitiveTabs, null, null, Blank: false);
        var (document, frame) = CreateRenderedPreview(request, actor, years);

        ProfilePrintSubmissionResult result = await WpfTestApp.Run(() => coordinator.ExecutePrintSubmissionAsync(document, request, frame));

        Assert.True(result.SubmittedToPrinter);
        Assert.True(result.PostSubmitDbFailure);
        Assert.Contains("تعذر تأكيد حالة الإرسال", result.ErrorMessage, StringComparison.Ordinal);
        Assert.DoesNotContain("DB locked", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Contains(FixedErrorId, result.ErrorMessage, StringComparison.Ordinal);

        CalculationIssuanceRecord record = Assert.Single(store.Records);
        Assert.Equal(CalculationIssuanceStatus.Prepared, record.Status);

        LogEvent logged = Assert.Single(logs.Events);
        Assert.Contains("DB locked", logged.Exception!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CancelledPreparationKeepsCancelledCopyWithoutTechnicalText()
    {
        InMemoryIssuanceStore store = new() { ShouldCancelOnPrepare = true };
        FakeActorProvider actor = new(10, CycleCodes.Qualifiant);
        FakeSchoolYearProvider years = new("2025/2026");
        FakePrinterAdapter printer = new();
        (CommandErrorSink sink, CollectingSink logs, _) = CreateErrorSink();
        StudentProfilePrintCoordinator coordinator = CreateCoordinator(store, actor, printer, years, sink);

        StudentProfilePrintRequest request = new(CreateSeededProfile(), "2025/2026", SensitiveTabs, null, null, Blank: false);
        var (document, frame) = CreateRenderedPreview(request, actor, years);

        ProfilePrintSubmissionResult result = await WpfTestApp.Run(() => coordinator.ExecutePrintSubmissionAsync(document, request, frame));

        Assert.False(result.SubmittedToPrinter);
        Assert.Contains("أُلغيت عملية حفظ التجهيز", result.ErrorMessage, StringComparison.Ordinal);
        Assert.DoesNotContain("Preparation response was cancelled", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Equal(0, printer.ShowPrintDialogCallCount);
        Assert.False(printer.PrintDocumentCalled);
        // Cancellation is classified as Cancelled and stays silent in the log.
        Assert.Empty(logs.Events);
    }

    [Fact]
    public async Task ExpectedUserFacingSpoolFailureKeepsItsDesignedLocalizedMessage()
    {
        InMemoryIssuanceStore store = new();
        FakeActorProvider actor = new(10, CycleCodes.Qualifiant);
        FakeSchoolYearProvider years = new("2025/2026");
        FakePrinterAdapter printer = new()
        {
            PrintException = new AuthorizationException(AuthorizationErrorCodes.Forbidden, string.Empty),
        };
        (CommandErrorSink sink, CollectingSink logs, ResxLocalizer localizer) = CreateErrorSink();
        StudentProfilePrintCoordinator coordinator = CreateCoordinator(store, actor, printer, years, sink);

        StudentProfilePrintRequest request = new(CreateSeededProfile(), "2025/2026", SensitiveTabs, null, null, Blank: false);
        var (document, frame) = CreateRenderedPreview(request, actor, years);

        ProfilePrintSubmissionResult result = await WpfTestApp.Run(() => coordinator.ExecutePrintSubmissionAsync(document, request, frame));

        Assert.False(result.SubmittedToPrinter);
        Assert.Equal(localizer.GetString("Errors.FORBIDDEN"), result.ErrorMessage);
        Assert.DoesNotContain(FixedErrorId, result.ErrorMessage, StringComparison.Ordinal);
        Assert.Equal(CalculationIssuanceStatus.Failed, Assert.Single(store.Records).Status);

        LogEvent logged = Assert.Single(logs.Events);
        Assert.Equal(LogEventLevel.Information, logged.Level);
        Assert.Null(logged.Exception);
    }

    [Fact]
    public async Task BlankPrintFailureShowsSafeTextAndStoresNoIssuance()
    {
        InMemoryIssuanceStore store = new();
        FakeActorProvider actor = new(1, CycleCodes.Collegial);
        FakeSchoolYearProvider years = new("2025/2026");
        FakePrinterAdapter printer = new() { ShouldThrowOnPrintDocument = true };
        (CommandErrorSink sink, CollectingSink logs, ResxLocalizer localizer) = CreateErrorSink();
        StudentProfilePrintCoordinator coordinator = CreateCoordinator(store, actor, printer, years, sink);

        StudentProfilePrintRequest request = new(CreateSeededProfile(), "2025/2026", SensitiveTabs, null, null, Blank: true);
        var (document, frame) = CreateRenderedPreview(request, actor, years);

        ProfilePrintSubmissionResult result = await WpfTestApp.Run(() => coordinator.ExecutePrintSubmissionAsync(document, request, frame));

        Assert.False(result.SubmittedToPrinter);
        Assert.Null(result.Issuance);
        Assert.Empty(store.Records);
        Assert.DoesNotContain("Paper jam", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(localizer.GetString("ErrorUnexpected"), result.ErrorMessage, StringComparison.Ordinal);
        Assert.Contains(FixedErrorId, result.ErrorMessage, StringComparison.Ordinal);

        Assert.Contains("Paper jam", Assert.Single(logs.Events).Exception!.Message, StringComparison.OrdinalIgnoreCase);
    }
}
