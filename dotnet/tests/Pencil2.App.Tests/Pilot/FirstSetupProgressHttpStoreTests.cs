// Wave 8, track 4: contract-level proofs for the first-setup wizard over the
// HTTP progress store (FirstSetupProgressHttpStore) on synthetic DEMO-A/
// DEMO-B data only. The "server" is an in-test handler that persists progress
// per tenant (the required in-school-DB point is a coordinator/server-track
// deliverable, see the store file header); a simulated restart therefore
// means a brand-new HttpClient/store/view-model over the same handler
// storage. Sentinels are synthetic and must never appear in request bodies,
// progress, public view-model state or reported errors.
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using Pencil2.App.Services;
using Pencil2.App.Services.Pilot;
using Pencil2.App.Startup;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.Application.Auth;
using Pencil2.Contracts;
using Xunit;

namespace Pencil2.App.Tests.Pilot;

public sealed class FirstSetupProgressHttpStoreTests
{
    private static readonly Guid TenantA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid TenantB = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Uri ServerUri = new("https://staging.example.test/");

    private const string TokenSentinel = "INVITE-TOKEN-SENTINEL-9f27";
    private const string PasswordSentinel = "Directeur-Secret-9f27!";
    private const string WrongTokenSentinel = "INVITE-TOKEN-WRONG-51ab";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private static FirstSetupProgressHttpStore NewHttpStore(FakeProgressServerHandler handler) =>
        NewHttpStore(handler, sessionTokenProvider: null);

    private static FirstSetupProgressHttpStore NewHttpStore(
        FakeProgressServerHandler handler, Func<string, string?>? sessionTokenProvider) =>
        new(
            new ServerPilotOptions(Enabled: true) { TenantRoutingEnabled = true },
            ServerUri,
            _ => new HttpClient(handler) { BaseAddress = ServerUri },
            sessionTokenProvider);

    private static FirstSetupWizardViewModel NewWizard(
        FakeFirstSetupGateway gateway,
        IFirstSetupProgressStore store,
        RecordingErrorSink? sink = null) =>
        new(gateway, store, sink ?? new RecordingErrorSink(), new FirstSetupWizardOptions(FirstSetupEnabled: true));

    private static FirstSetupActivationInput ValidInput() =>
        new("directeur", PasswordSentinel, PasswordSentinel);

    private static async Task<FirstSetupWizardViewModel> ActivatedAsync(
        FakeFirstSetupGateway gateway, FakeProgressServerHandler server, RecordingErrorSink? sink = null)
    {
        FirstSetupWizardViewModel vm = NewWizard(gateway, NewHttpStore(server), sink);
        vm.LoginCodeInput = "DEMO-A";
        Assert.True(await vm.PreviewAsync(TokenSentinel));
        Assert.True(await vm.ActivateAsync(ValidInput()));
        Assert.Equal(FirstSetupStep.DocumentIdentity, vm.CurrentStep);
        return vm;
    }

    private static void FillDocuments(FirstSetupWizardViewModel vm)
    {
        vm.DocumentAcademy = "الأكاديمية التجريبية";
        vm.DocumentDirectorate = "المديرية التجريبية";
        vm.DocumentSchoolName = "مؤسسة أ التجريبية";
    }

    private static void FillCalendar(FirstSetupWizardViewModel vm)
    {
        vm.CurrentSchoolYear = "2026/2027";
        vm.IsCollegialCycleSelected = true;
    }

    private static async Task AdvanceToAsync(FirstSetupWizardViewModel vm, FirstSetupStep target)
    {
        while (vm.CurrentStep != target)
        {
            switch (vm.CurrentStep)
            {
                case FirstSetupStep.DocumentIdentity:
                    FillDocuments(vm);
                    Assert.True(await vm.CompleteCurrentStepAsync("op-w8-documents"));
                    break;
                case FirstSetupStep.CalendarAndCycles:
                    FillCalendar(vm);
                    Assert.True(await vm.CompleteCurrentStepAsync("op-w8-calendar"));
                    break;
                case FirstSetupStep.Team:
                    Assert.True(await vm.AddTeamMemberAsync(
                        "الناظر التجريبي", "censeur", Roles.Censeur, "op-w8-member"));
                    Assert.True(await vm.CompleteCurrentStepAsync("op-w8-team"));
                    break;
                case FirstSetupStep.Import:
                    Assert.True(await vm.DeferImportAsync("op-w8-defer"));
                    break;
                case FirstSetupStep.FinalVerification:
                    Assert.True(await vm.CompleteCurrentStepAsync("op-w8-final"));
                    break;
                default:
                    throw new InvalidOperationException($"Cannot advance from {vm.CurrentStep}.");
            }
        }
    }

    // Successful activation, then a simulated restart (new client/store/VM
    // over the same server-side storage) at every step boundary: resume
    // restores the step and fields, never re-activates, and can continue to
    // completion without duplicating the recorded team member.
    [Theory]
    [InlineData(FirstSetupStep.DocumentIdentity)]
    [InlineData(FirstSetupStep.CalendarAndCycles)]
    [InlineData(FirstSetupStep.Team)]
    [InlineData(FirstSetupStep.Import)]
    [InlineData(FirstSetupStep.FinalVerification)]
    [InlineData(FirstSetupStep.Completed)]
    public async Task RestartAtEachStepResumesFromProgressEndpointWithoutReactivating(FirstSetupStep restartStep)
    {
        var server = new FakeProgressServerHandler();
        var gateway1 = new FakeFirstSetupGateway();
        FirstSetupWizardViewModel vm1 = await ActivatedAsync(gateway1, server);
        await AdvanceToAsync(vm1, restartStep);
        vm1.Dispose();

        var gateway2 = new FakeFirstSetupGateway();
        FirstSetupWizardViewModel vm2 = NewWizard(gateway2, NewHttpStore(server));
        Assert.True(await vm2.ResumeAsync(TenantA, "demo-a"));

        Assert.Equal(restartStep, vm2.CurrentStep);
        Assert.Equal("DEMO-A", vm2.PinnedLoginCode);
        Assert.Equal(0, gateway2.PreviewCalls);
        Assert.Equal(0, gateway2.ActivateCalls);
        if (restartStep > FirstSetupStep.DocumentIdentity)
        {
            Assert.Equal("مؤسسة أ التجريبية", vm2.DocumentSchoolName);
        }

        if (restartStep >= FirstSetupStep.Team)
        {
            Assert.Equal("2026/2027", vm2.CurrentSchoolYear);
            Assert.True(vm2.IsCollegialCycleSelected);
        }

        if (restartStep >= FirstSetupStep.Import)
        {
            Assert.Single(vm2.TeamMembers);
        }

        if (restartStep >= FirstSetupStep.FinalVerification)
        {
            Assert.True(vm2.ImportDeferred);
        }

        await AdvanceToAsync(vm2, FirstSetupStep.Completed);
        Assert.Equal(FirstSetupStep.Completed, vm2.CurrentStep);
        Assert.Single(vm2.TeamMembers);
        Assert.Equal(
            FirstSetupStep.Completed.ToString(),
            server.StoredFor(TenantA)!.CurrentStep);
        Assert.Equal(1, gateway1.AccountsCreated);
    }

    [Fact]
    public async Task ActivationOperationIdSurvivesRestartAsRecordedNoOp()
    {
        var server = new FakeProgressServerHandler();
        var gateway1 = new FakeFirstSetupGateway();
        FirstSetupWizardViewModel vm1 = await ActivatedAsync(gateway1, server);
        string activationOperationId = Assert.Single(gateway1.ActivationOperationIds);
        vm1.Dispose();

        FirstSetupWizardViewModel vm2 = NewWizard(new FakeFirstSetupGateway(), NewHttpStore(server));
        Assert.True(await vm2.ResumeAsync(TenantA, "DEMO-A"));

        // Replaying the recorded activation operation after the restart is an
        // idempotent no-op: it does not complete the current step a second time.
        Assert.True(await vm2.CompleteStepAsync(FirstSetupStep.DocumentIdentity, activationOperationId));
        Assert.Equal(FirstSetupStep.DocumentIdentity, vm2.CurrentStep);
        Assert.Contains(activationOperationId, server.StoredFor(TenantA)!.RecordedOperationIds);
    }

    [Fact]
    public async Task DisabledByDefaultWizardMakesNoGatewayOrProgressCalls()
    {
        var server = new FakeProgressServerHandler();
        var gateway = new FakeFirstSetupGateway();
        var vm = new FirstSetupWizardViewModel(gateway, NewHttpStore(server), new RecordingErrorSink());

        Assert.False(vm.IsEnabled);
        Assert.False(new ServerPilotOptions().FirstSetupEnabled);
        Assert.False(new FirstSetupWizardOptions().FirstSetupEnabled);
        vm.LoginCodeInput = "DEMO-A";
        Assert.False(await vm.PreviewAsync(TokenSentinel));
        Assert.False(await vm.ActivateAsync(ValidInput()));
        Assert.False(await vm.CompleteCurrentStepAsync("op-w8-disabled"));
        Assert.False(await vm.DeferImportAsync("op-w8-disabled-defer"));
        Assert.False(await vm.ResumeAsync(TenantA, "DEMO-A"));

        Assert.Equal(0, gateway.PreviewCalls);
        Assert.Equal(0, gateway.ActivateCalls);
        Assert.Empty(server.Requests);
        Assert.Null(vm.PinnedLoginCode);
    }

    [Fact]
    public async Task UniformActivationFailureSavesNoProgressAndDoesNotAdvance()
    {
        var server = new FakeProgressServerHandler();
        var gateway = new FakeFirstSetupGateway { ActivationRejected = true };
        FirstSetupWizardViewModel vm = NewWizard(gateway, NewHttpStore(server));
        vm.LoginCodeInput = "DEMO-A";
        Assert.True(await vm.PreviewAsync(TokenSentinel));

        Assert.False(await vm.ActivateAsync(ValidInput()));

        Assert.Equal(FirstSetupStep.VerifyAndActivate, vm.CurrentStep);
        Assert.Equal(0, gateway.AccountsCreated);
        Assert.Equal(0, server.PutCount);
        Assert.Null(server.StoredFor(TenantA));
        Assert.False(string.IsNullOrEmpty(vm.ErrorMessage));
    }

    [Fact]
    public async Task InvalidPreviewSavesNoProgressAndPinsNothing()
    {
        var server = new FakeProgressServerHandler();
        var gateway = new FakeFirstSetupGateway { PreviewReturnsNull = true };
        FirstSetupWizardViewModel vm = NewWizard(gateway, NewHttpStore(server));
        vm.LoginCodeInput = "DEMO-A";

        Assert.False(await vm.PreviewAsync(WrongTokenSentinel));
        Assert.Null(vm.PinnedLoginCode);
        Assert.Equal(FirstSetupStep.VerifyAndActivate, vm.CurrentStep);
        Assert.Equal(0, server.PutCount);
        Assert.Null(server.StoredFor(TenantA));
    }

    // Save-before-advance: when the progress save fails, the wizard must not
    // move and the previously stored progress must stand; the same operation
    // then succeeds on retry.
    [Fact]
    public async Task ProgressSaveFailureDoesNotAdvanceAndStoredProgressStands()
    {
        var server = new FakeProgressServerHandler();
        FirstSetupWizardViewModel vm = await ActivatedAsync(new FakeFirstSetupGateway(), server);
        FillDocuments(vm);

        server.FailPut = true;
        Assert.False(await vm.CompleteCurrentStepAsync("op-w8-documents"));
        Assert.Equal(FirstSetupStep.DocumentIdentity, vm.CurrentStep);
        Assert.False(string.IsNullOrEmpty(vm.ErrorMessage));
        FirstSetupProgressWire stored = server.StoredFor(TenantA)!;
        Assert.Equal(FirstSetupStep.DocumentIdentity.ToString(), stored.CurrentStep);
        Assert.DoesNotContain(FirstSetupStep.DocumentIdentity.ToString(), stored.CompletedSteps);

        server.FailPut = false;
        Assert.True(await vm.CompleteCurrentStepAsync("op-w8-documents"));
        Assert.Equal(FirstSetupStep.CalendarAndCycles, vm.CurrentStep);
    }

    [Fact]
    public async Task ForeignSchoolProgressIsNeverAppliedAndForeignSaveIsRejected()
    {
        var server = new FakeProgressServerHandler();
        FirstSetupWizardViewModel vmA = await ActivatedAsync(new FakeFirstSetupGateway(), server);
        await AdvanceToAsync(vmA, FirstSetupStep.CalendarAndCycles);

        FirstSetupWizardViewModel vmB = NewWizard(new FakeFirstSetupGateway(), NewHttpStore(server));
        Assert.False(await vmB.ResumeAsync(TenantB, "DEMO-B"));
        Assert.Null(vmB.PinnedLoginCode);
        Assert.Equal(FirstSetupStep.VerifyAndActivate, vmB.CurrentStep);
        Assert.Empty(vmB.CompletedSteps);

        // A direct save that tries to rewrite A's pin to B's code is rejected
        // by the store, and A's stored progress is unchanged.
        FirstSetupProgress foreign = new(
            TenantA, "DEMO-B", FirstSetupStep.Team,
            [FirstSetupStep.VerifyAndActivate, FirstSetupStep.DocumentIdentity],
            ["op-w8-foreign"], importDeferred: false, teamMembers: null, DateTimeOffset.UtcNow);
        await Assert.ThrowsAsync<FirstSetupProgressStoreMismatchException>(
            () => NewHttpStore(server).SaveAsync(foreign));

        FirstSetupProgressWire stored = server.StoredFor(TenantA)!;
        Assert.Equal("DEMO-A", stored.LoginCode);
        Assert.Equal(FirstSetupStep.CalendarAndCycles.ToString(), stored.CurrentStep);
    }

    [Fact]
    public async Task RogueServerReturningForeignProgressIsRejectedByClient()
    {
        var server = new FakeProgressServerHandler { RogueForeignWire = true };
        FirstSetupProgressHttpStore store = NewHttpStore(server);

        await Assert.ThrowsAsync<FirstSetupProgressStoreMismatchException>(
            () => store.LoadAsync(TenantA, "DEMO-A"));

        FirstSetupWizardViewModel vm = NewWizard(new FakeFirstSetupGateway(), store);
        Assert.False(await vm.ResumeAsync(TenantA, "DEMO-A"));
        Assert.Null(vm.PinnedLoginCode);
        Assert.Equal(FirstSetupStep.VerifyAndActivate, vm.CurrentStep);

        FirstSetupProgress candidate = new(
            TenantA, "DEMO-A", FirstSetupStep.DocumentIdentity,
            [FirstSetupStep.VerifyAndActivate], ["op-w8-rogue"],
            importDeferred: false, teamMembers: null, DateTimeOffset.UtcNow);
        await Assert.ThrowsAsync<FirstSetupProgressStoreMismatchException>(
            () => store.SaveAsync(candidate));
    }

    [Fact]
    public async Task ImportDeferralIsExplicitOnWireAndApprovedImportClearsIt()
    {
        var server = new FakeProgressServerHandler();
        FirstSetupWizardViewModel vm = await ActivatedAsync(new FakeFirstSetupGateway(), server);
        await AdvanceToAsync(vm, FirstSetupStep.Import);

        // The generic complete-step path must not close the import step.
        Assert.False(await vm.CompleteCurrentStepAsync("op-w8-generic-import"));
        Assert.Equal(FirstSetupStep.Import, vm.CurrentStep);
        Assert.False(vm.ImportDeferred);

        Assert.True(await vm.DeferImportAsync("op-w8-defer"));
        Assert.True(vm.ImportDeferred);
        Assert.True(server.StoredFor(TenantA)!.ImportDeferred);
        Assert.Equal(FirstSetupStep.FinalVerification.ToString(), server.StoredFor(TenantA)!.CurrentStep);

        Assert.True(await vm.RecordApprovedImportAsync("op-w8-approved-import"));
        Assert.False(vm.ImportDeferred);
        Assert.False(server.StoredFor(TenantA)!.ImportDeferred);
    }

    [Fact]
    public async Task UnknownStepNameOnWireFailsClosedWithoutApplyingProgress()
    {
        var server = new FakeProgressServerHandler();
        server.Seed(new FirstSetupProgressWire(
            TenantA, "DEMO-A", "NoSuchStep", ["VerifyAndActivate"], ["op-w8-seed"],
            false, [], "", "", "", "", "", "", [], DateTimeOffset.UtcNow));

        await Assert.ThrowsAsync<FirstSetupProgressStoreUnavailableException>(
            () => NewHttpStore(server).LoadAsync(TenantA, "DEMO-A"));

        FirstSetupWizardViewModel vm = NewWizard(new FakeFirstSetupGateway(), NewHttpStore(server));
        Assert.False(await vm.ResumeAsync(TenantA, "DEMO-A"));
        Assert.Null(vm.PinnedLoginCode);
        Assert.Equal(FirstSetupStep.VerifyAndActivate, vm.CurrentStep);
    }

    [Fact]
    public async Task LoadWithUnroutableCodeOrTenantMakesNoNetworkCall()
    {
        var server = new FakeProgressServerHandler();
        FirstSetupProgressHttpStore store = NewHttpStore(server);

        Assert.Null(await store.LoadAsync(TenantA, "bad code with spaces"));
        Assert.Null(await store.LoadAsync(Guid.Empty, "DEMO-A"));
        Assert.Empty(server.Requests);
    }

    [Fact]
    public async Task ProgressRequestsCarryPinnedSchoolHeaderAndNoSecretsAnywhere()
    {
        var server = new FakeProgressServerHandler();
        var sink = new RecordingErrorSink();
        FirstSetupWizardViewModel vm = await ActivatedAsync(new FakeFirstSetupGateway(), server, sink);
        await AdvanceToAsync(vm, FirstSetupStep.Import);
        Assert.False(await vm.CompleteStepAsync(FirstSetupStep.FinalVerification, "op-w8-secret-check"));

        Assert.NotEmpty(server.Requests);
        foreach (RecordedProgressRequest request in server.Requests)
        {
            Assert.Equal("DEMO-A", request.SchoolHeader);
            Assert.Equal(ServerPilotOptions.ResolveClientAppVersion(), request.AppVersionHeader);
            Assert.Contains(FirstSetupProgressHttpStore.RequiredProgressPath, request.Path, StringComparison.Ordinal);
            foreach (string secret in new[] { TokenSentinel, PasswordSentinel, WrongTokenSentinel })
            {
                Assert.DoesNotContain(secret, request.Body, StringComparison.Ordinal);
            }
        }

        foreach (string secret in new[] { TokenSentinel, PasswordSentinel, WrongTokenSentinel })
        {
            Assert.DoesNotContain(secret, vm.ErrorMessage ?? string.Empty, StringComparison.Ordinal);
            Assert.DoesNotContain(secret, vm.PinnedSchoolLabel, StringComparison.Ordinal);
            foreach (PropertyInfo property in typeof(FirstSetupWizardViewModel).GetProperties(
                         BindingFlags.Public | BindingFlags.Instance))
            {
                if (property.GetValue(vm) is string text)
                {
                    Assert.DoesNotContain(secret, text, StringComparison.Ordinal);
                }
            }

            Assert.DoesNotContain(secret, server.StoredFor(TenantA)!.ToString(), StringComparison.Ordinal);
            foreach (Exception reported in sink.Reported)
            {
                Assert.DoesNotContain(secret, reported.Message, StringComparison.Ordinal);
            }
        }
    }

    // Wave 10: a session token is sent only when the provider returns one for
    // the request's normalized school code; absent/throwing providers send
    // none and the save still proceeds (activation-tier path).
    [Fact]
    public async Task SessionTokenIsSentOnlyWhenProviderReturnsOneForThatSchool()
    {
        const string sessionSentinel = "WAVE10-SESSION-SENTINEL-7c31";
        FirstSetupProgress candidate = new(
            TenantA, "DEMO-A", FirstSetupStep.DocumentIdentity,
            [FirstSetupStep.VerifyAndActivate], ["op-w10-session-token"],
            importDeferred: false, teamMembers: null, DateTimeOffset.UtcNow);

        var server = new FakeProgressServerHandler();
        string? providerSchool = null;
        FirstSetupProgressHttpStore store = NewHttpStore(server, code =>
        {
            providerSchool = code;
            return code == "DEMO-A" ? sessionSentinel : null;
        });
        await store.SaveAsync(candidate);
        Assert.Equal("DEMO-A", providerSchool);
        Assert.Equal(sessionSentinel, Assert.Single(server.Requests).SessionHeader);

        var noSessionServer = new FakeProgressServerHandler();
        await NewHttpStore(noSessionServer).SaveAsync(candidate);
        Assert.Null(Assert.Single(noSessionServer.Requests).SessionHeader);

        var throwingServer = new FakeProgressServerHandler();
        FirstSetupProgressHttpStore throwingStore = NewHttpStore(
            throwingServer, _ => throw new InvalidOperationException("synthetic signed-out provider"));
        await throwingStore.SaveAsync(candidate);
        Assert.Null(Assert.Single(throwingServer.Requests).SessionHeader);
        Assert.NotNull(throwingServer.StoredFor(TenantA));
    }

    // Wave 10: ETag revisions are tracked from GET (including revision 0
    // after an empty GET) and PUT responses, sent as If-Match, and a stale
    // writer gets the distinct conflict exception — never a pin mismatch —
    // while the winning writer's stored progress stands.
    [Fact]
    public async Task IfMatchIsTrackedFromResponsesAndStaleWriterConflictsDistinctly()
    {
        var server = new FakeProgressServerHandler();
        var store1 = NewHttpStore(server);
        Assert.Null(await store1.LoadAsync(TenantA, "DEMO-A")); // tracks revision 0

        await store1.SaveAsync(Candidate("op-w10-writer1", "مؤسسة الكاتب الأول"));
        Assert.Equal("\"v0\"", server.Requests.Last(request => request.Method == "PUT").IfMatchHeader);

        var store2 = NewHttpStore(server);
        Assert.NotNull(await store2.LoadAsync(TenantA, "DEMO-A")); // tracks v1 from GET ETag
        await store2.SaveAsync(Candidate("op-w10-writer2", "مؤسسة الكاتب الثاني"));
        Assert.Equal("\"v1\"", server.Requests.Last(request => request.Method == "PUT").IfMatchHeader);
        Assert.Equal(2, server.RevisionFor(TenantA));

        // store1 still holds v1: its next save conflicts distinctly and the
        // stored (second writer's) progress is unchanged.
        FirstSetupProgressStoreConflictException conflict =
            await Assert.ThrowsAsync<FirstSetupProgressStoreConflictException>(
                () => store1.SaveAsync(Candidate("op-w10-writer1-retry", "تعديل الكاتب الأول المتأخر")));
        Assert.Equal("FIRST_SETUP_PROGRESS_CONFLICT", conflict.Code);
        Assert.Equal("مؤسسة الكاتب الثاني", server.StoredFor(TenantA)!.DocumentSchoolName);
        Assert.Equal(2, server.RevisionFor(TenantA));
    }

    // Wave 10: a save-time 409 conflict in the wizard does not advance, does
    // not lose the user's on-screen edits, is surfaced distinctly
    // (HasProgressConflict + message), and clears only on explicit resume.
    [Fact]
    public async Task SaveConflictInWizardPreservesLocalEditsAndDoesNotAdvance()
    {
        var server = new FakeProgressServerHandler();
        FirstSetupWizardViewModel vm = await ActivatedAsync(new FakeFirstSetupGateway(), server);

        // Another writer moves the stored progress past this wizard's revision.
        var otherStore = NewHttpStore(server);
        Assert.NotNull(await otherStore.LoadAsync(TenantA, "DEMO-A"));
        await otherStore.SaveAsync(new FirstSetupProgress(
            TenantA, "DEMO-A", FirstSetupStep.DocumentIdentity,
            [FirstSetupStep.VerifyAndActivate], ["op-w10-other-writer"],
            importDeferred: false, teamMembers: null, DateTimeOffset.UtcNow)
        {
            DocumentSchoolName = "محفوظ من كاتب آخر",
        });

        FillDocuments(vm);
        Assert.False(await vm.CompleteCurrentStepAsync("op-w10-documents"));
        Assert.True(vm.HasProgressConflict);
        Assert.Equal(FirstSetupStep.DocumentIdentity, vm.CurrentStep);
        Assert.Equal("مؤسسة أ التجريبية", vm.DocumentSchoolName);
        Assert.False(string.IsNullOrEmpty(vm.ErrorMessage));
        Assert.Equal("محفوظ من كاتب آخر", server.StoredFor(TenantA)!.DocumentSchoolName);

        // Explicit resume reloads the stored progress and clears the flag.
        Assert.True(await vm.ResumeAsync(TenantA, "DEMO-A"));
        Assert.False(vm.HasProgressConflict);
        Assert.Equal("محفوظ من كاتب آخر", vm.DocumentSchoolName);
    }

    private static FirstSetupProgress Candidate(string operationId, string schoolName) => new(
        TenantA, "DEMO-A", FirstSetupStep.DocumentIdentity,
        [FirstSetupStep.VerifyAndActivate], [operationId],
        importDeferred: false, teamMembers: null, DateTimeOffset.UtcNow)
    {
        DocumentSchoolName = schoolName,
    };

    private sealed record RecordedProgressRequest(
        string Method, string Path, string? SchoolHeader, string? AppVersionHeader, string Body,
        string? SessionHeader = null, string? IfMatchHeader = null);

    /// <summary>
    /// Test double for the required server point: persists one progress wire
    /// per tenant and enforces the pin server-side (a different login code
    /// for a stored tenant reads as absent on GET and conflicts on PUT).
    /// </summary>
    private sealed class FakeProgressServerHandler : HttpMessageHandler
    {
        private readonly object _gate = new();
        private readonly Dictionary<Guid, FirstSetupProgressWire> _stored = [];
        private readonly Dictionary<Guid, long> _revisions = [];

        public List<RecordedProgressRequest> Requests { get; } = [];
        public bool FailPut { get; set; }
        public bool RogueForeignWire { get; set; }
        public int PutCount => Requests.Count(request => request.Method == HttpMethod.Put.Method);

        public FirstSetupProgressWire? StoredFor(Guid tenantId)
        {
            lock (_gate)
            {
                return _stored.TryGetValue(tenantId, out FirstSetupProgressWire? wire) ? wire : null;
            }
        }

        public void Seed(FirstSetupProgressWire wire)
        {
            lock (_gate)
            {
                _stored[wire.TenantId] = wire;
                _revisions[wire.TenantId] = 1;
            }
        }

        public long RevisionFor(Guid tenantId)
        {
            lock (_gate)
            {
                return _revisions.GetValueOrDefault(tenantId);
            }
        }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string? schoolHeader = request.Headers.TryGetValues(Pencil2HttpHeaders.SchoolCode, out IEnumerable<string>? school)
                ? Assert.Single(school)
                : null;
            string? appVersionHeader = request.Headers.TryGetValues(Pencil2HttpHeaders.AppVersion, out IEnumerable<string>? version)
                ? Assert.Single(version)
                : null;
            string? sessionHeader = request.Headers.TryGetValues(
                    Pencil2HttpHeaders.SessionToken, out IEnumerable<string>? tokens)
                ? Assert.Single(tokens)
                : null;
            string? ifMatchHeader = request.Headers.TryGetValues(
                    "If-Match", out IEnumerable<string>? ifMatchValues)
                ? Assert.Single(ifMatchValues)
                : null;
            string body = request.Content is null
                ? string.Empty
                : await request.Content.ReadAsStringAsync(cancellationToken);
            string path = request.RequestUri?.AbsolutePath ?? string.Empty;
            lock (_gate)
            {
                Requests.Add(new RecordedProgressRequest(
                    request.Method.Method, path, schoolHeader, appVersionHeader, body,
                    sessionHeader, ifMatchHeader));
            }

            if (request.Method == HttpMethod.Get)
            {
                Guid tenantId = ParseTenantId(request.RequestUri);
                if (RogueForeignWire)
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = JsonContent.Create(SampleWire(tenantId, "DEMO-B")),
                    };
                }

                FirstSetupProgressWire? stored = StoredFor(tenantId);
                if (stored is null || !string.Equals(stored.LoginCode, schoolHeader, StringComparison.Ordinal))
                {
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
                }

                var getResponse = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(stored),
                };
                getResponse.Headers.ETag =
                    new System.Net.Http.Headers.EntityTagHeaderValue($"\"v{RevisionFor(tenantId)}\"");
                return getResponse;
            }

            if (request.Method == HttpMethod.Put)
            {
                if (FailPut)
                {
                    return new HttpResponseMessage(HttpStatusCode.InternalServerError)
                    {
                        Content = JsonContent.Create(new ApiErrorResponse(
                            "FIRST_SETUP_PROGRESS_UNAVAILABLE",
                            $"synthetic failure echo {TokenSentinel} {PasswordSentinel}")),
                    };
                }

                FirstSetupProgressWire? wire;
                try
                {
                    wire = JsonSerializer.Deserialize<FirstSetupProgressWire>(body, JsonOptions);
                }
                catch (JsonException)
                {
                    return new HttpResponseMessage(HttpStatusCode.BadRequest);
                }

                if (wire is null)
                {
                    return new HttpResponseMessage(HttpStatusCode.BadRequest);
                }

                long nextRevision;
                lock (_gate)
                {
                    if (_stored.TryGetValue(wire.TenantId, out FirstSetupProgressWire? existing)
                        && !string.Equals(existing.LoginCode, wire.LoginCode, StringComparison.Ordinal))
                    {
                        return new HttpResponseMessage(HttpStatusCode.Conflict)
                        {
                            Content = JsonContent.Create(new ApiErrorResponse(
                                "FIRST_SETUP_SCHOOL_MISMATCH", "synthetic pin conflict")),
                        };
                    }

                    long currentRevision = _revisions.GetValueOrDefault(wire.TenantId);
                    if (ifMatchHeader is not null
                        && ParseRevisionHeader(ifMatchHeader) != currentRevision)
                    {
                        // Web-default (camelCase "code") body, like the real server.
                        return new HttpResponseMessage(HttpStatusCode.Conflict)
                        {
                            Content = JsonContent.Create(new ApiErrorResponse(
                                "FIRST_SETUP_PROGRESS_CONFLICT", "synthetic stale revision"),
                                options: JsonOptions),
                        };
                    }

                    nextRevision = currentRevision + 1;
                    _revisions[wire.TenantId] = nextRevision;
                    _stored[wire.TenantId] = wire;
                }

                FirstSetupProgressWire responseWire = RogueForeignWire
                    ? wire with { LoginCode = "DEMO-B" }
                    : wire;
                var putResponse = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(responseWire),
                };
                putResponse.Headers.ETag =
                    new System.Net.Http.Headers.EntityTagHeaderValue($"\"v{nextRevision}\"");
                return putResponse;
            }

            return new HttpResponseMessage(HttpStatusCode.MethodNotAllowed);
        }

        private static FirstSetupProgressWire SampleWire(Guid tenantId, string loginCode) => new(
            tenantId, loginCode, FirstSetupStep.Team.ToString(),
            [FirstSetupStep.VerifyAndActivate.ToString()], ["op-w8-rogue"],
            false, [], "", "", "", "", "", "", [], DateTimeOffset.UtcNow);

        private static long? ParseRevisionHeader(string header)
        {
            string value = header.Trim().Trim('"');
            if (value.StartsWith('v'))
            {
                value = value[1..];
            }

            return long.TryParse(value, out long revision) ? revision : null;
        }

        private static Guid ParseTenantId(Uri? uri)
        {
            if (uri is null)
            {
                return Guid.Empty;
            }

            foreach (string pair in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                string[] parts = pair.Split('=', 2);
                if (parts.Length == 2
                    && string.Equals(parts[0], "tenantId", StringComparison.OrdinalIgnoreCase)
                    && Guid.TryParse(parts[1], out Guid tenantId))
                {
                    return tenantId;
                }
            }

            return Guid.Empty;
        }
    }

    private sealed class FakeFirstSetupGateway : IFirstSetupGateway
    {
        public int PreviewCalls { get; private set; }
        public int ActivateCalls { get; private set; }
        public int AccountsCreated { get; private set; }
        public List<string> ActivationOperationIds { get; } = [];
        public bool PreviewReturnsNull { get; init; }
        public bool ActivationRejected { get; init; }

        public Task<FirstSetupPreview?> PreviewAsync(string invitationToken, string loginCode, CancellationToken ct = default)
        {
            PreviewCalls++;
            if (PreviewReturnsNull || invitationToken == WrongTokenSentinel)
            {
                return Task.FromResult<FirstSetupPreview?>(null);
            }

            return Task.FromResult<FirstSetupPreview?>(new FirstSetupPreview(
                TenantA, loginCode, "مؤسسة أ التجريبية", DateTimeOffset.UtcNow.AddHours(24)));
        }

        public Task<FirstSetupActivationResult> ActivateAsync(FirstSetupActivationRequest request, CancellationToken ct = default)
        {
            ActivateCalls++;
            ActivationOperationIds.Add(request.OperationId);
            if (ActivationRejected)
            {
                return Task.FromResult(new FirstSetupActivationResult(
                    FirstSetupActivationOutcome.Rejected, null, request.LoginCode));
            }

            AccountsCreated++;
            return Task.FromResult(new FirstSetupActivationResult(
                FirstSetupActivationOutcome.Activated, TenantA, request.LoginCode));
        }
    }
}
