// Feature 14 first-setup wizard (wave 7, track 5): client-side halves of
// parallel-acceptance P14-W01/W02 on synthetic DEMO-A/DEMO-B data only.
// The gateway is a fake (no PostgreSQL, no server process, feature disabled
// by default); HTTP mapping is exercised through a recording stub handler.
// Sentinels are synthetic test strings and must never appear in observable
// view-model state, progress records, results or reported errors.
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Reflection;
using Pencil2.App.Services;
using Pencil2.App.Services.Pilot;
using Pencil2.App.Startup;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.Application.Auth;
using Pencil2.Contracts;
using Xunit;

namespace Pencil2.App.Tests.Pilot;

public sealed class ActivationWizardTests
{
    private static readonly Guid TenantA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid TenantB = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Uri ServerUri = new("https://staging.example.test/");

    private const string TokenSentinel = "INVITE-TOKEN-SENTINEL-9f27";
    private const string PasswordSentinel = "Directeur-Secret-9f27!";
    private const string WrongTokenSentinel = "INVITE-TOKEN-WRONG-51ab";

    private static FirstSetupWizardOptions EnabledOptions() => new(FirstSetupEnabled: true);

    private static FirstSetupActivationInput ValidInput() =>
        new("directeur", PasswordSentinel, PasswordSentinel);

    private static FirstSetupWizardViewModel NewWizard(
        FakeFirstSetupGateway gateway,
        InMemoryFirstSetupProgressStore store,
        RecordingErrorSink? sink = null,
        FirstSetupWizardOptions? options = null)
    {
        var viewModel = new FirstSetupWizardViewModel(
            gateway,
            store,
            sink ?? new RecordingErrorSink(),
            options ?? EnabledOptions());
        return viewModel;
    }

    private static async Task<FirstSetupWizardViewModel> ActivatedWizardAsync(
        FakeFirstSetupGateway gateway,
        InMemoryFirstSetupProgressStore store,
        RecordingErrorSink? sink = null)
    {
        FirstSetupWizardViewModel vm = NewWizard(gateway, store, sink);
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

    // Feature gate: with no options the wizard is disabled and touches nothing.
    [Fact]
    public async Task DisabledByDefaultWizardTouchesNeitherGatewayNorStore()
    {
        var gateway = new FakeFirstSetupGateway();
        var store = new InMemoryFirstSetupProgressStore();
        var vm = new FirstSetupWizardViewModel(gateway, store, new RecordingErrorSink());
        vm.LoginCodeInput = "DEMO-A";

        Assert.False(vm.IsEnabled);
        Assert.False(await vm.PreviewAsync(TokenSentinel));
        Assert.False(await vm.ActivateAsync(ValidInput()));
        Assert.False(await vm.CompleteCurrentStepAsync("op-disabled"));
        Assert.False(await vm.ResumeAsync(TenantA, "DEMO-A"));

        Assert.Equal(0, gateway.PreviewCalls);
        Assert.Equal(0, gateway.ActivateCalls);
        Assert.Equal(FirstSetupStep.VerifyAndActivate, vm.CurrentStep);
        Assert.Null(vm.PinnedLoginCode);
    }

    // Ordered flow: preview -> activate -> documents -> calendar -> team ->
    // deferred import -> final verification -> completed.
    [Fact]
    public async Task OrderedStepsAdvanceToCompletedWithExplicitDeferImport()
    {
        var gateway = new FakeFirstSetupGateway();
        var store = new InMemoryFirstSetupProgressStore();
        FirstSetupWizardViewModel vm = await ActivatedWizardAsync(gateway, store);
        bool completedRaised = false;
        vm.WizardCompleted += () => completedRaised = true;

        FillDocuments(vm);
        Assert.True(await vm.CompleteCurrentStepAsync("op-documents"));
        Assert.Equal(FirstSetupStep.CalendarAndCycles, vm.CurrentStep);

        FillCalendar(vm);
        Assert.True(await vm.CompleteCurrentStepAsync("op-calendar"));
        Assert.Equal(FirstSetupStep.Team, vm.CurrentStep);

        Assert.True(await vm.AddTeamMemberAsync(
            "الناظر التجريبي", "censeur", Roles.Censeur, "op-team-member"));
        Assert.True(await vm.CompleteCurrentStepAsync("op-team"));
        Assert.Equal(FirstSetupStep.Import, vm.CurrentStep);

        Assert.True(await vm.DeferImportAsync("op-defer-import"));
        Assert.True(vm.ImportDeferred);
        Assert.Equal(FirstSetupStep.FinalVerification, vm.CurrentStep);

        Assert.True(await vm.CompleteCurrentStepAsync("op-final"));
        Assert.Equal(FirstSetupStep.Completed, vm.CurrentStep);
        Assert.True(completedRaised);

        FirstSetupProgress? saved = await store.LoadAsync(TenantA, "DEMO-A");
        Assert.NotNull(saved);
        Assert.True(saved!.ImportDeferred);
        Assert.Equal(FirstSetupStep.Completed, saved.CurrentStep);
        Assert.Contains("op-defer-import", saved.RecordedOperationIds);
        Assert.Single(saved.TeamMembers);
        Assert.Equal(1, gateway.AccountsCreated);
    }

    // P14-W01: resume at every step reloads that step without duplicating users.
    [Theory]
    [InlineData(FirstSetupStep.DocumentIdentity)]
    [InlineData(FirstSetupStep.CalendarAndCycles)]
    [InlineData(FirstSetupStep.Team)]
    [InlineData(FirstSetupStep.Import)]
    [InlineData(FirstSetupStep.FinalVerification)]
    public async Task ResumeAtEachStepRestoresProgressWithoutDuplicatingTeam(FirstSetupStep resumeStep)
    {
        var gateway = new FakeFirstSetupGateway();
        var store = new InMemoryFirstSetupProgressStore();
        var member = new FirstSetupTeamMember("المختص التجريبي", "specialiste1", Roles.Specialiste, "op-member-seed");
        var completed = new List<FirstSetupStep> { FirstSetupStep.VerifyAndActivate };
        foreach (FirstSetupStep step in new[]
        {
            FirstSetupStep.DocumentIdentity, FirstSetupStep.CalendarAndCycles,
            FirstSetupStep.Team, FirstSetupStep.Import, FirstSetupStep.FinalVerification,
        })
        {
            if (step < resumeStep)
            {
                completed.Add(step);
            }
        }

        await store.SaveAsync(new FirstSetupProgress(
            TenantA, "DEMO-A", resumeStep, completed,
            ["op-activation-seed", "op-member-seed"],
            importDeferred: resumeStep == FirstSetupStep.FinalVerification,
            [member],
            DateTimeOffset.UtcNow)
        {
            DocumentSchoolName = "مؤسسة أ التجريبية",
        });

        FirstSetupWizardViewModel vm = NewWizard(gateway, store);
        Assert.True(await vm.ResumeAsync(TenantA, "demo-a"));

        Assert.Equal(resumeStep, vm.CurrentStep);
        Assert.Equal("DEMO-A", vm.PinnedLoginCode);
        Assert.Equal("مؤسسة أ التجريبية", vm.DocumentSchoolName);
        Assert.Single(vm.TeamMembers);

        // Replaying the recorded member operation after resume must not duplicate.
        if (resumeStep >= FirstSetupStep.Team)
        {
            Assert.True(await vm.AddTeamMemberAsync(
                "المختص التجريبي", "specialiste1", Roles.Specialiste, "op-member-seed"));
            Assert.Single(vm.TeamMembers);
        }
    }

    [Fact]
    public async Task OutOfOrderStepCompletionIsRejectedAndStoredProgressStands()
    {
        var gateway = new FakeFirstSetupGateway();
        var store = new InMemoryFirstSetupProgressStore();
        FirstSetupWizardViewModel vm = await ActivatedWizardAsync(gateway, store);

        Assert.False(await vm.CompleteStepAsync(FirstSetupStep.Team, "op-skip-to-team"));
        Assert.Equal(FirstSetupStep.DocumentIdentity, vm.CurrentStep);
        Assert.False(string.IsNullOrEmpty(vm.ErrorMessage));

        FirstSetupProgress? saved = await store.LoadAsync(TenantA, "DEMO-A");
        Assert.NotNull(saved);
        Assert.DoesNotContain(FirstSetupStep.Team, saved!.CompletedSteps);
        Assert.DoesNotContain("op-skip-to-team", saved.RecordedOperationIds);
    }

    // P14-W02: progress of school A is never applied to school B.
    [Fact]
    public async Task SchoolAProgressIsNeverAppliedToSchoolB()
    {
        var gateway = new FakeFirstSetupGateway();
        var store = new InMemoryFirstSetupProgressStore();
        FirstSetupWizardViewModel vmA = await ActivatedWizardAsync(gateway, store);
        FillDocuments(vmA);
        Assert.True(await vmA.CompleteCurrentStepAsync("op-a-documents"));

        // Resume under B (same tenant slot shape, different school) must reject uniformly.
        FirstSetupWizardViewModel vmB = NewWizard(gateway, store);
        Assert.False(await vmB.ResumeAsync(TenantB, "DEMO-B"));
        Assert.Null(vmB.PinnedLoginCode);
        Assert.Equal(FirstSetupStep.VerifyAndActivate, vmB.CurrentStep);
        Assert.Empty(vmB.CompletedSteps);

        // A save that tries to rewrite A's pin to B's code is rejected by the store seam.
        FirstSetupProgress foreign = new(
            TenantA, "DEMO-B", FirstSetupStep.Team,
            [FirstSetupStep.VerifyAndActivate, FirstSetupStep.DocumentIdentity],
            ["op-foreign"], importDeferred: false, teamMembers: null, DateTimeOffset.UtcNow);
        await Assert.ThrowsAsync<FirstSetupProgressStoreMismatchException>(
            () => store.SaveAsync(foreign));

        FirstSetupProgress? storedA = await store.LoadAsync(TenantA, "DEMO-A");
        Assert.NotNull(storedA);
        Assert.Equal("DEMO-A", storedA!.LoginCode);
        Assert.Contains(FirstSetupStep.DocumentIdentity, storedA.CompletedSteps);
    }

    [Fact]
    public async Task LoginCodeChangeMidWizardIsBlockedAndActivationUsesPinnedCode()
    {
        var gateway = new FakeFirstSetupGateway();
        var store = new InMemoryFirstSetupProgressStore();
        var vm = NewWizard(gateway, store);
        vm.LoginCodeInput = "demo-a";
        Assert.True(await vm.PreviewAsync(TokenSentinel));
        Assert.Equal("DEMO-A", vm.PinnedLoginCode);

        vm.LoginCodeInput = "DEMO-B";
        Assert.Equal("DEMO-A", vm.PinnedLoginCode);
        Assert.Equal("DEMO-A", vm.LoginCodeInput);
        Assert.False(string.IsNullOrEmpty(vm.ErrorMessage));

        Assert.True(await vm.ActivateAsync(ValidInput()));
        Assert.Equal("DEMO-A", gateway.LastActivateLoginCode);
        Assert.Equal("DEMO-A", gateway.LastPreviewLoginCode);
    }

    [Fact]
    public async Task DuplicateStepRecordingWithSameOperationIsIdempotent()
    {
        var gateway = new FakeFirstSetupGateway();
        var store = new InMemoryFirstSetupProgressStore();
        FirstSetupWizardViewModel vm = await ActivatedWizardAsync(gateway, store);
        FillDocuments(vm);

        Assert.True(await vm.CompleteCurrentStepAsync("op-documents-once"));
        Assert.Equal(FirstSetupStep.CalendarAndCycles, vm.CurrentStep);

        // Replay: same operation id must not record twice or disturb state.
        Assert.True(await vm.CompleteStepAsync(FirstSetupStep.DocumentIdentity, "op-documents-once"));
        Assert.Equal(FirstSetupStep.CalendarAndCycles, vm.CurrentStep);

        FirstSetupProgress? saved = await store.LoadAsync(TenantA, "DEMO-A");
        Assert.NotNull(saved);
        Assert.Equal(
            1,
            saved!.RecordedOperationIds.Count(id => id == "op-documents-once"));
    }

    [Fact]
    public async Task ActivationRetryReusesOperationIdAndAlreadyConsumedCreatesNoSecondAccount()
    {
        var gateway = new FakeFirstSetupGateway { FailFirstActivateWithNetworkError = true };
        var store = new InMemoryFirstSetupProgressStore();
        var vm = NewWizard(gateway, store);
        vm.LoginCodeInput = "DEMO-A";
        Assert.True(await vm.PreviewAsync(TokenSentinel));

        Assert.False(await vm.ActivateAsync(ValidInput()));
        // The fake persisted the account server-side before dropping the
        // connection; the wizard cannot know yet and must retry idempotently.
        Assert.Equal(1, gateway.AccountsCreated);
        Assert.Equal(FirstSetupStep.VerifyAndActivate, vm.CurrentStep);

        // Server actually created the account before the failure: replay reports
        // already-consumed-by-same-operation and must not create another.
        gateway.FailFirstActivateWithNetworkError = false;
        gateway.AccountAlreadyCreatedByFirstAttempt = true;
        Assert.True(await vm.ActivateAsync(ValidInput()));

        Assert.Equal(1, gateway.AccountsCreated);
        Assert.Equal(2, gateway.ActivationOperationIds.Count);
        Assert.Equal(gateway.ActivationOperationIds[0], gateway.ActivationOperationIds[1]);
        Assert.Equal(FirstSetupStep.DocumentIdentity, vm.CurrentStep);
    }

    [Fact]
    public async Task ActivateWithoutPreviewIsRejectedBeforeAnyWrite()
    {
        var gateway = new FakeFirstSetupGateway();
        var store = new InMemoryFirstSetupProgressStore();
        var vm = NewWizard(gateway, store);
        vm.LoginCodeInput = "DEMO-A";

        Assert.False(await vm.ActivateAsync(ValidInput()));
        Assert.Equal(0, gateway.ActivateCalls);
        Assert.Equal(0, gateway.AccountsCreated);
    }

    // Expired and unknown invitations are indistinguishable to the wizard, and
    // neither path creates an account or pins a school.
    [Theory]
    [InlineData("expired")]
    [InlineData("unknown")]
    [InlineData("wrong-code")]
    public async Task InvalidPreviewIsUniformWithoutPinOrAccount(string caseKind)
    {
        var gateway = new FakeFirstSetupGateway();
        var store = new InMemoryFirstSetupProgressStore();
        var sink = new RecordingErrorSink();
        var vm = NewWizard(gateway, store, sink);
        vm.LoginCodeInput = caseKind == "wrong-code" ? "DEMO-B" : "DEMO-A";
        string token = caseKind == "expired" ? TokenSentinel : WrongTokenSentinel;
        if (caseKind == "expired")
        {
            gateway.PreviewReturnsNull = true;
        }

        Assert.False(await vm.PreviewAsync(token));
        Assert.Null(vm.PinnedLoginCode);
        Assert.Equal(FirstSetupStep.VerifyAndActivate, vm.CurrentStep);
        Assert.Equal(0, gateway.AccountsCreated);
        Assert.False(string.IsNullOrEmpty(vm.ErrorMessage));

        // The uniform message must be byte-identical across the three cases:
        // collect through a second wizard for the other presentation.
        var gateway2 = new FakeFirstSetupGateway { PreviewReturnsNull = true };
        var vm2 = NewWizard(gateway2, store, sink);
        vm2.LoginCodeInput = "DEMO-A";
        Assert.False(await vm2.PreviewAsync(WrongTokenSentinel));
        Assert.Equal(vm.ErrorMessage, vm2.ErrorMessage);
    }

    [Fact]
    public async Task UniformActivationRejectionCreatesNoAccountAndKeepsWizardAtVerification()
    {
        var gateway = new FakeFirstSetupGateway { ActivationRejected = true };
        var store = new InMemoryFirstSetupProgressStore();
        var vm = NewWizard(gateway, store);
        vm.LoginCodeInput = "DEMO-A";
        Assert.True(await vm.PreviewAsync(TokenSentinel));

        Assert.False(await vm.ActivateAsync(ValidInput()));
        Assert.Equal(0, gateway.AccountsCreated);
        Assert.Equal(FirstSetupStep.VerifyAndActivate, vm.CurrentStep);
        Assert.Null(await store.LoadAsync(TenantA, "DEMO-A"));
    }

    [Fact]
    public async Task PreviewForAnotherSchoolCodeIsRejectedWithoutPinning()
    {
        var gateway = new FakeFirstSetupGateway { PreviewLoginCodeOverride = "DEMO-B" };
        var store = new InMemoryFirstSetupProgressStore();
        var vm = NewWizard(gateway, store);
        vm.LoginCodeInput = "DEMO-A";

        Assert.False(await vm.PreviewAsync(TokenSentinel));
        Assert.Null(vm.PinnedLoginCode);
        Assert.Equal(0, gateway.AccountsCreated);
    }

    [Fact]
    public async Task LatePreviewResponseAfterResetIsDiscarded()
    {
        var gateway = new FakeFirstSetupGateway();
        var store = new InMemoryFirstSetupProgressStore();
        var vm = NewWizard(gateway, store);
        vm.LoginCodeInput = "DEMO-A";

        var gate = new TaskCompletionSource<FirstSetupPreview?>(TaskCreationOptions.RunContinuationsAsynchronously);
        gateway.PreviewGate = gate;
        Task<bool> pending = vm.PreviewAsync(TokenSentinel);
        await gateway.PreviewStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        vm.Reset();
        gate.SetResult(new FirstSetupPreview(TenantA, "DEMO-A", "مؤسسة أ التجريبية", null));

        Assert.False(await pending.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Null(vm.PinnedLoginCode);
        Assert.Equal(FirstSetupStep.VerifyAndActivate, vm.CurrentStep);
    }

    [Fact]
    public async Task SecretsNeverAppearInObservableStateProgressOrReportedErrors()
    {
        var gateway = new FakeFirstSetupGateway();
        var store = new InMemoryFirstSetupProgressStore();
        var sink = new RecordingErrorSink();
        FirstSetupWizardViewModel vm = await ActivatedWizardAsync(gateway, store, sink);

        // Reach a failure too, so the error sink has something to report.
        Assert.False(await vm.CompleteStepAsync(FirstSetupStep.FinalVerification, "op-secret-check"));

        string[] secrets = [TokenSentinel, PasswordSentinel, WrongTokenSentinel];
        foreach (string secret in secrets)
        {
            Assert.DoesNotContain(secret, vm.ErrorMessage ?? string.Empty, StringComparison.Ordinal);
            Assert.DoesNotContain(secret, vm.PinnedSchoolLabel, StringComparison.Ordinal);
            Assert.DoesNotContain(secret, vm.ToString() ?? string.Empty, StringComparison.Ordinal);

            foreach (PropertyInfo property in typeof(FirstSetupWizardViewModel).GetProperties(
                         BindingFlags.Public | BindingFlags.Instance))
            {
                object? value = property.GetValue(vm);
                if (value is string text)
                {
                    Assert.DoesNotContain(secret, text, StringComparison.Ordinal);
                }
            }

            FirstSetupProgress? saved = await store.LoadAsync(TenantA, "DEMO-A");
            Assert.NotNull(saved);
            Assert.DoesNotContain(secret, saved!.ToString(), StringComparison.Ordinal);
            foreach (string operationId in saved.RecordedOperationIds)
            {
                Assert.DoesNotContain(secret, operationId, StringComparison.Ordinal);
            }

            foreach (Exception reported in sink.Reported)
            {
                Assert.DoesNotContain(secret, reported.Message, StringComparison.Ordinal);
            }

            Assert.DoesNotContain(secret, new FirstSetupCredentials("directeur", PasswordSentinel).ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain(
                secret,
                new FirstSetupActivationRequest(TokenSentinel, "DEMO-A", new FirstSetupCredentials("directeur", PasswordSentinel), "op-x").ToString(),
                StringComparison.Ordinal);
            Assert.DoesNotContain(secret, ValidInput().ToString(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ArabicStepAndRoleLabelsMatchGlossary()
    {
        var vm = NewWizard(new FakeFirstSetupGateway(), new InMemoryFirstSetupProgressStore());

        Assert.Contains("مدير المؤسسة", vm.StepArabicLabel(FirstSetupStep.VerifyAndActivate), StringComparison.Ordinal);
        Assert.Equal("هوية الوثائق", vm.StepArabicLabel(FirstSetupStep.DocumentIdentity));
        Assert.Equal("التقويم والأسلاك التعليمية", vm.StepArabicLabel(FirstSetupStep.CalendarAndCycles));
        Assert.Equal("فريق العمل", vm.StepArabicLabel(FirstSetupStep.Team));
        Assert.Equal("استيراد البيانات", vm.StepArabicLabel(FirstSetupStep.Import));
        Assert.Equal("التحقق النهائي", vm.StepArabicLabel(FirstSetupStep.FinalVerification));
        Assert.Equal("مدير المؤسسة", vm.DirecteurRoleLabel);

        Assert.Equal(
            ["الناظر", "الحارس العام", "المختص"],
            vm.TeamRoleOptions.Select(option => option.Label).ToArray());
        Assert.Equal(
            ["censeur", "surveillant", "specialiste"],
            vm.TeamRoleOptions.Select(option => option.Slug).ToArray());
    }

    // Gateway HTTP mapping: every invalid presentation collapses to the same
    // uniform result, and no result/text carries the presented secrets.
    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Gone)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task GatewayMapsEveryInvalidActivationToUniformRejectionWithoutEchoingSecrets(HttpStatusCode status)
    {
        using var gateway = new PilotFirstSetupGateway(
            new ServerPilotOptions(Enabled: true) { TenantRoutingEnabled = true },
            ServerUri,
            _ => new HttpClient(new StubHandler(_ => new HttpResponseMessage(status)
            {
                Content = JsonContent.Create(new ApiErrorResponse("INVITATION_INVALID", $"echo {TokenSentinel} {PasswordSentinel}")),
            }))
            { BaseAddress = ServerUri });

        FirstSetupActivationResult result = await gateway.ActivateAsync(
            new FirstSetupActivationRequest(
                TokenSentinel,
                "DEMO-A",
                new FirstSetupCredentials("directeur", PasswordSentinel),
                "op-http-uniform"));

        Assert.Equal(FirstSetupActivationOutcome.Rejected, result.Outcome);
        Assert.Null(result.TenantId);
        Assert.DoesNotContain(TokenSentinel, result.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(PasswordSentinel, result.ToString(), StringComparison.Ordinal);

        FirstSetupPreview? preview = await gateway.PreviewAsync(TokenSentinel, "DEMO-A");
        Assert.Null(preview);
    }

    // Track-4 wire truth: a same-operation replay answers the same 200 Active
    // receipt (InvitationActivationResponse), so the gateway reports Activated
    // for both the first success and the replay.
    [Fact]
    public async Task GatewaySendsPinnedSchoolAndOperationHeadersAndAcceptsActiveReceipt()
    {
        string? schoolHeader = null;
        string? operationHeader = null;
        string? requestBody = null;
        var handler = new StubHandler(request =>
        {
            schoolHeader = request.Headers.TryGetValues(Pencil2HttpHeaders.SchoolCode, out IEnumerable<string>? school)
                ? Assert.Single(school)
                : null;
            operationHeader = request.Headers.TryGetValues(Pencil2HttpHeaders.OperationId, out IEnumerable<string>? operation)
                ? Assert.Single(operation)
                : null;
            requestBody = request.Content?.ReadAsStringAsync().GetAwaiter().GetResult();
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new InvitationActivationResponse(
                    TenantA, "DEMO-A", InvitationTenantStatuses.Active, 1, "directeur")),
            };
        });
        using var gateway = new PilotFirstSetupGateway(
            new ServerPilotOptions(Enabled: true) { TenantRoutingEnabled = true },
            ServerUri,
            _ => new HttpClient(handler) { BaseAddress = ServerUri });

        FirstSetupActivationResult result = await gateway.ActivateAsync(
            new FirstSetupActivationRequest(
                TokenSentinel,
                "demo-a",
                new FirstSetupCredentials("directeur", PasswordSentinel),
                "op-http-42"));

        Assert.Equal("DEMO-A", schoolHeader);
        Assert.Equal("op-http-42", operationHeader);
        Assert.Contains("op-http-42", requestBody!);
        Assert.Contains("invitationToken", requestBody!);
        Assert.Contains("newPassword", requestBody!);
        Assert.Equal(FirstSetupActivationOutcome.Activated, result.Outcome);
        Assert.Equal(TenantA, result.TenantId);
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }

    private sealed class FakeFirstSetupGateway : IFirstSetupGateway
    {
        public int PreviewCalls { get; private set; }
        public int ActivateCalls { get; private set; }
        public int AccountsCreated { get; private set; }
        public string? LastPreviewLoginCode { get; private set; }
        public string? LastActivateLoginCode { get; private set; }
        public List<string> ActivationOperationIds { get; } = [];
        public bool PreviewReturnsNull { get; set; }
        public string? PreviewLoginCodeOverride { get; init; }
        public bool ActivationRejected { get; init; }
        public bool FailFirstActivateWithNetworkError { get; set; }
        public bool AccountAlreadyCreatedByFirstAttempt { get; set; }
        public TaskCompletionSource<FirstSetupPreview?>? PreviewGate { get; set; }
        public TaskCompletionSource PreviewStarted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<FirstSetupPreview?> PreviewAsync(string invitationToken, string loginCode, CancellationToken ct = default)
        {
            PreviewCalls++;
            LastPreviewLoginCode = loginCode;
            PreviewStarted.TrySetResult();
            if (PreviewGate is not null)
            {
                return await PreviewGate.Task.WaitAsync(ct).ConfigureAwait(false);
            }

            if (PreviewReturnsNull || invitationToken == WrongTokenSentinel)
            {
                return null;
            }

            return new FirstSetupPreview(
                TenantA,
                PreviewLoginCodeOverride ?? loginCode,
                "مؤسسة أ التجريبية",
                DateTimeOffset.UtcNow.AddHours(24));
        }

        public Task<FirstSetupActivationResult> ActivateAsync(FirstSetupActivationRequest request, CancellationToken ct = default)
        {
            ActivateCalls++;
            LastActivateLoginCode = request.LoginCode;
            ActivationOperationIds.Add(request.OperationId);

            if (FailFirstActivateWithNetworkError && ActivateCalls == 1)
            {
                AccountsCreated = 1; // Account persisted server-side before the connection dropped.
                throw new HttpRequestException("synthetic transport failure");
            }

            if (ActivationRejected)
            {
                return Task.FromResult(new FirstSetupActivationResult(
                    FirstSetupActivationOutcome.Rejected, null, request.LoginCode));
            }

            if (AccountAlreadyCreatedByFirstAttempt && ActivateCalls > 1)
            {
                return Task.FromResult(new FirstSetupActivationResult(
                    FirstSetupActivationOutcome.AlreadyConsumedBySameOperation, TenantA, request.LoginCode));
            }

            AccountsCreated++;
            return Task.FromResult(new FirstSetupActivationResult(
                FirstSetupActivationOutcome.Activated, TenantA, request.LoginCode));
        }
    }
}
