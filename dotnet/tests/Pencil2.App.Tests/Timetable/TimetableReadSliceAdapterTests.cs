using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Pencil2.App.Common.Session;
using Pencil2.App.Services;
using Pencil2.App.Services.Pilot;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.App.Tests.TestSupport;
using Pencil2.App.Timetable;
using Pencil2.Application.Auth;
using Pencil2.Application.Timetable;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Xunit;

namespace Pencil2.App.Tests.Timetable;

public sealed class TimetableReadSliceAdapterTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task PilotTimetableQueryReadsScopedSectionAndTeacherOverHttpAndFailsClosedForRoom()
    {
        List<string> capturedUrls = [];
        bool unauthorizedMode = false;

        using StubHttpMessageHandler handler = new(request =>
        {
            capturedUrls.Add(request.RequestUri!.PathAndQuery);
            if (unauthorizedMode)
            {
                return JsonResponse(
                    HttpStatusCode.Unauthorized,
                    new ApiErrorResponse("UNAUTHENTICATED", "Expired", "Authentication"));
            }

            string query = request.RequestUri.Query;
            TimetableReadScreenResponse payload = query.Contains("viewKind=teacher", StringComparison.Ordinal)
                ? BuildTeacherScreen("tafwij:T1")
                : BuildSectionScreen("1BAC-1");

            HttpResponseMessage resp = JsonResponse(HttpStatusCode.OK, payload);
            resp.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.ConfigVersion, "42");
            return resp;
        });

        (PilotSessionState sessionState, FakeContextProvider context) = await CreateAuthenticatedPilotSessionAsync(
            Roles.Directeur,
            ["timetable", "timetable-students", "timetable-teachers"]);

        using HttpClient httpClient = new(handler)
        {
            BaseAddress = new Uri("https://staging.example.test/"),
        };
        using PilotTimetableReadSliceSource remoteSource = new(
            sessionState,
            _ => new TimetableReadSliceHttpClient(httpClient));
        PilotTimetableQuery queryAdapter = new(remoteSource, context, context);

        // 1. Section query preserves G1/G2 subgroups and joint-section metadata.
        IReadOnlyList<LessonCell> classLessons = await queryAdapter.GetLessonsAsync(TimetableViewKind.Class, "1BAC-1");
        Assert.Equal(3, classLessons.Count);
        Assert.Contains(classLessons, l => l.Section == "1BAC-1:G1" && l.Subgroup == "G1" && l.OriginalSourceSection == "FET_1BAC:G1");
        Assert.Contains(classLessons, l => l.Section == "1BAC-1:G2" && l.Subgroup == "G2");
        LessonCell jointCell = Assert.Single(classLessons, l => l.ActivityId == "act-joint");
        Assert.Equal(["1BAC-1", "1BAC-2"], jointCell.JointSections);
        Assert.Equal(42, sessionState.LastConfigVersion);

        // 2. Teacher query maps duration slots cleanly.
        IReadOnlyList<LessonCell> teacherLessons = await queryAdapter.GetLessonsAsync(TimetableViewKind.Teacher, "tafwij:T1");
        Assert.Equal(2, teacherLessons.Count);
        Assert.Equal(["H1", "H2"], teacherLessons.Select(l => l.SlotKey).ToArray());

        // 3. Empty key returns empty without issuing HTTP calls.
        int callsBeforeEmpty = capturedUrls.Count;
        Assert.Empty(await queryAdapter.GetLessonsAsync(TimetableViewKind.Class, "   "));
        Assert.Equal(callsBeforeEmpty, capturedUrls.Count);

        // 4. Room query fails closed in Pilot mode without touching SQLite.
        BusinessRuleException roomEx = await Assert.ThrowsAsync<BusinessRuleException>(
            () => queryAdapter.GetLessonsAsync(TimetableViewKind.Room, "Salle 1"));
        Assert.Equal("PILOT_TIMETABLE_SCOPE_NOT_SUPPORTED", roomEx.Code);

        // 5. 401 invalidates pilot session and raises SessionExpired.
        bool expiredRaised = false;
        sessionState.SessionExpired += () => expiredRaised = true;
        unauthorizedMode = true;
        await Assert.ThrowsAsync<Pencil2ApiException>(
            () => queryAdapter.GetLessonsAsync(TimetableViewKind.Class, "1BAC-1"));
        Assert.True(expiredRaised);
        Assert.False(sessionState.IsAuthenticated);
    }

    [Fact]
    public async Task PilotTimetableReadSliceSourceEnforcesPagePermissionsAndExplicitScope()
    {
        (PilotSessionState teacherSession, _) = await CreateAuthenticatedPilotSessionAsync(
            Roles.Censeur,
            ["timetable", "timetable-students"]);

        int requestCount = 0;
        using StubHttpMessageHandler handler = new(_ =>
        {
            requestCount++;
            return JsonResponse(HttpStatusCode.OK, BuildSectionScreen("1BAC-1"));
        });
        using HttpClient httpClient = new(handler) { BaseAddress = new Uri("https://staging.example.test/") };
        using PilotTimetableReadSliceSource source = new(
            teacherSession,
            _ => new TimetableReadSliceHttpClient(httpClient));

        // Teacher role lacks "timetable-teachers" -> client guard fails closed before HTTP call.
        AuthorizationException forbidden = await Assert.ThrowsAsync<AuthorizationException>(() =>
            source.LoadScreenAsync("2026/2027", CycleCodes.Qualifiant, TimetableReadScopeKinds.Teacher, "tafwij:T1"));
        Assert.Equal(AuthorizationErrorCodes.Forbidden, forbidden.Code);
        Assert.Equal(0, requestCount);

        // Wrong session school year fails closed before HTTP call.
        BusinessRuleException wrongYear = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            source.LoadScreenAsync("2025/2026", CycleCodes.Qualifiant, TimetableReadScopeKinds.Section, "1BAC-1"));
        Assert.Equal(AcademicWriteGuardErrorCodes.NonCurrentYear, wrongYear.Code);
        Assert.Equal(0, requestCount);

        // Wrong cycle fails closed before HTTP call.
        AuthorizationException wrongCycle = await Assert.ThrowsAsync<AuthorizationException>(() =>
            source.LoadScreenAsync("2026/2027", CycleCodes.Collegial, TimetableReadScopeKinds.Section, "1BAC-1"));
        Assert.Equal(AuthorizationErrorCodes.CycleRequired, wrongCycle.Code);
        Assert.Equal(0, requestCount);
    }

    [Fact]
    public async Task TimetableViewModelInRemoteModeLoadsSingleRoundTripAndStaysReadOnly()
    {
        List<string> requests = [];
        using StubHttpMessageHandler handler = new(request =>
        {
            requests.Add(request.RequestUri!.PathAndQuery);
            string query = request.RequestUri.Query;
            TimetableReadScreenResponse payload = query.Contains("viewKind=section", StringComparison.Ordinal)
                ? BuildSectionScreen("1BAC-1")
                : BuildTeacherScreen("tafwij:T1");
            return JsonResponse(HttpStatusCode.OK, payload);
        });

        (PilotSessionState sessionState, FakeContextProvider context) = await CreateAuthenticatedPilotSessionAsync(
            Roles.Directeur,
            ["timetable", "timetable-students", "timetable-teachers"]);

        using HttpClient httpClient = new(handler) { BaseAddress = new Uri("https://staging.example.test/") };
        using PilotTimetableReadSliceSource remoteSource = new(
            sessionState,
            _ => new TimetableReadSliceHttpClient(httpClient));

        ThrowingWorkspaceSession localSession = new();
        RecordingErrorSink errors = new();
        using var store = new PilotTimetableDataStore(sessionState, new PilotIdempotentOperationRunner());

        using TimetableViewModel vm = new(
            localSession,
            context,
            context,
            errors,
            remoteSource: remoteSource,
            timetableDataStore: store);

        Assert.True(vm.IsReadOnlyRemoteMode);
        Assert.False(vm.CanWriteTimetable);
        Assert.False(vm.CanMutate);

        // Initial activation takes strictly 1 HTTP round-trip and never touches local ITimetableWorkspaceSession.
        await vm.ActivateAsync();
        Assert.Single(requests);
        Assert.Equal(0, localSession.LoadCalls);
        Assert.Equal("2026/2027", vm.SchoolYear);
        Assert.False(vm.IsEmpty);
        Assert.False(vm.IsEditMode);
        Assert.False(vm.IsDirty);
        Assert.Equal(2, vm.TotalTeacherCount);
        Assert.Equal(2, vm.TotalSubjectCount);
        Assert.Equal(2, vm.TotalClassCount);
        Assert.NotNull(vm.SelectedTeacher);
        Assert.Equal("tafwij:T1", vm.SelectedTeacher!.Key);
        Assert.Single(vm.TeacherGridModel.Cells);
        Assert.Equal(2, vm.TeacherWeeklyHours);

        // Switching to Students tab and selecting a section loads that section in 1 request.
        vm.ActiveTab = TimetableTab.Students;
        vm.SelectedClass = "1BAC-1";
        await vm.RefreshRemoteSelectionAsync();

        Assert.Equal(2, requests.Count);
        Assert.Equal(0, localSession.LoadCalls);
        Assert.Equal(3, vm.ClassTotalLessons);
        Assert.Equal(2, vm.ClassGridModel.Cells.Count); // G1+G2 split cluster cell + joint cell
        Assert.Contains(vm.ClassGridModel.Cells, c => c.IsSplitGroup);
        Assert.NotEmpty(vm.ClassTeacherRosterRows);
        Assert.NotEmpty(vm.ClassAssignments);
        Assert.Empty(errors.Reported);
    }

    [Fact]
    public async Task TimetableViewModelPreservesLocalModeWhenRemoteSourceIsNotRemote()
    {
        FakeContextProvider context = new();
        RecordingErrorSink errors = new();
        StubWorkspaceSession localSession = new();
        LocalDisabledRemoteSource disabledRemote = new();

        using TimetableViewModel vm = new(
            localSession,
            context,
            context,
            errors,
            remoteSource: disabledRemote);

        Assert.False(vm.IsReadOnlyRemoteMode);
        await vm.ActivateAsync();
        Assert.Equal(1, localSession.LoadCalls);
        Assert.Equal("2026/2027", vm.SchoolYear);
        Assert.True(vm.CanViewRooms);
        Assert.False(((ITimetableReadSliceSource)disabledRemote).CanReadRoomScope);
    }

    [Fact]
    public async Task SettingsBootstrapAndRoomSliceSourceEnforceServerSupportFlagAndPermissions()
    {
        const string legacyBootstrapJson = """
            {
              "cycleCode": "qualifiant",
              "role": "Principal",
              "configVersion": 1,
              "schoolName": "School",
              "academyName": "Academy",
              "provinceName": "Province",
              "schoolCode": "12345",
              "allowedPages": ["timetable", "timetable-rooms"],
              "grantedCapabilities": []
            }
            """;
        SettingsBootstrapResponse? deserializedLegacy = JsonSerializer.Deserialize<SettingsBootstrapResponse>(legacyBootstrapJson, JsonOptions);
        Assert.NotNull(deserializedLegacy);
        Assert.False(deserializedLegacy.SupportsTimetableRoomScope);

        int requestCount = 0;
        using StubHttpMessageHandler handler = new(request =>
        {
            requestCount++;
            string? requestedKey = TryGetQueryParam(request.RequestUri!, "key");
            HttpResponseMessage resp = JsonResponse(HttpStatusCode.OK, BuildRoomScreen(requestedKey ?? "amphi"));
            resp.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.ConfigVersion, "55");
            return resp;
        });

        // 2. Old bootstrap with no flag (even with timetable-rooms allowed) -> CanReadRoomScope is false and 0 HTTP calls.
        (PilotSessionState legacySession, _) = await CreateAuthenticatedPilotSessionAsync(
            Roles.Directeur,
            ["timetable", "timetable-students", "timetable-teachers", "timetable-rooms"],
            supportsTimetableRoomScope: false);

        using HttpClient legacyHttp = new(handler) { BaseAddress = new Uri("https://staging.example.test/") };
        using PilotTimetableReadSliceSource legacySource = new(
            legacySession,
            _ => new TimetableReadSliceHttpClient(legacyHttp));

        Assert.False(legacySource.CanReadRoomScope);
        Assert.False(new PilotModuleAvailability(FakeModuleAvailability.AllAvailable(), legacySession)
            .IsPageAvailable("timetable-rooms"));
        await Assert.ThrowsAsync<BusinessRuleException>(() =>
            legacySource.LoadScreenAsync("2026/2027", CycleCodes.Qualifiant, TimetableReadScopeKinds.Room, "amphi"));
        Assert.Equal(0, requestCount);

        // 3. Supported server missing "timetable-rooms" -> CanReadRoomScope is false and 0 HTTP calls.
        (PilotSessionState missingRoomPermSession, _) = await CreateAuthenticatedPilotSessionAsync(
            Roles.Censeur,
            ["timetable", "timetable-students"],
            supportsTimetableRoomScope: true);

        using HttpClient missingRoomHttp = new(handler) { BaseAddress = new Uri("https://staging.example.test/") };
        using PilotTimetableReadSliceSource missingRoomSource = new(
            missingRoomPermSession,
            _ => new TimetableReadSliceHttpClient(missingRoomHttp));

        Assert.False(missingRoomSource.CanReadRoomScope);
        AuthorizationException missingSubPageEx = await Assert.ThrowsAsync<AuthorizationException>(() =>
            missingRoomSource.LoadScreenAsync("2026/2027", CycleCodes.Qualifiant, TimetableReadScopeKinds.Room, "amphi"));
        Assert.Equal(AuthorizationErrorCodes.Forbidden, missingSubPageEx.Code);
        Assert.Equal(0, requestCount);

        // 4. Supported server missing base "timetable" -> CanReadRoomScope is false and 0 HTTP calls.
        (PilotSessionState missingBasePermSession, _) = await CreateAuthenticatedPilotSessionAsync(
            Roles.Directeur,
            ["timetable-rooms"],
            supportsTimetableRoomScope: true);

        using HttpClient missingBaseHttp = new(handler) { BaseAddress = new Uri("https://staging.example.test/") };
        using PilotTimetableReadSliceSource missingBaseSource = new(
            missingBasePermSession,
            _ => new TimetableReadSliceHttpClient(missingBaseHttp));

        Assert.False(missingBaseSource.CanReadRoomScope);
        AuthorizationException missingBaseEx = await Assert.ThrowsAsync<AuthorizationException>(() =>
            missingBaseSource.LoadScreenAsync("2026/2027", CycleCodes.Qualifiant, TimetableReadScopeKinds.Room, "amphi"));
        Assert.Equal(AuthorizationErrorCodes.Forbidden, missingBaseEx.Code);
        Assert.Equal(0, requestCount);

        // 5. Supported server with both "timetable" and "timetable-rooms" -> CanReadRoomScope is true and loads room screen over HTTP.
        (PilotSessionState supportedSession, _) = await CreateAuthenticatedPilotSessionAsync(
            Roles.Directeur,
            ["timetable", "timetable-students", "timetable-teachers", "timetable-rooms"],
            supportsTimetableRoomScope: true);

        using HttpClient supportedHttp = new(handler) { BaseAddress = new Uri("https://staging.example.test/") };
        using PilotTimetableReadSliceSource supportedSource = new(
            supportedSession,
            _ => new TimetableReadSliceHttpClient(supportedHttp));

        Assert.True(supportedSource.CanReadRoomScope);
        Assert.True(new PilotModuleAvailability(FakeModuleAvailability.AllAvailable(), supportedSession)
            .IsPageAvailable("timetable-rooms"));
        TimetableReadScreenResponse screen = await supportedSource.LoadScreenAsync(
            "2026/2027",
            CycleCodes.Qualifiant,
            TimetableReadScopeKinds.Room,
            "Amphi");

        Assert.Equal(1, requestCount);
        Assert.Equal(TimetableReadScopeKinds.Room, screen.ViewKind);
        Assert.Equal("amphi", screen.ResolvedKey);
        Assert.Equal(55, supportedSession.LastConfigVersion);
        Assert.Equal(
            [
                new TimetableRoomOptionDto("amphi", "Amphi"),
                new TimetableRoomOptionDto("lab 1", "Lab 1"),
                new TimetableRoomOptionDto("salle 1", "Salle 1"),
            ],
            screen.AvailableRooms);
        Assert.Equal(3, screen.Activities.Count);
    }

    [Fact]
    public async Task TimetableViewModelBlocksRoomScopeOnOldBootstrapOrMissingPermissionWithZeroRoomHttp()
    {
        // 1. Old bootstrap (no SupportsTimetableRoomScope flag) -> CanViewRooms false, 0 room HTTP, 0 local DB.
        List<string> legacyRequests = [];
        using StubHttpMessageHandler legacyHandler = new(request =>
        {
            legacyRequests.Add(request.RequestUri!.PathAndQuery);
            return JsonResponse(HttpStatusCode.OK, BuildTeacherScreen("tafwij:T1"));
        });

        (PilotSessionState legacySession, FakeContextProvider legacyContext) = await CreateAuthenticatedPilotSessionAsync(
            Roles.Directeur,
            ["timetable", "timetable-students", "timetable-teachers", "timetable-rooms"],
            supportsTimetableRoomScope: false);

        using HttpClient legacyHttp = new(legacyHandler) { BaseAddress = new Uri("https://staging.example.test/") };
        using PilotTimetableReadSliceSource legacySource = new(
            legacySession,
            _ => new TimetableReadSliceHttpClient(legacyHttp));
        ThrowingWorkspaceSession legacyLocal = new();
        RecordingErrorSink legacyErrors = new();

        using (TimetableViewModel vm = new(legacyLocal, legacyContext, legacyContext, legacyErrors, remoteSource: legacySource))
        {
            Assert.False(vm.CanViewRooms);
            vm.SetNavigationParameter("rooms");
            await vm.ActivateAsync();

            Assert.Empty(legacyRequests);
            Assert.Equal(0, legacyLocal.LoadCalls);
            Assert.Empty(vm.RoomOptions);
            Assert.Empty(vm.RoomGridModel.Cells);
            Assert.Empty(vm.RoomBookingsSummary);
            Assert.Equal(0, vm.RoomOccupiedPeriods);
            Assert.Equal(0, vm.RoomTotalBookings);
            Assert.False(vm.RoomHasConflicts);

            int requestsBeforeTabSwitch = legacyRequests.Count;
            vm.ActiveTab = TimetableTab.Rooms;
            vm.SelectedRoom = "Amphi";
            await vm.RefreshRemoteSelectionAsync();

            Assert.Equal(requestsBeforeTabSwitch, legacyRequests.Count);
            Assert.Equal(0, legacyLocal.LoadCalls);
            Assert.Empty(vm.RoomGridModel.Cells);
            Assert.Empty(legacyErrors.Reported);
        }

        // 2. Supported server but missing "timetable-rooms" permission -> CanViewRooms false, 0 room HTTP, 0 local DB.
        List<string> forbiddenRequests = [];
        using StubHttpMessageHandler forbiddenHandler = new(request =>
        {
            forbiddenRequests.Add(request.RequestUri!.PathAndQuery);
            return JsonResponse(HttpStatusCode.OK, BuildTeacherScreen("tafwij:T1"));
        });

        (PilotSessionState forbiddenSession, FakeContextProvider forbiddenContext) = await CreateAuthenticatedPilotSessionAsync(
            Roles.Censeur,
            ["timetable", "timetable-students"],
            supportsTimetableRoomScope: true);

        using HttpClient forbiddenHttp = new(forbiddenHandler) { BaseAddress = new Uri("https://staging.example.test/") };
        using PilotTimetableReadSliceSource forbiddenSource = new(
            forbiddenSession,
            _ => new TimetableReadSliceHttpClient(forbiddenHttp));
        ThrowingWorkspaceSession forbiddenLocal = new();
        RecordingErrorSink forbiddenErrors = new();

        using (TimetableViewModel vm = new(forbiddenLocal, forbiddenContext, forbiddenContext, forbiddenErrors, remoteSource: forbiddenSource))
        {
            Assert.False(vm.CanViewRooms);
            vm.SetNavigationParameter("rooms");
            await vm.ActivateAsync();

            Assert.Empty(forbiddenRequests);
            Assert.Equal(0, forbiddenLocal.LoadCalls);
            Assert.Empty(vm.RoomOptions);
            Assert.Empty(vm.RoomGridModel.Cells);

            int requestsBeforeRefresh = forbiddenRequests.Count;
            vm.ActiveTab = TimetableTab.Rooms;
            vm.SelectedRoom = "Amphi";
            await vm.RefreshRemoteSelectionAsync();

            Assert.Equal(requestsBeforeRefresh, forbiddenRequests.Count);
            Assert.Equal(0, forbiddenLocal.LoadCalls);
            Assert.Empty(vm.RoomGridModel.Cells);
            Assert.Equal(0, vm.RoomOccupiedPeriods);
            Assert.Equal(0, vm.RoomTotalBookings);
            Assert.Empty(forbiddenErrors.Reported);
        }
    }

    [Fact]
    public async Task TimetableViewModelSupportsRoomAliasActivationFirstRoomAndSwitchWithJointMultiGroupAndOverlapStats()
    {
        List<string> requests = [];
        using StubHttpMessageHandler handler = new(request =>
        {
            requests.Add(request.RequestUri!.PathAndQuery);
            string? viewKind = TryGetQueryParam(request.RequestUri, "viewKind");
            string? key = TryGetQueryParam(request.RequestUri, "key");
            bool autoSelect = string.Equals(TryGetQueryParam(request.RequestUri, "autoSelect"), "true", StringComparison.OrdinalIgnoreCase);

            TimetableReadScreenResponse payload = string.Equals(viewKind, TimetableReadScopeKinds.Room, StringComparison.Ordinal)
                ? BuildRoomScreen(key ?? (autoSelect ? "amphi" : null))
                : BuildTeacherScreen("tafwij:T1");

            return JsonResponse(HttpStatusCode.OK, payload);
        });

        (PilotSessionState sessionState, FakeContextProvider context) = await CreateAuthenticatedPilotSessionAsync(
            Roles.Directeur,
            ["timetable", "timetable-students", "timetable-teachers", "timetable-rooms"],
            supportsTimetableRoomScope: true);

        using HttpClient httpClient = new(handler) { BaseAddress = new Uri("https://staging.example.test/") };
        using PilotTimetableReadSliceSource remoteSource = new(
            sessionState,
            _ => new TimetableReadSliceHttpClient(httpClient));

        ThrowingWorkspaceSession localSession = new();
        RecordingErrorSink errors = new();
        using var store = new PilotTimetableDataStore(sessionState, new PilotIdempotentOperationRunner());

        using TimetableViewModel vm = new(
            localSession,
            context,
            context,
            errors,
            remoteSource: remoteSource,
            timetableDataStore: store);

        Assert.True(vm.IsReadOnlyRemoteMode);
        Assert.True(vm.CanViewRooms);

        // 1. Alias-style activation ("rooms") loads first room in strictly 1 HTTP round-trip, 0 local DB.
        vm.SetNavigationParameter("rooms");
        await vm.ActivateAsync();

        Assert.Single(requests);
        Assert.Contains("viewKind=room", requests[0], StringComparison.Ordinal);
        Assert.Contains("autoSelect=true", requests[0], StringComparison.Ordinal);
        Assert.Equal(0, localSession.LoadCalls);
        Assert.Equal(TimetableTab.Rooms, vm.ActiveTab);
        Assert.Equal(["Amphi", "Lab 1", "Salle 1"], vm.RoomOptions);
        Assert.Equal("Amphi", vm.SelectedRoom);

        // Joint activity (2 rows sharing SourceActivityId) + 1 multi-group activity -> no room overlap clash.
        Assert.False(vm.RoomHasConflicts);
        Assert.Equal(3, vm.RoomOccupiedPeriods); // Mon H1-H2 (2) + Tue H2 (1)
        Assert.Equal(3, vm.RoomTotalBookings);
        Assert.Equal(6.25, vm.RoomUtilizationPercentage, precision: 2);
        Assert.StartsWith("3 / 48", vm.RoomUtilizationText, StringComparison.Ordinal);
        Assert.Equal(3, vm.RoomGridModel.Cells.Count);
        Assert.Equal(3, vm.RoomBookingsSummary.Count);
        Assert.Contains(vm.RoomBookingsSummary, item => item.ClassGroup == "1BAC-1:G1 + 1BAC-2:G1" && item.WeeklyHours == 1);

        // 2. Switching room issues strictly 1 scoped HTTP request and computes overlap clash + tracks.
        vm.SelectedRoom = "Salle 1";
        await vm.RefreshRemoteSelectionAsync();

        Assert.Equal(2, requests.Count);
        Assert.Contains("viewKind=room", requests[1], StringComparison.Ordinal);
        Assert.Equal(0, localSession.LoadCalls);
        Assert.Equal("Salle 1", vm.SelectedRoom);
        Assert.True(vm.RoomHasConflicts);
        Assert.Equal(2, vm.RoomOccupiedPeriods); // Wed H1-H2 (2) overlapped with Wed H2 (1) => 2 unique periods
        Assert.Equal(2, vm.RoomTotalBookings);
        Assert.Equal(2, vm.RoomGridModel.Cells.Count);
        Assert.Contains(vm.RoomGridModel.Cells, c => c.CellHeight.HasValue);

        // 3. Re-refreshing unchanged selection issues 0 additional HTTP requests.
        await vm.RefreshRemoteSelectionAsync();
        Assert.Equal(2, requests.Count);
        Assert.Empty(errors.Reported);
    }

    [Fact]
    public async Task TimetableViewModelHandlesStaleRoomResponsesAndUnknownSelectionCleanly()
    {
        List<string> requests = [];
        TaskCompletionSource<bool> slowSalle1Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<TimetableReadScreenResponse> releaseSlowSalle1 = new(TaskCreationOptions.RunContinuationsAsynchronously);

        using AsyncStubHttpMessageHandler handler = new(async (request, _) =>
        {
            requests.Add(request.RequestUri!.PathAndQuery);
            string? key = TryGetQueryParam(request.RequestUri, "key");
            string normalized = RoomIdentity.NormalizeRoomKey(key);

            if (normalized == "salle 1")
            {
                slowSalle1Started.TrySetResult(true);
                TimetableReadScreenResponse delayed = await releaseSlowSalle1.Task.ConfigureAwait(false);
                return JsonResponse(HttpStatusCode.OK, delayed);
            }

            if (normalized == "ghost-room")
            {
                return JsonResponse(HttpStatusCode.OK, BuildRoomScreen(null) with
                {
                    AvailableRooms = [new TimetableRoomOptionDto("amphi", "Amphi")],
                });
            }

            bool autoSelect = string.Equals(TryGetQueryParam(request.RequestUri, "autoSelect"), "true", StringComparison.OrdinalIgnoreCase);
            return JsonResponse(HttpStatusCode.OK, BuildRoomScreen(key ?? (autoSelect ? "amphi" : null)));
        });

        (PilotSessionState sessionState, FakeContextProvider context) = await CreateAuthenticatedPilotSessionAsync(
            Roles.Directeur,
            ["timetable", "timetable-students", "timetable-teachers", "timetable-rooms"],
            supportsTimetableRoomScope: true);

        using HttpClient httpClient = new(handler) { BaseAddress = new Uri("https://staging.example.test/") };
        using PilotTimetableReadSliceSource remoteSource = new(
            sessionState,
            _ => new TimetableReadSliceHttpClient(httpClient));

        ThrowingWorkspaceSession localSession = new();
        RecordingErrorSink errors = new();

        using TimetableViewModel vm = new(
            localSession,
            context,
            context,
            errors,
            remoteSource: remoteSource);

        vm.SetNavigationParameter("rooms");
        await vm.ActivateAsync();
        Assert.Equal("Amphi", vm.SelectedRoom);

        // 1. Rapid switch: start slow "Salle 1", supersede with fast "Lab 1" before "Salle 1" finishes.
        vm.SelectedRoom = "Salle 1";
        await slowSalle1Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Task supersededLoad = vm.RefreshRemoteSelectionAsync();

        vm.SelectedRoom = "Lab 1";
        await vm.RefreshRemoteSelectionAsync();

        // Release stale "Salle 1" response after "Lab 1" has already rendered.
        releaseSlowSalle1.TrySetResult(BuildRoomScreen("salle 1"));
        await supersededLoad.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal("Lab 1", vm.SelectedRoom);
        Assert.False(vm.RoomHasConflicts);
        Assert.Equal(1, vm.RoomOccupiedPeriods);
        Assert.Equal(1, vm.RoomTotalBookings);
        TimetableGridCell labCell = Assert.Single(vm.RoomGridModel.Cells);
        Assert.Equal("2BAC-1", labCell.HeaderPrimaryText);

        // 2. Stale/missing room key where server returns ResolvedKey=null & empty Activities clears prior room grid/stats.
        vm.SelectedRoom = "ghost-room";
        await vm.RefreshRemoteSelectionAsync();

        Assert.Equal("Amphi", Assert.Single(vm.RoomOptions));
        Assert.Empty(vm.SelectedRoom);
        Assert.Empty(vm.RoomGridModel.Cells);
        Assert.Empty(vm.RoomBookingsSummary);
        Assert.Equal(0, vm.RoomOccupiedPeriods);
        Assert.Equal(0, vm.RoomTotalBookings);
        Assert.False(vm.RoomHasConflicts);
        Assert.Equal(0, localSession.LoadCalls);
        Assert.Empty(errors.Reported);
    }

    [Fact]
    public async Task TimetableViewModelLoadsRoomsWhenSwitchingFromTeachersTabToRoomsTabWithOneRequestPerGesture()
    {
        List<string> requests = [];
        using StubHttpMessageHandler handler = new(request =>
        {
            requests.Add(request.RequestUri!.PathAndQuery);
            string? viewKind = TryGetQueryParam(request.RequestUri, "viewKind");
            string? key = TryGetQueryParam(request.RequestUri, "key");
            bool autoSelect = string.Equals(TryGetQueryParam(request.RequestUri, "autoSelect"), "true", StringComparison.OrdinalIgnoreCase);

            TimetableReadScreenResponse payload = string.Equals(viewKind, TimetableReadScopeKinds.Room, StringComparison.Ordinal)
                ? BuildRoomScreen(key ?? (autoSelect ? "amphi" : null))
                : BuildTeacherScreen("tafwij:T1");

            return JsonResponse(HttpStatusCode.OK, payload);
        });

        (PilotSessionState sessionState, FakeContextProvider context) = await CreateAuthenticatedPilotSessionAsync(
            Roles.Directeur,
            ["timetable", "timetable-students", "timetable-teachers", "timetable-rooms"],
            supportsTimetableRoomScope: true);

        using HttpClient httpClient = new(handler) { BaseAddress = new Uri("https://staging.example.test/") };
        using PilotTimetableReadSliceSource remoteSource = new(
            sessionState,
            _ => new TimetableReadSliceHttpClient(httpClient));

        ThrowingWorkspaceSession localSession = new();
        RecordingErrorSink errors = new();

        using TimetableViewModel vm = new(
            localSession,
            context,
            context,
            errors,
            remoteSource: remoteSource);

        await vm.ActivateAsync();
        Assert.Single(requests);
        Assert.Contains("viewKind=teacher", requests[0], StringComparison.Ordinal);
        Assert.Empty(vm.RoomOptions);

        // Switching to Rooms tab loads the first room in 1 scoped request.
        vm.ActiveTab = TimetableTab.Rooms;
        await vm.RefreshRemoteSelectionAsync();

        Assert.Equal(2, requests.Count);
        Assert.Contains("viewKind=room", requests[1], StringComparison.Ordinal);
        Assert.Contains("autoSelect=true", requests[1], StringComparison.Ordinal);
        Assert.Equal(["Amphi", "Lab 1", "Salle 1"], vm.RoomOptions);
        Assert.Equal("Amphi", vm.SelectedRoom);
        Assert.Equal(3, vm.RoomTotalBookings);

        // Switching to another room issues 1 additional scoped request.
        vm.SelectedRoom = "Lab 1";
        await vm.RefreshRemoteSelectionAsync();

        Assert.Equal(3, requests.Count);
        Assert.Contains("viewKind=room", requests[2], StringComparison.Ordinal);
        Assert.Equal(1, vm.RoomOccupiedPeriods);
        Assert.Equal(1, vm.RoomTotalBookings);
        Assert.Equal(0, localSession.LoadCalls);
        Assert.Empty(errors.Reported);
    }

    private static Task<(PilotSessionState Session, FakeContextProvider Context)> CreateAuthenticatedPilotSessionAsync(
        string role,
        string[] allowedPages) =>
        CreateAuthenticatedPilotSessionAsync(role, allowedPages, supportsTimetableRoomScope: false);

    private static async Task<(PilotSessionState Session, FakeContextProvider Context)> CreateAuthenticatedPilotSessionAsync(
        string role,
        string[] allowedPages,
        bool supportsTimetableRoomScope)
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
            [])
        {
            SupportsTimetableRoomScope = supportsTimetableRoomScope,
        };
        await sessionState.RefreshBootstrapAsync();

        return (sessionState, new FakeContextProvider());
    }

    private static TimetableReadScreenResponse BuildTeacherScreen(string teacherKey) =>
        new(
            CycleCodes.Qualifiant,
            "2026/2027",
            TimetableReadScopeKinds.Teacher,
            teacherKey,
            teacherKey,
            HasTimetable: true,
            Revision: 3,
            GenerationId: "gen-1",
            TotalTeacherCount: 2,
            TotalSubjectCount: 2,
            TotalClassCount: 2,
            AvailableSubjects: ["الرياضيات", "الفيزياء"],
            AvailableSections:
            [
                new TimetableSectionOptionDto("1BAC-1", "1BAC"),
                new TimetableSectionOptionDto("1BAC-2", "1BAC"),
            ],
            AvailableTeachers:
            [
                new TimetableTeacherOptionDto("tafwij:T1", "أستاذ الرياضيات", "أستاذ الرياضيات", 10, "1BAC-1", ["الرياضيات"], ["MATH"]),
                new TimetableTeacherOptionDto("tafwij:T2", "أستاذ الفيزياء", "أستاذ الفيزياء", 11, "1BAC-1", ["الفيزياء"], ["PC"]),
            ],
            Activities:
            [
                new ScopedTimetableActivityDto(
                    "act-t1",
                    teacherKey,
                    10,
                    "أستاذ الرياضيات",
                    "MATH",
                    "الرياضيات",
                    "1BAC-1",
                    [new ScopedStudentGroupDto("1BAC-1", null, "1BAC-1", "1BAC-1")],
                    [new ScopedStudentGroupDto("1BAC-1", null, "1BAC-1", "1BAC-1")],
                    null,
                    "Salle 1",
                    TimetableDays.Monday,
                    0,
                    "Morning",
                    "H1",
                    1,
                    2,
                    null),
            ]);

    private static TimetableReadScreenResponse BuildSectionScreen(string section) =>
        new(
            CycleCodes.Qualifiant,
            "2026/2027",
            TimetableReadScopeKinds.Section,
            section,
            section,
            HasTimetable: true,
            Revision: 3,
            GenerationId: "gen-1",
            TotalTeacherCount: 2,
            TotalSubjectCount: 2,
            TotalClassCount: 2,
            AvailableSubjects: ["الرياضيات", "الفيزياء"],
            AvailableSections:
            [
                new TimetableSectionOptionDto("1BAC-1", "1BAC"),
                new TimetableSectionOptionDto("1BAC-2", "1BAC"),
            ],
            AvailableTeachers:
            [
                new TimetableTeacherOptionDto("tafwij:T1", "أستاذ الرياضيات", "أستاذ الرياضيات", 10, "1BAC-1", ["الرياضيات"], ["MATH"]),
                new TimetableTeacherOptionDto("tafwij:T2", "أستاذ الفيزياء", "أستاذ الفيزياء", 11, "1BAC-1", ["الفيزياء"], ["PC"]),
            ],
            Activities:
            [
                new ScopedTimetableActivityDto(
                    "act-g1",
                    "tafwij:T2",
                    11,
                    "أستاذ الفيزياء",
                    "PC",
                    "الفيزياء",
                    "FET_1BAC:G1",
                    [new ScopedStudentGroupDto("1BAC-1", "G1", "1BAC-1:G1", "FET_1BAC:G1")],
                    [new ScopedStudentGroupDto("1BAC-1", "G1", "1BAC-1:G1", "FET_1BAC:G1")],
                    null,
                    "Lab 1",
                    TimetableDays.Monday,
                    0,
                    "Morning",
                    "H1",
                    1,
                    1,
                    null),
                new ScopedTimetableActivityDto(
                    "act-g2",
                    "tafwij:T1",
                    10,
                    "أستاذ الرياضيات",
                    "MATH",
                    "الرياضيات",
                    "FET_1BAC:G2",
                    [new ScopedStudentGroupDto("1BAC-1", "G2", "1BAC-1:G2", "FET_1BAC:G2")],
                    [new ScopedStudentGroupDto("1BAC-1", "G2", "1BAC-1:G2", "FET_1BAC:G2")],
                    null,
                    "Salle 2",
                    TimetableDays.Monday,
                    0,
                    "Morning",
                    "H1",
                    1,
                    1,
                    null),
                new ScopedTimetableActivityDto(
                    "act-joint",
                    "tafwij:T1",
                    10,
                    "أستاذ الرياضيات",
                    "MATH",
                    "الرياضيات",
                    "1BAC-1 + 1BAC-2",
                    [
                        new ScopedStudentGroupDto("1BAC-1", null, "1BAC-1", "FET_1BAC1"),
                        new ScopedStudentGroupDto("1BAC-2", null, "1BAC-2", "FET_1BAC2"),
                    ],
                    [new ScopedStudentGroupDto("1BAC-1", null, "1BAC-1", "FET_1BAC1")],
                    ["1BAC-1", "1BAC-2"],
                    "Amphi",
                    TimetableDays.Tuesday,
                    1,
                    "Morning",
                    "H2",
                    1,
                    1,
                    "joint-src"),
            ]);

    private static IReadOnlyList<TimetableRoomOptionDto> DefaultRoomOptions() =>
    [
        new TimetableRoomOptionDto("amphi", "Amphi"),
        new TimetableRoomOptionDto("lab 1", "Lab 1"),
        new TimetableRoomOptionDto("salle 1", "Salle 1"),
    ];

    private static TimetableReadScreenResponse BuildRoomScreen(string? requestedKey)
    {
        string normalized = RoomIdentity.NormalizeRoomKey(requestedKey);
        string? resolvedKey = normalized switch
        {
            "amphi" => "amphi",
            "lab 1" => "lab 1",
            "salle 1" => "salle 1",
            _ => null,
        };

        IReadOnlyList<ScopedTimetableActivityDto> activities = resolvedKey switch
        {
            "amphi" =>
            [
                new ScopedTimetableActivityDto(
                    "act-joint-1",
                    "tafwij:T1",
                    10,
                    "أستاذ الرياضيات",
                    "MATH",
                    "الرياضيات",
                    "1BAC-1",
                    [new ScopedStudentGroupDto("1BAC-1", null, "1BAC-1", "FET_1BAC1")],
                    [new ScopedStudentGroupDto("1BAC-1", null, "1BAC-1", "FET_1BAC1")],
                    ["1BAC-1", "1BAC-2"],
                    "Amphi",
                    TimetableDays.Monday,
                    0,
                    "Morning",
                    "H1",
                    1,
                    2,
                    "joint-src-1"),
                new ScopedTimetableActivityDto(
                    "act-joint-2",
                    "tafwij:T1",
                    10,
                    "أستاذ الرياضيات",
                    "MATH",
                    "الرياضيات",
                    "1BAC-2",
                    [new ScopedStudentGroupDto("1BAC-2", null, "1BAC-2", "FET_1BAC2")],
                    [new ScopedStudentGroupDto("1BAC-2", null, "1BAC-2", "FET_1BAC2")],
                    ["1BAC-1", "1BAC-2"],
                    "Amphi",
                    TimetableDays.Monday,
                    0,
                    "Morning",
                    "H1",
                    1,
                    2,
                    "joint-src-1"),
                new ScopedTimetableActivityDto(
                    "act-multi",
                    "tafwij:T2",
                    11,
                    "أستاذ الفيزياء",
                    "PC",
                    "الفيزياء",
                    "1BAC-1:G1 + 1BAC-2:G1",
                    [
                        new ScopedStudentGroupDto("1BAC-1", "G1", "1BAC-1:G1", "FET_1BAC1:G1"),
                        new ScopedStudentGroupDto("1BAC-2", "G1", "1BAC-2:G1", "FET_1BAC2:G1"),
                    ],
                    [
                        new ScopedStudentGroupDto("1BAC-1", "G1", "1BAC-1:G1", "FET_1BAC1:G1"),
                        new ScopedStudentGroupDto("1BAC-2", "G1", "1BAC-2:G1", "FET_1BAC2:G1"),
                    ],
                    ["1BAC-1:G1", "1BAC-2:G1"],
                    "Amphi",
                    TimetableDays.Tuesday,
                    1,
                    "Morning",
                    "H2",
                    2,
                    1,
                    null),
            ],
            "salle 1" =>
            [
                new ScopedTimetableActivityDto(
                    "act-ov-1",
                    "tafwij:T1",
                    10,
                    "أستاذ الرياضيات",
                    "MATH",
                    "الرياضيات",
                    "1BAC-1",
                    [new ScopedStudentGroupDto("1BAC-1", null, "1BAC-1", "1BAC-1")],
                    [new ScopedStudentGroupDto("1BAC-1", null, "1BAC-1", "1BAC-1")],
                    null,
                    "Salle 1",
                    TimetableDays.Wednesday,
                    2,
                    "Morning",
                    "H1",
                    1,
                    2,
                    null),
                new ScopedTimetableActivityDto(
                    "act-ov-2",
                    "tafwij:T2",
                    11,
                    "أستاذ الفيزياء",
                    "PC",
                    "الفيزياء",
                    "2BAC-1",
                    [new ScopedStudentGroupDto("2BAC-1", null, "2BAC-1", "2BAC-1")],
                    [new ScopedStudentGroupDto("2BAC-1", null, "2BAC-1", "2BAC-1")],
                    null,
                    "Salle 1",
                    TimetableDays.Wednesday,
                    2,
                    "Morning",
                    "H2",
                    2,
                    1,
                    null),
            ],
            "lab 1" =>
            [
                new ScopedTimetableActivityDto(
                    "act-lab-1",
                    "tafwij:T2",
                    11,
                    "أستاذ الفيزياء",
                    "PC",
                    "الفيزياء",
                    "2BAC-1",
                    [new ScopedStudentGroupDto("2BAC-1", null, "2BAC-1", "2BAC-1")],
                    [new ScopedStudentGroupDto("2BAC-1", null, "2BAC-1", "2BAC-1")],
                    null,
                    "Lab 1",
                    TimetableDays.Thursday,
                    3,
                    "Afternoon",
                    "H1",
                    1,
                    1,
                    null),
            ],
            _ => [],
        };

        return new TimetableReadScreenResponse(
            CycleCodes.Qualifiant,
            "2026/2027",
            TimetableReadScopeKinds.Room,
            requestedKey,
            resolvedKey,
            HasTimetable: true,
            Revision: 3,
            GenerationId: "gen-1",
            TotalTeacherCount: 2,
            TotalSubjectCount: 2,
            TotalClassCount: 2,
            AvailableSubjects: ["الرياضيات", "الفيزياء"],
            AvailableSections:
            [
                new TimetableSectionOptionDto("1BAC-1", "1BAC"),
                new TimetableSectionOptionDto("1BAC-2", "1BAC"),
                new TimetableSectionOptionDto("2BAC-1", "2BAC"),
            ],
            AvailableTeachers:
            [
                new TimetableTeacherOptionDto("tafwij:T1", "أستاذ الرياضيات", "أستاذ الرياضيات", 10, "1BAC-1", ["الرياضيات"], ["MATH"]),
                new TimetableTeacherOptionDto("tafwij:T2", "أستاذ الفيزياء", "أستاذ الفيزياء", 11, "1BAC-1 + 2BAC-1", ["الفيزياء"], ["PC"]),
            ],
            Activities: activities)
        {
            AvailableRooms = DefaultRoomOptions(),
        };
    }

    private static string? TryGetQueryParam(Uri uri, string paramName)
    {
        string query = uri.Query;
        if (string.IsNullOrEmpty(query))
        {
            return null;
        }

        foreach (string pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = pair.IndexOf('=');
            string key = eq >= 0 ? Uri.UnescapeDataString(pair[..eq]) : Uri.UnescapeDataString(pair);
            if (string.Equals(key, paramName, StringComparison.Ordinal))
            {
                return eq >= 0 ? Uri.UnescapeDataString(pair[(eq + 1)..]) : string.Empty;
            }
        }

        return null;
    }

    private static HttpResponseMessage JsonResponse<T>(HttpStatusCode status, T body) =>
        new(status)
        {
            Content = new StringContent(JsonSerializer.Serialize(body, JsonOptions), Encoding.UTF8, "application/json"),
        };

    private sealed class LocalDisabledRemoteSource : ITimetableReadSliceSource
    {
        public bool IsRemote => false;
        public Task<TimetableReadScreenResponse> LoadScreenAsync(
            string schoolYear, string cycleCode, string viewKind, string? key, bool autoSelectDefault = false, CancellationToken ct = default) =>
            throw new InvalidOperationException("Remote source should not be called when IsRemote is false.");
    }

    private sealed class ThrowingWorkspaceSession : ITimetableWorkspaceSession
    {
        public int LoadCalls { get; private set; }
        public ITimetableWorkspace? CurrentWorkspace => null;
        public string? CurrentSchoolYear => null;
        public string? CurrentCycleCode => null;
        public bool HasActiveWorkspace => false;
        public bool IsDirty => false;
        public TimetableSaveResult? LastExitSaveFailure => null;
        public ITimetableWorkspace GetOrCreateWorkspace(string schoolYear, string cycleCode, TimetableDocument baseline, int revision, string generationId, TimetableValidationPolicy? policy = null, OtherCycleOccupancy? otherCycles = null) =>
            throw new InvalidOperationException("Local workspace should not be created in remote mode.");
        public Task<ITimetableWorkspace> GetOrLoadWorkspaceAsync(string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            LoadCalls++;
            throw new InvalidOperationException("Local workspace should not be loaded in remote mode.");
        }
        public void ResetWorkspace(string? schoolYear = null, string? cycleCode = null) { }
        public void NotifyExternalModification(string schoolYear, string cycleCode) { }
        public Task NotifyExternalModificationAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => Task.CompletedTask;
        public bool IsInternalDestination(string? pageId) => false;
        public Task<bool> HandleExitAsync(Func<Task<WorkspaceExitChoice>> promptChoice, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> HandleExitAsync(WorkspaceExitChoice choice, CancellationToken ct = default) => Task.FromResult(true);
    }

    private sealed class StubWorkspaceSession : ITimetableWorkspaceSession
    {
        private TimetableWorkspace? _workspace;
        public int LoadCalls { get; private set; }
        public ITimetableWorkspace? CurrentWorkspace => _workspace;
        public string? CurrentSchoolYear => _workspace?.SchoolYear;
        public string? CurrentCycleCode => _workspace?.CycleCode;
        public bool HasActiveWorkspace => _workspace is not null;
        public bool IsDirty => false;
        public TimetableSaveResult? LastExitSaveFailure => null;
        public ITimetableWorkspace GetOrCreateWorkspace(string schoolYear, string cycleCode, TimetableDocument baseline, int revision, string generationId, TimetableValidationPolicy? policy = null, OtherCycleOccupancy? otherCycles = null) =>
            throw new NotSupportedException();
        public Task<ITimetableWorkspace> GetOrLoadWorkspaceAsync(string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            LoadCalls++;
            _workspace = new TimetableWorkspace(new TimetableValidator(), schoolYear, cycleCode);
            _workspace.Initialize(new TimetableDocument(), 1, "gen-local");
            return Task.FromResult<ITimetableWorkspace>(_workspace);
        }
        public void ResetWorkspace(string? schoolYear = null, string? cycleCode = null) { }
        public void NotifyExternalModification(string schoolYear, string cycleCode) { }
        public Task NotifyExternalModificationAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => Task.CompletedTask;
        public bool IsInternalDestination(string? pageId) => false;
        public Task<bool> HandleExitAsync(Func<Task<WorkspaceExitChoice>> promptChoice, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> HandleExitAsync(WorkspaceExitChoice choice, CancellationToken ct = default) => Task.FromResult(true);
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
            SessionToken = "tok-timetable-1";
            return Task.FromResult(new LoginResponse(
                SessionToken,
                DateTimeOffset.UtcNow.AddHours(1),
                new SessionInfoDto(1, request.UserName, "user@school.test", role, false, [CycleCodes.Qualifiant], "2026/2027", 1)));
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
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }

    private sealed class AsyncStubHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            responder(request, cancellationToken);
    }
}
