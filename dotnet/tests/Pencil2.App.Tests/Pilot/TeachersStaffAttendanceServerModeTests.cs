using System.Net;
using System.Text;
using Microsoft.Extensions.Time.Testing;
using Pencil2.App.Common;
using Pencil2.App.Common.Errors;
using Pencil2.App.Services;
using Pencil2.App.Services.Pilot;
using Pencil2.App.Staff;
using Pencil2.App.Teachers;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Application.Staff;
using Pencil2.Application.Teachers;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Staff;
using Pencil2.Domain.Teachers;
using CommunityToolkit.Mvvm.Input;
using Xunit;

namespace Pencil2.App.Tests.Pilot;

public sealed class TeachersStaffAttendanceServerModeTests
{
    private const string Year = "2025/2026";

    [Fact]
    public async Task ScreenClientSendsCycleYearAndSessionHeadersForTeacherAndAttendanceReads()
    {
        StubHandler teachersHandler = new()
        {
            ResponseJson =
                """
                {"cycleCode":"secondary_collegial","schoolYear":"2025/2026","page":2,"pageSize":20,"totalCount":21,"items":[{"id":7,"fullName":"سامية","ppr":"P7","subjectName":"رياضيات","functionName":"مدرس","isActive":true,"assignmentCount":1}]}
                """,
        };
        using TeachersStaffAttendanceScreenClient teachersClient = CreateClient(teachersHandler);
        teachersClient.SessionToken = "token-1";
        teachersClient.ActiveCycleCode = CycleCodes.Collegial;
        teachersClient.SelectedSchoolYear = Year;
        teachersClient.AppVersion = "1.2.3";

        TeachersListPageResponse teachers = await teachersClient.GetTeachersListAsync(Year, "سام", 2, 20);

        Assert.Equal("سامية", teachers.Items[0].FullName);
        Assert.Equal(21, teachers.TotalCount);
        Assert.Contains("/api/v1/teachers/list", teachersHandler.LastRequest!.RequestUri!.AbsolutePath, StringComparison.Ordinal);
        Assert.Contains("search=%D8%B3%D8%A7%D9%85", teachersHandler.LastRequest.RequestUri.Query, StringComparison.Ordinal);
        Assert.Equal("token-1", Header(teachersHandler.LastRequest, Pencil2HttpHeaders.SessionToken));
        Assert.Equal(CycleCodes.Collegial, Header(teachersHandler.LastRequest, Pencil2HttpHeaders.CycleCode));
        Assert.Equal(Year, Header(teachersHandler.LastRequest, Pencil2HttpHeaders.SchoolYear));
        Assert.Equal("1.2.3", Header(teachersHandler.LastRequest, Pencil2HttpHeaders.AppVersion));

        StubHandler attendanceHandler = new()
        {
            ResponseJson =
                """
                {"cycleCode":"secondary_collegial","schoolYear":"2025/2026","date":"2026-03-04","entries":[{"id":4,"teacherId":null,"teacherName":"أحمد","status":"late","reason":"ازدحام","hours":1.5,"notes":null}],"totalTeachers":12,"recordedCount":1}
                """,
        };
        using TeachersStaffAttendanceScreenClient attendanceClient = CreateClient(attendanceHandler);
        attendanceClient.SessionToken = "token-1";
        attendanceClient.ActiveCycleCode = CycleCodes.Collegial;
        attendanceClient.SelectedSchoolYear = Year;

        StaffAttendanceScreenResponse attendance = await attendanceClient.GetStaffAttendanceScreenAsync(
            Year, new DateOnly(2026, 3, 4));

        Assert.Equal("أحمد", attendance.Entries[0].TeacherName);
        Assert.Equal(1.5, attendance.Entries[0].Hours);
        Assert.Contains("/api/v1/staff/attendance-screen", attendanceHandler.LastRequest!.RequestUri!.AbsolutePath, StringComparison.Ordinal);
        Assert.Contains("date=2026-03-04", attendanceHandler.LastRequest.RequestUri.Query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ScreenClientSurfacesForbiddenWithoutTreatingTheBodyAsSuccess()
    {
        StubHandler handler = new()
        {
            Status = HttpStatusCode.Forbidden,
            ResponseJson = """{"code":"FORBIDDEN","message":"no","failureKind":"Authorization"}""",
        };
        using TeachersStaffAttendanceScreenClient client = CreateClient(handler);

        Pencil2ApiException ex = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            client.GetTeachersListAsync(Year, null, 1, 20));

        Assert.Equal(HttpStatusCode.Forbidden, ex.StatusCode);
        Assert.Equal("FORBIDDEN", ex.ErrorCode);
    }

    [Fact]
    public async Task GatewayRefusesMissingCycleYearMismatchAndPageGrantWithoutCallingTheScreen()
    {
        RecordingPilotClient pilot = new();
        using PilotSessionState session = await OpenSessionAsync(pilot, TeachersStaffAttendanceScreenClient.TeachersListPageId);
        int created = 0;
        using TeachersStaffAttendanceScreenGateway gateway = new(session, _ =>
        {
            created++;
            return new RecordingScreenClient();
        });

        session.SyncDestination(null, Year);
        AuthorizationException cycle = await Assert.ThrowsAsync<AuthorizationException>(() =>
            gateway.ListTeachersAsync(Year, null, 1, 20));
        Assert.Equal(AuthorizationErrorCodes.CycleRequired, cycle.Code);
        Assert.Equal(0, created);

        session.SyncDestination(CycleCodes.Collegial, "2024/2025");
        BusinessRuleException year = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            gateway.ListTeachersAsync(Year, null, 1, 20));
        Assert.Equal(AcademicWriteGuardErrorCodes.NonCurrentYear, year.Code);
        Assert.Equal(0, created);

        session.SyncDestination(CycleCodes.Collegial, Year);
        using PilotSessionState denied = await OpenSessionAsync(pilot, "students-list");
        using TeachersStaffAttendanceScreenGateway deniedGateway = new(denied, _ =>
        {
            created++;
            return new RecordingScreenClient();
        });
        AuthorizationException forbidden = await Assert.ThrowsAsync<AuthorizationException>(() =>
            deniedGateway.LoadStaffAttendanceAsync(Year, new DateOnly(2026, 3, 4)));
        Assert.Equal(AuthorizationErrorCodes.Forbidden, forbidden.Code);
        Assert.Equal(0, created);
    }

    [Fact]
    public async Task GatewayRejectsAResponseWhoseCycleDoesNotMatchTheSession()
    {
        RecordingPilotClient pilot = new();
        using PilotSessionState session = await OpenSessionAsync(
            pilot, TeachersStaffAttendanceScreenClient.TeachersListPageId);
        RecordingScreenClient screen = new()
        {
            Teachers = new TeachersListPageResponse("other-cycle", Year, 1, 20, 0, []),
        };
        using TeachersStaffAttendanceScreenGateway gateway = new(session, _ => screen);

        BusinessRuleException mismatch = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            gateway.ListTeachersAsync(Year, null, 1, 20));

        Assert.Equal("PILOT_SCOPE_MISMATCH", mismatch.Code);
        Assert.Equal(CycleCodes.Collegial, screen.ActiveCycleCode);
        Assert.Equal(Year, screen.SelectedSchoolYear);
        Assert.Equal("session-token", screen.SessionToken);
    }

    [Fact]
    public async Task TeachersListServerModeReadsTheFacadeAndDisablesLocalCommands()
    {
        CountingTeacherRepository repository = new();
        FakeScreenGateway gateway = new()
        {
            Teachers = Page(
                new TeacherListItemDto(7, "سامية العلمي", "P7", "رياضيات", "مدرس", true, 2),
                totalCount: 25,
                page: 1),
        };
        using TeachersViewModel vm = CreateTeachers(repository, gateway, serverMode: true);
        vm.SchoolYear = Year;

        await vm.RefreshAsync();

        Assert.Equal(0, repository.ListCalls);
        Assert.Equal("سامية العلمي", Assert.Single(vm.PagedRows).Teacher.FullName);
        Assert.Equal("رياضيات", vm.PagedRows[0].Teacher.SubjectLabel);
        Assert.Equal(25, vm.TotalCount);
        Assert.Equal(2, vm.TotalPages);
        Assert.False(vm.SupportsDetailedTeacherFilters);
        Assert.False(vm.AddTeacherCommand.CanExecute(null));
        Assert.False(vm.OpenImportCommand.CanExecute(null));
        Assert.False(vm.PrintCommand.CanExecute(null));
        Assert.False(vm.PdfPreviewCommand.CanExecute(null));
        Assert.False(vm.OpenRowCommand.CanExecute(vm.PagedRows[0]));
        Assert.False(vm.DeleteSelectedCommand.CanExecute(null));
        Assert.Null(vm.ErrorMessage);

        gateway.Teachers = Page(
            new TeacherListItemDto(8, "يوسف", null, "فيزياء", null, true, 0),
            totalCount: 25,
            page: 2);
        vm.SetPage(2);
        await ((IAsyncRelayCommand)vm.RefreshCommand).ExecutionTask!;

        Assert.Equal(2, gateway.TeacherCalls[1].Page);
        Assert.Equal("يوسف", Assert.Single(vm.PagedRows).Teacher.FullName);
        Assert.Equal(0, repository.ListCalls);
    }

    [Theory]
    [InlineData(false, "سامية العلمي")]
    [InlineData(true, "نادية العلمي")]
    public async Task TeachersListLoadsExistingRecordsUsingAdvertisedTeacherManagement(
        bool supportsManagement, string expectedTeacher)
    {
        RecordingPilotClient pilot = new();
        using PilotSessionState session = await OpenSessionAsync(
            pilot, TeachersStaffAttendanceScreenClient.TeachersListPageId);
        if (supportsManagement)
        {
            pilot.Bootstrap = pilot.Bootstrap! with { SupportsTeacherManagement = true };
            pilot.RawTeachers =
            [
                new Teacher
                {
                    Id = 8, FullName = expectedTeacher, SchoolYear = Year, Gender = "2",
                    SpecialtySubject = "فيزياء", Cadre = "إطار التدريس", Grade = "الدرجة الأولى",
                    Echelon = 6, Source = TeacherQuery.SourceMinistryFile, FunctionTitle = "مدرس",
                },
                new Teacher { Id = 9, FullName = "أحمد", SchoolYear = Year, Gender = "1", Subject = "رياضيات" },
            ];
            await session.RefreshBootstrapAsync();
        }
        TestActorProvider actor = TestActorProvider.Admin();
        TeacherService teachers = new(new PilotTeacherRepository(session, new PilotIdempotentOperationRunner()), actor);
        AffiliationService affiliations = new(new EmptyAffiliations(), actor, new PassThroughUnit());
        FakeScreenGateway gateway = new()
        {
            Teachers = Page(new TeacherListItemDto(7, "سامية العلمي", "P7", "رياضيات", "مدرس", true, 2), 1, 1),
        };
        using TeachersViewModel vm = new(
            teachers, affiliations, new RecordingErrorSink(), actorProvider: actor,
            pilotSession: session, teachersStaffScreen: gateway);
        vm.SchoolYear = Year;

        await vm.RefreshAsync();

        Assert.Null(vm.ErrorMessage);
        Assert.Equal(supportsManagement, vm.SupportsDetailedTeacherFilters);
        if (supportsManagement)
        {
            Assert.Equal(2, vm.TotalCount);
            Assert.Contains(vm.SubjectOptions, option => option.Value == "فيزياء");
            Assert.Contains(vm.CadreOptions, option => option.Value == "إطار التدريس");
            vm.GenderFilter = TeacherQuery.GenderFemale;
            Assert.Equal(expectedTeacher, Assert.Single(vm.PagedRows).Teacher.FullName);
            vm.ClearFilters();
            vm.SubjectFilter = "فيزياء";
            Assert.Equal(expectedTeacher, Assert.Single(vm.PagedRows).Teacher.FullName);
            vm.ClearFilters();
            vm.CadreFilter = "إطار التدريس";
            TeacherListItem teacher = Assert.Single(vm.PagedRows).Teacher;
            Assert.Equal("الدرجة الأولى", teacher.Grade);
            Assert.Equal(6, teacher.Echelon);
            Assert.Equal("الوزارة", teacher.SourceLabel);
        }
        else
        {
            Assert.Equal(expectedTeacher, Assert.Single(vm.PagedRows).Teacher.FullName);
        }
    }

    [Fact]
    public async Task TeachersListServerSearchIsSentToTheFacadeAndFailuresDoNotReadSqlite()
    {
        CountingTeacherRepository repository = new()
        {
            Teachers = [new Teacher { Id = 1, FullName = "محلي", SchoolYear = Year }],
        };
        FakeScreenGateway gateway = new()
        {
            Teachers = Page(new TeacherListItemDto(3, "نادية", null, null, null, true, 0), 1, 1),
        };
        FakeTimeProvider clock = new(new DateTimeOffset(2026, 3, 4, 8, 0, 0, TimeSpan.Zero));
        using TeachersViewModel vm = CreateTeachers(repository, gateway, serverMode: true, clock);
        vm.SchoolYear = Year;
        await vm.RefreshAsync();

        vm.SearchText = "نادية";
        clock.Advance(TimeSpan.FromMilliseconds(TeachersViewModel.SearchDebounceMs));
        await vm.SearchDebouncePending;

        Assert.Equal("نادية", gateway.TeacherCalls[^1].Search);
        Assert.Equal(0, repository.ListCalls);

        gateway.Error = new AuthorizationException(AuthorizationErrorCodes.Forbidden, "ليست لديك صلاحية لتنفيذ هذه العملية.");
        await vm.RefreshAsync();

        Assert.Empty(vm.PagedRows);
        Assert.False(string.IsNullOrWhiteSpace(vm.ErrorMessage));
        Assert.Equal(0, repository.ListCalls);
    }

    [Fact]
    public async Task TeachersListLocalModeStillReadsTheRepositoryWhenAScreenGatewayIsPresent()
    {
        CountingTeacherRepository repository = new()
        {
            Teachers = [new Teacher { Id = 4, FullName = "محلي", SchoolYear = Year, Subject = "عربية" }],
        };
        FakeScreenGateway gateway = new();
        using TeachersViewModel vm = CreateTeachers(repository, gateway, serverMode: false);
        vm.SchoolYear = Year;

        await vm.RefreshAsync();

        Assert.Equal(1, repository.ListCalls);
        Assert.Empty(gateway.TeacherCalls);
        Assert.Equal("محلي", Assert.Single(vm.PagedRows).Teacher.FullName);
        Assert.True(vm.SupportsDetailedTeacherFilters);
        Assert.True(vm.OpenImportCommand.CanExecute(null));
        Assert.True(vm.PrintCommand.CanExecute(null));
    }

    [Fact]
    public async Task StaffAttendanceServerModeMapsOneDayAndDoesNotCallTheLocalService()
    {
        ProbeStaffService service = new();
        FakeScreenGateway gateway = new()
        {
            Attendance = new StaffAttendanceScreenResponse(
                CycleCodes.Collegial,
                Year,
                new DateOnly(2026, 3, 4),
                BuildAttendanceEntries(),
                12,
                22),
        };
        FakeTimeProvider clock = new(new DateTimeOffset(2026, 3, 4, 9, 0, 0, TimeSpan.Zero));
        using StaffAttendanceViewModel vm = CreateStaff(service, gateway, serverMode: true, clock);
        vm.SchoolYear = Year;
        vm.FilterTypeCode = AttendanceTypeCodes.Late;

        await vm.RefreshAsync();

        Assert.Equal(0, service.Calls);
        Assert.Equal(new DateOnly(2026, 3, 4), Assert.Single(gateway.AttendanceCalls).Date);
        Assert.Equal(20, vm.Rows.Count);
        StaffAttendanceGridRow row = vm.Rows[0];
        Assert.Equal("أحمد العلمي", row.TeacherName);
        Assert.Equal(90, row.Record.LateDuration);
        Assert.Equal("ملاحظة", row.Record.Notes);
        Assert.Equal(21, vm.Total);
        Assert.Equal(12, vm.YearTotal);
        Assert.Equal(1, vm.AbsencesThisMonth);
        Assert.Equal(21, vm.LatesThisMonth);
        Assert.Equal("غيابات اليوم", vm.AbsencesStatLabel);
        Assert.Equal("أساتذة السلك", vm.YearTotalStatLabel);
        Assert.False(vm.CanWrite);
        Assert.False(vm.SaveCommand.CanExecute(null));
        Assert.False(vm.DeleteRowCommand.CanExecute(row));
        Assert.Equal(StaffAttendanceViewModel.ServerReadOnlyReason, vm.ReadOnlyReason);

        await ((IAsyncRelayCommand)vm.NextPageCommand).ExecuteAsync(null);
        Assert.Single(gateway.AttendanceCalls);
        Assert.Equal("متأخر 19", Assert.Single(vm.Rows).TeacherName);
        Assert.Equal(0, service.Calls);
    }

    private static List<StaffAttendanceEntryDto> BuildAttendanceEntries()
    {
        List<StaffAttendanceEntryDto> entries =
        [
            new(4, 9, "أحمد العلمي", "late", "ازدحام", 1.5, "ملاحظة"),
            new(5, 10, "سميرة", "absence", "رخصة", null, null),
        ];
        for (int i = 0; i < 20; i++)
        {
            entries.Add(new StaffAttendanceEntryDto(100 + i, null, "متأخر " + i.ToString(System.Globalization.CultureInfo.InvariantCulture), "late", null, null, null));
        }

        return entries;
    }

    [Fact]
    public async Task StaffAttendanceLocalModeStillQueriesTheService()
    {
        ProbeStaffService service = new()
        {
            Page = new StaffAttendancePage(1,
            [
                new StaffAttendanceRow(new StaffAttendanceRecord
                {
                    Id = 2,
                    TeacherName = "محلي",
                    AttendanceDate = new DateOnly(2026, 3, 4),
                    Type = AttendanceType.Absence,
                    SchoolYear = Year,
                }, []),
            ]),
        };
        FakeScreenGateway gateway = new();
        using StaffAttendanceViewModel vm = CreateStaff(service, gateway, serverMode: false, clock: null);
        vm.SchoolYear = Year;

        await vm.RefreshAsync();

        Assert.True(service.Calls > 0);
        Assert.Empty(gateway.AttendanceCalls);
        Assert.Equal("محلي", Assert.Single(vm.Rows).TeacherName);
        Assert.True(vm.CanWrite);
        Assert.Null(vm.ReadOnlyReason);
    }

    private static TeachersStaffAttendanceScreenClient CreateClient(StubHandler handler)
    {
        HttpClient http = new(handler) { BaseAddress = new Uri("https://school.example/") };
        return new TeachersStaffAttendanceScreenClient(http);
    }

    private static string? Header(HttpRequestMessage request, string name) =>
        request.Headers.TryGetValues(name, out IEnumerable<string>? values) ? values.Single() : null;

    private static async Task<PilotSessionState> OpenSessionAsync(RecordingPilotClient pilot, params string[] allowedPages)
    {
        pilot.Bootstrap = new SettingsBootstrapResponse(
            CycleCodes.Collegial,
            Roles.Principal,
            1,
            "المدرسة",
            null,
            null,
            null,
            allowedPages,
            []);
        PilotSessionState state = new(
            new ServerPilotOptions(true, "https://school.example/"),
            new SessionContext(),
            _ => pilot);
        await state.LoginAsync(new Uri("https://school.example/"), "principal", "secret");
        await state.RefreshBootstrapAsync();
        state.SyncDestination(CycleCodes.Collegial, Year);
        return state;
    }

    private static TeachersListPageResponse Page(TeacherListItemDto item, int totalCount, int page) =>
        new(CycleCodes.Collegial, Year, page, 20, totalCount, [item]);

    private static TeachersViewModel CreateTeachers(
        CountingTeacherRepository repository,
        FakeScreenGateway gateway,
        bool serverMode,
        TimeProvider? clock = null)
    {
        TestActorProvider actor = TestActorProvider.Admin();
        TeacherService teachers = new(repository, actor, clock);
        AffiliationService affiliations = new(new EmptyAffiliations(), actor, new PassThroughUnit(), clock: clock);
        PilotSessionState? session = serverMode
            ? new PilotSessionState(new ServerPilotOptions(true, "https://school.example/"), new SessionContext())
            : new PilotSessionState(new ServerPilotOptions(false, null), new SessionContext());
        return new TeachersViewModel(
            teachers,
            affiliations,
            new RecordingErrorSink(),
            timeProvider: clock,
            actorProvider: actor,
            pilotSession: session,
            teachersStaffScreen: gateway);
    }

    private static StaffAttendanceViewModel CreateStaff(
        ProbeStaffService service,
        FakeScreenGateway gateway,
        bool serverMode,
        TimeProvider? clock)
    {
        PilotSessionState? session = serverMode
            ? new PilotSessionState(new ServerPilotOptions(true, "https://school.example/"), new SessionContext())
            : null;
        return new StaffAttendanceViewModel(
            service,
            new RecordingErrorSink(),
            new ResxLocalizer(),
            new QuietPrompts(),
            TestActorProvider.Admin(),
            timeProvider: clock,
            pilotSession: session,
            teachersStaffScreen: gateway);
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        public HttpRequestMessage? LastRequest { get; private set; }

        public HttpStatusCode Status { get; init; } = HttpStatusCode.OK;

        public string ResponseJson { get; init; } = "{}";

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastRequest = request;
            return Task.FromResult(new HttpResponseMessage(Status)
            {
                Content = new StringContent(ResponseJson, Encoding.UTF8, "application/json"),
                RequestMessage = request,
            });
        }
    }

    private sealed class RecordingScreenClient : ITeachersStaffAttendanceScreenClient
    {
        public string? SessionToken { get; set; }

        public string? ActiveCycleCode { get; set; }

        public string? SelectedSchoolYear { get; set; }

        public string AppVersion { get; set; } = "0.1.0";

        public TeachersListPageResponse? Teachers { get; init; }

        public Task<TeachersListPageResponse> GetTeachersListAsync(
            string schoolYear, string? search, int page, int pageSize, CancellationToken ct = default) =>
            Task.FromResult(Teachers ?? new TeachersListPageResponse(ActiveCycleCode ?? "", schoolYear, page, pageSize, 0, []));

        public Task<StaffAttendanceScreenResponse> GetStaffAttendanceScreenAsync(
            string schoolYear, DateOnly date, CancellationToken ct = default) =>
            Task.FromResult(new StaffAttendanceScreenResponse(ActiveCycleCode ?? "", schoolYear, date, [], 0, 0));
    }

    private sealed class RecordingPilotClient : IPencil2PilotClient
    {
        public string? SessionToken { get; set; }

        public string? ActiveCycleCode { get; set; }

        public string? SelectedSchoolYear { get; set; }

        public string AppVersion { get; set; } = "0.1.0";

        public long LastObservedConfigVersion => 0;

        public SettingsBootstrapResponse? Bootstrap { get; set; }
        public IReadOnlyList<Teacher>? RawTeachers { get; set; }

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
                new SessionInfoDto(1, "principal", null, Roles.Principal, false, [CycleCodes.Collegial], Year, 1)));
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

        public Task<IReadOnlyList<Teacher>> ListTeachersRawAsync(string schoolYear, CancellationToken ct = default) =>
            RawTeachers is { } teachers
                ? Task.FromResult(teachers)
                : Task.FromException<IReadOnlyList<Teacher>>(
                    new Pencil2ApiException(HttpStatusCode.NotFound, "HTTP_404", "Route not found."));
    }

    private sealed class FakeScreenGateway : ITeachersStaffAttendanceScreenGateway
    {
        public List<(string Year, string? Search, int Page, int PageSize)> TeacherCalls { get; } = [];

        public List<(string Year, DateOnly Date)> AttendanceCalls { get; } = [];

        public TeachersListPageResponse? Teachers { get; set; }

        public StaffAttendanceScreenResponse? Attendance { get; set; }

        public Exception? Error { get; set; }

        public Task<TeachersListPageResponse> ListTeachersAsync(
            string schoolYear, string? search, int page, int pageSize, CancellationToken ct = default)
        {
            TeacherCalls.Add((schoolYear, search, page, pageSize));
            if (Error is not null)
            {
                return Task.FromException<TeachersListPageResponse>(Error);
            }

            return Task.FromResult(Teachers ?? new TeachersListPageResponse(CycleCodes.Collegial, schoolYear, page, pageSize, 0, []));
        }

        public Task<StaffAttendanceScreenResponse> LoadStaffAttendanceAsync(
            string schoolYear, DateOnly date, CancellationToken ct = default)
        {
            AttendanceCalls.Add((schoolYear, date));
            if (Error is not null)
            {
                return Task.FromException<StaffAttendanceScreenResponse>(Error);
            }

            return Task.FromResult(Attendance ?? new StaffAttendanceScreenResponse(CycleCodes.Collegial, schoolYear, date, [], 0, 0));
        }
    }

    private sealed class CountingTeacherRepository : ITeacherRepository
    {
        public int ListCalls { get; private set; }

        public IReadOnlyList<Teacher> Teachers { get; init; } = [];

        public IReadOnlyList<Teacher> List(string schoolYear, CancellationToken ct = default)
        {
            ListCalls++;
            return Teachers;
        }

        public IReadOnlyList<Teacher> ListActiveForCycle(string schoolYear, string cycleCode, CancellationToken ct = default) => [];

        public Teacher? Find(int id, CancellationToken ct = default) => Teachers.FirstOrDefault(teacher => teacher.Id == id);

        public int Add(Teacher teacher, CancellationToken ct = default) => throw new NotSupportedException();

        public void Update(Teacher teacher, CancellationToken ct = default) => throw new NotSupportedException();

        public void Update(Teacher teacher, DateTime? expectedUpdatedAt, CancellationToken ct = default) => throw new NotSupportedException();

        public void SoftDelete(int id, CancellationToken ct = default) => throw new NotSupportedException();

        public int SoftDeleteByYear(string schoolYear, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class EmptyAffiliations : IAffiliationRepository
    {
        public Task<TeacherCycleAffiliation?> FindAsync(int teacherId, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<TeacherCycleAffiliation?>(null);

        public Task<IReadOnlyList<TeacherCycleAffiliation>> ListForTeacherAsync(int teacherId, string schoolYear, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<TeacherCycleAffiliation>>([]);

        public Task<Teacher?> FindTeacherAsync(int teacherId, CancellationToken ct = default) =>
            Task.FromResult<Teacher?>(null);

        public Task<bool> IsKnownCycleAsync(string cycleCode, CancellationToken ct = default) => Task.FromResult(false);

        public Task<bool> IsInstitutionCycleAsync(string cycleCode, CancellationToken ct = default) => Task.FromResult(false);

        public Task UpsertAsync(TeacherCycleAffiliation affiliation, CancellationToken ct = default) => Task.CompletedTask;

        public Task DeleteManualAsync(int teacherId, string schoolYear, string cycleCode, CancellationToken ct = default) => Task.CompletedTask;

        public Task AuditAsync(string kind, int teacherId, string schoolYear, string source, IReadOnlyList<string> cycles, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed class PassThroughUnit : IUnitOfWork
    {
        public Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default) => work(ct);

        public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct = default) => work(ct);
    }

    private sealed class QuietPrompts : IUserPrompts
    {
        public Task<bool> ConfirmAsync(string title, string message, CancellationToken ct = default) => Task.FromResult(false);

        public void Toast(string message, bool isError = false)
        {
        }
    }

    private sealed class ProbeStaffService : IStaffAttendanceService
    {
        public int Calls { get; private set; }

        public StaffAttendancePage Page { get; init; } = new(0, []);

        public Task<StaffAttendanceSaveOutcome> SaveAsync(StaffAttendanceSaveRequest request, CancellationToken ct = default) =>
            Hit<StaffAttendanceSaveOutcome>();

        public Task UpdateAsync(StaffAttendanceSaveRequest request, CancellationToken ct = default)
        {
            Calls++;
            return Task.CompletedTask;
        }

        public Task DeleteAsync(int id, CancellationToken ct = default)
        {
            Calls++;
            return Task.CompletedTask;
        }

        public Task<StaffAttendancePage> QueryAsync(StaffAttendanceEntryFilter filter, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(Page);
        }

        public Task<StaffAttendanceMonthStats> GetStatsAsync(CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(new StaffAttendanceMonthStats(1, 0, 1));
        }

        public Task<IReadOnlyList<StaffTeacherOption>> GetTeacherOptionsAsync(string? subject, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult<IReadOnlyList<StaffTeacherOption>>([]);
        }

        public Task<IReadOnlyList<string>> GetSubjectOptionsAsync(CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult<IReadOnlyList<string>>([]);
        }

        public Task<bool> HasTimetableDataAsync(CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(true);
        }

        public Task<IReadOnlyList<string>> GetAffectedSectionsAsync(int? teacherId, string teacherName, DateOnly day, AbsencePeriod period, CancellationToken ct = default) =>
            Hit<IReadOnlyList<string>>([]);

        public Task<IReadOnlyList<string>> GetScheduleAsync(int? teacherId, string teacherName, DateOnly day, AbsencePeriod period, CancellationToken ct = default) =>
            Hit<IReadOnlyList<string>>([]);

        public Task<IReadOnlyList<DateOnly>> GetSchedulableDatesAsync(int? teacherId, string teacherName, DateOnly from, DateOnly through, AbsencePeriod period, CancellationToken ct = default) =>
            Hit<IReadOnlyList<DateOnly>>([]);

        public Task<StaffAbsenceImpact> PreviewAbsenceImpactAsync(int? teacherId, string teacherName, DateOnly from, DateOnly through, AbsencePeriod period, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(StaffAbsenceImpact.Empty);
        }

        private Task<T> Hit<T>()
        {
            Calls++;
            throw new NotSupportedException();
        }

        private Task<T> Hit<T>(T value)
        {
            Calls++;
            return Task.FromResult(value);
        }
    }
}
