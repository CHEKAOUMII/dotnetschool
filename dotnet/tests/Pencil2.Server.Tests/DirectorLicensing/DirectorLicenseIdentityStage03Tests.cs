using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Pencil2.Server.DirectorLicensing;
using Pencil2.Server.Tests.MultiSchool;
using Xunit;

namespace Pencil2.Server.Tests.DirectorLicensing;

/// <summary>
/// Stage 03 acceptance pieces V03/V04/V26 against real PostgreSQL 19 (loopback synthetic server
/// from PENCIL2_TEST_POSTGRES19_CS, same contract as the multi-school suite): a personal director
/// account can register, verify, log in, recover and manage devices without ever touching a
/// school database; recovery revokes old sessions; at most two devices stay active with step-up
/// replacement; quotas fail with 429/Retry-After, recovery does not reveal registered contacts,
/// and account closure waits for assignment settlement.
/// </summary>
public sealed class DirectorLicenseIdentityStage03Tests
{
    private const string Password = "password-123";
    private const string NewPassword = "password-456";

    [Fact]
    public void ContactNormalizationAcceptsEmailAndPhoneRejectsGarbage()
    {
        Assert.Equal("a.b@example.com", DirectorIdentityService.NormalizeContact("  A.B@Example.COM "));
        Assert.Equal("+212612345678", DirectorIdentityService.NormalizeContact("+212 6-12-34-56-78"));
        Assert.Null(DirectorIdentityService.NormalizeContact("not-a-contact"));
        Assert.Null(DirectorIdentityService.NormalizeContact("a@b"));
        Assert.Null(DirectorIdentityService.NormalizeContact("  "));
    }

    [Fact]
    public async Task FailClosedDeliveryAlwaysRefuses()
    {
        var delivery = new DirectorIdentityFailClosedDelivery();
        await Assert.ThrowsAsync<DirectorIdentityDeliveryUnavailableException>(
            () => delivery.DeliverCodeAsync("a@example.com", "123456", "Verify", CancellationToken.None));
    }

    [MultiSchoolPostgreSqlFact]
    public async Task V03PersonalLoginWithoutAssignmentGrantsNoSchoolSession()
    {
        await using DirectorLicenseIdentityStage03Fixture fixture =
            await DirectorLicenseIdentityStage03Fixture.CreateAsync();
        (Microsoft.AspNetCore.Builder.WebApplication app, HttpClient client, DirectorIdentitySyntheticDelivery synthetic) =
            await fixture.CreateHostAsync();

        (HttpStatusCode registerStatus, JsonElement registerBody) = await PostJsonAsync(client, "/api/v1/director/accounts",
            new { fullName = "Synthetic Director", contact = "director.a@example.com", password = Password });
        Assert.Equal(HttpStatusCode.Accepted, registerStatus);
        Assert.False(registerBody.TryGetProperty("token", out _));
        Assert.False(registerBody.TryGetProperty("directorId", out _));
        Assert.True(registerBody.GetProperty("accepted").GetBoolean());
        Assert.Equal("Pending", registerBody.GetProperty("status").GetString());
        Assert.False(registerBody.GetProperty("verified").GetBoolean());

        // Correct password alone is not enough before the contact is verified.
        (HttpStatusCode earlyLoginStatus, JsonElement earlyLogin) = await PostJsonAsync(client, "/api/v1/director/login",
            new { contact = "director.a@example.com", password = Password });
        Assert.Equal(HttpStatusCode.Forbidden, earlyLoginStatus);
        Assert.Equal("ACCOUNT_NOT_VERIFIED", earlyLogin.GetProperty("code").GetString());

        string code = RequiredCode(synthetic, "director.a@example.com", "Verify");
        (HttpStatusCode verifyStatus, JsonElement verifyBody) = await PostJsonAsync(client, "/api/v1/director/verify",
            new { contact = "director.a@example.com", code });
        Assert.Equal(HttpStatusCode.OK, verifyStatus);
        Assert.True(verifyBody.GetProperty("verified").GetBoolean());
        Guid directorId = verifyBody.GetProperty("directorId").GetGuid();

        string token = await LoginAsync(client, "director.a@example.com", Password);
        Assert.False(string.IsNullOrWhiteSpace(token));

        using HttpClient anonymous = NewClient(app);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/v1/director/me")).StatusCode);

        using HttpClient me = NewClient(app, token);
        (HttpStatusCode meStatus, JsonElement meBody) = await GetJsonAsync(me, "/api/v1/director/me");
        Assert.Equal(HttpStatusCode.OK, meStatus);
        Assert.Equal(directorId, meBody.GetProperty("id").GetGuid());
        Assert.Equal("Active", meBody.GetProperty("status").GetString());
        Assert.True(meBody.GetProperty("verified").GetBoolean());

        // A second director sees only their own profile, never the first director's resources.
        Guid otherId = await RegisterVerifyLoginAsync(app, client, synthetic, "director.b@example.com");
        using HttpClient otherMe = NewClient(app, await LoginAsync(client, "director.b@example.com", Password));
        (HttpStatusCode otherStatus, JsonElement otherBody) = await GetJsonAsync(otherMe, "/api/v1/director/me");
        Assert.Equal(HttpStatusCode.OK, otherStatus);
        Assert.Equal(otherId, otherBody.GetProperty("id").GetGuid());
        Assert.NotEqual(directorId, otherBody.GetProperty("id").GetGuid());
    }

    [MultiSchoolPostgreSqlFact]
    public async Task V04RecoveryRevokesPreviousSessions()
    {
        await using DirectorLicenseIdentityStage03Fixture fixture =
            await DirectorLicenseIdentityStage03Fixture.CreateAsync();
        (Microsoft.AspNetCore.Builder.WebApplication app, HttpClient client, DirectorIdentitySyntheticDelivery synthetic) =
            await fixture.CreateHostAsync();
        await RegisterVerifyLoginAsync(app, client, synthetic, "recover.a@example.com");
        string oldToken = await LoginAsync(client, "recover.a@example.com", Password);

        (HttpStatusCode startStatus, _) = await PostJsonAsync(client, "/api/v1/director/recovery/start",
            new { contact = "recover.a@example.com" });
        Assert.Equal(HttpStatusCode.Accepted, startStatus);
        string code = RequiredCode(synthetic, "recover.a@example.com", "Recovery");

        (HttpStatusCode wrongStatus, _) = await PostJsonAsync(client, "/api/v1/director/recovery/complete",
            new { contact = "recover.a@example.com", code = WrongCode(code), newPassword = NewPassword });
        Assert.Equal(HttpStatusCode.Unauthorized, wrongStatus);

        (HttpStatusCode completeStatus, JsonElement completeBody) =
            await PostJsonAsync(client, "/api/v1/director/recovery/complete",
                new { contact = "recover.a@example.com", code, newPassword = NewPassword });
        Assert.Equal(HttpStatusCode.OK, completeStatus);
        Assert.True(completeBody.GetProperty("securityVersion").GetInt64() >= 2);

        using HttpClient stale = NewClient(app, oldToken);
        Assert.Equal(HttpStatusCode.Unauthorized, (await stale.GetAsync("/api/v1/director/me")).StatusCode);

        (HttpStatusCode oldPasswordStatus, _) = await PostJsonAsync(client, "/api/v1/director/login",
            new { contact = "recover.a@example.com", password = Password });
        Assert.Equal(HttpStatusCode.Unauthorized, oldPasswordStatus);

        string newToken = await LoginAsync(client, "recover.a@example.com", NewPassword);
        using HttpClient fresh = NewClient(app, newToken);
        Assert.Equal(HttpStatusCode.OK, (await fresh.GetAsync("/api/v1/director/me")).StatusCode);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task V04DevicesLimitedToTwoWithStepUpReplacement()
    {
        await using DirectorLicenseIdentityStage03Fixture fixture =
            await DirectorLicenseIdentityStage03Fixture.CreateAsync();
        (Microsoft.AspNetCore.Builder.WebApplication app, HttpClient client, DirectorIdentitySyntheticDelivery synthetic) =
            await fixture.CreateHostAsync();
        Guid ownerId = await RegisterVerifyLoginAsync(app, client, synthetic, "devices.a@example.com");
        // First password login auto-enrols device1 and returns its single-issue deviceKey.
        (HttpStatusCode login1Status, JsonElement login1Body) = await PostJsonAsync(client, "/api/v1/director/login",
            new { contact = "devices.a@example.com", password = Password, displayName = "PC-1" });
        Assert.Equal(HttpStatusCode.OK, login1Status);
        Guid device1 = login1Body.GetProperty("deviceId").GetGuid();
        string? device1Key = login1Body.GetProperty("deviceKey").GetString();
        Assert.False(string.IsNullOrWhiteSpace(device1Key));
        HttpClient owner = NewClient(app, login1Body.GetProperty("token").GetString()!);

        Guid device2 = await RegisterDeviceAsync(owner, "PC-2");
        Assert.Equal(2, await ActiveDeviceCountAsync(owner));

        (HttpStatusCode thirdStatus, JsonElement thirdBody) = await PostJsonAsync(owner, "/api/v1/director/devices",
            new { displayName = "PC-3" });
        Assert.Equal(HttpStatusCode.Conflict, thirdStatus);
        Assert.Equal("DEVICE_LIMIT_REACHED", thirdBody.GetProperty("code").GetString());
        Assert.Equal(2, await ActiveDeviceCountAsync(owner));

        // Login from an unrecognized 3rd device (no deviceKey) is also rejected at limit.
        (HttpStatusCode thirdLoginStatus, JsonElement thirdLoginBody) = await PostJsonAsync(client, "/api/v1/director/login",
            new { contact = "devices.a@example.com", password = Password, displayName = "PC-1" });
        Assert.Equal(HttpStatusCode.Conflict, thirdLoginStatus);
        Assert.Equal("DEVICE_LIMIT_REACHED", thirdLoginBody.GetProperty("code").GetString());

        // Re-login with existing deviceKey succeeds without consuming a 3rd slot and does not re-issue deviceKey.
        (HttpStatusCode reuseStatus, JsonElement reuseBody) = await PostJsonAsync(client, "/api/v1/director/login",
            new { contact = "devices.a@example.com", password = Password, deviceKey = device1Key, displayName = "PC-1" });
        Assert.Equal(HttpStatusCode.OK, reuseStatus);
        Assert.Equal(device1, reuseBody.GetProperty("deviceId").GetGuid());
        Assert.False(reuseBody.TryGetProperty("deviceKey", out _));
        owner.Dispose();
        owner = NewClient(app, reuseBody.GetProperty("token").GetString()!);

        using (HttpResponseMessage stepUpStart = await owner.PostAsync("/api/v1/director/devices/step-up/start", null))
        {
            Assert.Equal(HttpStatusCode.Accepted, stepUpStart.StatusCode);
        }
        string stepUpCode = RequiredCode(synthetic, "devices.a@example.com", "StepUp");

        (HttpStatusCode replaceStatus, JsonElement replaceBody) = await PostJsonAsync(owner, "/api/v1/director/devices",
            new { displayName = "PC-3", stepUpCode, revokeDeviceId = device2 });
        Assert.Equal(HttpStatusCode.Created, replaceStatus);
        Guid device3 = replaceBody.GetProperty("id").GetGuid();
        Assert.False(string.IsNullOrWhiteSpace(replaceBody.GetProperty("deviceKey").GetString()));
        Assert.Equal(2, await ActiveDeviceCountAsync(owner));

        // Another director cannot revoke this director's device (scoped 404, no leak).
        await RegisterVerifyLoginAsync(app, client, synthetic, "devices.b@example.com");
        HttpClient intruder = NewClient(app, await LoginAsync(client, "devices.b@example.com", Password));
        Assert.Equal(HttpStatusCode.NotFound,
            (await intruder.PostAsync($"/api/v1/director/devices/{device3}/revoke", null)).StatusCode);

        // Revoking the other device leaves the active session and account intact.
        (HttpStatusCode revokeOtherStatus, JsonElement revokeOtherBody) =
            await PostJsonAsync(owner, $"/api/v1/director/devices/{device3}/revoke", new { });
        Assert.Equal(HttpStatusCode.OK, revokeOtherStatus);
        Assert.Equal("Revoked", revokeOtherBody.GetProperty("status").GetString());
        Assert.Equal(1, await ActiveDeviceCountAsync(owner));

        // Revoking the session's own active device immediately invalidates that session too,
        // while keeping the personal account and freeing the device slot for future sign-in.
        (HttpStatusCode revokeSelfStatus, _) =
            await PostJsonAsync(owner, $"/api/v1/director/devices/{device1}/revoke", new { });
        Assert.Equal(HttpStatusCode.OK, revokeSelfStatus);
        Assert.Equal(HttpStatusCode.Unauthorized, (await owner.GetAsync("/api/v1/director/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await PostJsonAsync(client, "/api/v1/director/login",
                new { contact = "devices.a@example.com", password = Password, deviceKey = device1Key })).Status);

        string tokenAfterRevoke = await LoginAsync(client, "devices.a@example.com", Password);
        using HttpClient me = NewClient(app, tokenAfterRevoke);
        (HttpStatusCode meStatus, JsonElement meBody) = await GetJsonAsync(me, "/api/v1/director/me");
        Assert.Equal(HttpStatusCode.OK, meStatus);
        Assert.Equal(ownerId, meBody.GetProperty("id").GetGuid());
    }

    [MultiSchoolPostgreSqlFact]
    public async Task V26RegistrationQuotaReturns429WithRetryAfter()
    {
        await using DirectorLicenseIdentityStage03Fixture fixture =
            await DirectorLicenseIdentityStage03Fixture.CreateAsync();
        var config = new Dictionary<string, string?>
        {
            ["DirectorLicensing:Identity:RegisterMaxPerHour"] = "2",
            ["DirectorLicensing:Identity:CodeSendMaxPerHour"] = "100",
        };
        (_, HttpClient client, _) = await fixture.CreateHostAsync(configOverrides: config);

        for (int i = 0; i < 2; i++)
        {
            (HttpStatusCode status, _) = await PostJsonAsync(client, "/api/v1/director/accounts",
                new { fullName = "Quota Director", contact = $"quota-{i}@example.com", password = Password });
            Assert.Equal(HttpStatusCode.Accepted, status);
        }

        using HttpResponseMessage third = await client.PostAsJsonAsync("/api/v1/director/accounts",
            new { fullName = "Quota Director", contact = "quota-3@example.com", password = Password });
        Assert.Equal(HttpStatusCode.TooManyRequests, third.StatusCode);
        Assert.NotNull(third.Headers.RetryAfter);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task V26VerificationAttemptsExhaustCode()
    {
        await using DirectorLicenseIdentityStage03Fixture fixture =
            await DirectorLicenseIdentityStage03Fixture.CreateAsync();
        (_, HttpClient client, DirectorIdentitySyntheticDelivery synthetic) = await fixture.CreateHostAsync();

        (HttpStatusCode registerStatus, _) = await PostJsonAsync(client, "/api/v1/director/accounts",
            new { fullName = "Attempts Director", contact = "attempts@example.com", password = Password });
        Assert.Equal(HttpStatusCode.Accepted, registerStatus);
        string code = RequiredCode(synthetic, "attempts@example.com", "Verify");
        string wrong = WrongCode(code);

        for (int i = 0; i < 5; i++)
        {
            (HttpStatusCode status, _) = await PostJsonAsync(client, "/api/v1/director/verify",
                new { contact = "attempts@example.com", code = wrong });
            Assert.Equal(HttpStatusCode.Unauthorized, status);
        }

        (HttpStatusCode exhaustedStatus, _) = await PostJsonAsync(client, "/api/v1/director/verify",
            new { contact = "attempts@example.com", code });
        Assert.Equal(HttpStatusCode.Unauthorized, exhaustedStatus);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task V26RecoveryStartDoesNotRevealRegisteredContact()
    {
        await using DirectorLicenseIdentityStage03Fixture fixture =
            await DirectorLicenseIdentityStage03Fixture.CreateAsync();
        (Microsoft.AspNetCore.Builder.WebApplication app, HttpClient client, DirectorIdentitySyntheticDelivery synthetic) =
            await fixture.CreateHostAsync();
        await RegisterVerifyLoginAsync(app, client, synthetic, "known@example.com");
        synthetic.Clear("known@example.com", "Recovery");

        (HttpStatusCode unknownStatus, JsonElement unknownBody) =
            await PostJsonAsync(client, "/api/v1/director/recovery/start", new { contact = "ghost@example.com" });
        Assert.Equal(HttpStatusCode.Accepted, unknownStatus);
        Assert.True(unknownBody.GetProperty("accepted").GetBoolean());
        Assert.False(synthetic.TryGetCode("ghost@example.com", "Recovery", out _));
        Assert.Equal(0, await fixture.QueryCountAsync(
            "SELECT count(*) FROM director.contact_challenges WHERE contact = 'ghost@example.com';"));

        (HttpStatusCode knownStatus, JsonElement knownBody) =
            await PostJsonAsync(client, "/api/v1/director/recovery/start", new { contact = "known@example.com" });
        Assert.Equal(HttpStatusCode.Accepted, knownStatus);
        Assert.Equal(unknownBody.GetRawText(), knownBody.GetRawText());
        Assert.True(synthetic.TryGetCode("known@example.com", "Recovery", out string? delivered));
        Assert.False(string.IsNullOrWhiteSpace(delivered));
        Assert.Equal(1, await fixture.QueryCountAsync(
            "SELECT count(*) FROM director.contact_challenges WHERE contact = 'known@example.com' AND purpose = 'Recovery' AND consumed_at IS NULL;"));
    }

    [MultiSchoolPostgreSqlFact]
    public async Task V26ManualRecoveryAndClosurePendingAssignmentSettlement()
    {
        await using DirectorLicenseIdentityStage03Fixture fixture =
            await DirectorLicenseIdentityStage03Fixture.CreateAsync();
        (Microsoft.AspNetCore.Builder.WebApplication app, HttpClient client, DirectorIdentitySyntheticDelivery synthetic) =
            await fixture.CreateHostAsync();
        Guid withAssignment = await RegisterVerifyLoginAsync(app, client, synthetic, "closing.a@example.com");
        await fixture.ExecuteSqlAsync(
            "INSERT INTO director.assignments (id, director_id, tenant_id, status) VALUES (@p1, @p2, @p3, 'Active');",
            Guid.NewGuid(), withAssignment, Guid.NewGuid());

        (HttpStatusCode manualStatus, JsonElement manualBody) =
            await PostJsonAsync(client, "/api/v1/director/recovery/manual", new { contact = "closing.a@example.com" });
        Assert.Equal(HttpStatusCode.Accepted, manualStatus);
        Assert.True(manualBody.GetProperty("accepted").GetBoolean());
        Assert.Equal(1, await fixture.QueryCountAsync(
            "SELECT count(*) FROM director.recovery_requests WHERE director_id = @p1 AND status = 'Pending';",
            withAssignment));

        using HttpClient owner = NewClient(app, await LoginAsync(client, "closing.a@example.com", Password));
        (HttpStatusCode wrongStatus, _) = await PostJsonAsync(owner, "/api/v1/director/account/close",
            new { password = "wrong-password" });
        Assert.Equal(HttpStatusCode.Unauthorized, wrongStatus);

        (HttpStatusCode closeStatus, JsonElement closeBody) = await PostJsonAsync(owner, "/api/v1/director/account/close",
            new { password = Password });
        Assert.Equal(HttpStatusCode.Accepted, closeStatus);
        Assert.Equal("PendingAssignmentSettlement", closeBody.GetProperty("status").GetString());

        (HttpStatusCode getStatus, JsonElement getBody) = await GetJsonAsync(owner, "/api/v1/director/account/closure");
        Assert.Equal(HttpStatusCode.OK, getStatus);
        Assert.Equal("PendingAssignmentSettlement", getBody.GetProperty("status").GetString());

        // Closure remains a pending request: the account row itself is untouched.
        Assert.Equal(1, await fixture.QueryCountAsync(
            "SELECT count(*) FROM director.accounts WHERE id = @p1 AND status = 'Active';", withAssignment));

        // Without any assignment the same request settles immediately to ReadyToClose (still not deleted).
        Guid withoutAssignment = await RegisterVerifyLoginAsync(app, client, synthetic, "closing.b@example.com");
        using HttpClient noAssignment = NewClient(app, await LoginAsync(client, "closing.b@example.com", Password));
        (HttpStatusCode readyStatus, JsonElement readyBody) =
            await PostJsonAsync(noAssignment, "/api/v1/director/account/close", new { password = Password });
        Assert.Equal(HttpStatusCode.Accepted, readyStatus);
        Assert.Equal("ReadyToClose", readyBody.GetProperty("status").GetString());
        Assert.Equal(1, await fixture.QueryCountAsync(
            "SELECT count(*) FROM director.accounts WHERE id = @p1;", withoutAssignment));
    }

    [MultiSchoolPostgreSqlFact]
    public async Task V26FailClosedDeliveryLeavesNoUsableCodeButAllowsRetry()
    {
        await using DirectorLicenseIdentityStage03Fixture fixture =
            await DirectorLicenseIdentityStage03Fixture.CreateAsync();
        (_, HttpClient failClosedClient, _) = await fixture.CreateHostAsync(syntheticDelivery: false);

        (HttpStatusCode status, JsonElement body) = await PostJsonAsync(failClosedClient, "/api/v1/director/accounts",
            new { fullName = "Retry Director", contact = "retry@example.com", password = Password });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, status);
        Assert.Equal("DELIVERY_UNAVAILABLE", body.GetProperty("code").GetString());
        Assert.Equal(1, await fixture.QueryCountAsync(
            "SELECT count(*) FROM director.accounts WHERE contact = 'retry@example.com' AND status = 'Pending';"));
        Assert.Equal(0, await fixture.QueryCountAsync(
            "SELECT count(*) FROM director.contact_challenges WHERE contact = 'retry@example.com' AND consumed_at IS NULL;"));

        (Microsoft.AspNetCore.Builder.WebApplication app, HttpClient client, DirectorIdentitySyntheticDelivery synthetic) =
            await fixture.CreateHostAsync(syntheticDelivery: true);
        (HttpStatusCode retryStatus, JsonElement retryBody) = await PostJsonAsync(client, "/api/v1/director/accounts",
            new { fullName = "Retry Director", contact = "retry@example.com", password = Password });
        Assert.Equal(HttpStatusCode.Accepted, retryStatus);
        Assert.Equal("Pending", retryBody.GetProperty("status").GetString());

        string code = RequiredCode(synthetic, "retry@example.com", "Verify");
        (HttpStatusCode verifyStatus, JsonElement verifyBody) = await PostJsonAsync(client, "/api/v1/director/verify",
            new { contact = "retry@example.com", code });
        Assert.Equal(HttpStatusCode.OK, verifyStatus);
        Guid directorId = verifyBody.GetProperty("directorId").GetGuid();
        Assert.Equal(directorId, await LoginDirectorIdAsync(client, "retry@example.com"));
    }

    [MultiSchoolPostgreSqlFact]
    public async Task V04SessionExpiresByServerClock()
    {
        await using DirectorLicenseIdentityStage03Fixture fixture =
            await DirectorLicenseIdentityStage03Fixture.CreateAsync();
        (Microsoft.AspNetCore.Builder.WebApplication app, HttpClient client, DirectorIdentitySyntheticDelivery synthetic) =
            await fixture.CreateHostAsync();
        await RegisterVerifyLoginAsync(app, client, synthetic, "expiry@example.com");
        string token = await LoginAsync(client, "expiry@example.com", Password);

        using HttpClient before = NewClient(app, token);
        Assert.Equal(HttpStatusCode.OK, (await before.GetAsync("/api/v1/director/me")).StatusCode);

        fixture.Clock.Advance(TimeSpan.FromDays(31));
        using HttpClient after = NewClient(app, token);
        Assert.Equal(HttpStatusCode.Unauthorized, (await after.GetAsync("/api/v1/director/me")).StatusCode);
    }

    private static string RequiredCode(DirectorIdentitySyntheticDelivery synthetic, string contact, string purpose)
    {
        Assert.True(synthetic.TryGetCode(contact, purpose, out string? code),
            $"Expected a synthetic {purpose} code for {contact}.");
        Assert.False(string.IsNullOrWhiteSpace(code));
        return code!;
    }

    private static string WrongCode(string actual) => actual == "000000" ? "000001" : "000000";

    private static HttpClient NewClient(Microsoft.AspNetCore.Builder.WebApplication app, string? token = null)
    {
        HttpClient client = app.GetTestServer().CreateClient();
        if (!string.IsNullOrWhiteSpace(token))
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return client;
    }

    private static async Task<(HttpStatusCode Status, JsonElement Body)> PostJsonAsync(
        HttpClient client, string path, object body)
    {
        using HttpResponseMessage response = await client.PostAsJsonAsync(path, body);
        string text = await response.Content.ReadAsStringAsync();
        JsonElement json = string.IsNullOrWhiteSpace(text) ? default : JsonDocument.Parse(text).RootElement.Clone();
        return (response.StatusCode, json);
    }

    private static async Task<(HttpStatusCode Status, JsonElement Body)> GetJsonAsync(HttpClient client, string path)
    {
        using HttpResponseMessage response = await client.GetAsync(path);
        string text = await response.Content.ReadAsStringAsync();
        JsonElement json = string.IsNullOrWhiteSpace(text) ? default : JsonDocument.Parse(text).RootElement.Clone();
        return (response.StatusCode, json);
    }

    private static async Task<Guid> RegisterVerifyLoginAsync(
        Microsoft.AspNetCore.Builder.WebApplication app, HttpClient client,
        DirectorIdentitySyntheticDelivery synthetic, string contact)
    {
        _ = app;
        (HttpStatusCode registerStatus, JsonElement registerBody) = await PostJsonAsync(client, "/api/v1/director/accounts",
            new { fullName = "Synthetic Director", contact, password = Password });
        Assert.Equal(HttpStatusCode.Accepted, registerStatus);
        Assert.False(registerBody.TryGetProperty("directorId", out _));
        string code = RequiredCode(synthetic, contact, "Verify");
        (HttpStatusCode verifyStatus, JsonElement verifyBody) = await PostJsonAsync(client, "/api/v1/director/verify",
            new { contact, code });
        Assert.Equal(HttpStatusCode.OK, verifyStatus);
        return verifyBody.GetProperty("directorId").GetGuid();
    }

    private static async Task<string> LoginAsync(HttpClient client, string contact, string password)
    {
        (HttpStatusCode status, JsonElement body) = await PostJsonAsync(client, "/api/v1/director/login",
            new { contact, password });
        Assert.Equal(HttpStatusCode.OK, status);
        string? token = body.GetProperty("token").GetString();
        Assert.False(string.IsNullOrWhiteSpace(token));
        Assert.Equal(token, body.GetProperty("sessionToken").GetString());
        return token!;
    }

    private static async Task<Guid> LoginDirectorIdAsync(HttpClient client, string contact)
    {
        (HttpStatusCode status, JsonElement body) = await PostJsonAsync(client, "/api/v1/director/login",
            new { contact, password = Password });
        Assert.Equal(HttpStatusCode.OK, status);
        return body.GetProperty("directorId").GetGuid();
    }

    private static async Task<Guid> RegisterDeviceAsync(HttpClient owner, string displayName)
    {
        (HttpStatusCode status, JsonElement body) = await PostJsonAsync(owner, "/api/v1/director/devices",
            new { displayName });
        Assert.Equal(HttpStatusCode.Created, status);
        Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("deviceKey").GetString()));
        return body.GetProperty("id").GetGuid();
    }

    private static async Task<int> ActiveDeviceCountAsync(HttpClient owner)
    {
        (HttpStatusCode status, JsonElement body) = await GetJsonAsync(owner, "/api/v1/director/devices");
        Assert.Equal(HttpStatusCode.OK, status);
        int count = 0;
        foreach (JsonElement device in body.EnumerateArray())
        {
            if (device.GetProperty("status").GetString() == "Active")
            {
                count++;
            }
        }

        return count;
    }
}

/// <summary>Controllable server clock for the stage-03 fixture (no real sleeping).</summary>
internal sealed class DirectorLicenseIdentityStage03Clock(DateTimeOffset start) : TimeProvider
{
    private DateTimeOffset _now = start;

    public override DateTimeOffset GetUtcNow() => _now;

    internal void Advance(TimeSpan delta) => _now = _now.Add(delta);
}

/// <summary>
/// Disposable PostgreSQL fixture: one owned synthetic database per test, the shared
/// <c>director.*</c> tables exactly as in integration.md, then the real Identity.sql from the
/// server project. Follows the multi-school safety contract (loopback PG19 only, owned names
/// only, connection strings never printed).
/// </summary>
internal sealed class DirectorLicenseIdentityStage03Fixture : IAsyncDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 15, 10, 0, 0, TimeSpan.Zero);

    private readonly string _maintenanceConnectionString;
    private readonly string _databaseName;
    private readonly List<Microsoft.AspNetCore.Builder.WebApplication> _apps = [];
    private int _disposed;

    private DirectorLicenseIdentityStage03Fixture(
        NpgsqlDataSource dataSource, string maintenanceConnectionString, string databaseName)
    {
        DataSource = dataSource;
        _maintenanceConnectionString = maintenanceConnectionString;
        _databaseName = databaseName;
        Clock = new DirectorLicenseIdentityStage03Clock(T0);
    }

    internal NpgsqlDataSource DataSource { get; }

    internal DirectorLicenseIdentityStage03Clock Clock { get; }

    internal static async Task<DirectorLicenseIdentityStage03Fixture> CreateAsync()
    {
        string? baseConnectionString = MultiSchoolFixture.GetConfiguredBaseConnectionString();
        if (baseConnectionString is null || !MultiSchoolFixture.IsLoopbackConnectionString(baseConnectionString))
        {
            throw new InvalidOperationException(
                "Stage-03 PostgreSQL tests need a loopback synthetic PostgreSQL 19 server via "
                + MultiSchoolFixture.Postgres19ConnectionStringVariable + ".");
        }

        var maintenanceBuilder = new NpgsqlConnectionStringBuilder(baseConnectionString) { Database = "postgres" };
        string maintenanceCs = maintenanceBuilder.ConnectionString;
        string databaseName = "pencil2_dirlic_" + Guid.NewGuid().ToString("N")[..24];

        await using (var maintenance = new NpgsqlConnection(maintenanceCs))
        {
            await maintenance.OpenAsync();
            await using NpgsqlCommand version = new("SHOW server_version;", maintenance);
            string versionText = Convert.ToString(await version.ExecuteScalarAsync(), CultureInfo.InvariantCulture) ?? string.Empty;
            int major = ParseMajor(versionText);
            if (major != MultiSchoolFixture.ExpectedPostgreSqlMajorVersion)
            {
                throw new InvalidOperationException(
                    $"Expected PostgreSQL {MultiSchoolFixture.ExpectedPostgreSqlMajorVersion} for stage-03 tests, found major {major}.");
            }

            await using NpgsqlCommand create = new(
                "CREATE DATABASE " + QuoteIdentifier(databaseName) + ";", maintenance);
            await create.ExecuteNonQueryAsync();
        }

        try
        {
            var ownedBuilder = new NpgsqlConnectionStringBuilder(baseConnectionString) { Database = databaseName };
            NpgsqlDataSource dataSource = NpgsqlDataSource.Create(ownedBuilder.ConnectionString);
            var fixture = new DirectorLicenseIdentityStage03Fixture(dataSource, maintenanceCs, databaseName);
            await fixture.ApplySchemaAsync().ConfigureAwait(false);
            return fixture;
        }
        catch
        {
            await DropOwnedDatabaseAsync(maintenanceCs, databaseName).ConfigureAwait(false);
            throw;
        }
    }

    internal async Task<(Microsoft.AspNetCore.Builder.WebApplication App, HttpClient Client, DirectorIdentitySyntheticDelivery Synthetic)>
        CreateHostAsync(
            bool syntheticDelivery = true,
            Dictionary<string, string?>? configOverrides = null,
            string? environmentName = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = environmentName ?? (syntheticDelivery ? "Testing" : Microsoft.Extensions.Hosting.Environments.Production),
        });
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<TimeProvider>(Clock);
        builder.Services.AddSingleton(new DirectorDatabase(DataSource, DataSource, DataSource, DataSource));

        var configValues = new Dictionary<string, string?>
        {
            ["DirectorLicensing:Identity:Delivery"] = syntheticDelivery ? "Synthetic" : "FailClosed",
            ["DirectorLicensing:Identity:Environment"] = "Testing",
        };
        if (configOverrides is not null)
        {
            foreach ((string key, string? value) in configOverrides)
            {
                configValues[key] = value;
            }
        }

        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(configValues)
            .Build();

        var module = new DirectorIdentityModule();
        module.Register(builder.Services, configuration);
        var synthetic = new DirectorIdentitySyntheticDelivery();
        if (syntheticDelivery)
        {
            // Test-only override: the module's synthetic registration gate is bypassed by supplying
            // the very instance the assertions read codes from.
            builder.Services.AddSingleton<IDirectorContactDelivery>(synthetic);
        }

        Microsoft.AspNetCore.Builder.WebApplication app = builder.Build();
        IDirectorSessions sessions = app.Services.GetRequiredService<IDirectorSessions>();
        app.Use(async (HttpContext context, RequestDelegate next) =>
        {
            if (IsProtectedDirectorPath(context.Request.Path))
            {
                Guid? directorId = await sessions.AuthenticateAsync(context, context.RequestAborted);
                if (directorId is null)
                {
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    return;
                }

                context.Items[typeof(DirectorActor)] = directorId.Value;
            }

            await next(context);
        });
        module.Map(app);
        await app.StartAsync();
        _apps.Add(app);
        HttpClient client = app.GetTestServer().CreateClient();
        return (app, client, synthetic);
    }

    internal async Task ExecuteSqlAsync(string sql, params object?[] parameters)
    {
        await using NpgsqlConnection connection = await DataSource.OpenConnectionAsync();
        await using NpgsqlCommand command = new(sql, connection);
        for (int i = 0; i < parameters.Length; i++)
        {
            command.Parameters.AddWithValue("p" + (i + 1), parameters[i] ?? DBNull.Value);
        }

        await command.ExecuteNonQueryAsync();
    }

    internal async Task<long> QueryCountAsync(string sql, params object?[] parameters)
    {
        await using NpgsqlConnection connection = await DataSource.OpenConnectionAsync();
        await using NpgsqlCommand command = new(sql, connection);
        for (int i = 0; i < parameters.Length; i++)
        {
            command.Parameters.AddWithValue("p" + (i + 1), parameters[i] ?? DBNull.Value);
        }

        object? scalar = await command.ExecuteScalarAsync();
        return Convert.ToInt64(scalar, CultureInfo.InvariantCulture);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        foreach (Microsoft.AspNetCore.Builder.WebApplication app in _apps)
        {
            await app.DisposeAsync();
        }

        await DataSource.DisposeAsync();
        await DropOwnedDatabaseAsync(_maintenanceConnectionString, _databaseName);
    }

    private async Task ApplySchemaAsync()
    {
        string core = """
            create schema if not exists director;
            create table director.accounts(id uuid primary key, full_name text, contact text unique, verified_at timestamptz null, password_hash text, security_version bigint default 1, status text default 'Pending', created_at timestamptz default now());
            create table director.assignments(id uuid primary key, director_id uuid, tenant_id uuid, local_user_id bigint null, status text, version bigint default 1, starts_at timestamptz null, ends_at timestamptz null);
            create table director.events(id uuid primary key, actor_id uuid, resource_id uuid, kind text, occurred_at timestamptz default now());
            create table director.outbox(id uuid primary key, dedup_key text unique, recipient_id uuid, kind text, due_at timestamptz, delivered_at timestamptz null, attempts int default 0);
            """;
        await ExecuteRawSqlAsync(core);
        string identitySql = await File.ReadAllTextAsync(FindRepoFile(
            Path.Combine("src", "Pencil2.Server", "DirectorLicensing", "Identity", "Identity.sql")));
        await ExecuteRawSqlAsync(identitySql);
    }

    private async Task ExecuteRawSqlAsync(string sql)
    {
        await using NpgsqlConnection connection = await DataSource.OpenConnectionAsync();
        await using NpgsqlCommand command = new(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task DropOwnedDatabaseAsync(string maintenanceConnectionString, string databaseName)
    {
        if (!databaseName.StartsWith("pencil2_dirlic_", StringComparison.Ordinal))
        {
            return;
        }

        await using var maintenance = new NpgsqlConnection(maintenanceConnectionString);
        await maintenance.OpenAsync();
        await using (NpgsqlCommand terminate = new(
            "SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = @p1 AND pid <> pg_backend_pid();",
            maintenance))
        {
            terminate.Parameters.AddWithValue("p1", databaseName);
            await terminate.ExecuteNonQueryAsync();
        }

        await using NpgsqlCommand drop = new(
            "DROP DATABASE IF EXISTS " + QuoteIdentifier(databaseName) + ";", maintenance);
        await drop.ExecuteNonQueryAsync();
    }

    private static int ParseMajor(string versionText)
    {
        string digits = string.Empty;
        foreach (char c in versionText)
        {
            if (char.IsAsciiDigit(c))
            {
                digits += c;
            }
            else if (digits.Length > 0)
            {
                break;
            }
        }

        return int.TryParse(digits, out int major) ? major : -1;
    }

    private static bool IsProtectedDirectorPath(PathString path) =>
        path == "/api/v1/director/me"
        || path == "/api/v1/director/logout"
        || path.StartsWithSegments("/api/v1/director/devices")
        || path.StartsWithSegments("/api/v1/director/account");

    private static string QuoteIdentifier(string identifier) =>
        "\"" + identifier.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    private static string FindRepoFile(string relativeUnderDotnet, [System.Runtime.CompilerServices.CallerFilePath] string callerFilePath = "")
    {
        string[] roots =
        [
            Path.GetDirectoryName(callerFilePath) ?? string.Empty,
            AppContext.BaseDirectory,
            Directory.GetCurrentDirectory(),
        ];
        foreach (string root in roots)
        {
            DirectoryInfo? directory = string.IsNullOrEmpty(root) ? null : new DirectoryInfo(root);
            for (int depth = 0; depth < 16 && directory is not null; depth++)
            {
                string candidate = Path.Combine(directory.FullName, "dotnet", relativeUnderDotnet);
                if (File.Exists(candidate))
                {
                    return candidate;
                }

                candidate = Path.Combine(directory.FullName, relativeUnderDotnet);
                if (File.Exists(candidate))
                {
                    return candidate;
                }

                directory = directory.Parent;
            }
        }

        throw new FileNotFoundException("Could not locate repository file: " + relativeUnderDotnet);
    }
}
