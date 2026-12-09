using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Common.Session;
using Pencil2.App.Services;
using Pencil2.App.Services.Pilot;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.App.Timetable;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Grades;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.Teachers;
using Pencil2.Application.Timetable;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Teachers;
using Xunit;

namespace Pencil2.App.Tests.Timetable;

public sealed class TimetableRedistributionPilotModeTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task PilotModeLoadsWorkspaceEvaluatesGradeImpactAndSavesIdempotentlyWithoutTouchingLocalSqlite()
    {
        List<string> capturedPaths = [];
        List<string?> capturedOperationIds = [];
        TimetableRedistributionSaveRequest? capturedSavePayload = null;

        TimetableDocument doc = BuildSampleDocument();
        using StubHttpMessageHandler handler = new(request =>
        {
            capturedPaths.Add(request.RequestUri!.PathAndQuery);
            if (request.Method == HttpMethod.Get && request.RequestUri.AbsolutePath.EndsWith("/workspace", StringComparison.Ordinal))
            {
                var workspaceResp = new TimetableRedistributionWorkspaceResponse(
                    CycleCode: CycleCodes.Qualifiant,
                    SchoolYear: "2026/2027",
                    HasTimetable: true,
                    DataJson: TimetableDocumentCodec.Encode(doc),
                    PolicyJson: TimetableValidationPolicy.Default.ToJson(),
                    Revision: 4,
                    GenerationId: "gen-pilot-4",
                    OtherCycleOccupancy: new OtherCycleOccupancyDto([], [], [], []),
                    CandidateTeachers:
                    [
                        new RedistributionCandidateTeacherDto(1, "dbteacher:1", "الأستاذ الأول", "الرياضيات", false),
                        new RedistributionCandidateTeacherDto(2, "dbteacher:2", "الأستاذ الثاني", "الرياضيات", false),
                    ],
                    IsReadOnly: false,
                    ReadOnlyReason: null,
                    CanSyncGrades: true);
                HttpResponseMessage resp = JsonResponse(HttpStatusCode.OK, workspaceResp);
                resp.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.ConfigVersion, "17");
                return resp;
            }

            if (request.Method == HttpMethod.Post && request.RequestUri.AbsolutePath.EndsWith("/grade-impact", StringComparison.Ordinal))
            {
                return JsonResponse(HttpStatusCode.OK, new TimetableGradeImpactResponse(
                    CycleCode: CycleCodes.Qualifiant,
                    SchoolYear: "2026/2027",
                    Items:
                    [
                        new GradeSyncReviewItemDto(
                            ClassName: "2BAC-1",
                            SubjectCode: "MATH",
                            SubjectName: "الرياضيات",
                            OldTeacherKey: "dbteacher:1",
                            OldTeacherId: 1,
                            OldTeacherName: "الأستاذ الأول",
                            NewTeacherKey: "dbteacher:2",
                            NewTeacherId: 2,
                            NewTeacherName: "الأستاذ الثاني",
                            SelectedSemesters: [1],
                            MatchedRecordsCount: 3,
                            PreviewedGradeIds: [101, 102, 103],
                            CanSync: true,
                            IsSubgroupAmbiguous: false,
                            IsPermissionDenied: false,
                            Reason: null,
                            AttributableStudentCodes: null),
                    ]));
            }

            if (request.Method == HttpMethod.Post && request.RequestUri.AbsolutePath.EndsWith("/save", StringComparison.Ordinal))
            {
                string? opId = request.Headers.TryGetValues(Pencil2HttpHeaders.OperationId, out var vals)
                    ? vals.FirstOrDefault()
                    : null;
                capturedOperationIds.Add(opId);
                string body = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
                capturedSavePayload = JsonSerializer.Deserialize<TimetableRedistributionSaveRequest>(body, JsonOptions);

                return JsonResponse(HttpStatusCode.OK, new TimetableRedistributionSaveResponse(
                    NewRevision: 5,
                    NewGenerationId: "gen-pilot-4",
                    OperationId: opId ?? string.Empty,
                    ConfigVersion: 17));
            }

            throw new InvalidOperationException($"Unexpected HTTP call: {request.Method} {request.RequestUri}");
        });

        PilotSessionState sessionState = await CreateAuthenticatedPilotSessionAsync(
            Roles.Principal,
            ["timetable-redistribution"]);
        using HttpClient httpClient = new(handler) { BaseAddress = new Uri("https://staging.example.test/") };
        PilotIdempotentOperationRunner idempotency = new(maxTransientRetries: 0);
        using PilotTimetableRedistributionGateway gateway = new(
            sessionState,
            idempotency,
            _ => new TimetableRedistributionClient(httpClient));

        ThrowingWorkspaceSession localSession = new();
        ThrowingSaveService localSave = new();
        ThrowingCandidateProvider localCandidates = new();
        var localGradeReview = new GradeReassignmentReviewService(new ThrowingGradeStore(), new AllowAllWriteGuard());
        var context = new FakeContextProvider();
        var errors = new RecordingErrorSink();
        var messages = new RecordingMessages();

        using TimetableRedistributionViewModel vm = new(
            localSession,
            context,
            context,
            localSave,
            new TimetableValidator(),
            errors,
            candidateProvider: localCandidates,
            actorProvider: new PrincipalActorProvider(),
            gradeReviewService: localGradeReview,
            messages: messages,
            pilotGateway: gateway);

        // 1. Activate loads from server gateway without touching local session/candidates
        await vm.ActivateAsync();
        Assert.Equal(0, localSession.LoadCalls);
        Assert.Equal(0, localCandidates.Calls);
        Assert.Equal(17, sessionState.LastConfigVersion);
        Assert.NotNull(vm.Workspace);
        Assert.Equal(4, vm.Workspace!.CurrentRevision);
        Assert.Equal("gen-pilot-4", vm.Workspace.CurrentGenerationId);
        Assert.True(vm.CanSyncGrades);
        Assert.False(vm.IsDirty);
        TimetableRedistributionRowItemViewModel row = Assert.Single(vm.PagedRows);

        // 2. Select target teacher and review grade impact over HTTPS
        RedistributionCandidateTeacher target = Assert.Single(row.CandidateTeachers, c => c.TeacherId == 2);
        row.SelectedTargetTeacher = target;
        vm.SyncGrades = true;
        vm.SemesterOne = true;
        await vm.ReviewGradesCommand.ExecuteAsync(null);

        Assert.Single(vm.GradeReviewItems);
        Assert.True(vm.GradeReviewItems[0].CanSync);
        Assert.Equal(3, vm.GradeReviewItems[0].MatchedRecordsCount);
        Assert.True(vm.CanApplyBatch);

        // 3. Apply batch locally in pilot workspace, then save over HTTPS
        Assert.True(await vm.ApplyBatchAsync());
        Assert.True(vm.IsDirty);

        bool saved = await vm.SaveChangesAsync();
        Assert.True(saved);
        Assert.False(vm.IsDirty);
        Assert.Equal(5, vm.Workspace.CurrentRevision);
        Assert.Equal("gen-pilot-4", vm.Workspace.CurrentGenerationId);
        Assert.Empty(errors.Reported);

        Assert.Single(capturedOperationIds);
        Assert.False(string.IsNullOrWhiteSpace(capturedOperationIds[0]));
        Assert.NotNull(capturedSavePayload);
        Assert.Equal(4, capturedSavePayload!.ExpectedRevision);
        Assert.Equal("gen-pilot-4", capturedSavePayload.ExpectedGenerationId);
        Assert.True(capturedSavePayload.IsRedistribution);
        Assert.Single(capturedSavePayload.GradeSyncIntents!);
        Assert.Equal([101, 102, 103], capturedSavePayload.GradeSyncIntents![0].PreviewedGradeIds);
        Assert.Equal(3, capturedPaths.Count);
        Assert.Equal("/api/v1/timetable/redistribution/workspace?schoolYear=2026%2F2027", capturedPaths[0]);
        Assert.Equal("/api/v1/timetable/redistribution/grade-impact", capturedPaths[1]);
        Assert.Equal("/api/v1/timetable/redistribution/save", capturedPaths[2]);
    }

    [Fact]
    public async Task PilotModeStaleRevision409SurfacesConflictWithoutCorruptingDraft()
    {
        TimetableDocument doc = BuildSampleDocument();
        using StubHttpMessageHandler handler = new(request =>
        {
            if (request.Method == HttpMethod.Get)
            {
                return JsonResponse(HttpStatusCode.OK, new TimetableRedistributionWorkspaceResponse(
                    CycleCode: CycleCodes.Qualifiant,
                    SchoolYear: "2026/2027",
                    HasTimetable: true,
                    DataJson: TimetableDocumentCodec.Encode(doc),
                    PolicyJson: TimetableValidationPolicy.Default.ToJson(),
                    Revision: 4,
                    GenerationId: "gen-pilot-4",
                    OtherCycleOccupancy: new OtherCycleOccupancyDto([], [], [], []),
                    CandidateTeachers:
                    [
                        new RedistributionCandidateTeacherDto(1, "dbteacher:1", "الأستاذ الأول", "الرياضيات", false),
                        new RedistributionCandidateTeacherDto(2, "dbteacher:2", "الأستاذ الثاني", "الرياضيات", false),
                    ],
                    IsReadOnly: false,
                    ReadOnlyReason: null,
                    CanSyncGrades: true));
            }

            return JsonResponse(
                HttpStatusCode.Conflict,
                new ApiErrorResponse(
                    "TIMETABLE_STALE_REVISION",
                    "تعارض في مراجعة جدول الحصص.",
                    "Conflict"));
        });

        PilotSessionState sessionState = await CreateAuthenticatedPilotSessionAsync(
            Roles.Principal,
            ["timetable-redistribution"]);
        using HttpClient httpClient = new(handler) { BaseAddress = new Uri("https://staging.example.test/") };
        using PilotTimetableRedistributionGateway gateway = new(
            sessionState,
            new PilotIdempotentOperationRunner(maxTransientRetries: 0),
            _ => new TimetableRedistributionClient(httpClient));

        var context = new FakeContextProvider();
        var errors = new RecordingErrorSink();
        var messages = new RecordingMessages();

        using TimetableRedistributionViewModel vm = new(
            new ThrowingWorkspaceSession(),
            context,
            context,
            new ThrowingSaveService(),
            new TimetableValidator(),
            errors,
            candidateProvider: new ThrowingCandidateProvider(),
            actorProvider: new PrincipalActorProvider(),
            messages: messages,
            pilotGateway: gateway);

        await vm.ActivateAsync();
        TimetableRedistributionRowItemViewModel row = Assert.Single(vm.PagedRows);
        row.SelectedTargetTeacher = Assert.Single(row.CandidateTeachers, c => c.TeacherId == 2);
        Assert.True(await vm.ApplyBatchAsync());

        bool saved = await vm.SaveChangesAsync();

        Assert.False(saved);
        Assert.True(vm.IsDirty);
        Assert.Equal("dbteacher:2", Assert.Single(vm.Workspace!.DraftDocument.Activities).TeacherKey);
        Assert.Equal(4, vm.Workspace.CurrentRevision);
        Assert.False(string.IsNullOrWhiteSpace(vm.ValidationSummary));
        var toast = Assert.Single(messages.Toasts);
        Assert.Equal(MessageSeverity.Error, toast.Severity);
        Assert.Equal(vm.ValidationSummary, toast.Message);
    }

    [Fact]
    public async Task PilotModeReadOnlyWorkspaceAndCrossCycleOccupancyAreEnforced()
    {
        TimetableDocument doc = BuildSampleDocument();
        bool readOnlyMode = true;

        using StubHttpMessageHandler handler = new(_ =>
        {
            var otherCycles = new OtherCycleOccupancyDto(
                TeacherSlots:
                [
                    new OtherCycleTeacherSlotDto(
                        CycleCodes.Collegial,
                        TimetableDays.Monday,
                        (int)DayPeriod.Morning,
                        "H1",
                        TeacherId: 2,
                        TeacherKey: "dbteacher:2",
                        TeacherDisplayName: "الأستاذ الثاني")
                ],
                RoomSlots: [],
                IncompleteCheckDiagnostics: [],
                ActiveCycleCodes: [CycleCodes.Collegial]);

            return JsonResponse(HttpStatusCode.OK, new TimetableRedistributionWorkspaceResponse(
                CycleCode: CycleCodes.Qualifiant,
                SchoolYear: "2026/2027",
                HasTimetable: true,
                DataJson: TimetableDocumentCodec.Encode(doc),
                PolicyJson: TimetableValidationPolicy.Default.ToJson(),
                Revision: 2,
                GenerationId: "gen-pilot-2",
                OtherCycleOccupancy: otherCycles,
                CandidateTeachers:
                [
                    new RedistributionCandidateTeacherDto(1, "dbteacher:1", "الأستاذ الأول", "الرياضيات", false),
                    new RedistributionCandidateTeacherDto(2, "dbteacher:2", "الأستاذ الثاني", "الرياضيات", false),
                ],
                IsReadOnly: readOnlyMode,
                ReadOnlyReason: readOnlyMode ? "الموسم الدراسي مغلق ولا يقبل التعديل." : null,
                CanSyncGrades: !readOnlyMode));
        });

        PilotSessionState sessionState = await CreateAuthenticatedPilotSessionAsync(
            Roles.Principal,
            ["timetable-redistribution"]);
        using HttpClient httpClient = new(handler) { BaseAddress = new Uri("https://staging.example.test/") };
        using PilotTimetableRedistributionGateway gateway = new(
            sessionState,
            new PilotIdempotentOperationRunner(maxTransientRetries: 0),
            _ => new TimetableRedistributionClient(httpClient));

        var context = new FakeContextProvider();
        using TimetableRedistributionViewModel readOnlyVm = new(
            new ThrowingWorkspaceSession(),
            context,
            context,
            new ThrowingSaveService(),
            new TimetableValidator(),
            new RecordingErrorSink(),
            candidateProvider: new ThrowingCandidateProvider(),
            actorProvider: new PrincipalActorProvider(),
            pilotGateway: gateway);

        await readOnlyVm.ActivateAsync();
        Assert.False(readOnlyVm.CanMutate);
        Assert.False(readOnlyVm.CanSyncGrades);
        Assert.Equal("الموسم الدراسي مغلق ولا يقبل التعديل.", readOnlyVm.ValidationSummary);

        // Now test writable workspace with cross-cycle occupancy conflict on teacher 2 at Monday H1
        readOnlyMode = false;
        using TimetableRedistributionViewModel conflictVm = new(
            new ThrowingWorkspaceSession(),
            context,
            context,
            new ThrowingSaveService(),
            new TimetableValidator(),
            new RecordingErrorSink(),
            candidateProvider: new ThrowingCandidateProvider(),
            actorProvider: new PrincipalActorProvider(),
            pilotGateway: gateway);

        await conflictVm.ActivateAsync();
        TimetableRedistributionRowItemViewModel row = Assert.Single(conflictVm.PagedRows);
        row.SelectedTargetTeacher = Assert.Single(row.CandidateTeachers, c => c.TeacherId == 2);

        Assert.True(conflictVm.HasValidationConflicts);
        Assert.True(row.HasConflict);
        Assert.False(await conflictVm.ApplyBatchAsync());
        Assert.False(conflictVm.IsDirty);
    }

    private static TimetableDocument BuildSampleDocument()
    {
        TeacherIdentity t1 = new("dbteacher:1", 1, "الأستاذ الأول", "الأستاذ الأول");
        return new TimetableDocument
        {
            Subjects = ["الرياضيات"],
            Classes = ["2BAC-1"],
            Teachers =
            [
                new TimetableTeacherMeta { Key = t1.TeacherKey, TeacherId = 1, DisplayName = t1.DisplayName, TeacherName = t1.TeacherName },
            ],
            Activities =
            [
                new TimetableActivity(
                    "act-1",
                    t1.TeacherKey,
                    new SubjectIdentity("MATH", "الرياضيات"),
                    "2BAC-1",
                    RoomIdentity.Create("S1"),
                    TimetableSpan.Create(TimetableDays.Monday, DayPeriod.Morning, "H1", 1),
                    t1,
                    [new StudentGroupReference("2BAC-1", null, "2BAC-1")]),
            ],
        };
    }

    private static async Task<PilotSessionState> CreateAuthenticatedPilotSessionAsync(
        string role,
        string[] allowedPages)
    {
        FakePilotAuthClient authClient = new(role);
        SessionContext sessionContext = new();
        PilotSessionState sessionState = new(
            new ServerPilotOptions(Enabled: true, BaseUrl: "https://staging.example.test"),
            sessionContext,
            _ => authClient);

        await sessionState.LoginAsync(new Uri("https://staging.example.test/"), "user1", "Pass#123");
        sessionState.SyncDestination(CycleCodes.Qualifiant, "2026/2027");
        authClient.Bootstrap = new SettingsBootstrapResponse(
            CycleCodes.Qualifiant,
            role,
            1,
            "Test School",
            "Academy",
            "Province",
            "12345",
            allowedPages,
            []);
        await sessionState.RefreshBootstrapAsync();
        return sessionState;
    }

    private static HttpResponseMessage JsonResponse<T>(HttpStatusCode statusCode, T payload) =>
        new(statusCode)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload, JsonOptions), Encoding.UTF8, "application/json"),
        };

    private sealed class PrincipalActorProvider : IActorProvider
    {
        public ActorContext Current { get; } = new(1, CycleCodes.Qualifiant, new HashSet<string> { Roles.Principal });
    }

    private sealed class FakeContextProvider : ISchoolYearProvider, ICycleProvider
    {
        public event Action<string>? ActiveYearChanged { add { } remove { } }
        Task<string?> ISchoolYearProvider.GetActiveAsync(CancellationToken ct) => Task.FromResult<string?>("2026/2027");
        Task<string?> ICycleProvider.GetActiveAsync(CancellationToken ct) => Task.FromResult<string?>(CycleCodes.Qualifiant);
        Task<IReadOnlyList<string>> ISchoolYearProvider.ListAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<string>>(["2026/2027"]);
        Task<IReadOnlyList<(string, string, bool, string)>> ICycleProvider.ListAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<(string, string, bool, string)>>([]);
        public Task SetActiveAsync(string value, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class ThrowingWorkspaceSession : ITimetableWorkspaceSession
    {
        public int LoadCalls { get; private set; }
        public ITimetableWorkspace? CurrentWorkspace => null;
        public string? CurrentSchoolYear => null;
        public string? CurrentCycleCode => null;

        public ITimetableWorkspace GetOrCreateWorkspace(string schoolYear, string cycleCode, TimetableDocument baseline, int revision, string generationId, TimetableValidationPolicy? policy = null, OtherCycleOccupancy? otherCycles = null) =>
            throw new InvalidOperationException("Local workspace session must not be called in Pilot mode.");

        public Task<ITimetableWorkspace> GetOrLoadWorkspaceAsync(string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            LoadCalls++;
            throw new InvalidOperationException("Local SQLite workspace load must not be called in Pilot mode.");
        }

        public void ResetWorkspace(string? schoolYear = null, string? cycleCode = null) { }
        public void NotifyExternalModification(string schoolYear, string cycleCode) { }
        public Task NotifyExternalModificationAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => Task.CompletedTask;
        public bool IsInternalDestination(string? pageId) => false;
        public Task<bool> HandleExitAsync(Func<Task<WorkspaceExitChoice>> promptChoice, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> HandleExitAsync(WorkspaceExitChoice choice, CancellationToken ct = default) => Task.FromResult(true);
    }

    private sealed class ThrowingSaveService : ITimetableSaveService
    {
        public Task<TimetableSaveResult> SaveAsync(TimetableSaveRequest request, CancellationToken ct = default) =>
            throw new InvalidOperationException("Local TimetableSaveService must not be called in Pilot mode.");
    }

    private sealed class ThrowingCandidateProvider : ICandidateTeachersProvider
    {
        public int Calls { get; private set; }

        public IReadOnlyList<RedistributionCandidateTeacher> GetCandidateTeachers(string schoolYear, string cycleCode, TimetableDocument document, string subjectCode, string subjectName)
        {
            Calls++;
            throw new InvalidOperationException("Local candidate provider must not be called in Pilot mode.");
        }

        public IReadOnlyList<RedistributionCandidateTeacher> GetAllCandidateTeachers(string schoolYear, string cycleCode, TimetableDocument document)
        {
            Calls++;
            throw new InvalidOperationException("Local candidate provider must not be called in Pilot mode.");
        }
    }

    private sealed class ThrowingGradeStore : IGradeStore
    {
        public Task<GradePage> ListAsync(GradeFilter filter, CancellationToken ct = default) => throw new InvalidOperationException("Local IGradeStore must not be called.");
        public Task<IReadOnlyList<GradeRecord>> ListByStudentAsync(string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) => throw new InvalidOperationException("Local IGradeStore must not be called.");
        public Task<IReadOnlyList<GradeRecord>> ListByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new InvalidOperationException("Local IGradeStore must not be called.");
        public Task<IReadOnlyList<GradeRecord>> ListZeroGradesAsync(GradeFilter filter, CancellationToken ct = default) => throw new InvalidOperationException("Local IGradeStore must not be called.");
        public Task SaveAsync(GradeRecord record, string? actor, CancellationToken ct = default) => throw new InvalidOperationException("Local IGradeStore must not be called.");
        public Task SaveManyAsync(IReadOnlyList<GradeRecord> records, string? actor, CancellationToken ct = default) => throw new InvalidOperationException("Local IGradeStore must not be called.");
        public Task DeleteAsync(int id, string? actor, string? reason, CancellationToken ct = default) => throw new InvalidOperationException("Local IGradeStore must not be called.");
        public Task<IReadOnlyList<GradeRecord>> PreviewReassignmentAsync(ReassignGradeTeacherRequest request, CancellationToken ct = default) => throw new InvalidOperationException("Local IGradeStore must not be called.");
        public Task<ReassignGradeTeacherResult> ReassignTeacherAsync(ReassignGradeTeacherRequest request, CancellationToken ct = default) => throw new InvalidOperationException("Local IGradeStore must not be called.");
        public Task<bool> IsTeacherEligibleForCycleAsync(int teacherId, string schoolYear, string cycleCode, CancellationToken ct = default) => throw new InvalidOperationException("Local IGradeStore must not be called.");
    }

    private sealed class AllowAllWriteGuard : IAcademicWriteGuard
    {
        public AcademicWriteDecision Evaluate(AcademicWriteIntent intent) => AcademicWriteDecision.Allowed;
        public string Require(AcademicWriteIntent intent) => CycleCodes.Qualifiant;
    }

    private sealed class RecordingMessages : IMessageService
    {
        public List<(string Message, MessageSeverity Severity)> Toasts { get; } = [];
        public event EventHandler<(string Message, MessageSeverity Severity)>? ToastRaised { add { } remove { } }
        public event EventHandler<IReadOnlyList<FieldValidation>>? ValidationReported { add { } remove { } }
        public void Toast(string message, MessageSeverity severity = MessageSeverity.Info) => Toasts.Add((message, severity));
        public ILoadingHandle Loading(string message) => throw new NotSupportedException();
        public Task<ConfirmResult> ConfirmAsync(ConfirmRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<int> ActionAsync(ActionRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public void ReportValidation(IEnumerable<FieldValidation> issues) { }
    }

    private sealed class FakePilotAuthClient(string role) : IPencil2PilotClient
    {
        public SettingsBootstrapResponse Bootstrap { get; set; } = new(
            CycleCodes.Qualifiant, role, 1, "School", "Academy", "Province", "12345", [], []);
        public string? SessionToken { get; set; }
        public string? ActiveCycleCode { get; set; }
        public string? SelectedSchoolYear { get; set; }
        public string AppVersion { get; set; } = "0.1.0";
        public long LastObservedConfigVersion => 1;
        public event Action<long>? ConfigVersionChanged { add { } remove { } }

        public Task<LoginResponse> LoginAsync(LoginRequest request, CancellationToken ct = default)
        {
            SessionToken = "pilot-token";
            return Task.FromResult(new LoginResponse(
                SessionToken,
                DateTimeOffset.UtcNow.AddHours(1),
                new SessionInfoDto(1, request.UserName, "user@school.test", role, false, [CycleCodes.Qualifiant, CycleCodes.Collegial], "2026/2027", 1)));
        }

        public Task<SettingsBootstrapResponse> GetSettingsBootstrapAsync(CancellationToken ct = default) => Task.FromResult(Bootstrap);
        public Task<HealthStatusResponse> GetHealthAsync(CancellationToken ct = default) => throw new NotSupportedException();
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
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(responder(request));
        }
    }
}
