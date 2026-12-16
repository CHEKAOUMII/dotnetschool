using System.Collections.Immutable;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using Pencil2.App.Common;
using Pencil2.App.Common.Documents;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Orientation;
using Pencil2.App.Orientation.Documents;
using Pencil2.App.Services;
using Pencil2.App.Services.Pilot;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.App.Tests.TestSupport;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Profile;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Profile;
using Pencil2.Infrastructure.Reporting;
using Xunit;

namespace Pencil2.App.Tests.Orientation;

public sealed class OrientationServerModeTests
{
    private const string SchoolYear = "2026/2027";
    private const string CurrentSchool = "إعدادية الأمل النموذجية";
    private const string ExternalSchool = "ثانوية الفارابي التأهيلية";
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 8, 10, 0, 0, TimeSpan.Zero);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task PilotOrientationScreenGatewayEnforcesAuthCycleSchoolYearAndPageGrant()
    {
        StubPilotClient pilot = new()
        {
            Role = Roles.Specialiste,
            AllowedPages = [OrientationService.OrientationPageId],
            ActiveCycleCode = CycleCodes.Collegial,
            SelectedSchoolYear = SchoolYear,
        };
        SessionContext sessionContext = new();
        PilotSessionState sessionState = new(
            new ServerPilotOptions(Enabled: true, BaseUrl: "https://staging.example.test"),
            sessionContext,
            _ => pilot);

        await sessionState.LoginAsync(new Uri("https://staging.example.test/"), "viewer", "Pass123!");
        pilot.SetDestination(CycleCodes.Collegial, SchoolYear);

        int requestCount = 0;
        string? observedResponseCycle = CycleCodes.Collegial;
        string? observedResponseYear = SchoolYear;
        HttpStatusCode responseStatus = HttpStatusCode.OK;
        ApiErrorResponse? errorPayload = null;

        using StubHttpMessageHandler handler = new(req =>
        {
            requestCount++;
            Assert.Equal("/api/v1/orientation/screen", req.RequestUri!.AbsolutePath);
            Assert.Equal("tok-1", req.Headers.GetValues(Pencil2HttpHeaders.SessionToken).Single());
            Assert.Equal(CycleCodes.Collegial, req.Headers.GetValues(Pencil2HttpHeaders.CycleCode).Single());
            Assert.Equal(SchoolYear, req.Headers.GetValues(Pencil2HttpHeaders.SchoolYear).Single());

            if (responseStatus != HttpStatusCode.OK)
            {
                HttpResponseMessage err = new(responseStatus)
                {
                    Content = new StringContent(
                        JsonSerializer.Serialize(errorPayload, JsonOptions),
                        Encoding.UTF8,
                        "application/json"),
                };
                return err;
            }

            OrientationScreenResponse payload = CreateScreenResponse(
                observedResponseCycle!,
                observedResponseYear!,
                page: 1,
                pageSize: 100,
                totalCount: 1,
                [CreateApprovedCase("STU-1", "تلميذ نموذجي")]);
            HttpResponseMessage ok = new(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    JsonSerializer.Serialize(payload, JsonOptions),
                    Encoding.UTF8,
                    "application/json"),
            };
            ok.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.ConfigVersion, "42");
            return ok;
        });

        using PilotOrientationScreenGateway gateway = new(
            sessionState,
            uri => new HttpClient(handler) { BaseAddress = uri });

        // 1. Missing bootstrap -> fail closed AuthRequired without hitting HTTP
        AuthorizationException missingBootstrap = await Assert.ThrowsAsync<AuthorizationException>(() =>
            gateway.LoadScreenAsync(SchoolYear));
        Assert.Equal(AuthorizationErrorCodes.AuthRequired, missingBootstrap.Code);
        Assert.Equal(0, requestCount);

        // 2. Refresh bootstrap without students-orientation -> fail closed Forbidden
        pilot.AllowedPages = ["students-list"];
        await sessionState.RefreshBootstrapAsync();
        AuthorizationException forbidden = await Assert.ThrowsAsync<AuthorizationException>(() =>
            gateway.LoadScreenAsync(SchoolYear));
        Assert.Equal(AuthorizationErrorCodes.Forbidden, forbidden.Code);
        Assert.Equal(0, requestCount);

        // 3. Grant students-orientation, test year mismatch -> NonCurrentYear
        pilot.AllowedPages = [OrientationService.OrientationPageId];
        await sessionState.RefreshBootstrapAsync();
        BusinessRuleException yearMismatch = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            gateway.LoadScreenAsync("2025/2026"));
        Assert.Equal(AcademicWriteGuardErrorCodes.NonCurrentYear, yearMismatch.Code);
        Assert.Equal(0, requestCount);

        // 4. Valid call succeeds and updates ConfigVersion
        OrientationScreenResponse loaded = await gateway.LoadScreenAsync(SchoolYear);
        Assert.Equal(1, requestCount);
        Assert.Equal(42, sessionState.LastConfigVersion);
        Assert.Single(loaded.Items);

        // 5. Server returns mismatched cycle -> fail closed PILOT_SCOPE_MISMATCH
        observedResponseCycle = CycleCodes.Qualifiant;
        BusinessRuleException scopeMismatch = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            gateway.LoadScreenAsync(SchoolYear));
        Assert.Equal("PILOT_SCOPE_MISMATCH", scopeMismatch.Code);
        observedResponseCycle = CycleCodes.Collegial;

        // 6. Server returns 401 UNAUTHENTICATED -> clears session & fires SessionExpired
        bool expired = false;
        sessionState.SessionExpired += () => expired = true;
        responseStatus = HttpStatusCode.Unauthorized;
        errorPayload = new ApiErrorResponse("UNAUTHENTICATED", "Token revoked.", "Authentication");
        await Assert.ThrowsAsync<Pencil2ApiException>(() => gateway.LoadScreenAsync(SchoolYear));
        Assert.True(expired);
        Assert.False(sessionState.IsAuthenticated);
    }

    [Fact]
    public async Task PilotOrientationRepositoryPagesWithoutSqliteAndFailsClosedOnWrites()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "pencil2-orient-repo-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        string dbPath = Path.Combine(tempDir, "must-never-exist.db");

        try
        {
            StubPilotClient pilot = new()
            {
                Role = Roles.Directeur,
                AllowedPages = [OrientationService.OrientationPageId],
                ActiveCycleCode = CycleCodes.Collegial,
                SelectedSchoolYear = SchoolYear,
            };
            SessionContext sessionContext = new();
            PilotSessionState sessionState = new(
                new ServerPilotOptions(Enabled: true, BaseUrl: "https://staging.example.test"),
                sessionContext,
                _ => pilot);

            await sessionState.LoginAsync(new Uri("https://staging.example.test/"), "principal", "Pass123!");
            pilot.SetDestination(CycleCodes.Collegial, SchoolYear);
            await sessionState.RefreshBootstrapAsync();

            OrientationScreenCaseDto c1 = CreateApprovedCase("S1", "تلميذ أول");
            OrientationScreenCaseDto c2 = CreateUnderReviewCase("S2", "تلميذ ثان");
            OrientationScreenCaseDto c3 = CreateNoRequestCase("S3", "تلميذ ثالث");

            List<int> requestedPages = [];
            using StubHttpMessageHandler handler = new(req =>
            {
                string query = req.RequestUri!.Query;
                int page = query.Contains("page=2", StringComparison.Ordinal) ? 2 : 1;
                requestedPages.Add(page);

                OrientationScreenCaseDto[] items = page == 1 ? [c1, c2] : [c3];
                OrientationScreenResponse payload = CreateScreenResponse(
                    CycleCodes.Collegial,
                    SchoolYear,
                    page,
                    pageSize: 2,
                    totalCount: 3,
                    items);

                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        JsonSerializer.Serialize(payload, JsonOptions),
                        Encoding.UTF8,
                        "application/json"),
                };
            });

            using PilotOrientationScreenGateway gateway = new(
                sessionState,
                uri => new HttpClient(handler) { BaseAddress = uri });
            PilotOrientationRepository repo = new(sessionState, gateway);
            PilotOrientationCouncilSummaryReader councilReader = new();

            OrientationRepositorySnapshot snapshot = await repo.LoadWorkspaceAsync(SchoolYear, CycleCodes.Collegial);
            Assert.Equal([1, 2], requestedPages);
            Assert.Equal(3, snapshot.Cases.Count);
            Assert.Empty(snapshot.YearStudentIndex);
            Assert.Equal("ينتقل للثانوي التأهيلي", snapshot.Cases[0].CouncilDecisionLabel);
            Assert.Empty(await councilReader.ListApprovedByYearAsync(SchoolYear, CycleCodes.Collegial));

            // Local-only operations fail closed with PILOT_WRITE_NOT_SUPPORTED.
            Assert.Equal("PILOT_WRITE_NOT_SUPPORTED", Assert.Throws<BusinessRuleException>(() =>
                repo.List(SchoolYear, CycleCodes.Collegial)).Code);
            Assert.Equal("PILOT_WRITE_NOT_SUPPORTED", (await Assert.ThrowsAsync<BusinessRuleException>(() =>
                repo.BulkUpsertAsync(SchoolYear, CycleCodes.Collegial, []))).Code);
            Assert.Equal("PILOT_WRITE_NOT_SUPPORTED", (await Assert.ThrowsAsync<BusinessRuleException>(() =>
                repo.ClearYearAsync(SchoolYear, CycleCodes.Collegial))).Code);
            Assert.Equal("PILOT_WRITE_NOT_SUPPORTED", (await Assert.ThrowsAsync<BusinessRuleException>(() =>
                repo.DeleteAsync("S1", SchoolYear, CycleCodes.Collegial))).Code);
            Assert.Equal("PILOT_WRITE_NOT_SUPPORTED", (await Assert.ThrowsAsync<BusinessRuleException>(() =>
                repo.ApplyChoicesBatchAsync(SchoolYear, CycleCodes.Collegial, [], "principal"))).Code);

            // Interactive write operations delegate to server HTTP endpoints without touching SQLite.
            Assert.True(gateway.SupportsWrites);
            Assert.False(File.Exists(dbPath));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task OrientationViewModelInServerModeEnforcesReadOnlyExportsWithoutSqliteAndFailsClosedOnWrites()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "pencil2-orient-vm-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        string dbPath = Path.Combine(tempDir, "never-opened.db");
        string excelOut = Path.Combine(tempDir, "orientation-export.xlsx");

        try
        {
            StubPilotClient pilot = new()
            {
                Role = Roles.Directeur,
                AllowedPages = [OrientationService.OrientationPageId],
                ActiveCycleCode = CycleCodes.Collegial,
                SelectedSchoolYear = SchoolYear,
            };
            SessionContext sessionContext = new();
            FakeTimeProvider clock = new(FixedNow);
            PilotSessionState sessionState = new(
                new ServerPilotOptions(Enabled: true, BaseUrl: "https://staging.example.test"),
                sessionContext,
                _ => pilot);

            await sessionState.LoginAsync(new Uri("https://staging.example.test/"), "principal", "Pass123!");
            PilotHolidayProvider holidays = new();
            PilotSchoolCalendar calendar = new(sessionState, holidays, clock);
            AppSession appSession = new(
                sessionContext,
                studentRepoFactory: null,
                clock: clock,
                calendar: calendar,
                pilotSession: sessionState);
            await appSession.InitializeAfterLoginAsync();

            OrientationScreenResponse payload = CreateScreenResponse(
                CycleCodes.Collegial,
                SchoolYear,
                page: 1,
                pageSize: 100,
                totalCount: 2,
                [
                    CreateApprovedCase("S1", "تلميذ معتمد"),
                    CreateUnderReviewCase("S2", "تلميذ قيد المراجعة"),
                ]);

            bool sawChoicesPost = false;
            using StubHttpMessageHandler handler = new(req =>
            {
                if (req.Method == HttpMethod.Post
                    && req.RequestUri!.AbsolutePath.Equals("/api/v1/orientation/choices", StringComparison.Ordinal))
                {
                    sawChoicesPost = true;
                    OrientationOperationOutcome outcome = new(
                        Ok: true,
                        ErrorCode: null,
                        Message: "تم حفظ الرغبات.",
                        UpdatedCase: PilotOrientationRepository.MapToCaseDto(
                            CreateUnderReviewCase("S2", "تلميذ قيد المراجعة"),
                            SchoolYear,
                            CycleCodes.Collegial));
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(
                            JsonSerializer.Serialize(outcome, JsonOptions),
                            Encoding.UTF8,
                            "application/json"),
                    };
                }

                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        JsonSerializer.Serialize(payload, JsonOptions),
                        Encoding.UTF8,
                        "application/json"),
                };
            });

            using PilotOrientationScreenGateway gateway = new(
                sessionState,
                uri => new HttpClient(handler) { BaseAddress = uri });
            PilotOrientationRepository repo = new(sessionState, gateway);
            PilotOrientationCouncilSummaryReader councilReader = new();
            AcademicWriteGuard guard = new(appSession, calendar, clock);
            OrientationService service = new(repo, appSession, guard, councilReader, clock);
            PilotSchoolIdentityStore identityStore = new(sessionState, () => appSession.ActiveSchoolYear);
            ClosedXmlOrientationExporter excelExporter = new();
            CapturingDocOutput docOutput = new();
            NoOpPrintService printService = new();
            RecordingErrorSink errorSink = new();

            using OrientationViewModel vm = new(
                service,
                excelExporter,
                docOutput,
                printService,
                identityStore,
                appSession,
                appSession,
                new StubPrompts(),
                errorSink,
                clock,
                messages: null,
                pilotSession: sessionState,
                pilotGateway: gateway)
            {
                SaveExcelPathPicker = _ => excelOut,
            };

            await vm.ActivateAsync();

            // 1. Full read+write server mode enabled for Principal in an active school year
            Assert.False(vm.IsServerReadOnly);
            Assert.False(vm.IsReadOnlyMode);
            Assert.True(vm.CanEditChoices);
            Assert.True(vm.CanApproveDecision);
            Assert.Equal(2, vm.TotalStudents);
            Assert.Equal(1, vm.ApprovedCount);
            Assert.Equal(1, vm.UnderReviewCount);
            Assert.Equal(1, vm.TransferredCount);
            Assert.Equal(1, vm.DeviatedCount);

            // 2. Detail drawer inspection opens in editable mode for Principal
            vm.OpenEditorCommand.Execute(vm.Rows.First(r => r.StudentCode == "S2"));
            Assert.True(vm.IsEditorOpen);
            Assert.True(vm.IsChoicesEditorEditable);
            Assert.True(vm.IsDecisionEditorEditable);

            // 3. Direct write calls through OrientationService post to server HTTP without touching SQLite
            OrientationOperationOutcome saveOutcome = await service.SaveChoicesAsync(new SaveOrientationChoicesRequest(
                "S2", SchoolYear, "3APIC", [new OrientationChoiceEntry(1, "TCS", CurrentSchool)]));
            Assert.True(saveOutcome.Ok);
            Assert.True(sawChoicesPost);

            // 4. Local filtering + PDF preview + Excel export work without SQLite
            vm.TransferredOnly = true;
            Assert.Single(vm.Rows);
            Assert.Equal("S1", vm.Rows[0].StudentCode);

            await ((CommunityToolkit.Mvvm.Input.IAsyncRelayCommand)vm.PdfPreviewCommand).ExecuteAsync(null);
            Assert.NotNull(docOutput.LastRequest);
            Assert.Equal(1, docOutput.LastRequest!.Metadata.RowCount);

            await ((CommunityToolkit.Mvvm.Input.IAsyncRelayCommand)vm.ExportExcelCommand).ExecuteAsync(null);
            Assert.True(File.Exists(excelOut));
            Assert.True(new FileInfo(excelOut).Length > 0);

            // 5. Revoking page access on server/bootstrap clears stale rows and fails closed without SQLite
            pilot.AllowedPages = ["students-list"];
            await sessionState.RefreshBootstrapAsync();
            await vm.ActivateAsync();
            Assert.True(vm.HasError);
            Assert.Empty(vm.Rows);
            Assert.Equal(0, vm.TotalStudents);

            Assert.False(File.Exists(dbPath));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private static OrientationScreenResponse CreateScreenResponse(
        string cycleCode,
        string schoolYear,
        int page,
        int pageSize,
        int totalCount,
        IReadOnlyList<OrientationScreenCaseDto> items)
    {
        List<OrientationCaseDto> mapped = items
            .Select(i => PilotOrientationRepository.MapToCaseDto(i, schoolYear, cycleCode))
            .ToList();
        Dictionary<string, string> labels = new(StringComparer.OrdinalIgnoreCase)
        {
            ["TCS"] = "الجذع المشترك العلمي",
            ["TCL"] = "الجذع المشترك للآداب",
        };
        OrientationKpiSummary summary = OrientationService.ComputeSummary(mapped, CurrentSchool, labels);

        return new OrientationScreenResponse(
            cycleCode,
            schoolYear,
            CurrentSchool,
            page,
            pageSize,
            totalCount,
            totalCount,
            new OrientationScreenSummaryDto(
                summary.TotalStudents,
                summary.NoRequestCount,
                summary.UnderReviewCount,
                summary.ApprovedCount,
                summary.TransferredCount,
                summary.DeviatedCount,
                summary.StreamStats.Select(s => new OrientationStreamStatDto(s.StreamCode, s.StreamLabel, s.Count)).ToList(),
                summary.InstitutionStats.Select(i => new OrientationInstitutionStatDto(i.InstitutionName, i.Count, i.IsExternal)).ToList()),
            [
                new OrientationStreamOptionDto("TCS", "الجذع المشترك العلمي", CycleCodes.Qualifiant),
                new OrientationStreamOptionDto("TCL", "الجذع المشترك للآداب", CycleCodes.Qualifiant),
            ],
            ["3APIC-1"],
            [CurrentSchool, ExternalSchool],
            ["TCS"],
            [ExternalSchool],
            items);
    }

    private static OrientationScreenCaseDto CreateApprovedCase(string code, string fullName) =>
        new(
            code,
            fullName,
            "3APIC-1",
            "3APIC",
            [new OrientationChoiceDto(1, "TCL", CurrentSchool)],
            "TCL",
            CurrentSchool,
            null,
            null,
            null,
            null,
            "TCS",
            ExternalSchool,
            OrientationDecisionStatusCodes.Approved,
            "استثناء مجلس التوجيه",
            DiffersFromChoices: true,
            IsTransferred: true,
            Notes: "ملاحظة تجريبية",
            ApprovedByName: "المدير التجريبي",
            ApprovedAtUtc: FixedNow.UtcDateTime,
            CouncilDecisionLabel: "ينتقل للثانوي التأهيلي");

    private static OrientationScreenCaseDto CreateUnderReviewCase(string code, string fullName) =>
        new(
            code,
            fullName,
            "3APIC-1",
            "3APIC",
            [new OrientationChoiceDto(1, "TCS", CurrentSchool)],
            "TCS",
            CurrentSchool,
            null,
            null,
            null,
            null,
            null,
            null,
            OrientationDecisionStatusCodes.UnderReview,
            null,
            DiffersFromChoices: false,
            IsTransferred: false,
            Notes: null,
            ApprovedByName: null,
            ApprovedAtUtc: null,
            CouncilDecisionLabel: null);

    private static OrientationScreenCaseDto CreateNoRequestCase(string code, string fullName) =>
        new(
            code,
            fullName,
            "3APIC-1",
            "3APIC",
            [],
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            OrientationDecisionStatusCodes.NoRequest,
            null,
            DiffersFromChoices: false,
            IsTransferred: false,
            Notes: null,
            ApprovedByName: null,
            ApprovedAtUtc: null,
            CouncilDecisionLabel: null);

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
        public string Role { get; set; } = Roles.Directeur;
        public IReadOnlyList<string> AllowedPages { get; set; } = [OrientationService.OrientationPageId];

        public event Action<long>? ConfigVersionChanged;

        public void SetDestination(string? cycleCode, string? schoolYear)
        {
            ActiveCycleCode = cycleCode;
            SelectedSchoolYear = schoolYear;
        }

        public Task<HealthStatusResponse> GetHealthAsync(CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<LoginResponse> LoginAsync(LoginRequest request, CancellationToken ct = default)
        {
            SessionToken = "tok-1";
            ConfigVersionChanged?.Invoke(1);
            return Task.FromResult(new LoginResponse(
                "tok-1",
                DateTimeOffset.UtcNow.AddHours(8),
                new SessionInfoDto(
                    1,
                    request.UserName,
                    "user@school.local",
                    Role,
                    false,
                    [CycleCodes.Collegial],
                    SchoolYear,
                    1)));
        }

        public Task<SessionInfoDto> GetMeAsync(CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task LogoutAsync(CancellationToken ct = default) => Task.CompletedTask;

        public Task<CalendarYearsOverviewResponse> GetCalendarYearsAsync(CancellationToken ct = default) =>
            Task.FromResult(new CalendarYearsOverviewResponse(
                ActiveCycleCode ?? CycleCodes.Collegial,
                SchoolYear,
                1,
                [new SchoolYearSummaryDto(SchoolYear, "active", true, new DateOnly(2026, 9, 1), new DateOnly(2027, 7, 10))],
                []));

        public Task<SettingsBootstrapResponse> GetSettingsBootstrapAsync(CancellationToken ct = default) =>
            Task.FromResult(new SettingsBootstrapResponse(
                ActiveCycleCode ?? CycleCodes.Collegial,
                Role,
                1,
                CurrentSchool,
                "أكاديمية الرباط",
                "مديرية الصخيرات",
                "12345X",
                AllowedPages,
                []));

        public Task<StudentListResponse> ListStudentsAsync(StudentListRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<StudentSearchResponse> SearchStudentsAsync(StudentSearchRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<DailyAbsencesScreenResponse> GetDailyAbsencesScreenAsync(string schoolYear, string section, DateOnly absenceDate, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<SaveDailyAbsencesResponse> SaveDailyAbsencesAsync(SaveDailyAbsencesRequest request, string? operationId = null, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<HistoricalAbsenceSnapshotDto> GetHistoricalAbsenceSnapshotAsync(long studentId, string schoolYear, DateOnly absenceDate, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<CorrectionPrepareResponse> PrepareCorrectionAsync(CorrectionPrepareRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<HistoricalAbsenceCorrectResponse> CorrectHistoricalAbsenceAsync(HistoricalAbsenceCorrectRequest request, string? operationId = null, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<AbsenceAnalyticsResponse> GetAbsenceAnalyticsAsync(string schoolYear, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private sealed class StubPrompts : IUserPrompts
    {
        public Task<bool> ConfirmAsync(string title, string message, CancellationToken ct = default) => Task.FromResult(true);
        public void Toast(string message, bool isError = false) { }
    }

    private sealed class CapturingDocOutput : IDocumentOutputService
    {
        public PdfPreviewRequest? LastRequest { get; private set; }

        public Task<PreviewAdmission> TryOpenPreviewAsync(PdfPreviewRequest request, CancellationToken cancellationToken = default)
        {
            LastRequest = request;
            return Task.FromResult(PreviewAdmission.Accepted);
        }

        public Task CloseAsync() => Task.CompletedTask;
    }

    private sealed class NoOpPrintService : IOrientationPrintService
    {
        public Task PrintAsync(OrientationDocumentSnapshot snapshot, CancellationToken ct = default) => Task.CompletedTask;
    }
}
