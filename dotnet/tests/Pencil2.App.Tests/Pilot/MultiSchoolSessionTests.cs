// Wave 3 batch 08 (agent 4): desktop multi-school session behavior.
// Client-side halves of acceptance tests T05 (school pinned through the forced
// password change), T14 (draft isolation across schools on one workstation),
// T15 (late responses after a school switch are discarded) and T20 (invalid
// school code rejected before any network call; single mode preserved).
// No PostgreSQL, no server process: the HTTP layer is a recording stub.
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Pencil2.App.InputProtection;
using Pencil2.App.Services;
using Pencil2.App.Services.Pilot;
using Pencil2.App.Startup;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.App.Timetable;
using Pencil2.Application.Auth;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Xunit;
using AppLoginRequest = Pencil2.App.Startup.LoginRequest;

namespace Pencil2.App.Tests.Pilot;

public sealed class MultiSchoolSessionTests
{
    private static readonly Uri ServerUri = new("https://staging.example.test/");
    private static readonly Guid TenantA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid TenantB = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private static ServerPilotOptions RoutingOptions() =>
        new(Enabled: true) { TenantRoutingEnabled = true };

    private static SessionInfoDto SessionFor(SchoolSessionIdentity? school, long configVersion = 1) => new(
        1,
        "directeur",
        null,
        Roles.Directeur,
        false,
        [CycleCodes.Collegial],
        "2026/2027",
        configVersion)
    {
        School = school,
    };

    private static LoginResponse LoginFor(string token, SchoolSessionIdentity? school) =>
        new(token, DateTimeOffset.UtcNow.AddHours(8), SessionFor(school));

    private static PilotSessionState SessionWith(HttpMessageHandler handler, ServerPilotOptions options)
    {
        HttpClient http = new(handler) { BaseAddress = ServerUri };
        Pencil2.Contracts.Client.Pencil2HttpPilotClient client = new(http);
        return new PilotSessionState(options, new SessionContext(), _ => client);
    }

    // T20: in tenant-routing mode an invalid school code fails the login before
    // any HTTP request is made, so no school database can be probed without it.
    [Theory]
    [InlineData("")]
    [InlineData("bad code!")]
    [InlineData("DEMO--A")]
    public async Task T20InvalidSchoolCodeIsRejectedBeforeAnyNetworkCall(string schoolCode)
    {
        RecordingHandler handler = new(_ => new HttpResponseMessage(HttpStatusCode.OK));
        using PilotSessionState session = SessionWith(handler, RoutingOptions());
        LoginViewModel vm = new(null, null, new RecordingErrorSink(), session)
        {
            ServerUrl = ServerUri.AbsoluteUri,
            Username = "directeur",
            SchoolCode = schoolCode,
        };
        bool failed = false;
        vm.LoginFailed += () => failed = true;

        bool ok = await vm.LoginAsync(new AppLoginRequest("Secret123!", RememberMe: false));

        Assert.False(ok);
        Assert.True(failed);
        Assert.False(string.IsNullOrEmpty(vm.ErrorMessage));
        Assert.Equal(0, handler.CallCount);
        Assert.False(session.IsAuthenticated);
    }

    // T20 + single mode: with tenant routing off, login needs no school code,
    // sends no X-School-Code header and keeps the assembly app version.
    [Fact]
    public async Task T20SingleModeLoginSendsNoSchoolCodeAndNeedsNoSchoolIdentity()
    {
        RecordingHandler handler = new(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(LoginFor("token-single", school: null)),
        });
        ServerPilotOptions options = new(Enabled: true);
        using PilotSessionState session = SessionWith(handler, options);
        LoginViewModel vm = new(null, null, new RecordingErrorSink(), session)
        {
            ServerUrl = ServerUri.AbsoluteUri,
            Username = "directeur",
        };
        bool succeeded = false;
        vm.LoginSucceeded += () => succeeded = true;

        bool ok = await vm.LoginAsync(new AppLoginRequest("Secret123!", RememberMe: false));

        Assert.True(ok);
        Assert.True(succeeded);
        Assert.True(session.IsAuthenticated);
        Assert.Null(session.School);
        Assert.Null(handler.LastSchoolCodeHeader);
        // The assembly version can legitimately coincide with the multi-school minimum.
        Version assemblyVersion = typeof(ServerPilotOptions).Assembly.GetName().Version!;
        Assert.Equal(assemblyVersion.ToString(3), handler.LastAppVersionHeader);
    }

    // T05: the school entered at login stays pinned through the forced password
    // change even if the field is edited afterwards, and the one-time reference
    // issued with the change-required response is carried back.
    [Fact]
    public async Task T05PasswordChangeKeepsLoginSchoolAndReferenceAfterFieldEdit()
    {
        string? changeSchoolHeader = null;
        string? changeBody = null;
        RecordingHandler handler = new(request =>
        {
            if (request.RequestUri?.AbsolutePath == "/api/v1/auth/login")
            {
                return new HttpResponseMessage(HttpStatusCode.Forbidden)
                {
                    Content = JsonContent.Create(
                        new ApiErrorResponse(
                            LoginService.PasswordChangeRequiredCode,
                            "Password change required.")
                        {
                            PasswordChangeReference = "ref-t05",
                        }),
                };
            }

            if (request.RequestUri?.AbsolutePath == "/api/v1/auth/change-password")
            {
                changeSchoolHeader = request.Headers.TryGetValues(Pencil2HttpHeaders.SchoolCode, out IEnumerable<string>? values)
                    ? Assert.Single(values)
                    : null;
                changeBody = request.Content?.ReadAsStringAsync().GetAwaiter().GetResult();
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(LoginFor("token-a", new SchoolSessionIdentity(TenantA, "DEMO-A", 1))),
                };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        using PilotSessionState session = SessionWith(handler, RoutingOptions());
        LoginViewModel vm = new(null, null, new RecordingErrorSink(), session)
        {
            ServerUrl = ServerUri.AbsoluteUri,
            Username = "directeur",
            SchoolCode = "demo-a",
            PilotChangePasswordClientFactory = _ => new HttpClient(handler) { BaseAddress = ServerUri },
        };
        bool changeRequired = false;
        bool succeeded = false;
        vm.PasswordChangeRequired += () => changeRequired = true;
        vm.LoginSucceeded += () => succeeded = true;

        bool loginOk = await vm.LoginAsync(new AppLoginRequest("Temp-passw0rd!", RememberMe: false));

        Assert.False(loginOk);
        Assert.True(changeRequired);
        Assert.Equal("DEMO-A", vm.PasswordChangeSchoolCode);
        Assert.False(session.IsAuthenticated);

        // Tamper after the login step: the change must still target DEMO-A only.
        vm.SchoolCode = "DEMO-B";

        bool changed = await vm.ChangePasswordAsync(
            new PasswordChangeRequest("Temp-passw0rd!", "New-passw0rd!", "New-passw0rd!"));

        Assert.True(changed);
        Assert.True(succeeded);
        Assert.Equal("DEMO-A", changeSchoolHeader);
        Assert.Contains("ref-t05", changeBody);
        Assert.Equal(TenantA, session.School?.TenantId);
        Assert.Equal("DEMO-A", session.School?.LoginCode);
    }

    // T15: a response captured under school A can neither execute nor refresh
    // after the session switches to school B, and a drifted /auth/me identity
    // ends the session instead of updating the new school's screen.
    [Fact]
    public async Task T15StaleScopeAfterSchoolSwitchIsDiscardedAndMeDriftEndsSession()
    {
        int loginCount = 0;
        SchoolSessionIdentity schoolB = new(TenantB, "DEMO-B", 1);
        RecordingHandler handler = new(request =>
        {
            if (request.RequestUri?.AbsolutePath == "/api/v1/auth/login")
            {
                // 1: initial A login, 2: A re-login after the drift, 3: switch to B.
                loginCount++;
                return loginCount == 3
                    ? new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = JsonContent.Create(LoginFor("token-b", schoolB)),
                    }
                    : new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = JsonContent.Create(LoginFor("token-a", new SchoolSessionIdentity(TenantA, "DEMO-A", 1))),
                    };
            }

            if (request.RequestUri?.AbsolutePath == "/api/v1/auth/me")
            {
                // Server now reports school B while the snapshot still pins A (when
                // called below with the A session) — the drift must end the session.
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(SessionFor(schoolB)),
                };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        using PilotSessionState session = SessionWith(handler, RoutingOptions());

        await session.LoginAsync(ServerUri, "directeur", "Secret123!", "DEMO-A");
        PilotSessionState.RequestScope scopeA = session.CaptureScope();
        Assert.Equal("DEMO-A", scopeA.SchoolCode);
        Assert.True(session.IsCurrentDraftScope(scopeA, 1));

        // /me drift under the A session ends it.
        Pencil2ApiException drift = await Assert.ThrowsAsync<Pencil2.Contracts.Client.Pencil2ApiException>(
            () => session.RefreshMeAsync());
        Assert.Equal("SCHOOL_MISMATCH", drift.ErrorCode);
        Assert.False(session.IsAuthenticated);

        // Re-login as A, capture a scope, then switch to B: the A scope is stale.
        await session.LoginAsync(ServerUri, "directeur", "Secret123!", "DEMO-A");
        scopeA = session.CaptureScope();
        await session.LoginAsync(ServerUri, "directeur", "Secret123!", "DEMO-B");
        Assert.Equal("DEMO-B", session.School?.LoginCode);

        bool invoked = false;
        await Assert.ThrowsAsync<BusinessRuleException>(() => session.ExecuteAsync(
            scopeA,
            (_, _) =>
            {
                invoked = true;
                return Task.FromResult(1);
            },
            CancellationToken.None));
        Assert.False(invoked);
        Assert.False(session.IsCurrentDraftScope(scopeA, 1));
    }

    // T14 (remembered login): the school code round-trips normalized, and a
    // legacy file without the code still loads URL + user name with a null code.
    [Fact]
    public void T14RememberedLoginRoundTripsSchoolCodeAndLegacyFileStaysLoadable()
    {
        string path = Path.Combine(Path.GetTempPath(), "pencil2-remembered-" + Guid.NewGuid().ToString("N"), "pilot-login.json");
        try
        {
            RememberedPilotLogin remembered = new(path);
            remembered.Save("https://staging.example.test/", "directeur", "demo-a");

            RememberedPilotCredentials loaded = remembered.Load();
            Assert.Equal("https://staging.example.test/", loaded.ServerUrl);
            Assert.Equal("directeur", loaded.UserName);
            Assert.Equal("DEMO-A", loaded.SchoolCode);

            File.WriteAllText(path, "{\"serverUrl\":\"https://staging.example.test/\",\"userName\":\"directeur\"}");
            RememberedPilotCredentials legacy = remembered.Load();
            Assert.Equal("directeur", legacy.UserName);
            Assert.Null(legacy.SchoolCode);
        }
        finally
        {
            string? dir = Path.GetDirectoryName(path);
            if (dir is not null && Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }

    // T14 (draft files): access issued for tenant B cannot open the draft file
    // derived for tenant A on the same workstation, even with identical user id
    // and target.
    [Fact]
    public void T14DraftFileFromAnotherTenantDoesNotMatch()
    {
        string dir = Path.Combine(Path.GetTempPath(), "pencil2-drafts-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            DraftTarget target = new("grades-sheets", "COL", "2026/2027", "1APIC-1", null, "Math", "S1");
            byte[] key = new byte[32];
            DraftAccessResponse accessA = new(1, "deployment", TenantA.ToString("N"), key, DraftOutcome.Unknown);
            DraftAccessResponse accessB = new(1, "deployment", TenantB.ToString("N"), key, DraftOutcome.Unknown);

            using DraftFile<string> fileA = new(dir, accessA, target);
            Assert.True(fileA.Matches(accessA, target));
            Assert.False(fileA.Matches(accessB, target));

            // Produce the original V1 file independently of today's writer.
            byte[] legacyScope = JsonSerializer.SerializeToUtf8Bytes(new
                { accessA.Deployment, accessA.Institution, accessA.UserId, target });
            byte[] legacyKey = HMACSHA256.HashData(key, legacyScope);
            byte[] payload = JsonSerializer.SerializeToUtf8Bytes(new
            {
                Format = 1, Revision = 1, Edited = DateTimeOffset.UnixEpoch,
                Working = "legacy-school-a", Pending = (object?)null,
            });
            string path = Path.Combine(dir, Convert.ToHexString(SHA256.HashData(legacyScope)) + ".draft");
            File.WriteAllBytes(path, ProtectedData.Protect(payload, legacyKey, DataProtectionScope.CurrentUser));
            using (var fileB = new DraftFile<string>(dir, accessB, target))
            {
                Assert.Null(fileB.Read());
                Assert.True(fileB.Commit(1, new(1, 1, DateTimeOffset.UnixEpoch, "school-b", null)));
            }
            Assert.Equal("legacy-school-a", fileA.Read()?.Working);
            using var reopenedB = new DraftFile<string>(dir, accessB, target);
            Assert.Equal("school-b", reopenedB.Read()?.Working);
            Assert.Equal(2, Directory.GetFiles(dir, "*.draft").Length);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task T15ReissuedIdenticalTokenDoesNotReviveAnEarlierScope()
    {
        using RecordingHandler handler = new(_ => throw new InvalidOperationException());
        using PilotSessionState session = SessionWith(handler, RoutingOptions());
        LoginResponse login = LoginFor("reused", new SchoolSessionIdentity(TenantA, "DEMO-A", 1));
        session.CompleteLoginAsync(ServerUri, login, "DEMO-A");
        PilotSessionState.RequestScope first = session.CaptureScope();
        session.CompleteLoginAsync(ServerUri, login, "DEMO-A");
        Assert.False(session.IsCurrentDraftScope(first, 1));
        await Assert.ThrowsAsync<BusinessRuleException>(() =>
            session.ExecuteAsync(first, (_, _) => Task.FromResult(1), CancellationToken.None));
        Assert.True(session.IsAuthenticated);
    }

    [Fact]
    public async Task T15LateLoginCannotOverwriteNewSchoolOrItsToken()
    {
        using DelayedLoginHandler handler = new();
        using PilotSessionState session = SessionWith(handler, RoutingOptions());
        Task<LoginResponse> first = session.LoginAsync(ServerUri, "directeur", "synthetic", "DEMO-A");
        await handler.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await session.LoginAsync(ServerUri, "directeur", "synthetic", "DEMO-B");
        handler.Release.SetResult();
        BusinessRuleException error = await Assert.ThrowsAsync<BusinessRuleException>(() => first);
        Assert.Equal("STALE_LOGIN", error.Code);
        Assert.Equal("DEMO-B", session.School?.LoginCode);
        Assert.Equal("token-b", session.CaptureScope().Token);
    }

    [Fact]
    public async Task T28TrainingMarkAndSchoolReachTheDocumentFromTheSession()
    {
        using RecordingHandler handler = new(_ => throw new InvalidOperationException());
        using PilotSessionState session = SessionWith(handler, RoutingOptions());
        SchoolSessionIdentity school = new(TenantA, "DEMO-A", 7) { TenantKind = "Training" };
        session.CompleteLoginAsync(ServerUri, LoginFor("token-a", school), "DEMO-A");
        PilotSchoolIdentityStore store = new(session, () => "2026/2027");
        var branding = Pencil2.Application.SettingsMin.DocumentBrandingSnapshot.FromIdentity(await store.GetAsync());
        Assert.True(branding.MatchesTenantPin(TenantA, "DEMO-A", 7));
        Assert.Equal("تدريب", branding.TenantMark);
        session.CompleteLoginAsync(ServerUri, LoginFor("token-b",
            new SchoolSessionIdentity(TenantB, "DEMO-B", 1) { TenantKind = "Production" }), "DEMO-B");
        var production = Pencil2.Application.SettingsMin.DocumentBrandingSnapshot.FromIdentity(await store.GetAsync());
        Assert.Empty(production.TenantMark);
        Assert.False(production.MatchesTenantPin(TenantA, "DEMO-A", 7));
    }

    private static List<long> EventSnapshot(List<long> events, object gate)
    {
        lock (gate)
        {
            return [.. events];
        }
    }

    private static TimetableReadScreenResponse SliceScreen() => new(
        CycleCodes.Collegial,
        "2026/2027",
        TimetableReadScopeKinds.Section,
        "1APIC-1",
        "1APIC-1",
        HasTimetable: false,
        Revision: 0,
        GenerationId: null,
        TotalTeacherCount: 0,
        TotalSubjectCount: 0,
        TotalClassCount: 0,
        AvailableSubjects: [],
        AvailableSections: [],
        AvailableTeachers: [],
        Activities: []);

    // Finding 3 (main client): an account response sent under school A but
    // arriving after the switch to school B (config 3) carries version 100.
    // It must be discarded without mutating B's counter, and B's next valid
    // version 4 must still advance and notify.
    [Fact]
    public async Task T15CompletedPasswordChangeIgnoresPreviousSchoolHeaderBeforeFirstRequest()
    {
        using DelayedAccountHandler handler = new();
        using PilotSessionState session = SessionWith(handler, RoutingOptions());
        session.CompleteLoginAsync(ServerUri, LoginFor("token-a", new SchoolSessionIdentity(TenantA, "DEMO-A", 1)), "DEMO-A");
        Task stale = session.ExecuteAsync((client, ct) => client.GetMeAsync(ct));
        await handler.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        session.CompleteLoginAsync(ServerUri, new LoginResponse(
            "token-b", DateTimeOffset.UtcNow.AddHours(8),
            SessionFor(new SchoolSessionIdentity(TenantB, "DEMO-B", 1), 3)), "DEMO-B");

        handler.Release.SetResult();
        await Assert.ThrowsAsync<BusinessRuleException>(() => stale);
        Assert.Equal(3, session.LastConfigVersion);
        await session.ExecuteAsync((client, ct) => client.GetMeAsync(ct));
        Assert.Equal(4, session.LastConfigVersion);
    }

    [Fact]
    public async Task T15LateAccountResponseFromPreviousSchoolCannotMutateNewSchoolConfigVersion()
    {
        using DelayedAccountHandler handler = new();
        using PilotSessionState session = SessionWith(handler, RoutingOptions());
        List<long> events = [];
        object gate = new();
        session.ConfigVersionChanged += version =>
        {
            lock (gate)
            {
                events.Add(version);
            }
        };

        await session.LoginAsync(ServerUri, "directeur", "Secret123!", "DEMO-A");
        session.SyncDestination(CycleCodes.Collegial, "2026/2027");
        Task stale = session.RefreshMeAsync();
        await handler.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        await session.LoginAsync(ServerUri, "directeur", "Secret123!", "DEMO-B");
        session.SyncDestination(CycleCodes.Collegial, "2026/2027");
        Assert.Equal(3, session.LastConfigVersion);

        handler.Release.SetResult();
        await Assert.ThrowsAsync<BusinessRuleException>(() => stale);
        Assert.Equal(3, session.LastConfigVersion);
        Assert.DoesNotContain(100L, EventSnapshot(events, gate));

        await session.RefreshMeAsync();
        Assert.Equal(4, session.LastConfigVersion);
        Assert.Contains(4L, EventSnapshot(events, gate));
        Assert.DoesNotContain(100L, EventSnapshot(events, gate));
    }

    // Finding 3 (polling/specialized publishing): observations made under a
    // captured request scope are dropped once that scope's session ends, while
    // the new school's own scope still advances and notifies.
    [Fact]
    public async Task T15ScopedConfigObservationFromPreviousSchoolIsDropped()
    {
        using RecordingHandler handler = new(_ => throw new InvalidOperationException());
        using PilotSessionState session = SessionWith(handler, RoutingOptions());
        List<long> events = [];
        object gate = new();
        session.ConfigVersionChanged += version =>
        {
            lock (gate)
            {
                events.Add(version);
            }
        };

        session.CompleteLoginAsync(ServerUri, new LoginResponse(
            "token-a", DateTimeOffset.UtcNow.AddHours(8),
            SessionFor(new SchoolSessionIdentity(TenantA, "DEMO-A", 1), 1)), "DEMO-A");
        session.SyncDestination(CycleCodes.Collegial, "2026/2027");
        PilotSessionState.RequestScope scopeA = session.CaptureScope();

        session.CompleteLoginAsync(ServerUri, new LoginResponse(
            "token-b", DateTimeOffset.UtcNow.AddHours(8),
            SessionFor(new SchoolSessionIdentity(TenantB, "DEMO-B", 1), 3)), "DEMO-B");
        Assert.Equal(3, session.LastConfigVersion);

        Assert.False(session.ObserveConfigVersion(scopeA, 100));
        Assert.Equal(3, session.LastConfigVersion);
        Assert.Empty(EventSnapshot(events, gate));

        session.SyncDestination(CycleCodes.Collegial, "2026/2027");
        PilotSessionState.RequestScope scopeB = session.CaptureScope();
        Assert.True(session.ObserveConfigVersion(scopeB, 4));
        Assert.Equal(4, session.LastConfigVersion);
        Assert.Equal([4L], EventSnapshot(events, gate));
    }

    // Finding 3 (specialized desktop gateway): the reused timetable slice
    // client must not let a late school-A response (version 100) mutate the
    // school-B session (config 3) or suppress B's valid version 4.
    [Fact]
    public async Task T15LateTimetableSliceResponseFromPreviousSchoolCannotMutateNewSchoolConfigVersion()
    {
        using DelayedSliceHandler handler = new();
        using PilotSessionState session = SessionWith(handler, RoutingOptions());
        List<long> events = [];
        object gate = new();
        session.ConfigVersionChanged += version =>
        {
            lock (gate)
            {
                events.Add(version);
            }
        };

        await session.LoginAsync(ServerUri, "directeur", "Secret123!", "DEMO-A");
        session.SyncDestination(CycleCodes.Collegial, "2026/2027");
        using HttpClient sliceHttp = new(handler) { BaseAddress = ServerUri };
        using PilotTimetableReadSliceSource source = new(
            session,
            _ => new TimetableReadSliceHttpClient(sliceHttp));
        Task<TimetableReadScreenResponse> stale = source.LoadScreenAsync(
            "2026/2027", CycleCodes.Collegial, TimetableReadScopeKinds.Section, "1APIC-1");
        await handler.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        await session.LoginAsync(ServerUri, "directeur", "Secret123!", "DEMO-B");
        session.SyncDestination(CycleCodes.Collegial, "2026/2027");
        Assert.Equal(3, session.LastConfigVersion);

        handler.Release.SetResult();
        await Assert.ThrowsAsync<BusinessRuleException>(() => stale);
        Assert.Equal(3, session.LastConfigVersion);
        Assert.DoesNotContain(100L, EventSnapshot(events, gate));

        TimetableReadScreenResponse valid = await source.LoadScreenAsync(
            "2026/2027", CycleCodes.Collegial, TimetableReadScopeKinds.Section, "1APIC-1");
        Assert.Equal("2026/2027", valid.SchoolYear);
        Assert.Equal(4, session.LastConfigVersion);
        Assert.Contains(4L, EventSnapshot(events, gate));
        Assert.DoesNotContain(100L, EventSnapshot(events, gate));
    }

    // Finding 3 (reused specialized client): once a request under the new
    // school's scope has been sent, a late response under the previous scope
    // is ignored by the client tracker and never fires.
    [Fact]
    public async Task T15SpecializedClientIgnoresLateResponseFromPreviousSchoolScope()
    {
        using DelayedSliceHandler handler = new();
        using HttpClient http = new(handler) { BaseAddress = ServerUri };
        TimetableReadSliceHttpClient client = new(http);
        List<long> events = [];
        object gate = new();
        client.ConfigVersionChanged += version =>
        {
            lock (gate)
            {
                events.Add(version);
            }
        };
        TimetableReadSliceCallScope scopeA = new("token-a", CycleCodes.Collegial, "2026/2027", "0.3.0")
        {
            SchoolCode = "DEMO-A",
        };
        TimetableReadSliceCallScope scopeB = new("token-b", CycleCodes.Collegial, "2026/2027", "0.3.0")
        {
            SchoolCode = "DEMO-B",
        };

        Task<TimetableReadScreenResponse> stale = client.GetScreenAsync(
            "2026/2027", TimetableReadScopeKinds.Section, "1APIC-1", scopeA);
        await handler.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        await client.GetScreenAsync("2026/2027", TimetableReadScopeKinds.Section, "1APIC-1", scopeB);
        Assert.Equal(4, client.LastObservedConfigVersion);
        Assert.Equal([4L], EventSnapshot(events, gate));

        handler.Release.SetResult();
        await stale;
        Assert.Equal(4, client.LastObservedConfigVersion);
        Assert.Equal([4L], EventSnapshot(events, gate));

        await client.GetScreenAsync("2026/2027", TimetableReadScopeKinds.Section, "1APIC-1", scopeB);
        Assert.Equal(5, client.LastObservedConfigVersion);
        Assert.Equal([4L, 5L], EventSnapshot(events, gate));
    }

    private sealed class DelayedAccountHandler : HttpMessageHandler
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string path = request.RequestUri!.AbsolutePath;
            string school = request.Headers.GetValues(Pencil2HttpHeaders.SchoolCode).Single();
            if (path == "/api/v1/auth/login")
            {
                bool isB = school == "DEMO-B";
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new LoginResponse(
                        isB ? "token-b" : "token-a",
                        DateTimeOffset.UtcNow.AddHours(8),
                        SessionFor(
                            new SchoolSessionIdentity(isB ? TenantB : TenantA, school, 1),
                            isB ? 3 : 1))),
                };
            }

            if (path == "/api/v1/auth/me")
            {
                if (school == "DEMO-A")
                {
                    Started.SetResult();
                    await Release.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
                    return AccountResponse(new SchoolSessionIdentity(TenantA, "DEMO-A", 1), 100);
                }

                return AccountResponse(new SchoolSessionIdentity(TenantB, "DEMO-B", 1), 4);
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        private static HttpResponseMessage AccountResponse(SchoolSessionIdentity school, long configVersion)
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(SessionFor(school, configVersion)),
            };
            response.Headers.TryAddWithoutValidation(
                Pencil2HttpHeaders.ConfigVersion, configVersion.ToString(System.Globalization.CultureInfo.InvariantCulture));
            return response;
        }
    }

    private sealed class DelayedSliceHandler : HttpMessageHandler
    {
        private int _schoolBCalls;

        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string path = request.RequestUri!.AbsolutePath;
            string school = request.Headers.GetValues(Pencil2HttpHeaders.SchoolCode).Single();
            if (path == "/api/v1/auth/login")
            {
                bool isB = school == "DEMO-B";
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new LoginResponse(
                        isB ? "token-b" : "token-a",
                        DateTimeOffset.UtcNow.AddHours(8),
                        SessionFor(
                            new SchoolSessionIdentity(isB ? TenantB : TenantA, school, 1),
                            isB ? 3 : 1))),
                };
            }

            if (path == "/api/v1/timetable/screen")
            {
                if (school == "DEMO-A")
                {
                    Started.SetResult();
                    await Release.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
                    return SliceResponse("100");
                }

                int call = Interlocked.Increment(ref _schoolBCalls);
                return SliceResponse(call == 1 ? "4" : "5");
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        private static HttpResponseMessage SliceResponse(string configVersion)
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(SliceScreen()),
            };
            response.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.ConfigVersion, configVersion);
            return response;
        }
    }

    private sealed class DelayedLoginHandler : HttpMessageHandler
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string code = request.Headers.GetValues(Pencil2HttpHeaders.SchoolCode).Single();
            bool first = code == "DEMO-A";
            if (first)
            {
                Started.SetResult();
                await Release.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
            }
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(LoginFor(first ? "token-a" : "token-b",
                    new SchoolSessionIdentity(first ? TenantA : TenantB, code, 1))),
            };
        }
    }

    private sealed class RecordingHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public int CallCount { get; private set; }

        public string? LastSchoolCodeHeader { get; private set; }

        public string? LastAppVersionHeader { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            CallCount++;
            LastSchoolCodeHeader = request.Headers.TryGetValues(Pencil2HttpHeaders.SchoolCode, out IEnumerable<string>? schoolValues)
                ? string.Join(",", schoolValues)
                : null;
            LastAppVersionHeader = request.Headers.TryGetValues(Pencil2HttpHeaders.AppVersion, out IEnumerable<string>? versionValues)
                ? string.Join(",", versionValues)
                : null;
            return Task.FromResult(respond(request));
        }
    }
}
