using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using Pencil2.App.Services;
using Pencil2.App.Services.Pilot;
using Pencil2.App.Startup;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.Contracts;
using Xunit;

namespace Pencil2.App.Tests.Pilot;

public sealed class FirstDirectorActivationPackTests
{
    private static readonly Guid TenantB = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid InvitationB = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Uri ServerUri = new("https://staging.example.test/");

    private const string TokenSentinel = "ONE-TIME-TOKEN-PACK-99a1";
    private const string PasswordSentinel = "DirectorChosenPass#2026";

    [Fact]
    public void ActivationLinkIsSecretFreeAndRejectsEmbeddedSecrets()
    {
        string link = InvitationActivationLink.Create("demo-b", InvitationB);
        Assert.DoesNotContain(TokenSentinel, link, StringComparison.Ordinal);
        Assert.True(InvitationActivationLink.TryParse(link, out ParsedInvitationActivationLink? parsed, out string? error));
        Assert.Null(error);
        Assert.NotNull(parsed);
        Assert.Equal("DEMO-B", parsed!.LoginCode);
        Assert.Equal(InvitationB, parsed.InvitationId);

        foreach (string secretLink in new[]
        {
            $"pencil2://activate?school=DEMO-B&token={TokenSentinel}",
            $"pencil2://activate?school=DEMO-B&invitationToken={TokenSentinel}",
            $"pencil2://activate?school=DEMO-B&password={PasswordSentinel}",
            $"pencil2://activate?school=DEMO-B&secret=abc",
            $"pencil2://activate?school=DEMO-B#{TokenSentinel}",
        })
        {
            Assert.False(InvitationActivationLink.TryParse(secretLink, out _, out string? secretErr));
            Assert.Equal("ACTIVATION_LINK_SECRET_FORBIDDEN", secretErr);
        }
    }

    [Fact]
    public void DisabledWizardRefusesActivationLink()
    {
        var vm = new FirstSetupWizardViewModel(
            new RecordingGateway(),
            new InMemoryFirstSetupProgressStore(),
            new RecordingErrorSink(),
            new FirstSetupWizardOptions(FirstSetupEnabled: false));

        Assert.False(vm.IsEnabled);
        Assert.False(vm.ApplyActivationLink(InvitationActivationLink.Create("DEMO-B", InvitationB)));
        Assert.False(vm.IsSchoolCodeSuppliedByLink);
        Assert.True(vm.ShowManualLoginCodeInput);
    }

    [Fact]
    public async Task ActivationLinkBindsSchoolWithoutManualTypingAndChecksInvitationId()
    {
        var gateway = new RecordingGateway();
        var store = new InMemoryFirstSetupProgressStore();
        var vm = new FirstSetupWizardViewModel(
            gateway, store, new RecordingErrorSink(), new FirstSetupWizardOptions(FirstSetupEnabled: true));

        // Reject secret-bearing link without pinning or echoing the secret.
        Assert.False(vm.ApplyActivationLink($"pencil2://activate?school=DEMO-B&token={TokenSentinel}"));
        Assert.DoesNotContain(TokenSentinel, vm.ErrorMessage ?? string.Empty, StringComparison.Ordinal);
        Assert.False(vm.IsSchoolCodeSuppliedByLink);

        // Valid secret-free link populates LoginCode without manual typing.
        string link = InvitationActivationLink.Create("demo-b", InvitationB);
        Assert.True(vm.ApplyActivationLink(link));
        Assert.True(vm.IsSchoolCodeSuppliedByLink);
        Assert.False(vm.ShowManualLoginCodeInput);
        Assert.Equal("DEMO-B", vm.LoginCodeInput);

        // Mismatched invitation id in preview is rejected uniformly.
        gateway.OverrideInvitationId = Guid.NewGuid();
        Assert.False(await vm.PreviewAsync(TokenSentinel));
        Assert.Null(vm.PinnedLoginCode);

        // Matching invitation id succeeds.
        gateway.OverrideInvitationId = InvitationB;
        Assert.True(await vm.PreviewAsync(TokenSentinel));
        Assert.Equal("DEMO-B", vm.PinnedLoginCode);
    }

    [Fact]
    public async Task OptionalDocumentSchoolNameCanRemainBlankAndNeverPersistsPlaceholder()
    {
        var gateway = new RecordingGateway();
        var store = new InMemoryFirstSetupProgressStore();
        var vm = new FirstSetupWizardViewModel(
            gateway, store, new RecordingErrorSink(), new FirstSetupWizardOptions(FirstSetupEnabled: true));

        Assert.True(vm.ApplyActivationLink(InvitationActivationLink.Create("DEMO-B", InvitationB)));
        Assert.True(await vm.PreviewAsync(TokenSentinel));

        // Leave OptionalDocumentSchoolName blank (or even accidentally enter UI placeholder).
        vm.OptionalDocumentSchoolName = InvitationConstants.UnspecifiedDocumentSchoolName;
        Assert.True(vm.IsDocumentSchoolNameUnspecified);
        Assert.Equal(InvitationConstants.UnspecifiedDocumentSchoolName, vm.DocumentSchoolNameDisplayLabel);

        Assert.True(await vm.ActivateAsync(new FirstSetupActivationInput(
            "directeur_b", PasswordSentinel, PasswordSentinel, Email: null, DocumentSchoolName: null)));

        Assert.Null(gateway.LastActivateRequest!.Credentials.DocumentSchoolName);
        Assert.Equal(FirstSetupStep.DocumentIdentity, vm.CurrentStep);
        Assert.Equal(string.Empty, vm.DocumentSchoolName);
        Assert.True(vm.IsDocumentSchoolNameUnspecified);
        Assert.Equal(InvitationConstants.UnspecifiedDocumentSchoolName, vm.DocumentSchoolNameDisplayLabel);

        // DocumentIdentity step succeeds with DocumentSchoolName left blank.
        vm.DocumentAcademy = "الأكاديمية التجريبية";
        vm.DocumentDirectorate = "المديرية التجريبية";
        vm.DocumentSchoolName = string.Empty;
        Assert.True(await vm.CompleteCurrentStepAsync("op-doc-optional"));
        Assert.Equal(FirstSetupStep.CalendarAndCycles, vm.CurrentStep);

        FirstSetupProgress? saved = await store.LoadAsync(TenantB, "DEMO-B");
        Assert.NotNull(saved);
        Assert.Equal(string.Empty, saved!.DocumentSchoolName);
        Assert.DoesNotContain(InvitationConstants.UnspecifiedDocumentSchoolName, saved.DocumentSchoolName, StringComparison.Ordinal);

        // Continue to FinalVerification and verify both navigation actions when unspecified.
        vm.CurrentSchoolYear = "2026/2027";
        vm.IsCollegialCycleSelected = true;
        Assert.True(await vm.CompleteCurrentStepAsync("op-cal-optional"));
        Assert.True(await vm.CompleteCurrentStepAsync("op-team-skip"));
        Assert.True(await vm.DeferImportAsync("op-defer"));
        Assert.Equal(FirstSetupStep.FinalVerification, vm.CurrentStep);
        Assert.True(vm.IsDocumentSchoolNameUnspecified);

        Assert.True(vm.GoToImportStep());
        Assert.Equal(FirstSetupStep.Import, vm.CurrentStep);
        Assert.True(vm.EditDocumentIdentityManually());
        Assert.Equal(FirstSetupStep.DocumentIdentity, vm.CurrentStep);
    }

    [Fact]
    public async Task GatewayStripsUnspecifiedPlaceholderAndForwardsChosenDocumentSchoolName()
    {
        string? capturedBody = null;
        using var gateway = new PilotFirstSetupGateway(
            new ServerPilotOptions(Enabled: true) { TenantRoutingEnabled = true },
            ServerUri,
            _ => new HttpClient(new StubHandler(request =>
            {
                capturedBody = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new InvitationActivationResponse(
                        TenantB, "DEMO-B", InvitationTenantStatuses.Active, 1, "directeur_b")),
                };
            }))
            { BaseAddress = ServerUri });

        await gateway.ActivateAsync(new FirstSetupActivationRequest(
            TokenSentinel,
            "DEMO-B",
            new FirstSetupCredentials(
                "directeur_b",
                PasswordSentinel,
                DocumentSchoolName: InvitationConstants.UnspecifiedDocumentSchoolName),
            "op-placeholder-strip"));

        Assert.NotNull(capturedBody);
        using var omitted = System.Text.Json.JsonDocument.Parse(capturedBody!);
        Assert.True(!omitted.RootElement.TryGetProperty("documentSchoolName", out var name) || name.ValueKind == System.Text.Json.JsonValueKind.Null);

        await gateway.ActivateAsync(new FirstSetupActivationRequest(
            TokenSentinel,
            "DEMO-B",
            new FirstSetupCredentials(
                "directeur_b",
                PasswordSentinel,
                DocumentSchoolName: "ثانوية ب النموذجية"),
            "op-custom-name"));

        using var chosen = System.Text.Json.JsonDocument.Parse(capturedBody!);
        Assert.Equal("ثانوية ب النموذجية", chosen.RootElement.GetProperty("documentSchoolName").GetString());
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }

    private sealed class RecordingGateway : IFirstSetupGateway
    {
        public Guid OverrideInvitationId { get; set; } = InvitationB;
        public FirstSetupActivationRequest? LastActivateRequest { get; private set; }

        public Task<FirstSetupPreview?> PreviewAsync(
            string invitationToken, string loginCode, CancellationToken ct = default) =>
            Task.FromResult<FirstSetupPreview?>(new FirstSetupPreview(
                TenantB, loginCode, "المؤسسة ب", DateTimeOffset.UtcNow.AddHours(24), OverrideInvitationId));

        public Task<FirstSetupActivationResult> ActivateAsync(
            FirstSetupActivationRequest request, CancellationToken ct = default)
        {
            LastActivateRequest = request;
            return Task.FromResult(new FirstSetupActivationResult(
                FirstSetupActivationOutcome.Activated, TenantB, request.LoginCode));
        }
    }
}
