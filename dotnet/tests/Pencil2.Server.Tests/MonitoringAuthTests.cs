using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.Server.Monitoring;
using Xunit;

namespace Pencil2.Server.Tests;

public sealed class MonitoringAuthTests
{
    private const string Username = "synthetic-monitor";
    private const string Password = "Synthetic monitor fixture only!";
    // RFC 6238 Appendix B SHA-1 test key. Its six-digit code at Unix time 59 is 287082.
    private const string TotpSecret = "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ";
    private static readonly Uri Https = new("https://localhost");
    private static readonly Uri Http = new("http://localhost");

    [Theory]
    [InlineData("Enabled", null)]
    [InlineData("Enabled", "false")]
    [InlineData("Username", null)]
    [InlineData("PasswordHash", "plaintext")]
    [InlineData("TotpSecret", "bad-key")]
    public async Task MissingOrInvalidSettingsDenyLoginAndProtectedRoutes(string setting, string? value)
    {
        await using WebApplication app = await StartAsync(settings => settings[$"MonitoringAuth:{setting}"] = value);
        using HttpClient client = CreateClient(app);
        using HttpResponseMessage login = await LoginAsync(client);
        Assert.Equal(HttpStatusCode.Unauthorized, login.StatusCode);
        Assert.False(login.Headers.Contains("Set-Cookie"));
        await AssertProtectedAsync(client, HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData("wrong", Password, "287082")]
    [InlineData(Username, "wrong", "287082")]
    [InlineData(Username, Password, null)]
    [InlineData(Username, Password, "000000")]
    [InlineData(Username, Password, "94287082")]
    public async Task EveryFactorIsRequired(string username, string password, string? code)
    {
        await using WebApplication app = await StartAsync();
        using HttpClient client = CreateClient(app);
        using HttpResponseMessage login = await LoginAsync(client, username, password, code);
        Assert.Equal(HttpStatusCode.Unauthorized, login.StatusCode);
        Assert.False(login.Headers.Contains("Set-Cookie"));
    }

    [Fact]
    public async Task ValidCookieAloneAuthorizesEveryProtectedRouteAndLogoutRevokesIt()
    {
        await using WebApplication app = await StartAsync();
        using HttpClient client = CreateClient(app);
        await AssertProtectedAsync(client, HttpStatusCode.Unauthorized);

        using HttpResponseMessage login = await LoginAsync(client);
        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
        string header = Assert.Single(login.Headers.GetValues("Set-Cookie"));
        Assert.Contains("secure", header, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("httponly", header, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", header, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("path=/", header, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("max-age=900", header, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("domain=", header, StringComparison.OrdinalIgnoreCase);
        string cookie = header.Split(';')[0];
        Assert.StartsWith("__Host-Pencil2-Monitor=", cookie, StringComparison.Ordinal);

        client.DefaultRequestHeaders.Add("Cookie", cookie);
        await AssertProtectedAsync(client, HttpStatusCode.OK);
        using HttpResponseMessage logout = await client.PostAsync("/monitor/logout", null);
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        Assert.Contains("expires=", Assert.Single(logout.Headers.GetValues("Set-Cookie")), StringComparison.OrdinalIgnoreCase);
        await AssertProtectedAsync(client, HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task AnonymousHtmlNavigationToTheDashboardRedirectsButDataRequestsStayUnauthorized()
    {
        await using WebApplication app = await StartAsync();
        using HttpClient client = CreateClient(app);

        foreach (string path in new[] { "/monitor", "/monitor/" })
        {
            using var navigation = new HttpRequestMessage(HttpMethod.Get, path);
            navigation.Headers.Add("Accept", "text/html,application/xhtml+xml");
            using HttpResponseMessage response = await client.SendAsync(navigation);
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            Assert.Equal("/monitor/login", response.Headers.Location?.OriginalString);
        }

        foreach (string path in new[] { "/monitor/snapshot", "/monitor/dashboard.js", "/monitor/export" })
        {
            using var data = new HttpRequestMessage(HttpMethod.Get, path);
            data.Headers.Add("Accept", "text/html");
            using HttpResponseMessage response = await client.SendAsync(data);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Null(response.Headers.Location);
        }

        using var jsonNavigation = new HttpRequestMessage(HttpMethod.Get, "/monitor/");
        jsonNavigation.Headers.Add("Accept", "application/json");
        using HttpResponseMessage jsonResponse = await client.SendAsync(jsonNavigation);
        Assert.Equal(HttpStatusCode.Unauthorized, jsonResponse.StatusCode);

        await UseValidCookieAsync(client);
        using var authenticated = new HttpRequestMessage(HttpMethod.Get, "/monitor/");
        authenticated.Headers.Add("Accept", "text/html");
        using HttpResponseMessage dashboard = await client.SendAsync(authenticated);
        Assert.Equal(HttpStatusCode.OK, dashboard.StatusCode);
    }

    [Fact]
    public async Task FreshTotpReplacesAnActiveSessionAndEarlierStepCannotSignInAgain()
    {
        TestClock clock = new();
        await using WebApplication app = await StartAsync(clock: clock);
        using HttpClient firstClient = CreateClient(app);
        using HttpClient secondClient = CreateClient(app);
        await UseValidCookieAsync(firstClient);

        clock.Advance(TimeSpan.FromSeconds(1));
        await UseValidCookieAsync(secondClient, "359152");
        await AssertProtectedAsync(firstClient, HttpStatusCode.Unauthorized);
        await AssertProtectedAsync(secondClient, HttpStatusCode.OK);
        using HttpResponseMessage earlierStep = await LoginAsync(firstClient);
        Assert.Equal(HttpStatusCode.Unauthorized, earlierStep.StatusCode);
    }

    [Fact]
    public async Task ParallelLoginWithSameTotpOnlyIssuesOneSession()
    {
        await using WebApplication app = await StartAsync();
        using HttpClient client = CreateClient(app);
        HttpResponseMessage[] logins = await Task.WhenAll(LoginAsync(client), LoginAsync(client));
        using HttpResponseMessage first = logins[0];
        using HttpResponseMessage second = logins[1];
        Assert.Single(logins, response => response.StatusCode == HttpStatusCode.NoContent);
        Assert.Single(logins, response => response.StatusCode == HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task ExpiredTotpAndExpiredSessionAreRejected()
    {
        TestClock clock = new();
        await using WebApplication app = await StartAsync(clock: clock);
        using HttpClient client = CreateClient(app);
        await UseValidCookieAsync(client);

        clock.Advance(TimeSpan.FromMinutes(15));
        await AssertProtectedAsync(client, HttpStatusCode.Unauthorized);
        using HttpResponseMessage oldCode = await LoginAsync(client, code: "359152");
        Assert.Equal(HttpStatusCode.Unauthorized, oldCode.StatusCode);
    }

    [Fact]
    public async Task DisableAndReenableCannotRestoreAnIssuedSession()
    {
        await using WebApplication app = await StartAsync();
        using HttpClient client = CreateClient(app);
        await UseValidCookieAsync(client);
        await AssertProtectedAsync(client, HttpStatusCode.OK);

        var config = (IConfigurationRoot)app.Configuration;
        config["MonitoringAuth:Enabled"] = "false";
        config.Reload();
        config["MonitoringAuth:Enabled"] = "true";
        config.Reload();

        await AssertProtectedAsync(client, HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData("Username", "other-monitor")]
    [InlineData("PasswordHash", null)]
    [InlineData("TotpSecret", "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJA")]
    public async Task ChangingCredentialConfigurationRevokesAnIssuedSession(string name, string? value)
    {
        await using WebApplication app = await StartAsync();
        using HttpClient client = CreateClient(app);
        await UseValidCookieAsync(client);

        app.Configuration[$"MonitoringAuth:{name}"] = value;

        await AssertProtectedAsync(client, HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task LimitIsSharedAcrossUsernamesAndResetsAfterTheWindow()
    {
        TestClock clock = new();
        await using WebApplication app = await StartAsync(clock: clock);
        using HttpClient client = CreateClient(app);

        for (int i = 0; i < 5; i++)
        {
            using HttpResponseMessage failure = await LoginAsync(client, username: $"wrong-{i}", password: "");
            Assert.Equal(HttpStatusCode.Unauthorized, failure.StatusCode);
        }

        using HttpResponseMessage blocked = await LoginAsync(client);
        Assert.Equal(HttpStatusCode.TooManyRequests, blocked.StatusCode);
        Assert.Equal(TimeSpan.FromMinutes(1), blocked.Headers.RetryAfter?.Delta);
        Assert.False(blocked.Headers.Contains("Set-Cookie"));

        clock.Advance(TimeSpan.FromMinutes(1));
        using HttpResponseMessage retried = await LoginAsync(client, code: "969429");
        Assert.Equal(HttpStatusCode.NoContent, retried.StatusCode);
    }

    [Fact]
    public async Task CrossOriginPostsAndUntrustedForwardedHttpsAreRejected()
    {
        await using WebApplication app = await StartAsync();
        using HttpClient insecure = app.GetTestClient();
        insecure.BaseAddress = Http;
        insecure.DefaultRequestHeaders.Add("X-Forwarded-Proto", "https");
        using HttpResponseMessage plainLogin = await LoginAsync(insecure);
        Assert.Equal(HttpStatusCode.Forbidden, plainLogin.StatusCode);

        using HttpClient client = CreateClient(app);
        client.DefaultRequestHeaders.Add("Origin", "https://another.localhost");
        using HttpResponseMessage crossOriginLogin = await LoginAsync(client);
        Assert.Equal(HttpStatusCode.Forbidden, crossOriginLogin.StatusCode);
        client.DefaultRequestHeaders.Remove("Origin");

        using FormUrlEncodedContent form = new(new Dictionary<string, string>
        {
            ["username"] = Username,
            ["password"] = Password,
            ["code"] = "287082"
        });
        using HttpResponseMessage formLogin = await client.PostAsync("/monitor/login", form);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, formLogin.StatusCode);

        await UseValidCookieAsync(client);
        client.DefaultRequestHeaders.Add("Sec-Fetch-Site", "same-site");
        using HttpResponseMessage crossOriginLogout = await client.PostAsync("/monitor/logout", null);
        Assert.Equal(HttpStatusCode.Forbidden, crossOriginLogout.StatusCode);
        await AssertProtectedAsync(client, HttpStatusCode.OK);
    }

    internal static Dictionary<string, string?> CreateSettings()
    {
        byte[] salt = RandomNumberGenerator.GetBytes(16);
        byte[] digest = Rfc2898DeriveBytes.Pbkdf2(Password, salt, 600_000, HashAlgorithmName.SHA256, 32);
        return new()
        {
            ["MonitoringAuth:Enabled"] = "true",
            ["MonitoringAuth:Username"] = Username,
            ["MonitoringAuth:PasswordHash"] = $"{Convert.ToBase64String(salt)}.{Convert.ToBase64String(digest)}",
            ["MonitoringAuth:TotpSecret"] = TotpSecret
        };
    }

    private static async Task<WebApplication> StartAsync(
        Action<Dictionary<string, string?>>? customize = null, TestClock? clock = null)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        Dictionary<string, string?> settings = CreateSettings();
        customize?.Invoke(settings);
        builder.Configuration.AddInMemoryCollection(settings);
        builder.Services.AddSingleton<TimeProvider>(clock ?? new TestClock());
        builder.Services.AddMonitoringAuth();

        WebApplication app = builder.Build();
        RouteGroupBuilder group = app.MapMonitoringAuth();
        group.MapGet("/", () => "dashboard");
        group.MapGet("/dashboard.js", () => "script");
        group.MapGet("/snapshot", () => "snapshot");
        group.MapGet("/export", () => "export");
        await app.StartAsync();
        return app;
    }

    private static HttpClient CreateClient(WebApplication app)
    {
        HttpClient client = app.GetTestClient();
        client.BaseAddress = Https;
        return client;
    }

    private static Task<HttpResponseMessage> LoginAsync(
        HttpClient client, string username = Username, string password = Password, string? code = "287082") =>
        client.PostAsJsonAsync("/monitor/login", new { username, password, code });

    private static async Task UseValidCookieAsync(HttpClient client, string code = "287082")
    {
        using HttpResponseMessage login = await LoginAsync(client, code: code);
        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
        client.DefaultRequestHeaders.Add("Cookie", Assert.Single(login.Headers.GetValues("Set-Cookie")).Split(';')[0]);
    }

    private static async Task AssertProtectedAsync(HttpClient client, HttpStatusCode expected)
    {
        foreach (string path in new[] { "/", "/dashboard.js", "/snapshot", "/export" })
        {
            using HttpResponseMessage response = await client.GetAsync($"/monitor{path}");
            Assert.Equal(expected, response.StatusCode);
        }
    }

    private sealed class TestClock : TimeProvider
    {
        private long ticks;

        public override DateTimeOffset GetUtcNow() => DateTimeOffset.FromUnixTimeSeconds(59).AddTicks(ticks);
        public override long GetTimestamp() => ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public void Advance(TimeSpan duration) => ticks += duration.Ticks;
    }
}
