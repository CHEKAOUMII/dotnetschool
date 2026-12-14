using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using CommunityToolkit.Mvvm.Input;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using Pencil2.App.Absences;
using Pencil2.App.Common;
using Pencil2.App.Common.Errors;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Common.Session;
using Pencil2.App.Grades;
using Pencil2.App.ImportCenter;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Services.Pilot;
using Pencil2.App.Shell;
using Pencil2.App.Startup;
using Pencil2.App.Students;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.App.Tests.TestSupport;
using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Data;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Students;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Infrastructure.Data;
using Pencil2.UI.Theming;
using Xunit;
using AppLoginRequest = Pencil2.App.Startup.LoginRequest;
using ContractsLoginRequest = Pencil2.Contracts.LoginRequest;

namespace Pencil2.App.Tests.Pilot;

public sealed class ServerPilotIntegrationTests
{
    [Fact]
    public void HolidayCalendarIncludesBothEndsAndReplacesPreviousDates()
    {
        PilotHolidayProvider holidays = new();
        var start = new DateOnly(2026, 12, 31);
        holidays.ReplaceFromCalendar([
            new(1, "Break", start, start.AddDays(2), null),
            new(2, "Overlap", start.AddDays(1), start.AddDays(2), null),
            new(3, "Reversed", start.AddDays(5), start.AddDays(4), null),
        ]);
        holidays.MarkHoliday(start.AddDays(7));

        Assert.Equal([start, start.AddDays(1), start.AddDays(2), start.AddDays(5), start.AddDays(7)],
            holidays.GetHolidays().Order());
        holidays.ReplaceFromCalendar(null);
        Assert.Empty(holidays.GetHolidays());
    }

    [Fact]
    public void CorrectionPreparationContractRequiresReasonMember()
    {
        const string json = """
                            {
                              "operationName": "absences.historical-correct",
                              "schoolYear": "2025/2026",
                              "cycleCode": "qualifiant",
                              "capabilityName": "AbsencesWrite",
                              "entityType": "AbsenceDay",
                              "entityId": "42:2025-11-05"
                            }
                            """;

        Assert.Throws<JsonException>(
            () => JsonSerializer.Deserialize<CorrectionPrepareRequest>(json));
    }

    private static readonly DateTimeOffset FixedNow = new(2026, 12, 8, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task AbsenceAnalyticsUsesAllBreakdownsFromTheActiveServerScope()
    {
        StubPilotClient client = new();
        Uri server = new("https://staging.example.test/");
        PilotSessionState session = new(
            new ServerPilotOptions(Enabled: true, BaseUrl: server.AbsoluteUri),
            new SessionContext(),
            _ => client);
        await session.LoginAsync(server, "admin", "Pass123!");
        session.SyncDestination(CycleCodes.Collegial, "2026/2027");
        PilotDailyAbsencesGateway daily = new(session, new PilotIdempotentOperationRunner(), new PilotHolidayProvider());
        PilotAbsenceRepository repository = new(session, daily);

        AbsenceAnalyticsDto analytics = await repository.GetAnalyticsAsync("2026/2027", CycleCodes.Collegial);

        Assert.Equal(4.0, analytics.Stats.TotalHours);
        Assert.Equal(new SectionAbsenceDto("1AC-1", 4, 1), Assert.Single(analytics.Stats.BySection));
        Assert.Equal(new MonthAbsenceDto("2026-12", 4), Assert.Single(analytics.Stats.ByMonth));
        Assert.Equal("M001", Assert.Single(analytics.Stats.TopAbsentees).StudentCode);
        Assert.Equal(4.0, Assert.Single(analytics.StudentAbsenceHours));
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    public async Task RosterPreviewUsesExistingBootstrapImportPermissions(
        bool permitsImportPage, bool grantsImportWrite, bool expectedAccess)
    {
        StubPilotClient stub = new()
        {
            Role = Roles.Directeur,
            BootstrapOverride = new SettingsBootstrapResponse(
                CycleCodes.Collegial, Roles.Directeur, 1, null, null, null, null,
                permitsImportPage ? ["students-list", "settings-imports"] : ["students-list"],
                grantsImportWrite ? [Capability.ImportWrite.Name] : []),
        };
        Uri server = new("https://staging.example.test/");
        PilotSessionState session = new(
            new ServerPilotOptions(Enabled: true, BaseUrl: server.AbsoluteUri),
            new SessionContext(),
            _ => stub);
        await session.LoginAsync(server, "principal", "Pass123!");
        await session.RefreshBootstrapAsync();
        PageRegistry registry = new(new PilotPageAccessStore(session));
        await registry.LoadOverridesAsync();

        Assert.Equal(expectedAccess, registry.CanAccess(Roles.Directeur, "students-roster-preview"));
        Assert.False(new PilotModuleAvailability(FakeModuleAvailability.AllAvailable()).IsPageAvailable("settings-imports"));
    }

    [Fact]
    public async Task SwitchingTheSchoolYearCancelsAndDiscardsAPendingRosterPreview()
    {
        StubPilotClient stub = new() { Role = Roles.Directeur };
        SessionContext actor = new();
        Uri server = new("https://staging.example.test/");
        PilotSessionState pilot = new(new ServerPilotOptions(Enabled: true, BaseUrl: server.AbsoluteUri), actor, _ => stub);
        await pilot.LoginAsync(server, "principal", "Pass123!");
        FakeTimeProvider clock = new(FixedNow);
        AppSession session = new(actor, clock: clock, pilotSession: pilot);
        await session.InitializeAfterLoginAsync();
        PendingRosterPreview client = new();
        using PilotMassarRosterPreviewViewModel viewModel = new(
            client, pilot, new RecordingErrorSink(), destinationCoordinator: session,
            filePicker: () => "roster.xlsx", openRead: _ => new MemoryStream([1]));
        viewModel.ChooseFileCommand.Execute(null);
        IAsyncRelayCommand preview = Assert.IsAssignableFrom<IAsyncRelayCommand>(viewModel.PreviewCommand);
        Task review = preview.ExecuteAsync(null);
        Assert.True(viewModel.IsBusy);

        DestinationSwitchOutcome outcome = await session.SwitchDestinationAsync(
            new SessionDestination("2025/2026", CycleCodes.Collegial), _ => Task.FromResult(true));
        Assert.Equal(DestinationSwitchStatus.Applied, outcome.Status);
        Assert.True(client.Cancellation.IsCancellationRequested);
        client.Response.SetResult(new MassarRosterStagedPreviewResponse(
            "preview", "upload", "roster.xlsx", null, CycleCodes.Collegial, "2026/2027", "massar-roster", "review",
            1, 1, 0, 0, false, false, [], [], new MassarRosterPreviewScope(1, ["1AC-1"], [])));
        await review.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Null(viewModel.Review);
        Assert.Null(viewModel.FailureMessage);
        Assert.False(viewModel.IsBusy);
    }

    private sealed class PendingRosterPreview : IPilotMassarRosterPreviewClient
    {
        public CancellationToken Cancellation { get; private set; }
        public TaskCompletionSource<MassarRosterStagedPreviewResponse> Response { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<MassarRosterStagedPreviewResponse> PreviewAsync(
            Stream content, string fileName, PilotMassarRosterPreviewScope scope, CancellationToken ct = default)
        {
            Cancellation = ct;
            return Response.Task;
        }
    }

    [Theory]
    [InlineData("https://staging.school.ma", false, true, "https://staging.school.ma/", "")]
    [InlineData("https://staging.school.ma/api", false, true, "https://staging.school.ma/api/", "")]
    [InlineData("https://user:password@staging.school.ma/", false, false, null, "Pilot.ServerUrlInvalid")]
    [InlineData("http://staging.school.ma", false, false, null, "Pilot.ServerUrlHttpsRequired")]
    [InlineData("http://127.0.0.1:5000", false, false, null, "Pilot.ServerUrlHttpsRequired")]
    [InlineData("http://localhost:5000", true, true, "http://localhost:5000/", "")]
    [InlineData("", false, false, null, "Pilot.ServerUrlRequired")]
    [InlineData("not a url", false, false, null, "Pilot.ServerUrlInvalid")]
    public void TryValidateBaseUrlEnforcesHttpsWithExplicitLoopbackOptIn(
        string rawUrl,
        bool allowLoopbackHttp,
        bool expectedValid,
        string? expectedUri,
        string expectedErrorKey)
    {
        bool ok = ServerPilotOptions.TryValidateBaseUrl(
            rawUrl,
            allowLoopbackHttp,
            out Uri? parsed,
            out string errorKey);

        Assert.Equal(expectedValid, ok);
        Assert.Equal(expectedErrorKey, errorKey);
        if (expectedValid)
        {
            Assert.NotNull(parsed);
            Assert.Equal(expectedUri, parsed!.AbsoluteUri);
        }
        else
        {
            Assert.Null(parsed);
        }
    }

    [Fact]
    public void AppHostFactoryInPilotModeBindsPilotAdaptersWithoutTouchingSqlite()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "pencil2-pilot-host-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        string dbPath = Path.Combine(tempDir, "never-created.db");
        try
        {
            using IHost host = AppHostFactory.Create([
                $"--DbPath={dbPath}",
                "--Encryption:Enabled=false",
                "--ServerPilot:Enabled=true",
                "--ServerPilot:BaseUrl=https://staging.example.test",
            ]);

            ServerPilotOptions options = host.Services.GetRequiredService<ServerPilotOptions>();
            Assert.True(options.Enabled);
            Assert.Equal("https://staging.example.test", options.BaseUrl);

            PilotSessionState sessionState = host.Services.GetRequiredService<PilotSessionState>();
            Assert.True(sessionState.IsPilotMode);

            Assert.IsType<PilotSchoolCalendar>(host.Services.GetRequiredService<ISchoolCalendar>());
            Assert.IsType<PilotHolidayProvider>(host.Services.GetRequiredService<IHolidayProvider>());
            Assert.IsType<PilotPageAccessStore>(host.Services.GetRequiredService<IPageAccessStore>());
            Assert.IsType<PilotSchoolIdentityStore>(host.Services.GetRequiredService<ISchoolIdentityStore>());
            Assert.IsType<PilotModuleAvailability>(host.Services.GetRequiredService<IModuleAvailability>());
            Assert.IsType<PilotDailyAbsencesGateway>(host.Services.GetRequiredService<IPilotDailyAbsencesGateway>());
            Assert.IsType<InMemoryStudentListFilterStore>(host.Services.GetRequiredService<IStudentListFilterStore>());
            Assert.IsType<PilotGradeSheetOverviewGateway>(host.Services.GetRequiredService<IGradeSheetOverviewClient>());
            using GradeSheetOverviewViewModel gradeSheet = Assert.IsType<GradeSheetOverviewViewModel>(
                PageViewModelFactory.Create(host.Services, typeof(GradeSheetOverviewViewModel)));
            Assert.True(gradeSheet.IsReadOnly);
            using var users = Assert.IsType<Pencil2.App.Settings.UsersAdminViewModel>(
                PageViewModelFactory.Create(host.Services, typeof(Pencil2.App.Settings.UsersAdminViewModel)));
            Assert.True(users.CanEdit);
            Assert.True(users.CreateCommand.CanExecute(null));
            using var rules = Assert.IsType<Pencil2.App.StageRules.StageRulesViewModel>(
                PageViewModelFactory.Create(host.Services, typeof(Pencil2.App.StageRules.StageRulesViewModel)));
            Assert.NotNull(rules.AgePolicy);
            Assert.True(rules.CanUseAgePolicy);

            // Fail-closed SQLite guard: attempting to open a local DbContext in server mode must throw immediately.
            IDbContextFactory<Pencil2DbContext> dbFactory = host.Services.GetRequiredService<IDbContextFactory<Pencil2DbContext>>();
            Assert.Throws<InvalidOperationException>(() => dbFactory.CreateDbContext());

            using IServiceScope scope = host.Services.CreateScope();
            Assert.IsType<PilotStudentRepository>(scope.ServiceProvider.GetRequiredService<IStudentRepository>());
            Assert.IsType<PilotStudentManagementGateway>(scope.ServiceProvider.GetRequiredService<IPilotStudentManagementGateway>());
            Assert.IsType<PilotStudentMovementCorrectionStore>(scope.ServiceProvider.GetRequiredService<Pencil2.Application.Students.IStudentMovementCorrectionStore>());
            Assert.IsType<PilotStudentFileCorrectionStore>(scope.ServiceProvider.GetRequiredService<Pencil2.Application.Students.IStudentFileCorrectionStore>());
            Assert.IsType<PilotImportCenterGateway>(scope.ServiceProvider.GetRequiredService<IImportCenterPilotGateway>());
            Assert.IsType<PilotTimetableRedistributionGateway>(scope.ServiceProvider.GetRequiredService<IPilotTimetableRedistributionGateway>());
            Assert.IsType<PilotCompensationService>(scope.ServiceProvider.GetRequiredService<Pencil2.Application.Staff.ICompensationService>());
            Assert.IsType<PilotDailyReportService>(scope.ServiceProvider.GetRequiredService<Pencil2.Application.Staff.IDailyReportService>());
            Assert.IsType<PilotTeacherPerformanceService>(scope.ServiceProvider.GetRequiredService<Pencil2.Application.Staff.ITeacherPerformanceService>());
            Assert.IsType<PilotWorkCertificatesGateway>(scope.ServiceProvider.GetRequiredService<IPilotWorkCertificatesGateway>());
            Assert.IsType<PilotStaffMinutesGateway>(scope.ServiceProvider.GetRequiredService<IPilotStaffMinutesGateway>());
            Assert.IsType<PilotAbsenceRepository>(scope.ServiceProvider.GetRequiredService<IAbsenceRepository>());
            Assert.IsType<PilotAbsenceCorrectionStore>(scope.ServiceProvider.GetRequiredService<IAbsenceCorrectionStore>());
            Assert.IsType<PilotPassThroughUnitOfWork>(scope.ServiceProvider.GetRequiredService<IUnitOfWork>());

            // Every single server-supported page in PilotModuleAvailability.PilotPages (except timetable aliases)
            // must construct cleanly via DI without touching or creating SQLite.
            HashSet<string> timetableAliases = new(StringComparer.OrdinalIgnoreCase)
            {
                "timetable-teachers", "timetable-students", "timetable-rooms",
            };
            foreach (string pageId in PilotModuleAvailability.PilotPages)
            {
                if (timetableAliases.Contains(pageId))
                {
                    continue;
                }

                PageViewEntry entry = Assert.IsType<PageViewEntry>(PageRegistrations.Find(pageId));
                object vm = PageViewModelFactory.Create(host.Services, entry.ViewModelType);
                Assert.IsType(entry.ViewModelType, vm);
                if (vm is IDisposable disposable)
                {
                    disposable.Dispose();
                }
            }

            Assert.False(File.Exists(dbPath));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void AppHostFactoryDefaultsToServerModeWithDataDirAndNeverCreatesSqliteDb()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "pencil2-server-default-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            using IHost host = AppHostFactory.Create([$"--DataDir={tempDir}"]);

            Pencil2Options appOptions = host.Services.GetRequiredService<Pencil2Options>();
            Assert.Equal(Path.GetFullPath(tempDir), Path.GetFullPath(appOptions.DataDir));

            ServerPilotOptions options = host.Services.GetRequiredService<ServerPilotOptions>();
            Assert.True(options.Enabled);
            Assert.True(host.Services.GetRequiredService<PilotSessionState>().IsPilotMode);
            Assert.IsType<PilotModuleAvailability>(host.Services.GetRequiredService<IModuleAvailability>());
            Assert.False(File.Exists(Path.Combine(tempDir, "pencil2.db")));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task Pencil2HttpPilotClientSendsScopeHeadersObservesConfigVersionAndReadsCalendarAndBootstrap()
    {
        JsonSerializerOptions json = new(JsonSerializerDefaults.Web);
        List<HttpRequestMessage> captured = [];
        List<string> headerSnapshots = [];

        using StubHttpMessageHandler handler = new(request =>
        {
            captured.Add(request);
            string cycle = request.Headers.TryGetValues(Pencil2HttpHeaders.CycleCode, out IEnumerable<string>? c)
                ? string.Join(",", c)
                : "";
            string year = request.Headers.TryGetValues(Pencil2HttpHeaders.SchoolYear, out IEnumerable<string>? y)
                ? string.Join(",", y)
                : "";
            string opId = request.Headers.TryGetValues(Pencil2HttpHeaders.OperationId, out IEnumerable<string>? o)
                ? string.Join(",", o)
                : "";
            headerSnapshots.Add($"{request.Method} {request.RequestUri!.AbsolutePath} cycle={cycle} year={year} op={opId}");

            HttpResponseMessage resp = request.RequestUri.AbsolutePath switch
            {
                "/pencil2/api/v1/calendar/years" => JsonResponse(new CalendarYearsOverviewResponse(
                    "C",
                    "2026/2027",
                    7,
                    [
                        new SchoolYearSummaryDto(
                            "2026/2027",
                            "active",
                            true,
                            new DateOnly(2026, 9, 1),
                            new DateOnly(2027, 7, 10)),
                    ],
                    [
                        new CalendarHolidayDto(
                            1,
                            "المسيرة الخضراء",
                            new DateOnly(2026, 11, 6),
                            new DateOnly(2026, 11, 6),
                            "2026/2027"),
                    ]),
                    json),
                "/pencil2/api/v1/settings/bootstrap" => JsonResponse(new SettingsBootstrapResponse(
                    "C",
                    Roles.Directeur,
                    7,
                    "ثانوية الأمل",
                    "أكاديمية الرباط",
                    "مديرية الصخيرات",
                    "12345X",
                    ["students-list", "absence-daily", "absence-analytics"],
                    ["AbsencesWrite", "YearReopen"]),
                    json),
                _ => throw new InvalidOperationException($"Unexpected path: {request.RequestUri.AbsolutePath}"),
            };
            resp.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.ConfigVersion, "12");
            return resp;
        });

        using HttpClient httpClient = new(handler)
        {
            BaseAddress = new Uri("https://staging.example.test/pencil2/"),
        };
        Pencil2HttpPilotClient client = new(httpClient)
        {
            SessionToken = "tok-abc",
            ActiveCycleCode = "C",
            SelectedSchoolYear = "2026/2027",
            AppVersion = "0.1.0",
        };
        List<long> configVersions = [];
        client.ConfigVersionChanged += v => configVersions.Add(v);

        CalendarYearsOverviewResponse calendar = await client.GetCalendarYearsAsync();
        SettingsBootstrapResponse bootstrap = await client.GetSettingsBootstrapAsync();

        Assert.Equal("2026/2027", calendar.ActiveSchoolYear);
        Assert.Single(calendar.Years);
        Assert.Single(calendar.Holidays);
        Assert.Equal("ثانوية الأمل", bootstrap.SchoolName);
        Assert.Equal(7, bootstrap.ConfigVersion);
        Assert.Equal([12L], configVersions);
        Assert.Contains("GET /pencil2/api/v1/calendar/years cycle=C year=2026/2027 op=", headerSnapshots);
        Assert.Contains("GET /pencil2/api/v1/settings/bootstrap cycle=C year=2026/2027 op=", headerSnapshots);
        Assert.All(captured, req =>
        {
            Assert.True(req.Headers.TryGetValues(Pencil2HttpHeaders.SessionToken, out IEnumerable<string>? tokens));
            Assert.Equal("tok-abc", tokens!.Single());
            Assert.True(req.Headers.Contains(Pencil2HttpHeaders.AppVersion));
        });
    }

    [Fact]
    public async Task LoginViewModelPilotLoginValidatesHttpsSignsInRemembersOnlyUrlAndUserAndMapsErrors()
    {
        StubPilotClient stub = new();
        SessionContext sessionContext = new();
        PilotSessionState pilotState = new(
            new ServerPilotOptions(Enabled: true, BaseUrl: "https://staging.example.test"),
            sessionContext,
            _ => stub);

        string tempDir = Path.Combine(Path.GetTempPath(), "pencil2-pilot-login-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        string rememberedPath = Path.Combine(tempDir, "pilot-login.json");
        RememberedPilotLogin remembered = new(rememberedPath);
        LoginService dummyLocalLogin = CreateDummyLocalLoginService();

        try
        {
            ResxLocalizer localizer = new();
            WpfMessageService messages = new(localizer);
            CommandErrorSink sink = new(messages, localizer);

            LoginViewModel vm = new(dummyLocalLogin, null, sink, pilotState, remembered, localizer)
            {
                ServerUrl = "http://staging.example.test",
                Username = "admin",
            };

            // Reject non-HTTPS server URL before sending request
            bool insecureOk = await vm.LoginAsync(new AppLoginRequest("Secret123!", RememberMe: true));
            Assert.False(insecureOk);
            Assert.Equal(localizer.GetString("Pilot.ServerUrlHttpsRequired"), vm.ErrorMessage);
            Assert.Equal(0, stub.LoginCallCount);

            // Handle PASSWORD_CHANGE_REQUIRED handoff cleanly via PasswordChangeRequired event
            vm.ServerUrl = "https://staging.example.test";
            bool passwordChangePrompted = false;
            vm.PasswordChangeRequired += () => passwordChangePrompted = true;
            stub.LoginExceptionFactory = () => new Pencil2ApiException(
                HttpStatusCode.Forbidden,
                LoginService.PasswordChangeRequiredCode,
                "Password change required.");
            bool tempPassOk = await vm.LoginAsync(new AppLoginRequest("TempPass123!", RememberMe: false));
            Assert.False(tempPassOk);
            Assert.True(passwordChangePrompted);
            Assert.Null(vm.ErrorMessage);

            // Successful HTTPS login
            stub.LoginExceptionFactory = null;
            bool succeeded = false;
            vm.LoginSucceeded += () => succeeded = true;

            bool ok = await vm.LoginAsync(new AppLoginRequest("Secret123!", RememberMe: true));
            Assert.True(ok);
            Assert.True(succeeded);
            Assert.Null(vm.ErrorMessage);
            Assert.NotNull(sessionContext.Current);
            Assert.Equal("admin", sessionContext.Current!.Name);

            string rawSaved = File.ReadAllText(rememberedPath);
            Assert.Contains("https://staging.example.test/", rawSaved);
            Assert.Contains("admin", rawSaved);
            Assert.DoesNotContain("Secret123!", rawSaved);
            Assert.DoesNotContain(stub.SessionToken!, rawSaved);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task AppSessionAndPilotCalendarInitializeSyncDestinationAndRevertOnSwitchFailure()
    {
        StubPilotClient stub = new() { Role = Roles.Censeur };
        SessionContext sessionContext = new();
        FakeTimeProvider clock = new(FixedNow);
        PilotSessionState pilotState = new(
            new ServerPilotOptions(Enabled: true, BaseUrl: "https://staging.example.test"),
            sessionContext,
            _ => stub);

        await pilotState.LoginAsync(new Uri("https://staging.example.test/"), "coord", "Pass123!");

        PilotHolidayProvider holidays = new();
        PilotSchoolCalendar calendar = new(pilotState, holidays, clock);
        AppSession appSession = new(
            sessionContext,
            studentRepoFactory: null,
            clock: clock,
            calendar: calendar,
            pilotSession: pilotState);

        await appSession.InitializeAfterLoginAsync();

        Assert.Equal(CycleCodes.Collegial, appSession.ActiveCycle);
        Assert.Equal("2026/2027", appSession.ActiveSchoolYear);
        Assert.Equal(CycleCodes.Collegial, stub.ActiveCycleCode);
        Assert.Equal("2026/2027", stub.SelectedSchoolYear);
        Assert.True(holidays.IsHoliday(new DateOnly(2026, 11, 6)));
        Assert.Single(holidays.GetHolidays());
        Assert.Equal(SchoolYearState.Closed, calendar.Snapshot.GetState("2025/2026"));

        // Destination switch updates headers and refreshes calendar
        DestinationSwitchOutcome switched = await appSession.SwitchDestinationAsync(
            new SessionDestination("2025/2026", CycleCodes.Qualifiant),
            static _ => Task.FromResult(true));
        Assert.Equal(DestinationSwitchStatus.Applied, switched.Status);
        Assert.Equal(CycleCodes.Qualifiant, stub.ActiveCycleCode);
        Assert.Equal("2025/2026", stub.SelectedSchoolYear);

        // Cancelled switch preserves published destination and client headers
        DestinationSwitchOutcome cancelled = await appSession.SwitchDestinationAsync(
            new SessionDestination("2026/2027", CycleCodes.Collegial),
            static _ => Task.FromResult(false));
        Assert.Equal(DestinationSwitchStatus.Cancelled, cancelled.Status);
        Assert.Equal(CycleCodes.Qualifiant, stub.ActiveCycleCode);
        Assert.Equal("2025/2026", stub.SelectedSchoolYear);

        // Unauthorized cycle rejected without mutating client headers
        DestinationSwitchOutcome unauthorized = await appSession.SwitchDestinationAsync(
            new SessionDestination("2026/2027", "unsupported"),
            static _ => Task.FromResult(true));
        Assert.Equal(DestinationSwitchStatus.Rejected, unauthorized.Status);
        Assert.Equal(CycleCodes.Qualifiant, stub.ActiveCycleCode);
        Assert.Equal("2025/2026", stub.SelectedSchoolYear);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ShellAndNavigationRestrictUnsupportedPagesAllowLogoutAndHandleSessionExpiry(bool newServer)
    {
        string[] linkedPages =
        [
            "settings-school", "settings-defaults", "grades-continuous-assessment-marks", "periodic-grade-sheets",
            "grades-results", "exam-paper-tracking", "absence-weekly", "absence-students", "students-arrivals",
            "students-departures", "school-file-request", "school-file-send", "inspectors", "settings-users", "students-access-codes",
            "settings-imports", "timetable-redistribution", "students-register", "students-movement", "students-status",
            "students-files", "compensation-tracking", "staff-daily-report", "staff-work-certificates", "staff-minutes",
            "tracking-teachers-performance",
        ];
        StubPilotClient stub = new()
        {
            BootstrapOverride = new SettingsBootstrapResponse(
                CycleCodes.Collegial, Roles.Directeur, 1, null, null, null, null, linkedPages, [])
            {
                SupportedPages = newServer ? linkedPages : [],
            },
        };
        SessionContext sessionContext = new();
        FakeTimeProvider clock = new(FixedNow);
        PilotSessionState pilotState = new(
            new ServerPilotOptions(Enabled: true, BaseUrl: "https://staging.example.test"),
            sessionContext,
            _ => stub);

        await pilotState.LoginAsync(new Uri("https://staging.example.test/"), "admin", "Pass123!");
        PilotHolidayProvider holidays = new();
        PilotSchoolCalendar calendar = new(pilotState, holidays, clock);
        AppSession appSession = new(
            sessionContext,
            clock: clock,
            calendar: calendar,
            pilotSession: pilotState);
        await appSession.InitializeAfterLoginAsync();

        PilotModuleAvailability availability = new(FakeModuleAvailability.AllAvailable(), pilotState);
        PageRegistry registry = new();
        ResxLocalizer localizer = new();
        WpfMessageService messages = new(localizer);
        CommandErrorSink sink = new(messages, localizer);
        RecordingNavigationService nav = new(messages, localizer, registry, availability, appSession);
        PageRegistrations.RegisterFactories(nav, _ => new object());
        string settingsPath = Path.Combine(Path.GetTempPath(), "pencil2-theme-" + Guid.NewGuid().ToString("N") + ".json");
        ThemeManager themes = new(settingsPath);

        using ShellViewModel shell = new(
            registry,
            nav,
            messages,
            themes,
            localizer,
            sink,
            availability,
            cycles: appSession,
            schoolYears: appSession,
            role: Roles.Directeur,
            timeProvider: clock,
            destinationCoordinator: appSession,
            pilotSession: pilotState,
            schoolCalendar: calendar,
            appSession: appSession);

        await shell.LoadCyclesAsync();
        await shell.LoadSchoolYearsAsync();
        await shell.NavigateHomeAsync();

        Assert.True(shell.IsPilotMode);
        Assert.False(shell.IsLocalMode);
        Assert.False(shell.CanBackup);
        Assert.True(shell.CanLogout);
        Assert.Equal("2026/2027", shell.SelectedSchoolYear);
        Assert.Equal("index", nav.LastNavigatedPageId);

        string[] visiblePageIds = shell.Groups
            .SelectMany(g => g.Items)
            .Select(i => i.PageId)
            .ToArray();
        string[] removedStudentPages = ["students-register", "students-status", "students-files"];
        Assert.Equal(
            newServer ? linkedPages.Except(removedStudentPages).Order().ToArray() : [],
            visiblePageIds.Intersect(linkedPages).Order().ToArray());
        Assert.Equal(
            [
                "index", "students-list", "absence-daily", "absence-correspondence", "absence-analytics",
                "teachers-list", "staff-attendance", "timetable",
                "grades-sheets", "class-council", "students-orientation",
            ],
            visiblePageIds.Except(linkedPages));

        // Direct navigation to an unsupported local page is blocked even if requested directly
        nav.RealNavigation.RegisterFactory("exams-proctors", () => new object());
        bool allowedUnsupported = await nav.RealNavigation.NavigateAsync("exams-proctors");
        Assert.False(allowedUnsupported);
        Assert.Null(nav.RealNavigation.CurrentPageId);
        nav.RealNavigation.RegisterFactory("settings-imports", () => new object());
        Assert.Equal(newServer, await nav.RealNavigation.NavigateAsync("settings-imports"));
        nav.RealNavigation.RegisterFactory("settings-school", () => new object());
        Assert.Equal(newServer, await nav.RealNavigation.NavigateAsync("settings-school"));
        nav.RealNavigation.RegisterFactory("student-profile-prototype", () => new object());
        Assert.True(await nav.RealNavigation.NavigateAsync("student-profile-prototype",
            new Pencil2.App.StudentProfile.StudentProfileRequest("M42")));
        nav.RealNavigation.RegisterFactory("students-list", () => new object());
        Assert.True(await nav.RealNavigation.NavigateAsync("students-list"));
        object? firstSessionPage = nav.RealNavigation.CurrentViewModel;

        // Logout revokes token on server and clears session
        bool logoutRaised = false;
        shell.LogoutCompleted += () => logoutRaised = true;
        await shell.LogoutCommand.ExecuteAsync(null);

        Assert.True(logoutRaised);
        Assert.Equal(1, stub.LogoutCallCount);
        Assert.Null(sessionContext.Current);
        Assert.False(pilotState.IsAuthenticated);
        nav.RealNavigation.ResetSession();
        Assert.Null(nav.RealNavigation.CurrentViewModel);
        Assert.Null(nav.RealNavigation.CurrentPageId);
        Assert.False(nav.RealNavigation.CanGoBack);

        // Re-authenticate, then simulate server 401 expiry
        await pilotState.LoginAsync(new Uri("https://staging.example.test/"), "admin", "Pass123!");
        await appSession.InitializeAfterLoginAsync();
        Assert.True(await nav.RealNavigation.NavigateAsync("students-list"));
        Assert.NotSame(firstSessionPage, nav.RealNavigation.CurrentViewModel);
        TaskCompletionSource expiredHandled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        shell.LogoutCompleted += () => expiredHandled.TrySetResult();
        stub.MeExceptionFactory = () => new Pencil2ApiException(
            HttpStatusCode.Unauthorized,
            "UNAUTHENTICATED",
            "Session expired.");
        await Assert.ThrowsAsync<Pencil2ApiException>(() => pilotState.RefreshMeAsync());
        await expiredHandled.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task StudentsListViewModelInPilotModeLoadsServerRosterAndRestrictsLocalMutations()
    {
        StubPilotClient stub = new();
        SessionContext sessionContext = new();
        PilotSessionState pilotState = new(
            new ServerPilotOptions(Enabled: true, BaseUrl: "https://staging.example.test"),
            sessionContext,
            _ => stub);
        await pilotState.LoginAsync(new Uri("https://staging.example.test/"), "admin", "Pass123!");

        PilotHolidayProvider holidays = new();
        PilotSchoolCalendar calendar = new(pilotState, holidays, new FakeTimeProvider(FixedNow));
        AppSession appSession = new(
            sessionContext,
            clock: new FakeTimeProvider(FixedNow),
            calendar: calendar,
            pilotSession: pilotState);
        await appSession.InitializeAfterLoginAsync();

        PilotStudentRepository repo = new(pilotState);
        PilotSectionLevelProvider sectionLevels = new();
        PilotStudentListPageStore pageStore = new(pilotState, repo);
        PilotNoOpAgeRiskQueryService ageRisk = new();
        StudentQueryService studentQueries = new(repo, appSession);
        StudentCommandService studentCommands = new(
            repo,
            appSession,
            new PilotPassThroughUnitOfWork(),
            clock: new FakeTimeProvider(FixedNow));
        StudentListQueryService listQuery = new(repo, appSession, sectionLevels, pageStore, ageRisk);

        ResxLocalizer localizer = new();
        WpfMessageService messages = new(localizer);
        CommandErrorSink sink = new(messages, localizer);
        InMemoryStudentListFilterStore filterStore = new();
        FakePrinter printer = new();
        FakePrompts prompts = new();
        PilotPageAccessStore pageAccess = new(pilotState);
        PilotSchoolIdentityStore identityStore = new(pilotState, () => appSession.ActiveSchoolYear);

        using StudentsListViewModel vm = new(
            studentQueries,
            studentCommands,
            appSession,
            prompts,
            sink,
            listQuery,
            () => throw new InvalidOperationException("Profile should be disabled in pilot mode"),
            filterStore,
            printer,
            yearProvider: appSession,
            timeProvider: new FakeTimeProvider(FixedNow),
            identityStore: identityStore,
            messages: messages,
            ageRisk: ageRisk,
            localizer: localizer,
            databaseLifecycle: new DatabaseLifecycle(),
            pilotSession: pilotState);

        vm.SchoolYear = "2026/2027";
        await vm.LoadAsync();

        Assert.True(vm.IsPilotMode);
        Assert.Equal(2, vm.Total);
        Assert.Equal(2, vm.Rows.Count);
        Assert.Contains(vm.Rows, r => r.Student.FullName == "سلمى العلمي");
        Assert.False(vm.OpenProfileCommand.CanExecute(vm.Rows[0]));
        Assert.False(vm.OpenImportCommand.CanExecute(null));
        Assert.False(vm.ArchiveSelectedCommand.CanExecute(vm.Rows[0]));
        Assert.False(vm.DeleteCommand.CanExecute(vm.Rows[0]));
        Assert.Null(vm.ArchiveBrowser);

        // Direct repository/store write fails closed cleanly
        BusinessRuleException writeEx = await Assert.ThrowsAsync<BusinessRuleException>(
            () => repo.SoftDeleteByIdAsync(1, CycleCodes.Collegial));
        Assert.Equal("PILOT_WRITE_NOT_SUPPORTED", writeEx.Code);
        IReadOnlyDictionary<string, IReadOnlyList<string>> overrides = await pageAccess.GetAllAsync();
        Assert.Equal([Roles.Directeur], overrides["students-list"]);
        Assert.Empty(overrides["settings-imports"]);
        BusinessRuleException identityWriteEx = await Assert.ThrowsAsync<BusinessRuleException>(
            () => identityStore.SaveAsync(SchoolIdentity.Defaults));
        Assert.Equal("PILOT_WRITE_NOT_SUPPORTED", identityWriteEx.Code);
    }

    [Fact]
    public async Task DailyAbsencesViewModelUsesSingleRoundTripScreenAndIdempotentSaveRetries()
    {
        StubPilotClient stub = new();
        SessionContext sessionContext = new();
        FakeTimeProvider clock = new(FixedNow);
        PilotSessionState pilotState = new(
            new ServerPilotOptions(Enabled: true, BaseUrl: "https://staging.example.test"),
            sessionContext,
            _ => stub);
        await pilotState.LoginAsync(new Uri("https://staging.example.test/"), "admin", "Pass123!");

        PilotHolidayProvider holidays = new();
        PilotSchoolCalendar calendar = new(pilotState, holidays, clock);
        AppSession appSession = new(
            sessionContext,
            clock: clock,
            calendar: calendar,
            pilotSession: pilotState);
        await appSession.InitializeAfterLoginAsync();

        List<string> issuedIds = [];
        int seq = 0;
        PilotIdempotentOperationRunner runner = new(
            maxTransientRetries: 1,
            retryDelay: TimeSpan.Zero,
            clock: clock,
            newOperationId: () =>
            {
                string id = $"op-{++seq}";
                issuedIds.Add(id);
                return id;
            });
        PilotDailyAbsencesGateway gateway = new(pilotState, runner, holidays);
        PilotAbsenceRepository absenceRepo = new(pilotState, gateway);
        PilotStudentRepository studentRepo = new(pilotState);
        PilotAbsenceCorrectionStore correctionStore = new(pilotState, runner);
        PilotPassThroughUnitOfWork uow = new();
        AcademicWriteGuard guard = new(
            appSession,
            () => new PilotSchoolYearCalendarSnapshot(
                pilotState.CalendarOverview?.Years ?? [],
                pilotState.CalendarOverview?.ActiveSchoolYear,
                clock),
            clock);
        AbsenceService absenceService = new(
            absenceRepo,
            new PilotAbsenceStudentResolver(studentRepo),
            uow,
            appSession,
            clock,
            holidays,
            guard,
            correctionStore);

        ResxLocalizer localizer = new();
        WpfMessageService messages = new(localizer);
        CommandErrorSink sink = new(messages, localizer);
        using DailyAbsencesViewModel vm = new(
            absenceService,
            sink,
            studentRepo,
            appSession,
            timetableQuery: null,
            cycleCode: CycleCodes.Collegial,
            timeProvider: clock,
            guard: guard,
            messages: messages,
            correctionSession: appSession,
            corrections: new CorrectionExecution(appSession, clock),
            localizer: localizer,
            pilotGateway: gateway,
            pilotSession: pilotState);

        vm.SchoolYear = "2026/2027";
        await vm.LoadFiltersAsync();
        Assert.Contains("1AC", vm.Levels);
        vm.SelectedLevel = "1AC";
        vm.SelectedSection = "1AC-1";
        vm.Date = new DateOnly(2026, 12, 8);
        await vm.RefreshCommand.ExecuteAsync(null);

        Assert.Equal(2, vm.Students.Count);
        DailyAbsenceStudentRow salma = vm.Students.Single(s => s.StudentCode == "M001");
        Assert.True(salma.Slots.Single(s => s.SlotKey == "8-9").IsChecked);

        // Inject a transient 503 on first save attempt; runner retries once with the exact same X-Operation-Id
        stub.RemainingSave503Failures = 1;
        salma.Slots.Single(s => s.SlotKey == "9-10").IsChecked = true;
        await vm.SaveCommand.ExecuteAsync(null);

        Assert.Equal(2, stub.SavedOperationIds.Count);
        Assert.Equal(stub.SavedOperationIds[0], stub.SavedOperationIds[1]);
        Assert.Equal(["op-1"], issuedIds);

        // Mutating payload afterwards generates a new X-Operation-Id
        salma.Slots.Single(s => s.SlotKey == "10-11").IsChecked = true;
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal(3, stub.SavedOperationIds.Count);
        Assert.NotEqual(stub.SavedOperationIds[1], stub.SavedOperationIds[2]);
        Assert.Equal(["op-1", "op-2"], issuedIds);

        // Holiday screen response clears roster and sets localized holiday validation error
        stub.ReturnHolidayScreen = true;
        vm.Date = new DateOnly(2026, 12, 7);
        await vm.RefreshCommand.ExecuteAsync(null);
        Assert.Empty(vm.Students);
        Assert.Equal(localizer.GetString("Errors.HOLIDAY"), vm.DateValidationError);
        Assert.False(vm.CanSave);
    }

    [Fact]
    public async Task ConfirmedHistoricalCorrectionLoadsSnapshotAndExecutesPreparePlusCorrect()
    {
        StubPilotClient stub = new();
        SessionContext sessionContext = new();
        FakeTimeProvider clock = new(FixedNow);
        PilotSessionState pilotState = new(
            new ServerPilotOptions(Enabled: true, BaseUrl: "https://staging.example.test"),
            sessionContext,
            _ => stub);
        await pilotState.LoginAsync(new Uri("https://staging.example.test/"), "admin", "Pass123!");

        PilotHolidayProvider holidays = new();
        PilotSchoolCalendar calendar = new(pilotState, holidays, clock);
        AppSession appSession = new(
            sessionContext,
            clock: clock,
            calendar: calendar,
            pilotSession: pilotState);
        await appSession.InitializeAfterLoginAsync();
        await appSession.SwitchDestinationAsync(
            new SessionDestination("2025/2026", CycleCodes.Collegial),
            static _ => Task.FromResult(true));

        int generatedOperationIds = 0;
        PilotIdempotentOperationRunner runner = new(
            maxTransientRetries: 1,
            retryDelay: TimeSpan.Zero,
            clock: clock,
            newOperationId: () => $"hist-op-{++generatedOperationIds}");

        AbsenceDayCorrectionState dayState = new(
            Id: 55,
            StudentId: 1,
            StudentCode: "M001",
            AbsenceDate: new DateOnly(2026, 2, 10),
            IsFullDay: false,
            Slots: "8-9",
            Hours: 1,
            AbsenceType: AbsenceType.Unjustified,
            Reason: null,
            Source: "daily",
            SchoolYear: "2025/2026",
            CycleCode: CycleCodes.Collegial,
            DeletedAt: null,
            CreatedAt: FixedNow.UtcDateTime);
        string stateHash = AbsenceCorrection.Fingerprint(dayState, [dayState], [dayState], []);
        stub.HistoricalSnapshot = new HistoricalAbsenceSnapshotDto(1, "M001", "سلمى العلمي", "1AC-1",
            "2025/2026", CycleCodes.Collegial, dayState.AbsenceDate,
            new HistoricalAbsenceDayStateDto(dayState.Id, dayState.StudentId, dayState.AbsenceDate,
                dayState.IsFullDay, dayState.Slots, dayState.Hours, AbsenceTypeText.Unjustified,
                dayState.Reason, dayState.Source, dayState.CreatedAt), [], [], stateHash);
        PilotAbsenceCorrectionStore bridgedStore = new(pilotState, runner);

        AcademicWriteGuard correctionGuard = new(
            appSession,
            () => new PilotSchoolYearCalendarSnapshot(
                pilotState.CalendarOverview?.Years ?? [],
                pilotState.CalendarOverview?.ActiveSchoolYear,
                clock),
            clock);
        AbsenceService service = new(
            new PilotAbsenceRepository(pilotState, new PilotDailyAbsencesGateway(pilotState, runner, holidays)),
            new PilotAbsenceStudentResolver(new PilotStudentRepository(pilotState)),
            new PilotPassThroughUnitOfWork(),
            appSession,
            clock,
            holidays,
            correctionGuard,
            bridgedStore);

        AbsenceCorrectionSnapshot? snapshot = await service.GetHistoricalCorrectionSnapshotAsync(
            1, "2025/2026", dayState.AbsenceDate);
        Assert.NotNull(snapshot);
        Assert.Equal(dayState, snapshot.Day);
        Assert.Equal(stateHash, snapshot.StateHash);

        CorrectionExecution execution = new(appSession, clock);
        AbsenceCorrectionRequest request = AbsenceCorrection.CreateRequest(
            snapshot,
            new AbsenceDayCorrectionProposal(false, "8-9,9-10", 2, AbsenceType.Justified, "شهادة طبية"))
            with { Reason = "تبرير الغياب بشهادة طبية" };

        stub.RemainingHistoricalTransportFailures = 2;
        await Assert.ThrowsAsync<HttpRequestException>(() => bridgedStore.CorrectAsync(request));

        using PendingCorrection pending = execution.Prepare(AbsenceCorrection.For(request));
        using ConfirmedCorrection confirmed = pending.Confirm("تبرير الغياب بشهادة طبية");
        await confirmed.ExecuteAsync(ct => service.CorrectHistoricalDayAsync(request, ct));

        Assert.NotNull(stub.LastPrepareRequest);
        Assert.Equal(request.Reason, stub.LastPrepareRequest!.Reason);
        Assert.Equal(1, stub.PrepareCallCount);
        Assert.Equal(1, generatedOperationIds);
        Assert.Equal(3, stub.HistoricalCorrectCallCount);
        Assert.NotNull(stub.LastHistoricalCorrectRequest);
        Assert.Equal("hist-op-1", stub.LastHistoricalOperationId);
        Assert.Equal("M001", stub.LastHistoricalCorrectRequest!.StudentCode);
        Assert.Equal("8-9,9-10", stub.LastHistoricalCorrectRequest.ProposedDay!.Slots);
        Assert.Equal("conf-token-1", stub.LastHistoricalCorrectRequest.ConfirmedCorrection.Token);
        Assert.Equal(request.Reason, stub.LastHistoricalCorrectRequest.ConfirmedCorrection.Reason);
    }

    [Fact]
    public void ErrorClassifierAndPresenterClassifyNetworkTimeoutAndApiErrorsCleanly()
    {
        ResxLocalizer localizer = new();

        ErrorClassification conn = ErrorClassifier.Classify(new HttpRequestException("raw host unreachable"));
        Assert.Equal(ErrorKind.Known, conn.Kind);
        Assert.Equal(KnownFailureKeys.ServerConnectionFailed, conn.MessageKey);
        UserError connErr = ErrorPresenter.Present(new HttpRequestException("raw host"), localizer, Serilog.Log.Logger, () => "E1");
        Assert.Contains(localizer.GetString(KnownFailureKeys.ServerConnectionFailed), connErr.Message);
        Assert.DoesNotContain("raw host", connErr.Message);

        ErrorClassification timeout = ErrorClassifier.Classify(
            new TaskCanceledException("timeout", new TimeoutException("timed out")));
        Assert.Equal(ErrorKind.Known, timeout.Kind);
        Assert.Equal(KnownFailureKeys.ServerTimeout, timeout.MessageKey);

        ErrorClassification canceled = ErrorClassifier.Classify(new TaskCanceledException("user canceled"));
        Assert.Equal(ErrorKind.Cancelled, canceled.Kind);

        ErrorClassification inFlight = ErrorClassifier.Classify(
            new Pencil2ApiException(HttpStatusCode.Conflict, "OPERATION_IN_FLIGHT", "In flight"));
        Assert.Equal(ErrorKind.Expected, inFlight.Kind);
        Assert.Equal("Errors.OPERATION_IN_FLIGHT", inFlight.MessageKey);

        ErrorClassification busy = ErrorClassifier.Classify(
            new Pencil2ApiException(HttpStatusCode.ServiceUnavailable, "DB_BUSY", "Busy"));
        Assert.Equal(ErrorKind.Known, busy.Kind);
        Assert.Equal(KnownFailureKeys.DatabaseBusy, busy.MessageKey);

        ErrorClassification forbidden = ErrorClassifier.Classify(
            new Pencil2ApiException(HttpStatusCode.Forbidden, "PERMISSION_DENIED", "Forbidden"));
        Assert.Equal(ErrorKind.Expected, forbidden.Kind);
        Assert.Equal("Errors.PERMISSION_DENIED", forbidden.MessageKey);
    }

    [Fact]
    public async Task IdempotentOperationRunnerPreservesOnExhaustedRetriesAndClearsOnPayloadMismatchOrPermanent4xx()
    {
        int seq = 0;
        PilotIdempotentOperationRunner runner = new(
            maxTransientRetries: 1,
            retryDelay: TimeSpan.Zero,
            clock: new FakeTimeProvider(FixedNow),
            newOperationId: () => $"idemp-{++seq}");

        List<string> seenOps = [];
        // Exhaust automatic transient retries -> same OperationId retained for manual retry
        await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            runner.ExecuteAsync<string, int>(
                "absences.daily-save",
                CycleCodes.Collegial,
                "2026/2027",
                "payload-A",
                (opId, _) =>
                {
                    seenOps.Add(opId);
                    throw new Pencil2ApiException(HttpStatusCode.Conflict, "OPERATION_IN_FLIGHT", "Busy");
                }));
        Assert.Equal(["idemp-1", "idemp-1"], seenOps);

        // Manual retry succeeds using preserved idemp-1, then clears slot
        int ok = await runner.ExecuteAsync<string, int>(
            "absences.daily-save",
            CycleCodes.Collegial,
            "2026/2027",
            "payload-A",
            (opId, _) =>
            {
                seenOps.Add(opId);
                return Task.FromResult(42);
            });
        Assert.Equal(42, ok);
        Assert.Equal(["idemp-1", "idemp-1", "idemp-1"], seenOps);

        // Permanent 422 failure clears immediately -> next call gets new OperationId
        await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            runner.ExecuteAsync<string, int>(
                "absences.daily-save",
                CycleCodes.Collegial,
                "2026/2027",
                "payload-A",
                (opId, _) =>
                {
                    seenOps.Add(opId);
                    throw new Pencil2ApiException(HttpStatusCode.UnprocessableEntity, "VALIDATION_FAILED", "Bad");
                }));

        // OPERATION_ID_PAYLOAD_MISMATCH also clears -> next call gets fresh OperationId
        await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            runner.ExecuteAsync<string, int>(
                "absences.daily-save",
                CycleCodes.Collegial,
                "2026/2027",
                "payload-A",
                (opId, _) =>
                {
                    seenOps.Add(opId);
                    throw new Pencil2ApiException(HttpStatusCode.Conflict, "OPERATION_ID_PAYLOAD_MISMATCH", "Mismatch");
                }));

        await runner.ExecuteAsync<string, int>(
            "absences.daily-save",
            CycleCodes.Collegial,
            "2026/2027",
            "payload-A",
            (opId, _) =>
            {
                seenOps.Add(opId);
                return Task.FromResult(1);
            });
        Assert.Equal(["idemp-1", "idemp-1", "idemp-1", "idemp-2", "idemp-3", "idemp-4"], seenOps);
    }

    private static HttpResponseMessage JsonResponse<T>(T value, JsonSerializerOptions options) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(value, options), Encoding.UTF8, "application/json"),
        };

    private static LoginService CreateDummyLocalLoginService() =>
        new(
            new StubPasswordHasher(),
            new NoOpCredentialStore(),
            new SessionContext(),
            new FakeTimeProvider(FixedNow));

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
        public long LastObservedConfigVersion { get; private set; } = 1;
#pragma warning disable CS0067
        public event Action<long>? ConfigVersionChanged;
#pragma warning restore CS0067

        public int LoginCallCount { get; private set; }
        public int LogoutCallCount { get; private set; }
        public int RemainingSave503Failures { get; set; }
        public int RemainingHistoricalTransportFailures { get; set; }
        public int PrepareCallCount { get; private set; }
        public int HistoricalCorrectCallCount { get; private set; }
        public string Role { get; set; } = Roles.Directeur;
        public bool ReturnHolidayScreen { get; set; }
        public Func<Exception>? LoginExceptionFactory { get; set; }
        public Func<Exception>? MeExceptionFactory { get; set; }
        public List<string?> SavedOperationIds { get; } = [];
        public HistoricalAbsenceSnapshotDto? HistoricalSnapshot { get; set; }
        public CorrectionPrepareRequest? LastPrepareRequest { get; private set; }
        public HistoricalAbsenceCorrectRequest? LastHistoricalCorrectRequest { get; private set; }
        public string? LastHistoricalOperationId { get; private set; }

        private static readonly IReadOnlyList<StudentListItemDto> Roster =
        [
            new(1, "M001", "سلمى العلمي", "1AC-1", "1AC", "active", CycleCodes.Collegial, "2026/2027"),
            new(2, "M002", "يوسف بنعلي", "1AC-1", "1AC", "active", CycleCodes.Collegial, "2026/2027"),
        ];

        public Task<HealthStatusResponse> GetHealthAsync(CancellationToken ct = default) =>
            Task.FromResult(new HealthStatusResponse("Healthy", "PostgreSql", FixedNow, 1));

        public Task<LoginResponse> LoginAsync(ContractsLoginRequest request, CancellationToken ct = default)
        {
            LoginCallCount++;
            if (LoginExceptionFactory is not null)
            {
                throw LoginExceptionFactory();
            }

            SessionToken = "tok-live-123";
            SessionInfoDto session = new(
                1,
                request.UserName,
                $"{request.UserName}@school.ma",
                Role,
                MustChangePassword: false,
                [CycleCodes.Collegial, CycleCodes.Qualifiant],
                "2026/2027",
                ConfigVersion: 1);
            return Task.FromResult(new LoginResponse(SessionToken, DateTimeOffset.UtcNow.AddHours(8), session));
        }

        public Task LogoutAsync(CancellationToken ct = default)
        {
            LogoutCallCount++;
            SessionToken = null;
            return Task.CompletedTask;
        }

        public Task<SessionInfoDto> GetMeAsync(CancellationToken ct = default)
        {
            if (MeExceptionFactory is not null)
            {
                throw MeExceptionFactory();
            }

            return Task.FromResult(new SessionInfoDto(
                1,
                "admin",
                "admin@school.ma",
                Role,
                MustChangePassword: false,
                [CycleCodes.Collegial, CycleCodes.Qualifiant],
                "2026/2027",
                ConfigVersion: 1));
        }

        public Task<StudentListResponse> ListStudentsAsync(StudentListRequest request, CancellationToken ct = default) =>
            Task.FromResult(new StudentListResponse(Roster, Roster.Count, request.Page, request.PageSize));

        public Task<StudentSearchResponse> SearchStudentsAsync(StudentSearchRequest request, CancellationToken ct = default)
        {
            string q = request.Query ?? string.Empty;
            List<StudentListItemDto> matches = Roster
                .Where(s => s.FullName.Contains(q, StringComparison.OrdinalIgnoreCase)
                    || s.Code.Contains(q, StringComparison.OrdinalIgnoreCase))
                .ToList();
            return Task.FromResult(new StudentSearchResponse(matches));
        }

        public Task<DailyAbsencesScreenResponse> GetDailyAbsencesScreenAsync(
            string schoolYear, string section, DateOnly absenceDate, CancellationToken ct = default)
        {
            if (ReturnHolidayScreen)
            {
                return Task.FromResult(new DailyAbsencesScreenResponse(
                    schoolYear,
                    ActiveCycleCode ?? "C",
                    section,
                    absenceDate,
                    IsHoliday: true,
                    HolidayName: "المسيرة الخضراء",
                    Students: [],
                    AbsenceDays: [],
                    SessionStatuses: []));
            }

            return Task.FromResult(new DailyAbsencesScreenResponse(
                schoolYear,
                ActiveCycleCode ?? CycleCodes.Collegial,
                section,
                absenceDate,
                IsHoliday: false,
                HolidayName: null,
                Students:
                [
                    new(1, "M001", "سلمى العلمي", section, "active"),
                    new(2, "M002", "يوسف بنعلي", section, "active"),
                ],
                AbsenceDays:
                [
                    new("M001", "unjustified", 1, false, "8-9", null, null),
                ],
                SessionStatuses:
                [
                    new("8-9", "completed"),
                ]));
        }

        public Task<SaveDailyAbsencesResponse> SaveDailyAbsencesAsync(
            SaveDailyAbsencesRequest request, string? operationId = null, CancellationToken ct = default)
        {
            SavedOperationIds.Add(operationId);
            if (RemainingSave503Failures > 0)
            {
                RemainingSave503Failures--;
                throw new Pencil2ApiException(HttpStatusCode.ServiceUnavailable, "DB_BUSY", "Transient DB busy");
            }

            return Task.FromResult(new SaveDailyAbsencesResponse(
                request.DayRows.Count,
                operationId ?? "op",
                ConfigVersion: 1));
        }

        public Task<HistoricalAbsenceSnapshotDto> GetHistoricalAbsenceSnapshotAsync(
            long studentId, string schoolYear, DateOnly absenceDate, CancellationToken ct = default) =>
            HistoricalSnapshot is { } snapshot && snapshot.StudentId == studentId
                && snapshot.SchoolYear == schoolYear && snapshot.AbsenceDate == absenceDate
                ? Task.FromResult(snapshot)
                : Task.FromException<HistoricalAbsenceSnapshotDto>(new Pencil2ApiException(HttpStatusCode.NotFound,
                    "ABSENCE_CORRECTION_STUDENT_NOT_FOUND", "Student not found."));

        public Task<HistoricalAbsenceCorrectResponse> CorrectHistoricalAbsenceAsync(
            HistoricalAbsenceCorrectRequest request, string? operationId = null, CancellationToken ct = default)
        {
            HistoricalCorrectCallCount++;
            LastHistoricalCorrectRequest = request;
            LastHistoricalOperationId = operationId;
            if (RemainingHistoricalTransportFailures > 0)
            {
                RemainingHistoricalTransportFailures--;
                throw new HttpRequestException("Historical correction response was lost.");
            }

            return Task.FromResult(new HistoricalAbsenceCorrectResponse(operationId ?? "hist-op", ConfigVersion: 2));
        }

        public Task<AbsenceAnalyticsResponse> GetAbsenceAnalyticsAsync(string schoolYear, CancellationToken ct = default) =>
            Task.FromResult(new AbsenceAnalyticsResponse(1, 4, 1, [4])
            {
                Details = new AbsenceAnalyticsDetailsDto(
                    [new("1AC-1", 4, 1)],
                    [new("2026-12", 4)],
                    [new(1, "M001", "سلمى العلمي", "1AC-1", 4)]),
            });

        public Task<CorrectionPrepareResponse> PrepareCorrectionAsync(
            CorrectionPrepareRequest request, CancellationToken ct = default)
        {
            PrepareCallCount++;
            LastPrepareRequest = request;
            return Task.FromResult(new CorrectionPrepareResponse("conf-token-1", FixedNow.AddMinutes(5)));
        }

        public Task<CalendarYearsOverviewResponse> GetCalendarYearsAsync(CancellationToken ct = default) =>
            Task.FromResult(new CalendarYearsOverviewResponse(
                ActiveCycleCode ?? CycleCodes.Collegial,
                "2026/2027",
                ConfigVersion: 1,
                [
                    new SchoolYearSummaryDto(
                        "2026/2027",
                        "active",
                        true,
                        new DateOnly(2026, 9, 1),
                        new DateOnly(2027, 7, 10)),
                    new SchoolYearSummaryDto(
                        "2025/2026",
                        "closed",
                        false,
                        new DateOnly(2025, 9, 1),
                        new DateOnly(2026, 7, 10)),
                ],
                [
                    new CalendarHolidayDto(
                        1,
                        "المسيرة الخضراء",
                        new DateOnly(2026, 11, 6),
                        new DateOnly(2026, 11, 6),
                        "2026/2027"),
                ]));

        public SettingsBootstrapResponse? BootstrapOverride { get; init; }

        public Task<SettingsBootstrapResponse> GetSettingsBootstrapAsync(CancellationToken ct = default) =>
            Task.FromResult(BootstrapOverride ?? new SettingsBootstrapResponse(
                ActiveCycleCode ?? CycleCodes.Collegial,
                Roles.Directeur,
                ConfigVersion: 1,
                "ثانوية الأمل",
                "أكاديمية الرباط",
                "مديرية الصخيرات",
                "12345X",
                ["students-list", "absence-daily", "absence-analytics"],
                ["AbsencesWrite", "YearReopen"]));
    }

    private sealed class RecordingNavigationService : INavigationService
    {
        private readonly Dictionary<string, Func<object>> _factories = new(StringComparer.OrdinalIgnoreCase);

        public RecordingNavigationService(
            IMessageService messages,
            ILocalizer localizer,
            PageRegistry registry,
            IModuleAvailability availability,
            IActorProvider actorProvider)
        {
            RealNavigation = new NavigationService(messages, localizer, registry, availability, actorProvider);
        }

        public NavigationService RealNavigation { get; }
        public object? CurrentViewModel => null;
        public string? CurrentPageId => LastNavigatedPageId;
        public string? LastNavigatedPageId { get; private set; }
        public IReadOnlyCollection<string> RegisteredPageIds => _factories.Keys;
        public event EventHandler<string>? Navigated;

        public void RegisterFactory(string pageId, Func<object> viewModelFactory) =>
            _factories[pageId] = viewModelFactory;

        public Task<bool> CanLeaveAsync(CancellationToken ct = default) => Task.FromResult(true);

        public Task<bool> NavigateAsync(string pageId, CancellationToken ct = default)
        {
            LastNavigatedPageId = pageId;
            Navigated?.Invoke(this, pageId);
            return Task.FromResult(true);
        }
    }

    private sealed class FakePrinter : IStudentListPrintService
    {
        public Task PrintAsync(StudentListPrintRequest request, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed class FakePrompts : IUserPrompts
    {
        public Task<bool> ConfirmAsync(string title, string message, CancellationToken ct = default) => Task.FromResult(false);
        public void Toast(string message, bool isError = false) { }
    }

    private sealed class StubPasswordHasher : IPasswordHasher
    {
        public string Hash(string password) => "stub:" + password;
        public bool Verify(string password, string? storedHash) => false;
        public bool NeedsRehash(string? storedHash) => false;
    }

    private sealed class NoOpCredentialStore : IUserCredentialStore
    {
        public Task<IReadOnlyList<UserCredential>> FindByNameAsync(string userName, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<UserCredential>>([]);
        public Task<UserCredential?> FindByIdAsync(long userId, CancellationToken ct = default) => Task.FromResult<UserCredential?>(null);
        public Task<LockoutPolicy.AttemptRecord?> GetAttemptsAsync(long userId, CancellationToken ct = default) => Task.FromResult<LockoutPolicy.AttemptRecord?>(null);
        public Task SaveAttemptsAsync(long userId, LockoutPolicy.AttemptRecord? record, CancellationToken ct = default) => Task.CompletedTask;
        public Task<LockoutPolicy.AttemptRecord> RegisterFailedAttemptAsync(long userId, long nowMs, CancellationToken ct = default) => Task.FromResult(new LockoutPolicy.AttemptRecord(0, 0, 0));
        public Task UpdatePasswordHashAsync(long userId, string newHash, CancellationToken ct = default) => Task.CompletedTask;
        public Task UpdatePasswordAsync(long userId, string newHash, bool mustChange, CancellationToken ct = default) => Task.CompletedTask;
        public Task TouchLastLoginAsync(long userId, CancellationToken ct = default) => Task.CompletedTask;
    }
}
