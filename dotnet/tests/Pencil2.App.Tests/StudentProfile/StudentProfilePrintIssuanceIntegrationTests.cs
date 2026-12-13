using System.Security.Cryptography;
using System.Text;
using System.Windows.Documents;
using Microsoft.EntityFrameworkCore;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Services;
using Pencil2.App.StudentProfile;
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
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Repositories;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Xunit;

namespace Pencil2.App.Tests.StudentProfile;

/// <summary>
/// Coordinator + real EF issuance store (migrated temporary SQLite) with the
/// fake printer as the only external boundary. The issuance test database is a
/// deliberately chosen plain-SQLite boundary; EF encryption plumbing exists in
/// production via Pencil2DbContextFactory (SqlitePragmaInterceptor) and is not
/// replaced or bypassed here.
/// </summary>
[Collection(WpfUiCollectionDefinition.Name)]
public sealed class StudentProfilePrintIssuanceIntegrationTests
{
    private static DbContextOptions<Pencil2DbContext> CreateSqliteOptions(string path) =>
        new DbContextOptionsBuilder<Pencil2DbContext>()
            .UseSqlite($"Data Source={path};Foreign Keys=True;Pooling=False")
            .Options;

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

    private static string TempDbPath() =>
        Path.Combine(Path.GetTempPath(), $"pencil2-issuance-coordinator-{Guid.NewGuid():N}.db");

    private static void DeleteDbFiles(string path)
    {
        foreach (string file in new[] { path, path + "-wal", path + "-shm" })
        {
            if (File.Exists(file))
            {
                try
                {
                    File.Delete(file);
                }
                catch (IOException)
                {
                    // best effort cleanup of the throwaway database
                }
                catch (UnauthorizedAccessException)
                {
                    // best effort cleanup of the throwaway database
                }
            }
        }
    }

    private sealed class TestDbContextFactory(DbContextOptions<Pencil2DbContext> options)
        : IDbContextFactory<Pencil2DbContext>
    {
        public Pencil2DbContext CreateDbContext() => new(options);
    }

    private sealed class FakeActorProvider(long userId, string cycleCode, string username = "teacher1") : IActorProvider
    {
        public ActorContext Current { get; set; } = new(userId, cycleCode, new HashSet<string> { Roles.Directeur }, username);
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

    /// <summary>External boundary; never touches a real printer or dialog.</summary>
    private sealed class CapturingPrinterAdapter
        (DbContextOptions<Pencil2DbContext> options, bool dialogConfirmed = true, bool throwOnPrint = false) : IProfilePrinterAdapter
    {
        public List<(string Key, string Status)> PreparedAtDialogTime { get; } = [];

        public int ShowPrintDialogCallCount { get; private set; }

        public int PrintDocumentCallCount { get; private set; }

        public string? PrintedDocumentText { get; private set; }

        public string? PrintedDescription { get; private set; }

        public PrintDialogResult ShowPrintDialog()
        {
            ShowPrintDialogCallCount++;
            // Preparation MUST be committed before the external dialog opens;
            // capture what the database holds at handoff time.
            using Pencil2DbContext db = new(options);
            foreach (CalculationIssuanceRecord row in db.CalculationIssuances.AsNoTracking().ToList())
            {
                PreparedAtDialogTime.Add((row.IssuanceKey, row.Status));
            }

            return new PrintDialogResult(dialogConfirmed, "Office_LaserJet");
        }

        public void PrintDocument(FlowDocument document, string description, PrintDialogResult dialogResult)
        {
            PrintDocumentCallCount++;
            if (throwOnPrint)
            {
                throw new InvalidOperationException("Spooler rejected the document");
            }

            PrintedDescription = description;
            PrintedDocumentText = new TextRange(document.ContentStart, document.ContentEnd).Text;
        }
    }

    private static StudentProfileDto CreateSeededProfile()
    {
        StudentDto student = new(
            1, "ST_ITEST_1", "تلميذ تجريبي", null, null, "", null, "A", "1",
            "مدرسة النجاح", "2025/2026", "active", "new", CycleCodes.Qualifiant);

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
            General: 15.25,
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

    private static Task<ProfilePrintSubmissionResult> ExecutePrintAsync(
        StudentProfilePrintCoordinator coordinator,
        FlowDocument document,
        StudentProfilePrintRequest request,
        ProfilePrintPreviewFrame frame) =>
        WpfTestApp.Run(() => coordinator.ExecutePrintSubmissionAsync(document, request, frame));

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

    private static async Task MigrateTempDatabaseAsync(string path)
    {
        await using Pencil2DbContext db = new(CreateSqliteOptions(path));
        await db.Database.MigrateAsync();
    }

    [Fact]
    public async Task CoordinatorPreparesBeforeHandoffAndStoresTruthfulSubmittedEvidence()
    {
        string path = TempDbPath();
        try
        {
            DbContextOptions<Pencil2DbContext> options = CreateSqliteOptions(path);
            await MigrateTempDatabaseAsync(path);

            EfCalculationIssuanceStore store = new(new TestDbContextFactory(options));
            FakeActorProvider actor = new(42, CycleCodes.Qualifiant, "teacher42");
            CapturingPrinterAdapter printer = new(options);
            FakeSchoolYearProvider years = new("2025/2026");
            StudentProfilePrintCoordinator coordinator = CreateCoordinator(store, actor, printer, years);

            StudentProfilePrintRequest request = new(CreateSeededProfile(), "2025/2026", SensitiveTabs, null, null, false);
            (FlowDocument Document, ProfilePrintPreviewFrame Frame) preview = CreatePreparedPreview(request, actor, years);

            ProfilePrintSubmissionResult result = await ExecutePrintAsync(coordinator, preview.Document, request, preview.Frame);

            Assert.True(result.SubmittedToPrinter);
            Assert.Null(result.ErrorMessage);
            Assert.False(result.PostSubmitDbFailure);
            Assert.Equal(1, printer.ShowPrintDialogCallCount);
            Assert.Equal(1, printer.PrintDocumentCallCount);

            // Preparation must have been committed before the external handoff.
            (string Key, string Status) preparedAtDialog = Assert.Single(printer.PreparedAtDialogTime);
            Assert.Equal(CalculationIssuanceStatus.Prepared, preparedAtDialog.Status);
            Assert.StartsWith("ISS-2025-2026-", preparedAtDialog.Key, StringComparison.Ordinal);

            await using Pencil2DbContext verify = new(options);
            CalculationIssuanceRecord stored = await verify.CalculationIssuances.AsNoTracking().SingleAsync();
            Assert.Equal(preparedAtDialog.Key, stored.IssuanceKey);
            Assert.Equal(CalculationIssuanceStatus.Submitted, stored.Status);
            Assert.Equal("Office_LaserJet", stored.Destination);
            Assert.NotNull(stored.SubmittedAt);
            Assert.Equal("2025/2026", stored.DocumentSchoolYear);
            Assert.Equal("2025/2026", stored.DataSchoolYear);
            Assert.Equal(CycleCodes.Qualifiant, stored.CycleCode);
            Assert.Equal("ST_ITEST_1", stored.StudentCode);
            Assert.Equal("42", stored.ActorUserId);
            Assert.Equal("teacher42", stored.ActorName);
            Assert.False(stored.IsBlank);
            Assert.NotEqual(default, stored.PreparedAt);

            Assert.False(string.IsNullOrWhiteSpace(stored.GradingSnapshotJson));
            byte[] bytes = SHA256.HashData(Encoding.UTF8.GetBytes(stored.GradingSnapshotJson!));
            Assert.True(
                string.Equals(Convert.ToHexStringLower(bytes), stored.GradingSnapshotHash, StringComparison.OrdinalIgnoreCase),
                "Stored snapshot hash does not match the stored snapshot payload.");

            AcademicGradingSnapshot? snapshot = AcademicGradingSnapshot.Deserialize(stored.GradingSnapshotJson);
            Assert.NotNull(snapshot);
            Assert.Equal(stored.StudentCode, snapshot.StudentCode);
            Assert.Equal(stored.DocumentSchoolYear, snapshot.DocumentSchoolYear);
            Assert.Equal(stored.GeneralAverage, snapshot.GeneralAverage);
            string? mismatch = snapshot.ValidateHeaderConsistency(
                stored.DocumentSchoolYear,
                stored.DataSchoolYear,
                stored.CycleCode,
                stored.StudentCode,
                stored.StudentName,
                stored.StudentId,
                stored.RuleSetId,
                stored.RuleRevision,
                stored.Algorithm,
                stored.ReferenceDate,
                stored.ReferenceDateSource,
                stored.ReferenceDateLabel,
                stored.GeneralAverage,
                stored.Term1Average,
                stored.Term2Average,
                stored.PassingText,
                stored.Mention,
                stored.IsLegacy,
                stored.IsBlank,
                stored.IsProvisional);
            Assert.Null(mismatch);

            Assert.Contains(stored.IssuanceKey, printer.PrintedDocumentText, StringComparison.Ordinal);
            Assert.DoesNotContain("قيد التجهيز", printer.PrintedDocumentText, StringComparison.Ordinal);
        }
        finally
        {
            DeleteDbFiles(path);
        }
    }

    [Fact]
    public async Task DialogCancellationLeavesTruthfulCancelledEvidenceAndNoSpool()
    {
        string path = TempDbPath();
        try
        {
            DbContextOptions<Pencil2DbContext> options = CreateSqliteOptions(path);
            await MigrateTempDatabaseAsync(path);

            EfCalculationIssuanceStore store = new(new TestDbContextFactory(options));
            FakeActorProvider actor = new(42, CycleCodes.Qualifiant, "teacher42");
            CapturingPrinterAdapter printer = new(options, dialogConfirmed: false);
            FakeSchoolYearProvider years = new("2025/2026");
            StudentProfilePrintCoordinator coordinator = CreateCoordinator(store, actor, printer, years);

            StudentProfilePrintRequest request = new(CreateSeededProfile(), "2025/2026", SensitiveTabs, null, null, false);
            (FlowDocument Document, ProfilePrintPreviewFrame Frame) preview = CreatePreparedPreview(request, actor, years);

            ProfilePrintSubmissionResult result = await ExecutePrintAsync(coordinator, preview.Document, request, preview.Frame);

            Assert.False(result.SubmittedToPrinter);
            Assert.False(result.PostSubmitDbFailure);
            Assert.Equal(1, printer.ShowPrintDialogCallCount);
            Assert.Equal(0, printer.PrintDocumentCallCount);

            // Preparation happened before the dialog; the cancelled record stays truthful.
            (string Key, string Status) preparedAtDialog = Assert.Single(printer.PreparedAtDialogTime);
            Assert.Equal(CalculationIssuanceStatus.Prepared, preparedAtDialog.Status);

            await using Pencil2DbContext verify = new(options);
            CalculationIssuanceRecord stored = await verify.CalculationIssuances.AsNoTracking().SingleAsync();
            Assert.Equal(preparedAtDialog.Key, stored.IssuanceKey);
            Assert.Equal(CalculationIssuanceStatus.Cancelled, stored.Status);
            Assert.Null(stored.SubmittedAt);
            Assert.Null(stored.Destination);
        }
        finally
        {
            DeleteDbFiles(path);
        }
    }

    [Fact]
    public async Task SpoolerFailureLeavesTruthfulFailedEvidenceAndNoSubmissionClaim()
    {
        string path = TempDbPath();
        try
        {
            DbContextOptions<Pencil2DbContext> options = CreateSqliteOptions(path);
            await MigrateTempDatabaseAsync(path);

            EfCalculationIssuanceStore store = new(new TestDbContextFactory(options));
            FakeActorProvider actor = new(42, CycleCodes.Qualifiant, "teacher42");
            CapturingPrinterAdapter printer = new(options, throwOnPrint: true);
            FakeSchoolYearProvider years = new("2025/2026");
            (CommandErrorSink sink, CollectingSink logs, ResxLocalizer localizer) = CreateErrorSink();
            StudentProfilePrintCoordinator coordinator = CreateCoordinator(store, actor, printer, years, sink);

            StudentProfilePrintRequest request = new(CreateSeededProfile(), "2025/2026", SensitiveTabs, null, null, false);
            (FlowDocument Document, ProfilePrintPreviewFrame Frame) preview = CreatePreparedPreview(request, actor, years);

            ProfilePrintSubmissionResult result = await ExecutePrintAsync(coordinator, preview.Document, request, preview.Frame);

            Assert.False(result.SubmittedToPrinter);
            Assert.False(result.PostSubmitDbFailure);
            // The native spooler text is withheld from the result and from the
            // stored reason; the localized safe text plus reference replaces it.
            Assert.DoesNotContain("Spooler rejected the document", result.ErrorMessage, StringComparison.Ordinal);
            Assert.Contains(localizer.GetString("ErrorUnexpected"), result.ErrorMessage, StringComparison.Ordinal);
            Assert.Contains(FixedErrorId, result.ErrorMessage, StringComparison.Ordinal);
            Assert.Equal(1, printer.ShowPrintDialogCallCount);
            Assert.Equal(1, printer.PrintDocumentCallCount);

            await using Pencil2DbContext verify = new(options);
            CalculationIssuanceRecord stored = await verify.CalculationIssuances.AsNoTracking().SingleAsync();
            Assert.Equal(CalculationIssuanceStatus.Failed, stored.Status);
            Assert.DoesNotContain("Spooler rejected the document", stored.FailureReason, StringComparison.Ordinal);
            Assert.Contains(FixedErrorId, stored.FailureReason, StringComparison.Ordinal);
            Assert.Null(stored.SubmittedAt);

            LogEvent logged = Assert.Single(logs.Events);
            Assert.Contains("Spooler rejected the document", logged.Exception!.Message, StringComparison.Ordinal);
        }
        finally
        {
            DeleteDbFiles(path);
        }
    }
}
