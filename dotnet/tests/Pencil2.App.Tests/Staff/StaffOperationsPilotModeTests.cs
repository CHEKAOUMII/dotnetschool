using System.Net;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Time.Testing;
using Pencil2.App.Common;
using Pencil2.App.Common.Documents;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Services;
using Pencil2.App.Services.Pilot;
using Pencil2.App.Staff;
using Pencil2.App.Teachers;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Data;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Staff;
using Pencil2.Application.Teachers;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Staff;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Reporting;
using Xunit;
using AppSchoolYearProvider = Pencil2.App.Common.Session.ISchoolYearProvider;

namespace Pencil2.App.Tests.Staff;

public sealed class StaffOperationsPilotModeTests
{
    private const string Year = "2026/2027";
    private static readonly DateTimeOffset FixedNow = new(2026, 11, 20, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task GatewayEnforcesCycleYearPageGrantAndResponseScopeBeforeCallingClient()
    {
        RecordingPilotClient pilot = new();
        using PilotSessionState session = await OpenSessionAsync(pilot, StaffOperationsClient.CompensationPageId);
        int clientCreations = 0;
        using StaffOperationsPilotGateway gateway = new(
            session,
            new PilotIdempotentOperationRunner(clock: new FakeTimeProvider(FixedNow)),
            _ =>
            {
                clientCreations++;
                return new FakeStaffOperationsClient();
            });

        // Missing cycle -> AuthorizationException(CycleRequired)
        session.SyncDestination(null, Year);
        AuthorizationException cycleEx = await Assert.ThrowsAsync<AuthorizationException>(() =>
            gateway.ExecuteReadAsync(
                Year,
                StaffOperationsClient.CompensationPageId,
                (client, _, y, ct) => client.GetCompensationScreenAsync(y, new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 20), ct: ct),
                r => (r.CycleCode, r.SchoolYear)));
        Assert.Equal(AuthorizationErrorCodes.CycleRequired, cycleEx.Code);
        Assert.Equal(0, clientCreations);

        // Year mismatch -> BusinessRuleException(NonCurrentYear)
        session.SyncDestination(CycleCodes.Collegial, "2025/2026");
        BusinessRuleException yearEx = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            gateway.ExecuteReadAsync(
                Year,
                StaffOperationsClient.CompensationPageId,
                (client, _, y, ct) => client.GetCompensationScreenAsync(y, new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 20), ct: ct),
                r => (r.CycleCode, r.SchoolYear)));
        Assert.Equal(AcademicWriteGuardErrorCodes.NonCurrentYear, yearEx.Code);
        Assert.Equal(0, clientCreations);

        // Page grant missing -> AuthorizationException(Forbidden)
        session.SyncDestination(CycleCodes.Collegial, Year);
        AuthorizationException pageEx = await Assert.ThrowsAsync<AuthorizationException>(() =>
            gateway.ExecuteReadAsync(
                Year,
                StaffOperationsClient.DailyReportPageId,
                (client, _, y, ct) => client.GetDailyReportAsync(y, new DateOnly(2026, 11, 20), ct: ct),
                r => (r.CycleCode, r.SchoolYear)));
        Assert.Equal(AuthorizationErrorCodes.Forbidden, pageEx.Code);
        Assert.Equal(0, clientCreations);

        // Response scope mismatch -> BusinessRuleException(PILOT_SCOPE_MISMATCH)
        FakeStaffOperationsClient mismatchedClient = new()
        {
            CompensationResponse = new CompensationScreenResponse(
                CycleCodes.Qualifiant,
                Year,
                new CompensationFilterOptions([], [], []),
                new CompensationStats(0, 0, 0),
                [],
                [],
                new CompensationPage(0, []),
                new StaffWriteDecisionDto(true, null, null)),
        };
        using StaffOperationsPilotGateway mismatchGateway = new(
            session,
            new PilotIdempotentOperationRunner(clock: new FakeTimeProvider(FixedNow)),
            _ => mismatchedClient);
        BusinessRuleException mismatchEx = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            mismatchGateway.ExecuteReadAsync(
                Year,
                StaffOperationsClient.CompensationPageId,
                (client, _, y, ct) => client.GetCompensationScreenAsync(y, new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 20), ct: ct),
                r => (r.CycleCode, r.SchoolYear)));
        Assert.Equal("PILOT_SCOPE_MISMATCH", mismatchEx.Code);
    }

    [Fact]
    public async Task CompensationViewModelInPilotModeLoadsInSingleRoundTripAndTogglesIdempotently()
    {
        RecordingPilotClient pilot = new();
        using PilotSessionState session = await OpenSessionAsync(pilot, StaffOperationsClient.CompensationPageId);
        FakeTimeProvider clock = new(FixedNow);
        FakeStaffOperationsClient client = new()
        {
            CompensationSeedOutcome = new CompensationSeedOutcome(2, 0),
            CompensationResponse = new CompensationScreenResponse(
                CycleCodes.Collegial,
                Year,
                new CompensationFilterOptions(["1AC-1"], ["رياضيات"], ["أحمد العلمي"]),
                new CompensationStats(1, 1, 0),
                [new CompensationTopItem("أحمد العلمي", 1)],
                [new CompensationTopItem("1AC-1", 1)],
                new CompensationPage(
                    1,
                    [
                        new CompensationRowGroup([
                            new CompensationSession
                            {
                                Id = 44,
                                AbsenceDate = new DateOnly(2026, 11, 18),
                                TeacherId = 7,
                                TeacherName = "أحمد العلمي",
                                Section = "1AC-1",
                                PeriodSlot = "h1",
                                PeriodTime = "08:30-09:30",
                                Subject = "رياضيات",
                                Compensated = false,
                                SchoolYear = Year,
                                CycleCode = CycleCodes.Collegial,
                            },
                        ]),
                    ]),
                new StaffWriteDecisionDto(true, null, null)),
        };
        using StaffOperationsPilotGateway gateway = new(
            session,
            new PilotIdempotentOperationRunner(clock: clock),
            _ => client);
        PilotCompensationService service = new(gateway, clock);

        using CompensationViewModel vm = new(
            service,
            new NoOpCompensationPrinter(),
            new RecordingErrorSink(),
            new ResxLocalizer(),
            new QuietPrompts(),
            TestActorProvider.Admin(),
            new StubSchoolYearProvider(Year),
            clock);

        await vm.ActivateAsync();

        Assert.Single(client.SeedCalls);
        Assert.False(string.IsNullOrWhiteSpace(client.SeedCalls[0].OperationId));
        Assert.Equal(Year, client.SeedCalls[0].Request.SchoolYear);
        Assert.Equal(1, client.CompensationGetCalls);
        Assert.Equal(1, vm.Total);
        CompensationGridRow row = Assert.Single(vm.Rows);
        Assert.Equal("أحمد العلمي", row.TeacherName);
        Assert.False(row.IsDone);
        Assert.NotNull(vm.SeedNotice);

        await ((IAsyncRelayCommand<CompensationGridRow>)vm.ToggleDoneCommand).ExecuteAsync(row);

        Assert.Single(client.ToggleCalls);
        Assert.Equal([44], client.ToggleCalls[0].Request.Ids);
        Assert.True(client.ToggleCalls[0].Request.Done);
        Assert.False(string.IsNullOrWhiteSpace(client.ToggleCalls[0].OperationId));
        Assert.Single(client.SeedCalls);
        Assert.Equal(2, client.CompensationGetCalls);
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict, "YEAR_CLOSED", false)]
    [InlineData(HttpStatusCode.Conflict, "TERM_CLOSED", true)]
    [InlineData(HttpStatusCode.Forbidden, "FORBIDDEN", true)]
    [InlineData(HttpStatusCode.Forbidden, "LICENSE_EXPIRED", true)]
    [InlineData(HttpStatusCode.Forbidden, "SubscriptionReadOnly", true)]
    public async Task CompensationViewModelInPilotModeDegradesToUsableReadOnlyViewingWhenSeedingIsDisallowed(
        HttpStatusCode postStatus,
        string postErrorCode,
        bool serverGetWriteAllowed)
    {
        RecordingPilotClient pilot = new();
        using PilotSessionState session = await OpenSessionAsync(pilot, StaffOperationsClient.CompensationPageId);
        FakeTimeProvider clock = new(FixedNow);
        FakeStaffOperationsClient client = new()
        {
            SeedHandler = (_, _) => throw new Pencil2ApiException(postStatus, postErrorCode, "Read-only refusal"),
            CompensationResponse = new CompensationScreenResponse(
                CycleCodes.Collegial,
                Year,
                new CompensationFilterOptions(["1AC-1"], ["رياضيات"], ["أحمد العلمي"]),
                new CompensationStats(1, 1, 0),
                [new CompensationTopItem("أحمد العلمي", 1)],
                [new CompensationTopItem("1AC-1", 1)],
                new CompensationPage(
                    1,
                    [
                        new CompensationRowGroup([
                            new CompensationSession
                            {
                                Id = 44,
                                AbsenceDate = new DateOnly(2026, 11, 18),
                                TeacherId = 7,
                                TeacherName = "أحمد العلمي",
                                Section = "1AC-1",
                                PeriodSlot = "h1",
                                PeriodTime = "08:30-09:30",
                                Subject = "رياضيات",
                                Compensated = false,
                                SchoolYear = Year,
                                CycleCode = CycleCodes.Collegial,
                            },
                        ]),
                    ]),
                new StaffWriteDecisionDto(
                    serverGetWriteAllowed,
                    serverGetWriteAllowed ? null : postErrorCode,
                    serverGetWriteAllowed ? null : "الموسم الدراسي مغلق.")),
        };
        using StaffOperationsPilotGateway gateway = new(
            session,
            new PilotIdempotentOperationRunner(clock: clock),
            _ => client);
        PilotCompensationService service = new(gateway, clock);

        using CompensationViewModel vm = new(
            service,
            new NoOpCompensationPrinter(),
            new RecordingErrorSink(),
            new ResxLocalizer(),
            new QuietPrompts(),
            TestActorProvider.Admin(),
            new StubSchoolYearProvider(Year),
            clock);

        await vm.ActivateAsync();

        Assert.Single(client.SeedCalls);
        Assert.Equal(1, client.CompensationGetCalls);
        Assert.Null(vm.ErrorMessage);
        Assert.Null(vm.SeedNotice);
        Assert.False(vm.CanWrite);
        Assert.False(string.IsNullOrWhiteSpace(vm.WriteReason));
        Assert.DoesNotContain("Read-only refusal", vm.WriteReason, StringComparison.Ordinal);
        Assert.DoesNotContain("!", vm.WriteReason, StringComparison.Ordinal);
        Assert.True(vm.CanPrint);
        Assert.Single(vm.Rows);
        Assert.False(vm.ToggleDoneCommand.CanExecute(vm.Rows[0]));

        // Subsequent filter query uses read-only GET only and stays read-only
        vm.StatusFilterCode = CompensationViewModel.StatusAll;
        clock.Advance(TimeSpan.FromMilliseconds(CompensationViewModel.DebounceMs + 50));
        await vm.FilterDebouncePending;

        Assert.Single(client.SeedCalls);
        Assert.Equal(2, client.CompensationGetCalls);
        Assert.False(vm.CanWrite);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "UNAUTHENTICATED", false)]
    [InlineData(HttpStatusCode.Forbidden, "PAGE_DENIED", false)]
    [InlineData(HttpStatusCode.Forbidden, "SubscriptionReadOnly", true)]
    public async Task CompensationDoesNotFallBackToGetAfterUnauthorizedOrChangedSession(
        HttpStatusCode status, string errorCode, bool changedSession)
    {
        RecordingPilotClient pilot = new();
        using PilotSessionState session = await OpenSessionAsync(pilot, StaffOperationsClient.CompensationPageId);
        FakeTimeProvider clock = new(FixedNow);
        FakeStaffOperationsClient client = new()
        {
            SeedHandler = (_, _) =>
            {
                if (changedSession)
                {
                    pilot.SessionToken = "next-session";
                }

                throw new Pencil2ApiException(status, errorCode, "Access denied");
            },
        };
        using StaffOperationsPilotGateway gateway = new(
            session,
            new PilotIdempotentOperationRunner(clock: clock),
            _ => client);
        PilotCompensationService service = new(gateway, clock);

        using CompensationViewModel vm = new(
            service,
            new NoOpCompensationPrinter(),
            new RecordingErrorSink(),
            new ResxLocalizer(),
            new QuietPrompts(),
            TestActorProvider.Admin(),
            new StubSchoolYearProvider(Year),
            clock);

        await vm.ActivateAsync();

        Assert.Single(client.SeedCalls);
        Assert.Equal(0, client.CompensationGetCalls);
        Assert.False(string.IsNullOrWhiteSpace(vm.ErrorMessage));
        Assert.Empty(vm.Rows);
    }

    [Fact]
    public async Task DailyReportViewModelInPilotModeLoadsSearchesMentionsInOneCallAndMutatesNotes()
    {
        RecordingPilotClient pilot = new();
        using PilotSessionState session = await OpenSessionAsync(pilot, StaffOperationsClient.DailyReportPageId);
        FakeTimeProvider clock = new(FixedNow);
        DailyReportDto reportDto = new(
            new DateOnly(2026, 11, 20),
            Year,
            CycleCodes.Collegial,
            HasTimetableData: true,
            AbsentTeachers: 1,
            Lates: 0,
            AffectedSections: 1,
            LostHours: 2,
            CompensatedDone: 0,
            CompensatedTotal: 2,
            Absences: [new DailyReportAbsenceRow(7, "أحمد العلمي", "رياضيات", ["08:30-10:30"], "رخصة", ["1AC-1"], "الثانوي الإعدادي")],
            SessionsNeedingCompensation: [new DailyReportSessionRow(new DateOnly(2026, 11, 20), "أحمد العلمي", "1AC-1", "h1", "08:30-09:30", "رياضيات", true)],
            Tardiness: [],
            HoursBySection: [new DailyReportSectionHours("1AC-1", 2, ["أحمد العلمي"])],
            Tags: [new DailyReportTagRow("group-1", "educational_activity", "نشاط تربوي", "10:00", "أولمبياد", "مشاركة @أحمد", ["أحمد العلمي"])],
            CompensationPersistence: DailyReportCompensationPersistence.Seeded(2, 0));
        FakeStaffOperationsClient client = new()
        {
            DailyReportResponse = new DailyReportScreenResponse(
                CycleCodes.Collegial,
                Year,
                reportDto,
                new StaffWriteDecisionDto(true, null, null)),
            MentionsResponse = new DailyReportMentionsResponse(
                CycleCodes.Collegial,
                Year,
                [
                    new MentionCandidate(MentionIndex.Teacher, 7, "أحمد العلمي"),
                    new MentionCandidate(MentionIndex.Section, null, "1AC-1"),
                ]),
        };
        using StaffOperationsPilotGateway gateway = new(
            session,
            new PilotIdempotentOperationRunner(clock: clock),
            _ => client);

        using DailyReportViewModel vm = new(
            new PilotDailyReportService(gateway),
            new PilotTagNoteService(gateway),
            new PilotMentionIndex(gateway),
            new NoOpDailyReportPrinter(),
            new RecordingErrorSink(),
            new ResxLocalizer(),
            new QuietPrompts(),
            TestActorProvider.Admin(),
            clock);

        await vm.ActivateAsync();

        Assert.Equal(1, client.DailyReportGetCalls);
        Assert.Single(vm.Absences);
        Assert.Single(vm.Tags);

        vm.NoteText = "زيارة @أح";
        clock.Advance(TimeSpan.FromMilliseconds(DailyReportViewModel.DebounceMs + 50));
        await vm.MentionDebouncePending;

        Assert.Equal(1, client.MentionsGetCalls);
        Assert.Equal(2, vm.MentionSuggestions.Count);

        vm.NoteTitle = "نشاط جديد";
        vm.NoteText = "تفاصيل النشاط";
        await ((IAsyncRelayCommand)vm.SaveNoteCommand).ExecuteAsync(null);
        Assert.Single(client.SaveNoteCalls);

        await ((IAsyncRelayCommand<DailyReportTagRow>)vm.EditNoteCommand).ExecuteAsync(vm.Tags[0]);
        vm.NoteText = "تعديل الملاحظة";
        await ((IAsyncRelayCommand)vm.SaveNoteCommand).ExecuteAsync(null);
        Assert.Single(client.UpdateNoteCalls);
        Assert.Equal("group-1", client.UpdateNoteCalls[0].NoteKey);

        await ((IAsyncRelayCommand<DailyReportTagRow>)vm.DeleteNoteCommand).ExecuteAsync(vm.Tags[0]);
        Assert.Single(client.DeleteNoteCalls);
        Assert.Equal("group-1", client.DeleteNoteCalls[0].NoteKey);
    }

    [Fact]
    public async Task WorkCertificatesViewModelInPilotModeNeverTouchesLocalRepositories()
    {
        RecordingPilotClient pilot = new();
        using PilotSessionState session = await OpenSessionAsync(pilot, StaffOperationsClient.WorkCertificatesPageId);
        FakeTimeProvider clock = new(FixedNow);
        WorkCertificate issuedCert = new()
        {
            Id = 55,
            SchoolYear = Year,
            Number = 12,
            Language = WorkCertificateLanguage.Arabic,
            IssueDate = new DateOnly(2026, 11, 20),
            TeacherId = 7,
            EmployeeName = "أحمد العلمي",
            Function = "التدريس",
        };
        FakeStaffOperationsClient client = new()
        {
            WorkCertificatesResponse = new WorkCertificatesScreenResponse(
                CycleCodes.Collegial,
                Year,
                [
                    new StaffEmployeeDto(7, Year, "أحمد العلمي", "Ahmed Alami", "P123", "AB123", "M", "أستاذ", "1", "أستاذ التعليم الثانوي", "E001", "teaching_assignment", "الرياضيات", "الرياضيات", null, null, null, true),
                ],
                [],
                12,
                new StaffWriteDecisionDto(true, null, null)),
            IssuedCertificate = issuedCert,
        };
        using StaffOperationsPilotGateway gateway = new(
            session,
            new PilotIdempotentOperationRunner(clock: clock),
            _ => client);

        ThrowingTeacherRepository throwingTeachers = new();
        ThrowingWorkCertificateRepository throwingCerts = new();
        ActorContext principal = new(1, CycleCodes.Collegial, new HashSet<string>(StringComparer.Ordinal) { Roles.Directeur });
        IAcademicWriteGuard guard = new AcademicWriteGuard(new FixedActorProvider(principal), new PermissiveCalendar(), clock);
        WorkCertificateService localService = new(throwingTeachers, throwingCerts, guard, new InlineUnitOfWork());
        FakeMessages messages = new();
        StaffDocumentOutput output = new(
            new FakeDocumentOutput(), new FakeIdentityStore(), messages, clock, new OpenXmlStaffOfficeExporter());

        using WorkCertificatesViewModel vm = new(
            localService,
            new StubSchoolYearProvider(Year),
            output,
            messages,
            new RecordingErrorSink(),
            clock,
            new PilotWorkCertificatesGateway(gateway),
            session);

        await vm.ActivateAsync();

        Assert.Equal(0, throwingTeachers.Calls);
        Assert.Equal(0, throwingCerts.Calls);
        Assert.Equal(1, client.WorkCertificatesGetCalls);
        Assert.Equal("12", vm.Number);
        vm.SelectedEmployee = Assert.Single(vm.Employees);

        await vm.IssueCommand.ExecuteAsync(null);
        Assert.Single(client.IssueCertificateCalls);
        Assert.Equal(0, throwingTeachers.Calls);
        Assert.Equal(0, throwingCerts.Calls);

        // Removing selected certificate routes to server
        client.WorkCertificatesResponse = client.WorkCertificatesResponse with { Certificates = [issuedCert] };
        await vm.RefreshCommand.ExecuteAsync(null);
        vm.SelectedCertificate = Assert.Single(vm.Certificates);
        await vm.DeleteCommand.ExecuteAsync(null);
        Assert.Single(client.RemoveCertificateCalls);
        Assert.Equal([55], client.RemoveCertificateCalls[0].Request.Ids);
        Assert.Equal(0, throwingCerts.Calls);

        // Fail-closed when pilot session is enabled without a gateway
        RecordingErrorSink failClosedErrors = new();
        using WorkCertificatesViewModel missingGatewayVm = new(
            localService,
            new StubSchoolYearProvider(Year),
            output,
            messages,
            failClosedErrors,
            clock,
            pilotGateway: null,
            pilotSession: session);
        await missingGatewayVm.ActivateAsync();
        Assert.NotNull(missingGatewayVm.LoadError);
        Assert.Equal(0, throwingTeachers.Calls);
    }

    [Fact]
    public async Task StaffMinutesViewModelInPilotModeLoadsSavesLayoutAndDisablesEmployeeEditing()
    {
        RecordingPilotClient pilot = new();
        using PilotSessionState session = await OpenSessionAsync(pilot, StaffOperationsClient.StaffMinutesPageId);
        FakeTimeProvider clock = new(FixedNow);
        FakeStaffOperationsClient client = new()
        {
            StaffMinutesResponse = new StaffMinutesScreenResponse(
                CycleCodes.Collegial,
                Year,
                [
                    new StaffEmployeeDto(7, Year, "أحمد العلمي", null, "P123", "AB123", "M", "أستاذ", "1", "أستاذ", "E001", "teaching_assignment", "الرياضيات", "الرياضيات", "الرباط", "0600000000", null, true),
                ],
                new Dictionary<StaffMinutesKind, StaffMinutesLayout?>
                {
                    [StaffMinutesKind.TeachingEntry] = StaffMinutesLayout.DefaultFor(StaffMinutesKind.TeachingEntry),
                    [StaffMinutesKind.AdministrationEntry] = null,
                    [StaffMinutesKind.TeachingExit] = null,
                    [StaffMinutesKind.AdministrationExit] = null,
                },
                new StaffWriteDecisionDto(true, null, null)),
        };
        using StaffOperationsPilotGateway gateway = new(
            session,
            new PilotIdempotentOperationRunner(clock: clock),
            _ => client);

        ThrowingTeacherRepository throwingTeachers = new();
        ThrowingSettingsStore throwingSettings = new();
        ActorContext principal = new(1, CycleCodes.Collegial, new HashSet<string>(StringComparer.Ordinal) { Roles.Directeur });
        FixedActorProvider actorProvider = new(principal);
        IAcademicWriteGuard guard = new AcademicWriteGuard(actorProvider, new PermissiveCalendar(), clock);
        InlineUnitOfWork unit = new();
        StaffMinutesService localMinutes = new(throwingTeachers, throwingSettings, guard, unit);
        TeacherService localTeacherService = new(throwingTeachers, actorProvider, clock, unit, guard);
        FakeMessages messages = new();
        RecordingErrorSink errors = new();
        TeacherEditorViewModel editor = new(localTeacherService, errors, messages, new StubSchoolYearProvider(Year), actorProvider, clock);
        StaffDocumentOutput output = new(
            new FakeDocumentOutput(), new FakeIdentityStore(), messages, clock, new OpenXmlStaffOfficeExporter());

        using StaffMinutesViewModel vm = new(
            localMinutes,
            new StubSchoolYearProvider(Year),
            output,
            guard,
            editor,
            messages,
            errors,
            clock,
            new PilotStaffMinutesGateway(gateway),
            session);

        await vm.ActivateAsync();

        Assert.Equal(0, throwingTeachers.Calls);
        Assert.Equal(0, throwingSettings.Calls);
        Assert.Equal(1, client.StaffMinutesGetCalls);
        Assert.Single(vm.RosterRows);

        vm.ConfigureLayoutCommand.Execute(null);
        vm.BlankAddresses = true;
        await vm.SaveLayoutCommand.ExecuteAsync(null);
        Assert.Single(client.SaveLayoutCalls);
        Assert.True(client.SaveLayoutCalls[0].Request.Layout.BlankAddresses);
        Assert.Equal(0, throwingSettings.Calls);

        // Joining mode must disable employee editing & fail closed without hitting local SQLite TeacherEditor
        vm.SelectedType = vm.MinutesTypes.Single(t => t.Kind == StaffMinutesKind.Joining);
        Assert.False(vm.AddEmployeeCommand.CanExecute(null));
        Assert.False(vm.EditEmployeeCommand.CanExecute(null));
        await vm.AddEmployeeCommand.ExecuteAsync(null);
        Assert.False(vm.IsEditorOpen);
        Assert.Equal(0, throwingTeachers.Calls);
    }

    [Fact]
    public async Task PerformanceViewModelInPilotModeLoadsInSingleRoundTripAndExportsCsv()
    {
        RecordingPilotClient pilot = new();
        using PilotSessionState session = await OpenSessionAsync(pilot, StaffOperationsClient.PerformancePageId);
        FakeTimeProvider clock = new(FixedNow);
        TeacherPerformanceRow row = new(
            "id:7",
            "أحمد العلمي",
            "الرياضيات",
            ["1AC-1"],
            25,
            14.5,
            88.0,
            14.0,
            15.0,
            1.0,
            "ممتاز",
            1,
            1,
            100,
            "تحسّن",
            1.0);
        PerformanceAnalysis analysis = new(
            [row],
            [new PerformanceSectionBar("1AC-1", 14.5)],
            new PerformanceDistribution(5, 10, 6, 3, 1),
            [new PerformanceSemesterCompare("أحمد العلمي", 14.0, 15.0, 1.0)],
            new PerformanceRadar(72.5, 88.0, 80.0, 20.0, 60.0),
            new PerformanceCompSupport(2, 0, 100, "لا شيء معلّق", 1, 2.0, ["1AC-1"], [new PerformanceSectionBar("1AC-1", 2.0)]),
            [],
            []);
        FakeStaffOperationsClient client = new()
        {
            PerformanceResponse = new TeacherPerformanceScreenResponse(
                CycleCodes.Collegial,
                Year,
                ["الرياضيات"],
                ["1", "2"],
                [new PerformanceTeacherOption("id:7", "أحمد العلمي")],
                null,
                null,
                "id:7",
                analysis),
        };
        using StaffOperationsPilotGateway gateway = new(
            session,
            new PilotIdempotentOperationRunner(clock: clock),
            _ => client);
        PilotTeacherPerformanceService service = new(gateway, clock);
        RecordingCsvSink csvSink = new();
        ActorContext principal = new(1, CycleCodes.Collegial, new HashSet<string>(StringComparer.Ordinal) { Roles.Directeur });

        using PerformanceViewModel vm = new(
            service,
            csvSink,
            new NoOpPerformancePrinter(),
            new RecordingErrorSink(),
            new ResxLocalizer(),
            new QuietPrompts(),
            new FixedActorProvider(principal),
            new StubSchoolYearProvider(Year),
            clock);

        await vm.ActivateAsync();

        Assert.Equal(1, client.PerformanceGetCalls);
        Assert.Single(vm.Rows);
        Assert.Equal("أحمد العلمي", vm.Rows[0].TeacherName);
        Assert.Single(vm.SectionPoints);
        Assert.Equal(5, vm.DistributionPoints.Count);

        await ((IAsyncRelayCommand)vm.ExportCsvCommand).ExecuteAsync(null);
        Assert.Equal(2, client.PerformanceGetCalls);
        Assert.Equal("tracking-teachers-performance-2026-11-20.csv", csvSink.LastFileName);
        Assert.Contains("أحمد العلمي", csvSink.LastContent, StringComparison.Ordinal);
    }

    // ── Helpers & test doubles ──

    private static async Task<PilotSessionState> OpenSessionAsync(RecordingPilotClient pilot, params string[] allowedPages)
    {
        pilot.Bootstrap = new SettingsBootstrapResponse(
            CycleCodes.Collegial,
            Roles.Directeur,
            1,
            "المدرسة",
            null,
            null,
            null,
            allowedPages,
            [Capability.StaffWrite.Name]);
        PilotSessionState state = new(
            new ServerPilotOptions(true, "https://school.example/"),
            new SessionContext(),
            _ => pilot);
        await state.LoginAsync(new Uri("https://school.example/"), "principal", "secret");
        await state.RefreshBootstrapAsync();
        state.SyncDestination(CycleCodes.Collegial, Year);
        return state;
    }

    private sealed class FakeStaffOperationsClient : IStaffOperationsClient
    {
        public string? SessionToken { get; set; }
        public string? ActiveCycleCode { get; set; }
        public string? SelectedSchoolYear { get; set; }
        public string AppVersion { get; set; } = "0.1.0";

        public event Action<long>? ConfigVersionChanged
        {
            add { }
            remove { }
        }

        public int CompensationGetCalls { get; private set; }
        public int DailyReportGetCalls { get; private set; }
        public int MentionsGetCalls { get; private set; }
        public int WorkCertificatesGetCalls { get; private set; }
        public int StaffMinutesGetCalls { get; private set; }
        public int PerformanceGetCalls { get; private set; }

        public List<(CompensationSeedRequest Request, string OperationId)> SeedCalls { get; } = [];
        public List<(CompensationToggleRequest Request, string OperationId)> ToggleCalls { get; } = [];
        public List<(DailyReportNoteSaveHttpRequest Request, string OperationId)> SaveNoteCalls { get; } = [];
        public List<(string NoteKey, DailyReportNoteSaveHttpRequest Request, string OperationId)> UpdateNoteCalls { get; } = [];
        public List<(string SchoolYear, string NoteKey, string OperationId)> DeleteNoteCalls { get; } = [];
        public List<(WorkCertificateIssueHttpRequest Request, string OperationId)> IssueCertificateCalls { get; } = [];
        public List<(WorkCertificateRemoveHttpRequest Request, string OperationId)> RemoveCertificateCalls { get; } = [];
        public List<(StaffMinutesSaveLayoutHttpRequest Request, string OperationId)> SaveLayoutCalls { get; } = [];

        public CompensationSeedOutcome CompensationSeedOutcome { get; set; } = new(0, 0);
        public Func<CompensationSeedRequest, string, CompensationSeedResponse>? SeedHandler { get; set; }
        public CompensationScreenResponse? CompensationResponse { get; set; }
        public DailyReportScreenResponse? DailyReportResponse { get; set; }
        public DailyReportMentionsResponse? MentionsResponse { get; set; }
        public WorkCertificatesScreenResponse? WorkCertificatesResponse { get; set; }
        public WorkCertificate? IssuedCertificate { get; set; }
        public StaffMinutesScreenResponse? StaffMinutesResponse { get; set; }
        public TeacherPerformanceScreenResponse? PerformanceResponse { get; set; }

        public Task<CompensationScreenResponse> GetCompensationScreenAsync(
            string schoolYear, DateOnly from, DateOnly through, string? section = null, string? subject = null,
            string? teacherName = null, int? teacherId = null, string? status = null, string? search = null,
            int page = 1, int pageSize = 20, CancellationToken ct = default)
        {
            CompensationGetCalls++;
            return Task.FromResult(CompensationResponse!);
        }

        public Task<CompensationSeedResponse> SeedCompensationAsync(
            CompensationSeedRequest request, string operationId, CancellationToken ct = default)
        {
            SeedCalls.Add((request, operationId));
            if (SeedHandler is not null)
            {
                return Task.FromResult(SeedHandler(request, operationId));
            }

            return Task.FromResult(new CompensationSeedResponse(
                ActiveCycleCode ?? CycleCodes.Collegial,
                request.SchoolYear,
                CompensationSeedOutcome));
        }

        public Task<CompensationToggleResponse> ToggleCompensationAsync(
            CompensationToggleRequest request, string operationId, CancellationToken ct = default)
        {
            ToggleCalls.Add((request, operationId));
            return Task.FromResult(new CompensationToggleResponse(request.Ids.Count, request.Done));
        }

        public Task<DailyReportScreenResponse> GetDailyReportAsync(
            string schoolYear, DateOnly reportDate, bool isAdministrative = false, CancellationToken ct = default)
        {
            DailyReportGetCalls++;
            return Task.FromResult(DailyReportResponse!);
        }

        public Task<DailyReportMentionsResponse> GetDailyReportMentionsAsync(
            string schoolYear, string? query, string? type = null, int? limit = null, CancellationToken ct = default)
        {
            MentionsGetCalls++;
            return Task.FromResult(MentionsResponse!);
        }

        public Task<DailyReportNoteOperationResponse> SaveDailyReportNoteAsync(
            DailyReportNoteSaveHttpRequest request, string operationId, CancellationToken ct = default)
        {
            SaveNoteCalls.Add((request, operationId));
            return Task.FromResult(new DailyReportNoteOperationResponse(true));
        }

        public Task<DailyReportNoteOperationResponse> UpdateDailyReportNoteAsync(
            string noteKey, DailyReportNoteSaveHttpRequest request, string operationId, CancellationToken ct = default)
        {
            UpdateNoteCalls.Add((noteKey, request, operationId));
            return Task.FromResult(new DailyReportNoteOperationResponse(true));
        }

        public Task<DailyReportNoteOperationResponse> DeleteDailyReportNoteAsync(
            string schoolYear, string noteKey, string operationId, CancellationToken ct = default)
        {
            DeleteNoteCalls.Add((schoolYear, noteKey, operationId));
            return Task.FromResult(new DailyReportNoteOperationResponse(true));
        }

        public Task<WorkCertificatesScreenResponse> GetWorkCertificatesScreenAsync(
            string schoolYear, CancellationToken ct = default)
        {
            WorkCertificatesGetCalls++;
            return Task.FromResult(WorkCertificatesResponse!);
        }

        public Task<WorkCertificate> IssueWorkCertificateAsync(
            WorkCertificateIssueHttpRequest request, string operationId, CancellationToken ct = default)
        {
            IssueCertificateCalls.Add((request, operationId));
            return Task.FromResult(IssuedCertificate!);
        }

        public Task<WorkCertificateRemoveResponse> RemoveWorkCertificatesAsync(
            WorkCertificateRemoveHttpRequest request, string operationId, CancellationToken ct = default)
        {
            RemoveCertificateCalls.Add((request, operationId));
            return Task.FromResult(new WorkCertificateRemoveResponse(request.Ids.Count));
        }

        public Task<StaffMinutesScreenResponse> GetStaffMinutesScreenAsync(
            string schoolYear, StaffMinutesKind? kind = null, CancellationToken ct = default)
        {
            StaffMinutesGetCalls++;
            return Task.FromResult(StaffMinutesResponse!);
        }

        public Task<StaffMinutesLayout> SaveStaffMinutesLayoutAsync(
            StaffMinutesSaveLayoutHttpRequest request, string operationId, CancellationToken ct = default)
        {
            SaveLayoutCalls.Add((request, operationId));
            return Task.FromResult(request.Layout);
        }

        public Task<TeacherPerformanceScreenResponse> GetTeacherPerformanceAsync(
            string schoolYear, string? subject = null, string? semester = null, string? teacherKey = null, CancellationToken ct = default)
        {
            PerformanceGetCalls++;
            return Task.FromResult(PerformanceResponse!);
        }
    }

    private sealed class RecordingPilotClient : IPencil2PilotClient
    {
        public string? SessionToken { get; set; }
        public string? ActiveCycleCode { get; set; }
        public string? SelectedSchoolYear { get; set; }
        public string AppVersion { get; set; } = "0.1.0";
        public long LastObservedConfigVersion => 0;
        public SettingsBootstrapResponse? Bootstrap { get; set; }

        public event Action<long>? ConfigVersionChanged
        {
            add { }
            remove { }
        }

        public Task<HealthStatusResponse> GetHealthAsync(CancellationToken ct = default) => throw new NotSupportedException();

        public Task<LoginResponse> LoginAsync(LoginRequest request, CancellationToken ct = default)
        {
            SessionToken = "session-token";
            return Task.FromResult(new LoginResponse(
                "session-token",
                DateTimeOffset.UtcNow.AddHours(1),
                new SessionInfoDto(1, "principal", null, Roles.Directeur, false, [CycleCodes.Collegial], Year, 1)));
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
        public Task<SettingsBootstrapResponse> GetSettingsBootstrapAsync(CancellationToken ct = default) =>
            Task.FromResult(Bootstrap ?? throw new InvalidOperationException("Bootstrap was not arranged."));
    }

    private sealed class ThrowingTeacherRepository : ITeacherRepository
    {
        public int Calls { get; private set; }
        public IReadOnlyList<Teacher> List(string schoolYear, CancellationToken ct = default) { Calls++; throw new InvalidOperationException("SQLite must not be touched in pilot mode."); }
        public IReadOnlyList<Teacher> ListActiveForCycle(string schoolYear, string cycleCode, CancellationToken ct = default) { Calls++; throw new InvalidOperationException("SQLite must not be touched in pilot mode."); }
        public Teacher? Find(int id, CancellationToken ct = default) { Calls++; throw new InvalidOperationException("SQLite must not be touched in pilot mode."); }
        public int Add(Teacher teacher, CancellationToken ct = default) { Calls++; throw new InvalidOperationException("SQLite must not be touched in pilot mode."); }
        public void Update(Teacher teacher, CancellationToken ct = default) { Calls++; throw new InvalidOperationException("SQLite must not be touched in pilot mode."); }
        public void Update(Teacher teacher, DateTime? expectedUpdatedAt, CancellationToken ct = default) { Calls++; throw new InvalidOperationException("SQLite must not be touched in pilot mode."); }
        public void SoftDelete(int id, CancellationToken ct = default) { Calls++; throw new InvalidOperationException("SQLite must not be touched in pilot mode."); }
        public int SoftDeleteByYear(string schoolYear, CancellationToken ct = default) { Calls++; throw new InvalidOperationException("SQLite must not be touched in pilot mode."); }
    }

    private sealed class ThrowingWorkCertificateRepository : IWorkCertificateRepository
    {
        public int Calls { get; private set; }
        public Task<IReadOnlyList<WorkCertificate>> ListAsync(string schoolYear, CancellationToken ct) { Calls++; throw new InvalidOperationException("SQLite must not be touched in pilot mode."); }
        public Task<int> NextNumberAsync(string schoolYear, CancellationToken ct) { Calls++; throw new InvalidOperationException("SQLite must not be touched in pilot mode."); }
        public Task<WorkCertificate> IssueAsync(WorkCertificate certificate, CancellationToken ct) { Calls++; throw new InvalidOperationException("SQLite must not be touched in pilot mode."); }
        public Task RemoveAsync(string schoolYear, IReadOnlyList<int> ids, CancellationToken ct) { Calls++; throw new InvalidOperationException("SQLite must not be touched in pilot mode."); }
    }

    private sealed class ThrowingSettingsStore : ISettingsStore
    {
        public int Calls { get; private set; }
        public Task<string?> GetAsync(string key, CancellationToken ct = default) { Calls++; throw new InvalidOperationException("SQLite must not be touched in pilot mode."); }
        public Task SetAsync(string key, string value, CancellationToken ct = default) { Calls++; throw new InvalidOperationException("SQLite must not be touched in pilot mode."); }
    }

    private sealed class StubSchoolYearProvider(string year) : AppSchoolYearProvider
    {
        private readonly string _initialYear = year;
        public string? ActiveYear { get; set; } = year;
        public event Action<string>? ActiveYearChanged;
        public Task<string?> GetActiveAsync(CancellationToken ct = default) => Task.FromResult(ActiveYear);
        public Task<IReadOnlyList<string>> ListAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<string>>([_initialYear]);
        public Task SetActiveAsync(string schoolYear, CancellationToken ct = default) { ActiveYear = schoolYear; ActiveYearChanged?.Invoke(schoolYear); return Task.CompletedTask; }
    }

    private sealed class FixedActorProvider(ActorContext current) : IActorProvider
    {
        public ActorContext Current { get; } = current;
    }

    private sealed class PermissiveCalendar : ISchoolYearCalendarSnapshot
    {
        public bool IsClosed(string schoolYear) => false;
    }

    private sealed class InlineUnitOfWork : IUnitOfWork
    {
        public Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default) => work(ct);
        public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct = default) => work(ct);
    }

    private sealed class QuietPrompts : IUserPrompts
    {
        public Task<bool> ConfirmAsync(string title, string message, CancellationToken ct = default) => Task.FromResult(true);
        public void Toast(string message, bool isError = false) { }
    }

    private sealed class NoOpCompensationPrinter : ICompensationPrintService
    {
        public Task PrintAsync(CompensationPrintRequest request, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class NoOpDailyReportPrinter : IDailyReportPrintService
    {
        public Task PrintAsync(DailyReportPrintRequest request, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class NoOpPerformancePrinter : IPerformancePrintService
    {
        public Task PrintAsync(PerformancePrintRequest request, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class RecordingCsvSink : ICsvExportSink
    {
        public string? LastFileName { get; private set; }
        public string? LastContent { get; private set; }
        public Task<bool> SaveAsync(string defaultFileName, string content, CancellationToken ct = default)
        {
            LastFileName = defaultFileName;
            LastContent = content;
            return Task.FromResult(true);
        }
    }

    private sealed class FakeDocumentOutput : IDocumentOutputService
    {
        public Task<PreviewAdmission> TryOpenPreviewAsync(PdfPreviewRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(PreviewAdmission.Accepted);
        public Task CloseAsync() => Task.CompletedTask;
    }

    private sealed class FakeIdentityStore : ISchoolIdentityStore
    {
        public Task<SchoolIdentity> GetAsync(CancellationToken ct = default) => Task.FromResult(SchoolIdentity.Defaults);
        public Task SaveAsync(SchoolIdentity identity, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FakeMessages : IMessageService
    {
        public void Toast(string message, MessageSeverity severity = MessageSeverity.Info) { }
        public ILoadingHandle Loading(string message) => throw new NotImplementedException();
        public Task<ConfirmResult> ConfirmAsync(ConfirmRequest request, CancellationToken ct = default) =>
            Task.FromResult(new ConfirmResult(true, null, false));
        public Task<int> ActionAsync(ActionRequest request, CancellationToken ct = default) => Task.FromResult(-1);
        public void ReportValidation(IEnumerable<FieldValidation> issues) { }
        public event EventHandler<(string Message, MessageSeverity Severity)>? ToastRaised { add { } remove { } }
        public event EventHandler<IReadOnlyList<FieldValidation>>? ValidationReported { add { } remove { } }
    }
}
