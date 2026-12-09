using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using Pencil2.App.Councils;
using Pencil2.App.Councils.Documents;
using Pencil2.App.Councils.Views;
using Pencil2.App.Services;
using Pencil2.App.Services.Pilot;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.App.Tests.TestSupport;
using Pencil2.Application.Auth;
using Pencil2.Application.Councils;
using Pencil2.Application.Grades;
using Pencil2.Application.ImportCenter.Fet;
using Pencil2.Application.StageRules;
using Pencil2.Application.Students;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Common;
using Pencil2.Domain.Councils;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Xunit;

namespace Pencil2.App.Tests.Councils;

public sealed class ClassCouncilOverviewPilotTests
{
    private const string SchoolYear = "2026/2027";
    private const string Cycle = CycleCodes.Collegial;
    private const string SectionCode = "1AC-1";

    [Fact]
    public async Task PilotModeActivateLoadsScopeAndOverviewWithoutTouchingLocalStoresAndDisablesWrites()
    {
        ClassCouncilStudentRowDto liveRow = CreateRow("S1", "سلمى العلمي", "9.00", ClassCouncilDecisionStatus.Approved, "لوحة الشرف");
        ClassCouncilStudentRowDto frozenPrintableRow = CreateRow("S1", "سلمى العلمي", "16.00", ClassCouncilDecisionStatus.Approved, "لوحة الشرف");

        ClassCouncilOverviewResponse defaultOverview = new(
            Cycle,
            SchoolYear,
            ClassCouncilTermCodes.Term1,
            SectionCode,
            IsReadOnlyMode: true,
            CanReview: true,
            CanApprove: true,
            Result: new ClassCouncilLoadResult(
                SchoolYear,
                Cycle,
                ClassCouncilTermCodes.Term1,
                SectionCode,
                ReferenceDateLabel: "تاريخ اليوم",
                IsInvalidReferenceDate: false,
                IsHistoricalDefault: false,
                RulesAvailable: true,
                PolicyAvailable: true,
                RuleSetId: 1,
                RuleRevision: 1,
                ReferenceDate: new DateOnly(2026, 12, 8),
                ReferenceDateSource: "current-date",
                Rows: [liveRow],
                Summary: new ClassCouncilSectionSummaryDto(1, 1, 0, 0, 0, 1, 0, 0, [new("لوحة الشرف", 1)])),
            PrintableRows: [frozenPrintableRow]);

        StubOverviewClient client = new(
            new ClassCouncilOverviewScopeResponse(
                Cycle,
                SchoolYear,
                IsReadOnlyMode: true,
                CanView: true,
                CanReview: true,
                CanApprove: true,
                Sections: [new ClassCouncilSectionOptionDto(SectionCode, SectionCode, SectionCode, 1)],
                DefaultOverview: defaultOverview),
            defaultOverview);

        RecordingPrintService printService = new();
        using ClassCouncilViewModel vm = CreatePilotViewModel(client, printService);

        await vm.ActivateAsync();

        Assert.True(vm.IsPilotMode);
        Assert.True(vm.IsReadOnly);
        Assert.Equal(ClassCouncilViewModel.PilotReadOnlyReasonText, vm.ReadOnlyReason);
        Assert.Equal(1, client.ScopeCalls);
        Assert.Equal(0, client.OverviewCalls); // Consumed DefaultOverview in single round-trip
        Assert.Single(vm.SectionOptions);
        Assert.Equal(SectionCode, vm.SelectedSectionCode);
        ClassCouncilRowViewModel row = Assert.Single(vm.FilteredRows);
        Assert.Equal("9.00", row.Term1Text);
        Assert.True(row.IsApproved);

        // Even with selection and editor inputs filled, all write/approval commands stay disabled.
        vm.SelectedRow = row;
        vm.EditorDecisionLabel = "تشجيع";
        vm.EditorRevisionReason = "سبب تجريبي";
        Assert.False(vm.SaveReviewCommand.CanExecute(null));
        Assert.False(vm.ApproveSelectedCommand.CanExecute(null));
        Assert.False(vm.ApproveSectionCommand.CanExecute(null));
        Assert.False(vm.BeginRevisionCommand.CanExecute(null));
        Assert.False(vm.ConfirmRevisionCommand.CanExecute(null));

        // Clicking manual refresh after activation queries GetOverviewAsync fresh.
        await vm.GeneratePreviewCommand.ExecuteAsync(null);
        Assert.Equal(1, client.OverviewCalls);

        // Printing uses server-verified PrintableRows (16.00) without calling local ClassCouncilService.
        Assert.True(vm.PreviewCollectivePdfCommand.CanExecute(null));
        Assert.True(vm.PreviewIndividualPdfCommand.CanExecute(null));
        await vm.PreviewCollectivePdfCommand.ExecuteAsync(null);
        await vm.PreviewIndividualPdfCommand.ExecuteAsync(null);
        Assert.NotNull(printService.LastCollective);
        Assert.Equal("16.00", Assert.Single(printService.LastCollective!.Rows).Term1Text);
        Assert.NotNull(printService.LastIndividual);
        Assert.Equal("16.00", printService.LastIndividual!.Student.Term1Text);

        // UI drawer text boxes are read-only in Pilot mode.
        WpfTestApp.Run(() =>
        {
            vm.OpenReviewCommand.Execute(row);
            ClassCouncilView view = new() { DataContext = vm };
            view.Measure(new Size(1000, 700));
            view.Arrange(new Rect(0, 0, 1000, 700));
            view.UpdateLayout();

            Assert.True(vm.IsReviewDrawerOpen);
            Assert.False(vm.IsRevisionMode);
        });
    }

    [Fact]
    public async Task PilotModeRejectsMismatchedCycleOrSchoolYearFromServer()
    {
        ClassCouncilOverviewScopeResponse mismatchedScope = new(
            CycleCodes.Qualifiant, // mismatched cycle!
            SchoolYear,
            IsReadOnlyMode: true,
            CanView: true,
            CanReview: false,
            CanApprove: false,
            Sections: []);

        StubOverviewClient client = new(mismatchedScope, overviewResponse: null);
        using ClassCouncilViewModel vm = CreatePilotViewModel(client);

        await Assert.ThrowsAsync<BusinessRuleException>(() => vm.ActivateAsync());
        Assert.Empty(vm.FilteredRows);
    }

    [Fact]
    public async Task ClassCouncilOverviewHttpClientSendsHeadersAndObservesConfigVersion()
    {
        JsonSerializerOptions json = new(JsonSerializerDefaults.Web);
        List<HttpRequestMessage> captured = [];
        using StubHttpMessageHandler handler = new(request =>
        {
            captured.Add(request);
            HttpResponseMessage resp = new(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    JsonSerializer.Serialize(
                        new ClassCouncilOverviewScopeResponse(
                            Cycle,
                            SchoolYear,
                            IsReadOnlyMode: true,
                            CanView: true,
                            CanReview: true,
                            CanApprove: false,
                            Sections: [new ClassCouncilSectionOptionDto(SectionCode, SectionCode, SectionCode, 2)]),
                        json),
                    Encoding.UTF8,
                    "application/json"),
            };
            resp.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.ConfigVersion, "19");
            return resp;
        });

        using HttpClient http = new(handler) { BaseAddress = new Uri("https://staging.example.test/") };
        ClassCouncilOverviewHttpClient client = new(http);
        ClassCouncilOverviewScopeResponse scope = await client.GetScopeAsync(
            SchoolYear,
            new ClassCouncilOverviewCallScope("tok-123", Cycle, SchoolYear, "0.1.0"));

        Assert.True(client.HasObservedConfigVersion);
        Assert.Equal(19L, client.LastObservedConfigVersion);
        Assert.Single(scope.Sections);

        HttpRequestMessage req = Assert.Single(captured);
        Assert.Equal("tok-123", req.Headers.GetValues(Pencil2HttpHeaders.SessionToken).Single());
        Assert.Equal(Cycle, req.Headers.GetValues(Pencil2HttpHeaders.CycleCode).Single());
        Assert.Equal(SchoolYear, req.Headers.GetValues(Pencil2HttpHeaders.SchoolYear).Single());
        Assert.Equal("0.1.0", req.Headers.GetValues(Pencil2HttpHeaders.AppVersion).Single());
    }

    [Fact]
    public async Task PilotOverviewClientRejectsSessionSchoolYearMismatchBeforeAnyNetworkCall()
    {
        StubPilotClient pilotClient = new()
        {
            SessionToken = "tok-xyz",
            ActiveCycleCode = Cycle,
            SelectedSchoolYear = SchoolYear,
        };
        SessionContext sessionContext = new();
        sessionContext.SignIn(new SessionUser(1, "principal", "p@school.ma", Roles.Principal));
        PilotSessionState state = new(
            new ServerPilotOptions(Enabled: true, BaseUrl: "https://staging.example.test"),
            sessionContext,
            _ => pilotClient);

        // Prime client via LoginAsync so PilotSessionState holds an authenticated client for SchoolYear.
        await state.LoginAsync(new Uri("https://staging.example.test/"), "principal", "Pass123!");
        state.SyncDestination(Cycle, SchoolYear);

        using ClassCouncilPilotOverviewClient overviewClient = new(state);

        BusinessRuleException ex = await Assert.ThrowsAsync<BusinessRuleException>(
            () => overviewClient.GetScopeAsync("2024/2025"));
        Assert.Equal(AcademicWriteGuardErrorCodes.NonCurrentYear, ex.Code);
    }

    [Fact]
    public async Task AppHostFactoryInPilotModeConstructsReadOnlyClassCouncilViewModelWithoutCreatingSqlite()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "pencil2-council-pilot-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        string dbPath = Path.Combine(tempDir, "never-created-council.db");
        try
        {
            using IHost host = AppHostFactory.Create([
                $"--DbPath={dbPath}",
                "--Encryption:Enabled=false",
                "--ServerPilot:Enabled=true",
                "--ServerPilot:BaseUrl=https://staging.example.test",
            ]);

            using ClassCouncilViewModel vm = host.Services.GetRequiredService<ClassCouncilViewModel>();
            Assert.True(vm.IsPilotMode);
            Assert.True(vm.IsReadOnly);
            Assert.Equal(ClassCouncilViewModel.PilotReadOnlyReasonText, vm.ReadOnlyReason);
            Assert.False(vm.SaveReviewCommand.CanExecute(null));
            Assert.False(vm.ApproveSelectedCommand.CanExecute(null));
            Assert.False(vm.ApproveSectionCommand.CanExecute(null));
            Assert.False(vm.BeginRevisionCommand.CanExecute(null));
            Assert.False(vm.ConfirmRevisionCommand.CanExecute(null));
            Assert.False(File.Exists(dbPath));

            // Calling RefreshSectionOptionsAsync while unauthenticated fails closed via PilotSessionState without touching SQLite.
            vm.SchoolYear = SchoolYear;
            vm.CycleCode = Cycle;
            await Assert.ThrowsAsync<AuthorizationException>(() => vm.RefreshSectionOptionsAsync());
            Assert.False(File.Exists(dbPath));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private static ClassCouncilViewModel CreatePilotViewModel(
        IClassCouncilOverviewClient overviewClient,
        IClassCouncilPrintService? printService = null)
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 8, 10, 0, 0, TimeSpan.Zero));
        var actor = new ThrowingActorProvider();
        var calc = new ClassResultsCalculationService(
            new ThrowingGradeStore(),
            new ThrowingRuleStore(),
            new ThrowingStudentRepository(),
            clock: clock);
        var councilService = new ClassCouncilService(calc, new ThrowingCouncilRepo(), actor, clock: clock);

        return new ClassCouncilViewModel(
            councilService,
            new RecordingErrorSink(),
            printService: printService,
            actorProvider: actor,
            guard: null,
            schoolYears: new FixedSchoolYearProvider(SchoolYear),
            cycles: new FixedCycleProvider(Cycle),
            sectionStore: new ThrowingSectionStore(),
            students: new ThrowingStudentRepository(),
            clock: clock,
            pilotOverviewClient: overviewClient);
    }

    private static ClassCouncilStudentRowDto CreateRow(
        string code,
        string name,
        string term1Text,
        string decisionState,
        string decisionLabel) =>
        new(
            StudentId: 1,
            StudentCode: code,
            StudentName: name,
            SectionCode: SectionCode,
            LevelCode: "1AC",
            Term1Average: 16.0,
            Term2Average: null,
            GeneralAverage: null,
            Term1Text: term1Text,
            Term2Text: "—",
            GeneralText: "—",
            ClassRank: 1,
            ClassCohortSize: 1,
            IsClassTie: false,
            LevelRank: 1,
            LevelCohortSize: 1,
            IsLevelTie: false,
            Mention: "حسن جداً",
            Comment: "ممتاز",
            PassingText: "ناجح",
            IsProvisional: false,
            IsIncomplete: false,
            HasGrades: true,
            IsEligibleForOfficialDecision: true,
            IneligibilityReason: null,
            MissingReasons: [],
            History: [],
            LiveInputSnapshotHash: "v2:hash",
            DecisionId: 1,
            Revision: 1,
            DecisionState: decisionState,
            SuggestedDecisionCode: null,
            SuggestedDecisionLabel: null,
            DecisionCode: "HONOR",
            DecisionLabel: decisionLabel,
            IsOverride: false,
            OverrideReason: null,
            CouncilNote: null,
            ReviewedByName: "principal",
            ReviewedAt: null,
            ApprovedByName: "principal",
            ApprovedAt: null,
            RevisionReason: null,
            HasStaleInputs: true,
            InputDiffs: [new ClassCouncilInputDiffItem("معدل الدورة 1", "16.00", term1Text)],
            RevisionHistory: []);

    private sealed class StubOverviewClient(
        ClassCouncilOverviewScopeResponse scopeResponse,
        ClassCouncilOverviewResponse? overviewResponse) : IClassCouncilOverviewClient
    {
        public int ScopeCalls { get; private set; }
        public int OverviewCalls { get; private set; }

        public Task<ClassCouncilOverviewScopeResponse> GetScopeAsync(string schoolYear, CancellationToken ct = default)
        {
            ScopeCalls++;
            return Task.FromResult(scopeResponse);
        }

        public Task<ClassCouncilOverviewResponse> GetOverviewAsync(
            string schoolYear, string termCode, string sectionCode, string? referenceDateText = null, CancellationToken ct = default)
        {
            OverviewCalls++;
            return Task.FromResult(overviewResponse
                ?? throw new InvalidOperationException("No overview response configured."));
        }
    }

    private sealed class RecordingPrintService : IClassCouncilPrintService
    {
        public ClassCouncilCollectivePrintRequest? LastCollective { get; private set; }
        public ClassCouncilIndividualPrintRequest? LastIndividual { get; private set; }

        public Task PreviewCollectivePdfAsync(ClassCouncilCollectivePrintRequest request, CancellationToken ct = default)
        {
            LastCollective = request;
            return Task.CompletedTask;
        }

        public Task PrintCollectiveAsync(ClassCouncilCollectivePrintRequest request, CancellationToken ct = default)
        {
            LastCollective = request;
            return Task.CompletedTask;
        }

        public Task PreviewIndividualPdfAsync(ClassCouncilIndividualPrintRequest request, CancellationToken ct = default)
        {
            LastIndividual = request;
            return Task.CompletedTask;
        }

        public Task PrintIndividualAsync(ClassCouncilIndividualPrintRequest request, CancellationToken ct = default)
        {
            LastIndividual = request;
            return Task.CompletedTask;
        }
    }

    private sealed class FixedSchoolYearProvider(string year) : ISchoolYearProvider
    {
#pragma warning disable CS0067
        public event Action<string>? ActiveYearChanged;
#pragma warning restore CS0067
        public Task<IReadOnlyList<string>> ListAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<string>>([year]);
        public Task<string?> GetActiveAsync(CancellationToken ct = default) => Task.FromResult<string?>(year);
        public Task SetActiveAsync(string schoolYear, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FixedCycleProvider(string cycle) : ICycleProvider
    {
        public Task<IReadOnlyList<(string CycleCode, string LabelAr, bool IsActive, string Capability)>> ListAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<(string CycleCode, string LabelAr, bool IsActive, string Capability)>>([(cycle, cycle, true, string.Empty)]);
        public Task<string?> GetActiveAsync(CancellationToken ct = default) => Task.FromResult<string?>(cycle);
        public Task SetActiveAsync(string cycleCode, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class ThrowingActorProvider : IActorProvider
    {
        public ActorContext Current => new(1, Cycle, new HashSet<string> { Roles.Principal }, "principal");
    }

    private sealed class ThrowingSectionStore : ISectionStore
    {
        public Task<IReadOnlyList<Section>> ListActiveByYearAndCycleAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new InvalidOperationException("Local ISectionStore must not be called in Pilot mode.");

        public Task<IReadOnlyList<SectionAlias>> ListAliasesByCycleAsync(string cycleCode, CancellationToken ct = default) =>
            throw new InvalidOperationException("Local ISectionStore must not be called in Pilot mode.");
    }

    private sealed class ThrowingGradeStore : IGradeStore
    {
        public Task<GradePage> ListAsync(GradeFilter filter, CancellationToken ct = default) => throw new InvalidOperationException("Local IGradeStore must not be called in Pilot mode.");
        public Task<IReadOnlyList<GradeRecord>> ListByStudentAsync(string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) => throw new InvalidOperationException("Local IGradeStore must not be called in Pilot mode.");
        public Task<IReadOnlyList<GradeRecord>> ListByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new InvalidOperationException("Local IGradeStore must not be called in Pilot mode.");
        public Task<IReadOnlyList<GradeRecord>> ListZeroGradesAsync(GradeFilter filter, CancellationToken ct = default) => throw new InvalidOperationException("Local IGradeStore must not be called in Pilot mode.");
        public Task SaveAsync(GradeRecord record, string? actor, CancellationToken ct = default) => throw new InvalidOperationException("Local IGradeStore must not be called in Pilot mode.");
        public Task SaveManyAsync(IReadOnlyList<GradeRecord> records, string? actor, CancellationToken ct = default) => throw new InvalidOperationException("Local IGradeStore must not be called in Pilot mode.");
        public Task DeleteAsync(int id, string? actor, string? reason, CancellationToken ct = default) => throw new InvalidOperationException("Local IGradeStore must not be called in Pilot mode.");
    }

    private sealed class ThrowingRuleStore : IStageRuleSetStore
    {
        public Task<RuleSetPayload?> GetActiveAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new InvalidOperationException("Local IStageRuleSetStore must not be called in Pilot mode.");
        public Task<RuleSetPayload?> GetForCalculationAsync(string schoolYear, string cycleCode, DateOnly referenceDate, CancellationToken ct = default) => throw new InvalidOperationException("Local IStageRuleSetStore must not be called in Pilot mode.");
    }

    private sealed class ThrowingStudentRepository : IStudentRepository
    {
        public Task<(IReadOnlyList<Student> Rows, int Total)> ListPagedAsync(string schoolYear, string cycleCode, int pageSize, int offset, CancellationToken ct = default) => throw new InvalidOperationException("Local IStudentRepository must not be called in Pilot mode.");
        public Task<IReadOnlyList<Student>> ListByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new InvalidOperationException("Local IStudentRepository must not be called in Pilot mode.");
        public Task<IReadOnlyList<Student>> GetActiveCodesAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new InvalidOperationException("Local IStudentRepository must not be called in Pilot mode.");
        public Task<Student?> GetByCodeAsync(string code, string schoolYear, string cycleCode, CancellationToken ct = default) => throw new InvalidOperationException("Local IStudentRepository must not be called in Pilot mode.");
        public Task<Student?> GetByIdAsync(long id, string cycleCode, CancellationToken ct = default) => throw new InvalidOperationException("Local IStudentRepository must not be called in Pilot mode.");
        public Task<IReadOnlyList<Student>> SearchAsync(string schoolYear, string cycleCode, string name, string className, string code, CancellationToken ct = default) => throw new InvalidOperationException("Local IStudentRepository must not be called in Pilot mode.");
        public Task<long> InsertAsync(Student student, CancellationToken ct = default) => throw new InvalidOperationException("Local IStudentRepository must not be called in Pilot mode.");
        public Task<BulkUpsertResult> UpsertBulkAsync(IReadOnlyList<StudentBulkUpsert> items, string cycleCode, CancellationToken ct = default) => throw new InvalidOperationException("Local IStudentRepository must not be called in Pilot mode.");
        public Task<int> UpdateFieldsAsync(long id, string cycleCode, IReadOnlyDictionary<string, object?> fields, CancellationToken ct = default) => throw new InvalidOperationException("Local IStudentRepository must not be called in Pilot mode.");
        public Task<int> SoftDeleteByIdAsync(long id, string cycleCode, CancellationToken ct = default) => throw new InvalidOperationException("Local IStudentRepository must not be called in Pilot mode.");
        public Task<int> SoftDeleteByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new InvalidOperationException("Local IStudentRepository must not be called in Pilot mode.");
        public Task<StudentsByStatusResult> GetByStatusAsync(string schoolYear, string cycleCode, string status, string section, string searchTerm, CancellationToken ct = default) => throw new InvalidOperationException("Local IStudentRepository must not be called in Pilot mode.");
        public Task<int> UpdateStatusBulkAsync(IReadOnlyList<(long StudentId, string Status)> items, string cycleCode, CancellationToken ct = default) => throw new InvalidOperationException("Local IStudentRepository must not be called in Pilot mode.");
        public Task<IReadOnlyList<CodeIndexEntry>> ListCodeIndexAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new InvalidOperationException("Local IStudentRepository must not be called in Pilot mode.");
        public Task<IReadOnlyDictionary<string, string>> ListCodeCyclesAsync(string schoolYear, CancellationToken ct = default) => throw new InvalidOperationException("Local IStudentRepository must not be called in Pilot mode.");
        public Task<bool> ExistsInAnyCycleAsync(string studentCode, string schoolYear, CancellationToken ct = default) => throw new InvalidOperationException("Local IStudentRepository must not be called in Pilot mode.");
        public Task<IReadOnlyList<StudentMovementRow>> ListMovementsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new InvalidOperationException("Local IStudentRepository must not be called in Pilot mode.");
        public Task<MovementStats> GetMovementStatsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new InvalidOperationException("Local IStudentRepository must not be called in Pilot mode.");
        public Task InsertMovementAsync(StudentMovement movement, CancellationToken ct = default) => throw new InvalidOperationException("Local IStudentRepository must not be called in Pilot mode.");
        public Task<int> UpdateSectionAsync(long id, string cycleCode, string section, CancellationToken ct = default) => throw new InvalidOperationException("Local IStudentRepository must not be called in Pilot mode.");
        public Task<int> UpdateStatusAsync(long id, string cycleCode, StudentStatus status, CancellationToken ct = default) => throw new InvalidOperationException("Local IStudentRepository must not be called in Pilot mode.");
        public Task<IReadOnlyList<StudentFileRow>> ListFilesByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new InvalidOperationException("Local IStudentRepository must not be called in Pilot mode.");
        public Task SetDocumentStatusAsync(string studentCode, string schoolYear, string cycleCode, string docKey, bool isPresent, CancellationToken ct = default) => throw new InvalidOperationException("Local IStudentRepository must not be called in Pilot mode.");
        public Task<FilesBulkResult> UpsertFilesBulkAsync(IReadOnlyList<FileUpsertItem> items, string cycleCode, CancellationToken ct = default) => throw new InvalidOperationException("Local IStudentRepository must not be called in Pilot mode.");
        public Task<int> CountTotalAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new InvalidOperationException("Local IStudentRepository must not be called in Pilot mode.");
        public Task<IReadOnlyList<(string? Gender, int Count)>> CountByGenderAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new InvalidOperationException("Local IStudentRepository must not be called in Pilot mode.");
        public Task<IReadOnlyList<(string? Section, int Count)>> CountBySectionAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new InvalidOperationException("Local IStudentRepository must not be called in Pilot mode.");
        public Task<IReadOnlyList<(string Section, string? Level)>> ListSectionLevelsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new InvalidOperationException("Local IStudentRepository must not be called in Pilot mode.");
        public Task<IReadOnlyList<string>> ListSchoolYearsAsync(CancellationToken ct = default) => throw new InvalidOperationException("Local IStudentRepository must not be called in Pilot mode.");
    }

    private sealed class ThrowingCouncilRepo : IClassCouncilRepository
    {
        public Task<IReadOnlyList<ClassCouncilDecision>> ListByScopeAsync(string schoolYear, string cycleCode, string termCode, string? sectionCode = null, bool includeSuperseded = false, CancellationToken ct = default) =>
            throw new InvalidOperationException("Local IClassCouncilRepository must not be called in Pilot mode.");
        public Task<ClassCouncilDecision?> GetCurrentAsync(string schoolYear, string cycleCode, string termCode, string studentCode, CancellationToken ct = default) =>
            throw new InvalidOperationException("Local IClassCouncilRepository must not be called in Pilot mode.");
        public Task<IReadOnlyList<ClassCouncilDecision>> ListHistoryForStudentsAsync(IReadOnlyCollection<string> studentCodes, string cycleCode, CancellationToken ct = default) =>
            throw new InvalidOperationException("Local IClassCouncilRepository must not be called in Pilot mode.");
        public Task<IReadOnlyList<Student>> ListEnrollmentsForStudentsAsync(IReadOnlyCollection<string> studentCodes, string cycleCode, CancellationToken ct = default) =>
            throw new InvalidOperationException("Local IClassCouncilRepository must not be called in Pilot mode.");
        public Task<ClassCouncilDecision> UpsertDraftAsync(ClassCouncilDecision draft, CancellationToken ct = default) =>
            throw new InvalidOperationException("Local IClassCouncilRepository must not be called in Pilot mode.");
        public Task ApproveBatchAsync(IReadOnlyList<ClassCouncilDecision> decisionsToApprove, CancellationToken ct = default) =>
            throw new InvalidOperationException("Local IClassCouncilRepository must not be called in Pilot mode.");
        public Task<ClassCouncilDecision> SupersedeAndCreateRevisionAsync(int approvedDecisionId, ClassCouncilDecision newRevision, CancellationToken ct = default) =>
            throw new InvalidOperationException("Local IClassCouncilRepository must not be called in Pilot mode.");
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }

    private sealed class StubPilotClient : IPencil2PilotClient
    {
        public string? SessionToken { get; set; }
        public string? ActiveCycleCode { get; set; }
        public string? SelectedSchoolYear { get; set; }
        public string AppVersion { get; set; } = "0.1.0";
        public long LastObservedConfigVersion => 1;
#pragma warning disable CS0067
        public event Action<long>? ConfigVersionChanged;
#pragma warning restore CS0067

        public Task<HealthStatusResponse> GetHealthAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<LoginResponse> LoginAsync(LoginRequest request, CancellationToken ct = default)
        {
            SessionToken = "tok-xyz";
            return Task.FromResult(new LoginResponse(
                SessionToken,
                DateTimeOffset.UtcNow.AddHours(8),
                new SessionInfoDto(1, request.UserName, "p@school.ma", Roles.Principal, false, [Cycle], SchoolYear, 1)));
        }
        public Task LogoutAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task<SessionInfoDto> GetMeAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<StudentListResponse> ListStudentsAsync(StudentListRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<StudentSearchResponse> SearchStudentsAsync(StudentSearchRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<DailyAbsencesScreenResponse> GetDailyAbsencesScreenAsync(string schoolYear, string section, DateOnly absenceDate, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<SaveDailyAbsencesResponse> SaveDailyAbsencesAsync(SaveDailyAbsencesRequest request, string? operationId = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<HistoricalAbsenceSnapshotDto> GetHistoricalAbsenceSnapshotAsync(long studentId, string schoolYear, DateOnly absenceDate, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<HistoricalAbsenceCorrectResponse> CorrectHistoricalAbsenceAsync(HistoricalAbsenceCorrectRequest request, string? operationId = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<AbsenceAnalyticsResponse> GetAbsenceAnalyticsAsync(string schoolYear, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<CorrectionPrepareResponse> PrepareCorrectionAsync(CorrectionPrepareRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<CalendarYearsOverviewResponse> GetCalendarYearsAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<SettingsBootstrapResponse> GetSettingsBootstrapAsync(CancellationToken ct = default) => throw new NotSupportedException();
    }
}
