using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Pencil2.Contracts;
using Pencil2.Server.Security;
using Pencil2.Server.Tenancy.Invitations;
using Xunit;

namespace Pencil2.Server.Tests.MultiSchool;

/// <summary>
/// Batch 14 wired invitation endpoint tests (feature 14): the default-off
/// gate, preview/activate happy paths, uniform 401 rejection, header and
/// input validation before any port contact, source rate limiting before
/// the port, and secret hygiene. The activation port is an in-memory fake —
/// the real PostgreSQL store/activation behaviour is covered in
/// <c>Pencil2.Migrator.Tests.Batch14WiredInvitationTests</c>; here the port
/// stands in for every registry/school contact, so call counts prove the
/// ordering guarantees. No PostgreSQL is used in this file.
/// </summary>
public sealed class Batch14WiredInvitationTests
{
    private const string ValidToken = "synthetic-valid-token-marker-a";
    private const string PasswordSentinel = "SyntheticChosenPassword9!";
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);
    private static readonly Guid TenantA = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");

    [Fact]
    public async Task DisabledByDefaultMapsNoInvitationRoutes()
    {
        var port = new FakeInvitationPort();
        await using WebApplication app = await CreateHostAsync(enabled: false, port);
        using HttpClient client = app.GetTestServer().CreateClient();

        HttpResponseMessage preview = await client.PostAsJsonAsync(
            "/api/v1/auth/invitations/preview", new InvitationPreviewRequest(ValidToken));
        HttpResponseMessage activate = await client.PostAsJsonAsync(
            "/api/v1/auth/invitations/activate", ActivationRequest());

        Assert.Equal(HttpStatusCode.NotFound, preview.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, activate.StatusCode);
        Assert.Equal(0, port.PreviewCalls);
        Assert.Equal(0, port.ActivateCalls);
    }

    [Fact]
    public async Task PreviewWithValidTokenReturnsOnlyTheSchoolIdentity()
    {
        var port = new FakeInvitationPort();
        await using WebApplication app = await CreateHostAsync(enabled: true, port);
        using HttpClient client = app.GetTestServer().CreateClient();

        using HttpRequestMessage request = JsonRequest(
            "/api/v1/auth/invitations/preview", new InvitationPreviewRequest(ValidToken), "demo-a");
        HttpResponseMessage response = await client.SendAsync(request);
        string body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        InvitationPreviewResponse preview =
            JsonSerializer.Deserialize<InvitationPreviewResponse>(body, WebJson)!;
        Assert.Equal(TenantA, preview.TenantId);
        Assert.Equal("DEMO-A", preview.LoginCode);
        Assert.Equal("Demo A School", preview.SchoolDisplayName);
        Assert.Equal(1, port.PreviewCalls);
        Assert.DoesNotContain(ValidToken, body, StringComparison.Ordinal);
        Assert.DoesNotContain("SessionToken", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task UnknownExpiredAndForeignTokensReturnTheIdentical401()
    {
        var port = new FakeInvitationPort();
        await using WebApplication app = await CreateHostAsync(enabled: true, port);
        using HttpClient client = app.GetTestServer().CreateClient();

        ApiErrorResponse unknown = await PreviewErrorAsync(client, "synthetic-unknown-token", "DEMO-A");
        ApiErrorResponse expired = await PreviewErrorAsync(client, "synthetic-expired-token", "DEMO-A");
        ApiErrorResponse foreign = await PreviewErrorAsync(client, ValidToken, "DEMO-B");

        Assert.Equal(InvitationErrorCodes.InvalidInvitation, unknown.Code);
        Assert.Equal("Authentication", unknown.FailureKind);
        Assert.Equal(unknown.Message, expired.Message);
        Assert.Equal(unknown.Message, foreign.Message);
        Assert.Equal(unknown.Code, expired.Code);
        Assert.Equal(unknown.Code, foreign.Code);
        Assert.Equal(unknown.FailureKind, expired.FailureKind);
        Assert.Equal(unknown.FailureKind, foreign.FailureKind);
    }

    [Fact]
    public async Task MissingOrMalformedSchoolCodeIsRejectedBeforeThePort()
    {
        var port = new FakeInvitationPort();
        await using WebApplication app = await CreateHostAsync(enabled: true, port);
        using HttpClient client = app.GetTestServer().CreateClient();

        using (HttpRequestMessage missing = JsonRequest(
            "/api/v1/auth/invitations/preview", new InvitationPreviewRequest(ValidToken), schoolCode: null))
        {
            HttpResponseMessage response = await client.SendAsync(missing);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            ApiErrorResponse error = JsonSerializer.Deserialize<ApiErrorResponse>(
                await response.Content.ReadAsStringAsync(), WebJson)!;
            Assert.Equal("SCHOOL_CODE_REQUIRED", error.Code);
        }

        using (HttpRequestMessage malformed = JsonRequest(
            "/api/v1/auth/invitations/preview", new InvitationPreviewRequest(ValidToken), "not a code!"))
        {
            HttpResponseMessage response = await client.SendAsync(malformed);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            ApiErrorResponse error = JsonSerializer.Deserialize<ApiErrorResponse>(
                await response.Content.ReadAsStringAsync(), WebJson)!;
            Assert.Equal("SCHOOL_CODE_INVALID", error.Code);
        }

        Assert.Equal(0, port.PreviewCalls);
        Assert.Equal(0, port.ActivateCalls);
    }

    [Fact]
    public async Task ActivateWithValidTokenReturnsActiveWithoutSessionAndWithoutSecrets()
    {
        var port = new FakeInvitationPort();
        await using WebApplication app = await CreateHostAsync(enabled: true, port);
        using HttpClient client = app.GetTestServer().CreateClient();

        using HttpRequestMessage request = JsonRequest(
            "/api/v1/auth/invitations/activate", ActivationRequest(), "DEMO-A");
        HttpResponseMessage response = await client.SendAsync(request);
        string body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        InvitationActivationResponse result =
            JsonSerializer.Deserialize<InvitationActivationResponse>(body, WebJson)!;
        Assert.Equal(InvitationTenantStatuses.Active, result.Status);
        Assert.Equal(TenantA, result.TenantId);
        Assert.Equal("directeur", result.UserName);
        Assert.Equal(1, port.ActivateCalls);
        Assert.Equal("activate-op-1", port.LastOperationId);
        Assert.DoesNotContain(ValidToken, body, StringComparison.Ordinal);
        Assert.DoesNotContain(PasswordSentinel, body, StringComparison.Ordinal);
        Assert.DoesNotContain("SessionToken", body, StringComparison.Ordinal);
        Assert.DoesNotContain("sessionToken", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ActivateWithInvalidTokenReturnsTheUniform401()
    {
        var port = new FakeInvitationPort();
        await using WebApplication app = await CreateHostAsync(enabled: true, port);
        using HttpClient client = app.GetTestServer().CreateClient();

        InvitationActivationRequest request = ActivationRequest() with
        {
            InvitationToken = "synthetic-unknown-token",
            NewPassword = PasswordSentinel,
        };
        using HttpRequestMessage httpRequest = JsonRequest(
            "/api/v1/auth/invitations/activate", request, "DEMO-A");
        HttpResponseMessage response = await client.SendAsync(httpRequest);
        string body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        ApiErrorResponse error = JsonSerializer.Deserialize<ApiErrorResponse>(body, WebJson)!;
        Assert.Equal(InvitationErrorCodes.InvalidInvitation, error.Code);
        Assert.Equal("The invitation is invalid or expired.", error.Message);
        Assert.DoesNotContain(PasswordSentinel, body, StringComparison.Ordinal);
        Assert.DoesNotContain("synthetic-unknown-token", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ShortPasswordIsInvalidInputBeforeThePort()
    {
        var port = new FakeInvitationPort();
        await using WebApplication app = await CreateHostAsync(enabled: true, port);
        using HttpClient client = app.GetTestServer().CreateClient();

        InvitationActivationRequest request = ActivationRequest() with { NewPassword = "short" };
        using HttpRequestMessage httpRequest = JsonRequest(
            "/api/v1/auth/invitations/activate", request, "DEMO-A");
        HttpResponseMessage response = await client.SendAsync(httpRequest);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        ApiErrorResponse error = JsonSerializer.Deserialize<ApiErrorResponse>(
            await response.Content.ReadAsStringAsync(), WebJson)!;
        Assert.Equal(InvitationErrorCodes.InvalidInput, error.Code);
        Assert.Equal(0, port.ActivateCalls);
    }

    [Fact]
    public async Task SourceRateLimitRejectsBeforeThePortWhenExceeded()
    {
        var port = new FakeInvitationPort();
        await using WebApplication app = await CreateHostAsync(
            enabled: true, port, authPermitLimit: 3);
        using HttpClient client = app.GetTestServer().CreateClient();

        for (int index = 0; index < 3; index++)
        {
            using HttpRequestMessage request = JsonRequest(
                "/api/v1/auth/invitations/preview", new InvitationPreviewRequest(ValidToken), "DEMO-A");
            HttpResponseMessage response = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        using (HttpRequestMessage limited = JsonRequest(
            "/api/v1/auth/invitations/preview", new InvitationPreviewRequest(ValidToken), "DEMO-A"))
        {
            HttpResponseMessage response = await client.SendAsync(limited);
            Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        }

        Assert.Equal(3, port.PreviewCalls);
    }

    [Fact]
    public async Task EnabledWithoutPortAnswers503AndCreatesNothing()
    {
        await using WebApplication app = await CreateHostAsync(enabled: true, port: null);
        using HttpClient client = app.GetTestServer().CreateClient();

        using HttpRequestMessage request = JsonRequest(
            "/api/v1/auth/invitations/preview", new InvitationPreviewRequest(ValidToken), "DEMO-A");
        HttpResponseMessage response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        ApiErrorResponse error = JsonSerializer.Deserialize<ApiErrorResponse>(
            await response.Content.ReadAsStringAsync(), WebJson)!;
        Assert.Equal(InvitationErrorCodes.InvitationUnavailable, error.Code);
    }

    [Fact]
    public void RequestDtoToStringNeverContainsTokenOrPassword()
    {
        var preview = new InvitationPreviewRequest(ValidToken);
        var activation = ActivationRequest();

        Assert.DoesNotContain(ValidToken, preview.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(ValidToken, activation.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(PasswordSentinel, activation.ToString(), StringComparison.Ordinal);
        Assert.Contains("<redacted>", activation.ToString(), StringComparison.Ordinal);
    }

    private static InvitationActivationRequest ActivationRequest() => new(
        InvitationToken: ValidToken,
        OperationId: "activate-op-1",
        UserName: "directeur",
        FullName: "Demo Director A",
        Email: null,
        NewPassword: PasswordSentinel);

    private static async Task<ApiErrorResponse> PreviewErrorAsync(
        HttpClient client, string token, string schoolCode)
    {
        using HttpRequestMessage request = JsonRequest(
            "/api/v1/auth/invitations/preview", new InvitationPreviewRequest(token), schoolCode);
        HttpResponseMessage response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        string body = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain(token, body, StringComparison.Ordinal);
        return JsonSerializer.Deserialize<ApiErrorResponse>(body, WebJson)!;
    }

    private static HttpRequestMessage JsonRequest(string path, object body, string? schoolCode)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = JsonContent.Create(body, options: WebJson),
        };
        if (schoolCode is not null)
        {
            request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.SchoolCode, schoolCode);
        }

        return request;
    }

    private static async Task<WebApplication> CreateHostAsync(
        bool enabled, FakeInvitationPort? port, int authPermitLimit = 100_000)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Configuration["Server:AuthRateLimitPermitLimit"] =
            authPermitLimit.ToString(System.Globalization.CultureInfo.InvariantCulture);
        builder.Configuration["Server:AuthRateLimitWindowSeconds"] = "60";
        AuthEndpointProtection.Add(builder);
        builder.Services.AddInvitationActivationServices(options => options.Enabled = enabled);
        if (port is not null)
        {
            builder.Services.AddSingleton<IInvitationActivationPort>(port);
        }

        builder.Services.AddProblemDetails();
        WebApplication app = builder.Build();
        app.UseExceptionHandler();
        app.UseRateLimiter();
        app.MapInvitationEndpoints();
        await app.StartAsync();
        return app;
    }

    private sealed class FakeInvitationPort : IInvitationActivationPort
    {
        public int PreviewCalls;

        public int ActivateCalls;

        public string? LastOperationId { get; private set; }

        public Task<InvitationPreviewResponse?> PreviewAsync(
            string normalizedLoginCode, string invitationToken, CancellationToken ct)
        {
            PreviewCalls++;
            InvitationPreviewResponse? result =
                normalizedLoginCode == "DEMO-A" && invitationToken == ValidToken
                    ? new InvitationPreviewResponse(
                        TenantA, "DEMO-A", "Demo A School", Guid.NewGuid(),
                        DateTimeOffset.UtcNow.AddHours(24))
                    : null;
            return Task.FromResult(result);
        }

        public Task<InvitationActivationResponse?> ActivateAsync(
            string normalizedLoginCode, InvitationActivationRequest request, CancellationToken ct)
        {
            ActivateCalls++;
            LastOperationId = request.OperationId;
            InvitationActivationResponse? result =
                normalizedLoginCode == "DEMO-A"
                && request.InvitationToken == ValidToken
                && request.OperationId == "activate-op-1"
                    ? new InvitationActivationResponse(
                        TenantA, "DEMO-A", InvitationTenantStatuses.Active, 7, "directeur")
                    : null;
            return Task.FromResult(result);
        }
    }
}
