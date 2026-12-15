using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using Pencil2.App.Services;
using Pencil2.App.Services.Pilot;
using Pencil2.Contracts;
using Xunit;

namespace Pencil2.App.Tests.Pilot;

/// <summary>
/// Wave-8 track 6 (independent verifier): desktop contract regressions for
/// the first-setup wizard gateway on synthetic data only. Complements
/// ActivationWizardTests by pinning the wire-mapping halves it does not
/// cover: a 200 preview/activation receipt whose identity does not match
/// the pinned school code must collapse to the uniform rejection, and
/// persisted progress must stay secret-shaped-member free. Feature 14
/// remains disabled by default; nothing here wires a production entry.
/// </summary>
public sealed class Wave8WizardContractTests
{
    private static readonly Guid TenantA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Uri ServerUri = new("https://staging.example.test/");

    private static PilotFirstSetupGateway GatewayWith(Func<HttpResponseMessage> respond) =>
        new(
            new ServerPilotOptions(Enabled: true) { TenantRoutingEnabled = true },
            ServerUri,
            _ => new HttpClient(new StubHandler(_ => respond()))
            {
                BaseAddress = ServerUri,
            });

    // A 200 preview for a *different* normalized school code than the one
    // sent must not pin or reveal anything: uniform null.
    [Fact]
    public async Task PreviewReceiptForAnotherSchoolCodeIsUniformlyNull()
    {
        using PilotFirstSetupGateway gateway = GatewayWith(() => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(new InvitationPreviewResponse(
                TenantA, "DEMO-B", "Foreign School", Guid.NewGuid(), DateTimeOffset.UtcNow.AddHours(1))),
        });

        FirstSetupPreview? preview = await gateway.PreviewAsync("synthetic-token-marker", "DEMO-A");

        Assert.Null(preview);
    }

    // A 200 activation receipt that is not yet Active (or carries no tenant)
    // must collapse to Rejected with no tenant identity.
    [Theory]
    [InlineData("AwaitingActivation")]
    [InlineData("")]
    public async Task NonActiveActivationReceiptsAreUniformlyRejected(string status)
    {
        using PilotFirstSetupGateway gateway = GatewayWith(() => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(new InvitationActivationResponse(
                TenantA, "DEMO-A", status, 1, "directeur")),
        });

        FirstSetupActivationResult result = await gateway.ActivateAsync(
            new FirstSetupActivationRequest(
                "synthetic-token-marker",
                "DEMO-A",
                new FirstSetupCredentials("directeur", "SyntheticChosen9!"),
                "op-wave8-reject"));

        Assert.Equal(FirstSetupActivationOutcome.Rejected, result.Outcome);
        Assert.Null(result.TenantId);
    }

    // Persisted wizard progress is the long-lived record: it must never
    // gain a token/password/session-shaped member.
    [Fact]
    public void ProgressRecordCarriesNoSecretShapedMember()
    {
        string[] forbidden = ["Token", "Password", "Session", "Secret", "Fingerprint"];
        foreach (var property in typeof(FirstSetupProgress).GetProperties())
        {
            foreach (string fragment in forbidden)
            {
                Assert.DoesNotContain(fragment, property.Name, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    // Pin membership is exact: same code wrong tenant (and vice versa)
    // never belongs; an un-normalizable code is false, not an exception.
    [Fact]
    public void ProgressPinMembershipIsExactAndTotal()
    {
        var progress = new FirstSetupProgress(
            TenantA, "demo-a", FirstSetupStep.DocumentIdentity,
            [FirstSetupStep.VerifyAndActivate], ["op-1"], importDeferred: false,
            teamMembers: [], DateTimeOffset.UtcNow);

        Assert.Equal("DEMO-A", progress.LoginCode);
        Assert.True(progress.BelongsTo(TenantA, "demo-a"));
        Assert.False(progress.BelongsTo(TenantA, "DEMO-B"));
        Assert.False(progress.BelongsTo(Guid.NewGuid(), "DEMO-A"));
        Assert.False(progress.BelongsTo(TenantA, "not a code!"));
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }
}
