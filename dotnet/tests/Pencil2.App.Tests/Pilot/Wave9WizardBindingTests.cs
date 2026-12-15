// Wave 9, track 2: binding proofs for the Arabic first-setup wizard against
// activation + progress + interruption resume + invitation-to-first-sign-in,
// on synthetic DEMO-A/DEMO-B data only. The "server" doubles are isolated
// in-test fakes: the real progress endpoint is the server track's deliverable
// (wave 9 task 1) and its auth binding is still a coordinator decision; the
// HTTP store here speaks the existing wave-8 wire contract unchanged
// (same path/headers/wire, plus the by-code GET variant documented in
// FirstSetupProgressHttpStore.cs). Sentinels are synthetic and must never
// appear in progress, observable view-model state or reported errors.
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using Pencil2.App.Services;
using Pencil2.App.Services.Pilot;
using Pencil2.App.Startup;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.Application.Auth;
using Pencil2.Contracts;
using Xunit;

namespace Pencil2.App.Tests.Pilot;

public sealed class Wave9WizardBindingTests
{
    private static readonly Guid TenantA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid TenantB = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Uri ServerUri = new("https://staging.example.test/");

    private const string TokenSentinel = "INVITE-TOKEN-SENTINEL-w9";
    private const string PasswordSentinel = "Directeur-Secret-w9!";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private static FirstSetupProgressHttpStore NewHttpStore(FakeProgressHttpHandler handler) =>
        new(
            new ServerPilotOptions(Enabled: true) { TenantRoutingEnabled = true },
            ServerUri,
            _ => new HttpClient(handler) { BaseAddress = ServerUri });

    private static FirstSetupWizardViewModel NewWizard(
        IFirstSetupGateway gateway,
        IFirstSetupProgressStore store,
        RecordingErrorSink? sink = null) =>
        new(gateway, store, sink ?? new RecordingErrorSink(), new FirstSetupWizardOptions(FirstSetupEnabled: true));

    private static FirstSetupActivationInput ValidInput() =>
        new("directeur", PasswordSentinel, PasswordSentinel);

    private static async Task<FirstSetupWizardViewModel> ActivatedAsync(
        FakeGateway gateway, IFirstSetupProgressStore store, string loginCode = "DEMO-A")
    {
        FirstSetupWizardViewModel vm = NewWizard(gateway, store);
        vm.LoginCodeInput = loginCode;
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

    private static async Task AdvanceToTeamAsync(FirstSetupWizardViewModel vm)
    {
        FillDocuments(vm);
        Assert.True(await vm.CompleteCurrentStepAsync("op-w9-documents"));
        FillCalendar(vm);
        Assert.True(await vm.CompleteCurrentStepAsync("op-w9-calendar"));
        Assert.Equal(FirstSetupStep.Team, vm.CurrentStep);
    }

    private static FirstSetupProgressWire SampleWire(Guid tenantId, string loginCode, FirstSetupStep step) => new(
        tenantId, loginCode, step.ToString(),
        [FirstSetupStep.VerifyAndActivate.ToString()], ["op-w9-seed"],
        false, [], "", "", "", "", "", "", [], DateTimeOffset.UtcNow);

    // By-code load: the header alone selects the school (no tenantId query),
    // the echoed code must match the requested normalized code, and the wire
    // tenant id becomes the caller's pin.
    [Fact]
    public async Task ByCodeHttpLoadResolvesByHeaderWithoutTenantQuery()
    {
        var server = new FakeProgressHttpHandler();
        server.Seed(SampleWire(TenantB, "DEMO-B", FirstSetupStep.Team));

        FirstSetupProgress? loaded = await NewHttpStore(server).LoadByLoginCodeAsync("demo-b");

        Assert.NotNull(loaded);
        Assert.Equal(TenantB, loaded!.TenantId);
        Assert.Equal("DEMO-B", loaded.LoginCode);
        Assert.Equal(FirstSetupStep.Team, loaded.CurrentStep);
        FakeProgressHttpHandler.RecordedRequest request = Assert.Single(server.Requests);
        Assert.Equal("DEMO-B", request.SchoolHeader);
        Assert.DoesNotContain("tenantId", request.PathAndQuery, StringComparison.OrdinalIgnoreCase);
    }

    // By-code failures fail closed: 404 -> null, rogue foreign code ->
    // mismatch, transport throw -> unavailable. No progress is ever returned
    // for a school the caller did not pin.
    [Fact]
    public async Task ByCodeHttpLoadFailsClosedOnAbsentRogueAndTransport()
    {
        var empty = new FakeProgressHttpHandler();
        Assert.Null(await NewHttpStore(empty).LoadByLoginCodeAsync("DEMO-A"));

        var rogue = new FakeProgressHttpHandler { RogueForeignCode = true };
        rogue.Seed(SampleWire(TenantA, "DEMO-A", FirstSetupStep.Team));
        await Assert.ThrowsAsync<FirstSetupProgressStoreMismatchException>(
            () => NewHttpStore(rogue).LoadByLoginCodeAsync("DEMO-A"));

        var transport = new FakeProgressHttpHandler { ThrowTransport = true };
        await Assert.ThrowsAsync<FirstSetupProgressStoreUnavailableException>(
            () => NewHttpStore(transport).LoadByLoginCodeAsync("DEMO-A"));

        var unroutable = new FakeProgressHttpHandler();
        Assert.Null(await NewHttpStore(unroutable).LoadByLoginCodeAsync("bad code with spaces"));
        Assert.Empty(unroutable.Requests);
    }

    // Interruption resume without a locally known tenant id: a fresh wizard
    // (new gateway/store/view-model over the same server-side storage)
    // resumes by login code alone, restores the step and fields, never
    // re-previews or re-activates, and continues to completion.
    [Fact]
    public async Task ResumeByLoginCodeAfterInterruptionRestoresAndCompletesWithoutGateway()
    {
        var server = new FakeProgressHttpHandler();
        var gateway1 = new FakeGateway();
        FirstSetupWizardViewModel vm1 = await ActivatedAsync(gateway1, NewHttpStore(server));
        FillDocuments(vm1);
        Assert.True(await vm1.CompleteCurrentStepAsync("op-w9-documents"));
        vm1.Dispose(); // simulated interruption: process/window gone

        var gateway2 = new FakeGateway();
        FirstSetupWizardViewModel vm2 = NewWizard(gateway2, NewHttpStore(server));
        Assert.True(await vm2.ResumeByLoginCodeAsync("demo-a"));

        Assert.Equal(FirstSetupStep.CalendarAndCycles, vm2.CurrentStep);
        Assert.Equal(TenantA, vm2.PinnedTenantId);
        Assert.Equal("DEMO-A", vm2.PinnedLoginCode);
        Assert.Equal("DEMO-A", vm2.LoginCodeInput);
        Assert.Equal("مؤسسة أ التجريبية", vm2.DocumentSchoolName);
        Assert.Equal(0, gateway2.PreviewCalls);
        Assert.Equal(0, gateway2.ActivateCalls);

        FillCalendar(vm2);
        Assert.True(await vm2.CompleteCurrentStepAsync("op-w9-calendar"));
        Assert.True(await vm2.AddTeamMemberAsync("الناظر التجريبي", "censeur", Roles.Censeur, "op-w9-member"));
        Assert.True(await vm2.CompleteCurrentStepAsync("op-w9-team"));
        Assert.True(await vm2.DeferImportAsync("op-w9-defer"));
        Assert.True(await vm2.CompleteCurrentStepAsync("op-w9-final"));
        Assert.Equal(FirstSetupStep.Completed, vm2.CurrentStep);
        Assert.Equal(1, gateway1.AccountsCreated);
    }

    // By-code resume for a school with no stored progress (or a code that
    // belongs to another school) is the uniform rejection: no pin, no step
    // change, no gateway call.
    [Fact]
    public async Task ResumeByLoginCodeForUnknownSchoolIsUniformRejection()
    {
        var server = new FakeProgressHttpHandler();
        server.Seed(SampleWire(TenantA, "DEMO-A", FirstSetupStep.Team));
        var gateway = new FakeGateway();
        FirstSetupWizardViewModel vm = NewWizard(gateway, NewHttpStore(server));

        Assert.False(await vm.ResumeByLoginCodeAsync("DEMO-B"));

        Assert.Null(vm.PinnedTenantId);
        Assert.Null(vm.PinnedLoginCode);
        Assert.Equal(FirstSetupStep.VerifyAndActivate, vm.CurrentStep);
        Assert.Equal(0, gateway.PreviewCalls);
        Assert.Equal(0, gateway.ActivateCalls);
    }

    // Invitation -> completion -> first sign-in binding at view-model level:
    // after completion the host-facing pin (tenant id + login code) and the
    // chosen directeur user name are available for the ordinary login form,
    // ActivationSucceeded fired exactly once, and no secret is retained in
    // observable state.
    [Fact]
    public async Task CompletionExposesPinAndDirecteurUserNameForFirstSignIn()
    {
        var gateway = new FakeGateway();
        var store = new InMemoryFirstSetupProgressStore();
        FirstSetupWizardViewModel vm = await ActivatedAsync(gateway, store);
        bool completed = false;
        vm.WizardCompleted += () => completed = true;

        await AdvanceToTeamAsync(vm);
        Assert.True(await vm.AddTeamMemberAsync("الناظر التجريبي", "censeur", Roles.Censeur, "op-w9-member"));
        Assert.True(await vm.CompleteCurrentStepAsync("op-w9-team"));
        Assert.True(await vm.DeferImportAsync("op-w9-defer"));
        Assert.True(await vm.CompleteCurrentStepAsync("op-w9-final"));

        Assert.Equal(FirstSetupStep.Completed, vm.CurrentStep);
        Assert.True(completed);
        Assert.Equal(TenantA, vm.PinnedTenantId);
        Assert.Equal("DEMO-A", vm.PinnedLoginCode);
        Assert.Equal("directeur", vm.DirecteurUserName);
        Assert.Equal(1, gateway.AccountsCreated);
        Assert.DoesNotContain(PasswordSentinel, vm.DirecteurUserName, StringComparison.Ordinal);
        Assert.DoesNotContain(PasswordSentinel, vm.PinnedSchoolLabel, StringComparison.Ordinal);
    }

    // Login host resume-identity resolution: captured pin wins for its own
    // code, a different typed code never resumes the captured school, the
    // pilot snapshot is second, the typed code alone is third, and an
    // unroutable typed code resumes nothing.
    [Theory]
    [InlineData("DEMO-A", true, true, "11111111-1111-1111-1111-111111111111", "DEMO-A")]
    [InlineData("", true, false, "11111111-1111-1111-1111-111111111111", "DEMO-A")]
    [InlineData("DEMO-B", true, true, null, "DEMO-B")]
    [InlineData("demo-a", false, true, "11111111-1111-1111-1111-111111111111", "DEMO-A")]
    [InlineData("", false, true, "11111111-1111-1111-1111-111111111111", "DEMO-A")]
    [InlineData("DEMO-B", false, false, null, "DEMO-B")]
    [InlineData("bad code", true, true, null, null)]
    [InlineData("", false, false, null, null)]
    public void ResumeIdentityResolutionPriorityAndIsolation(
        string typed, bool hasCaptured, bool hasSnapshot, string? expectedTenant, string? expectedCode)
    {
        (Guid TenantId, string LoginCode)? pin = hasCaptured ? (TenantA, "DEMO-A") : null;
        (Guid TenantId, string LoginCode)? snapshot = hasSnapshot ? (TenantA, "DEMO-A") : null;
        var result = LoginWindow.ResolveFirstSetupResumeIdentity(typed, pin, snapshot);

        Assert.Equal(expectedTenant is null ? null : Guid.Parse(expectedTenant), result.TenantId);
        Assert.Equal(expectedCode, result.LoginCode);
    }

    // Retry after a lost save response must not duplicate the team member:
    // the window command resolves one pending operation id per exact fields
    // and reuses it until the member is recorded server-side.
    [Fact]
    public async Task TeamAddRetryAfterLostSaveResponseDoesNotDuplicate()
    {
        var gateway = new FakeGateway();
        var inner = new InMemoryFirstSetupProgressStore();
        var store = new LostResponseStore(inner);
        FirstSetupWizardViewModel vm = await ActivatedAsync(gateway, store);
        await AdvanceToTeamAsync(vm);

        vm.NewTeamFullName = "الناظر التجريبي";
        vm.NewTeamUserName = "censeur";
        vm.SelectedTeamRole = Roles.Censeur;

        store.LoseNextSaveResponse = true;
        await vm.AddTeamMemberCommand.ExecuteAsync(new object());

        // The save landed server-side but the response was lost: locally the
        // member is not yet shown, stored once with the pending operation id.
        Assert.Empty(vm.TeamMembers);
        FirstSetupProgress? storedAfterLoss = await inner.LoadAsync(TenantA, "DEMO-A");
        Assert.NotNull(storedAfterLoss);
        FirstSetupTeamMember storedMember = Assert.Single(storedAfterLoss!.TeamMembers);

        await vm.AddTeamMemberCommand.ExecuteAsync(new object());

        FirstSetupTeamMember shown = Assert.Single(vm.TeamMembers);
        Assert.Equal(storedMember.OperationId, shown.OperationId);
        FirstSetupProgress? storedAfterRetry = await inner.LoadAsync(TenantA, "DEMO-A");
        Assert.Single(storedAfterRetry!.TeamMembers);
        Assert.Equal(storedMember.OperationId, storedAfterRetry.TeamMembers[0].OperationId);
    }

    // Client/network errors are uniform and retry-safe: a transport failure
    // during preview pins nothing; a transport failure during activation
    // keeps the same operation id, so the retry creates exactly one account.
    [Fact]
    public async Task GatewayTransportFailuresAreUniformAndActivationRetryReusesOperationId()
    {
        var previewDownGateway = new FakeGateway { PreviewTransportFailures = 1 };
        FirstSetupWizardViewModel vm1 = NewWizard(previewDownGateway, new InMemoryFirstSetupProgressStore());
        vm1.LoginCodeInput = "DEMO-A";
        Assert.False(await vm1.PreviewAsync(TokenSentinel));
        Assert.Null(vm1.PinnedLoginCode);
        Assert.Equal(FirstSetupStep.VerifyAndActivate, vm1.CurrentStep);
        Assert.False(string.IsNullOrEmpty(vm1.ErrorMessage));

        var gateway = new FakeGateway { ActivateTransportFailures = 1 };
        FirstSetupWizardViewModel vm2 = NewWizard(gateway, new InMemoryFirstSetupProgressStore());
        vm2.LoginCodeInput = "DEMO-A";
        Assert.True(await vm2.PreviewAsync(TokenSentinel));
        Assert.False(await vm2.ActivateAsync(ValidInput()));
        Assert.Equal(FirstSetupStep.VerifyAndActivate, vm2.CurrentStep);
        Assert.Equal(0, gateway.AccountsCreated);

        Assert.True(await vm2.ActivateAsync(ValidInput()));
        Assert.Equal(1, gateway.AccountsCreated);
        Assert.Equal(2, gateway.ActivationOperationIds.Count);
        Assert.Equal(gateway.ActivationOperationIds[0], gateway.ActivationOperationIds[1]);
    }

    // Session/school isolation over one shared store: school B cannot resume
    // school A's progress, both flows pin independently, and neither flow's
    // progress rewrites the other's stored row.
    [Fact]
    public async Task TwoSessionsIsolateProgressBySchool()
    {
        var gateway = new FakeGateway();
        var store = new InMemoryFirstSetupProgressStore();

        FirstSetupWizardViewModel vmA = await ActivatedAsync(gateway, store, "DEMO-A");
        FillDocuments(vmA);
        Assert.True(await vmA.CompleteCurrentStepAsync("op-w9-a-documents"));

        FirstSetupWizardViewModel vmB = NewWizard(gateway, store);
        Assert.False(await vmB.ResumeAsync(TenantB, "DEMO-B"));
        Assert.False(await vmB.ResumeByLoginCodeAsync("DEMO-B"));

        vmB.LoginCodeInput = "DEMO-B";
        Assert.True(await vmB.PreviewAsync(TokenSentinel));
        Assert.True(await vmB.ActivateAsync(ValidInput()));
        Assert.Equal(TenantB, vmB.PinnedTenantId);
        Assert.Equal(FirstSetupStep.DocumentIdentity, vmB.CurrentStep);

        // A is untouched by B's flow, and each stored row keeps its own pin.
        Assert.Equal(TenantA, vmA.PinnedTenantId);
        Assert.Equal(FirstSetupStep.CalendarAndCycles, vmA.CurrentStep);
        FirstSetupProgress? storedA = await store.LoadAsync(TenantA, "DEMO-A");
        FirstSetupProgress? storedB = await store.LoadByLoginCodeAsync("DEMO-B");
        Assert.Equal(FirstSetupStep.CalendarAndCycles, storedA!.CurrentStep);
        Assert.Equal(FirstSetupStep.DocumentIdentity, storedB!.CurrentStep);
        Assert.Null(await store.LoadByLoginCodeAsync("DEMO-C"));
    }

    /// <summary>Isolated progress-server double for the wave-9 wire contract.</summary>
    private sealed class FakeProgressHttpHandler : HttpMessageHandler
    {
        private readonly object _gate = new();
        private readonly Dictionary<Guid, FirstSetupProgressWire> _stored = [];

        public List<RecordedRequest> Requests { get; } = [];
        public bool ThrowTransport { get; set; }
        public bool RogueForeignCode { get; set; }

        public sealed record RecordedRequest(string Method, string PathAndQuery, string? SchoolHeader, string Body);

        public void Seed(FirstSetupProgressWire wire)
        {
            lock (_gate)
            {
                _stored[wire.TenantId] = wire;
            }
        }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (ThrowTransport)
            {
                throw new HttpRequestException("synthetic transport failure");
            }

            string? schoolHeader = request.Headers.TryGetValues(Pencil2HttpHeaders.SchoolCode, out IEnumerable<string>? school)
                ? Assert.Single(school)
                : null;
            string body = request.Content is null
                ? string.Empty
                : await request.Content.ReadAsStringAsync(cancellationToken);
            string pathAndQuery = request.RequestUri?.PathAndQuery ?? string.Empty;
            lock (_gate)
            {
                Requests.Add(new RecordedRequest(request.Method.Method, pathAndQuery, schoolHeader, body));
            }

            if (request.Method == HttpMethod.Get)
            {
                Guid? tenantId = ParseTenantId(request.RequestUri);
                FirstSetupProgressWire? stored;
                lock (_gate)
                {
                    stored = tenantId is { } id
                        ? _stored.GetValueOrDefault(id)
                        : _stored.Values.FirstOrDefault(wire =>
                            string.Equals(wire.LoginCode, schoolHeader, StringComparison.Ordinal));
                }

                if (stored is null || !string.Equals(stored.LoginCode, schoolHeader, StringComparison.Ordinal))
                {
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
                }

                FirstSetupProgressWire wire = RogueForeignCode
                    ? stored with { LoginCode = "DEMO-B" }
                    : stored;
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(wire) };
            }

            if (request.Method == HttpMethod.Put)
            {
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

                lock (_gate)
                {
                    if (_stored.TryGetValue(wire.TenantId, out FirstSetupProgressWire? existing)
                        && !string.Equals(existing.LoginCode, wire.LoginCode, StringComparison.Ordinal))
                    {
                        return new HttpResponseMessage(HttpStatusCode.Conflict);
                    }

                    _stored[wire.TenantId] = wire;
                }

                return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(wire) };
            }

            return new HttpResponseMessage(HttpStatusCode.MethodNotAllowed);
        }

        private static Guid? ParseTenantId(Uri? uri)
        {
            if (uri is null)
            {
                return null;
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

            return null;
        }
    }

    /// <summary>Gateway double keyed by login code, with scriptable transport failures.</summary>
    private sealed class FakeGateway : IFirstSetupGateway
    {
        public int PreviewCalls { get; private set; }
        public int ActivateCalls { get; private set; }
        public int AccountsCreated { get; private set; }
        public List<string> ActivationOperationIds { get; } = [];
        public int PreviewTransportFailures { get; init; }
        public int ActivateTransportFailures { get; init; }

        private int _previewFailuresLeft;
        private int _activateFailuresLeft;
        private bool _initialized;

        private void EnsureInitialized()
        {
            if (!_initialized)
            {
                _initialized = true;
                _previewFailuresLeft = PreviewTransportFailures;
                _activateFailuresLeft = ActivateTransportFailures;
            }
        }

        public Task<FirstSetupPreview?> PreviewAsync(string invitationToken, string loginCode, CancellationToken ct = default)
        {
            EnsureInitialized();
            PreviewCalls++;
            if (_previewFailuresLeft > 0)
            {
                _previewFailuresLeft--;
                throw new HttpRequestException("synthetic preview transport failure");
            }

            (Guid tenantId, string name) = loginCode switch
            {
                "DEMO-B" => (TenantB, "مؤسسة ب التجريبية"),
                _ => (TenantA, "مؤسسة أ التجريبية"),
            };
            return Task.FromResult<FirstSetupPreview?>(
                new FirstSetupPreview(tenantId, loginCode, name, DateTimeOffset.UtcNow.AddHours(24)));
        }

        public Task<FirstSetupActivationResult> ActivateAsync(FirstSetupActivationRequest request, CancellationToken ct = default)
        {
            EnsureInitialized();
            ActivateCalls++;
            ActivationOperationIds.Add(request.OperationId);
            if (_activateFailuresLeft > 0)
            {
                _activateFailuresLeft--;
                throw new HttpRequestException("synthetic activation transport failure");
            }

            AccountsCreated++;
            Guid tenantId = request.LoginCode == "DEMO-B" ? TenantB : TenantA;
            return Task.FromResult(new FirstSetupActivationResult(
                FirstSetupActivationOutcome.Activated, tenantId, request.LoginCode));
        }
    }

    /// <summary>Store decorator that persists a save and then loses the response once.</summary>
    private sealed class LostResponseStore(IFirstSetupProgressStore inner) : IFirstSetupProgressStore
    {
        public bool LoseNextSaveResponse { get; set; }

        public Task<FirstSetupProgress?> LoadAsync(Guid tenantId, string loginCode, CancellationToken ct = default) =>
            inner.LoadAsync(tenantId, loginCode, ct);

        public Task<FirstSetupProgress?> LoadByLoginCodeAsync(string loginCode, CancellationToken ct = default) =>
            inner.LoadByLoginCodeAsync(loginCode, ct);

        public async Task<FirstSetupProgress> SaveAsync(FirstSetupProgress progress, CancellationToken ct = default)
        {
            FirstSetupProgress saved = await inner.SaveAsync(progress, ct);
            if (LoseNextSaveResponse)
            {
                LoseNextSaveResponse = false;
                throw new HttpRequestException("synthetic lost save response");
            }

            return saved;
        }
    }
}
