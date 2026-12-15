using System.Net;
using System.Net.Http.Json;
using Microsoft.Data.Sqlite;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Pencil2.Application.Auth;
using Pencil2.Contracts;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Identity;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Persistence;
using Pencil2.Server.Security;
using Xunit;

namespace Pencil2.Server.Tests;

public sealed class AuthDefenseTests : IClassFixture<Pencil2ServerTestFactory>
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly Pencil2ServerTestFactory _factory;

    public AuthDefenseTests(Pencil2ServerTestFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public void TrustedProxyNetworksRequireAnEntireAllowlistOfValidRestrictedCidrs()
    {
        Assert.Empty(AuthEndpointProtection.ParseTrustedNetworks(null));
        Assert.Empty(AuthEndpointProtection.ParseTrustedNetworks("   "));
        Assert.Empty(AuthEndpointProtection.ParseTrustedNetworks("not-a-network"));
        Assert.Empty(AuthEndpointProtection.ParseTrustedNetworks("10.254.21.0/24, not-a-network"));
        Assert.Empty(AuthEndpointProtection.ParseTrustedNetworks("0.0.0.0/0"));

        IReadOnlyList<System.Net.IPNetwork> networks =
            AuthEndpointProtection.ParseTrustedNetworks("10.254.21.0/24; 192.168.0.0/16");

        Assert.Equal(2, networks.Count);
        Assert.Equal("10.254.21.0/24", networks[0].ToString());
        Assert.Equal("192.168.0.0/16", networks[1].ToString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("invalid")]
    public async Task ForwardingIsDisabledWithoutATrustedNetwork(string trustedNetworks)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Configuration["Server:TrustedProxyNetworks"] = trustedNetworks;
        AuthEndpointProtection.Add(builder);
        await using WebApplication app = builder.Build();

        ForwardedHeadersOptions options = app.Services.GetRequiredService<IOptions<ForwardedHeadersOptions>>().Value;
        Assert.Equal(ForwardedHeaders.None, options.ForwardedHeaders);
    }

    [Fact]
    public void ClientKeyFallsBackWhenTheConnectionHasNoAddress()
    {
        DefaultHttpContext missing = new();
        Assert.Equal("unknown", AuthEndpointProtection.ResolveClientKey(missing));

        DefaultHttpContext mapped = new();
        mapped.Connection.RemoteIpAddress = System.Net.IPAddress.Parse("::ffff:203.0.113.8");
        Assert.Equal("203.0.113.8", AuthEndpointProtection.ResolveClientKey(mapped));
    }

    [Fact]
    public async Task CredentialEndpointsShareTheAddressRateLimit()
    {
        await using WebApplicationFactory<Program> limited = _factory.WithWebHostBuilder(builder =>
            builder.UseSetting("Server:AuthRateLimitPermitLimit", "1"));
        using HttpClient http = limited.CreateClient();

        using HttpResponseMessage first = await http.PostAsJsonAsync(
            "/api/v1/auth/login", new LoginRequest(string.Empty, string.Empty));
        using HttpResponseMessage second = await http.PostAsJsonAsync(
            "/api/v1/auth/change-password", new ChangePasswordRequest(string.Empty, string.Empty, string.Empty));

        Assert.Equal(HttpStatusCode.BadRequest, first.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, second.StatusCode);
        Assert.NotNull(second.Headers.RetryAfter?.Delta);
    }

    [Fact]
    public async Task AuthenticatedRequestWithoutClientVersionIsRejected()
    {
        using HttpClient http = _factory.CreateClient();
        LoginResponse login = await LoginAsync(http, Pencil2ServerTestFactory.SupervisorUserName);

        http.DefaultRequestHeaders.Remove(Pencil2HttpHeaders.AppVersion);
        using HttpRequestMessage request = new(HttpMethod.Get, "/api/v1/auth/me");
        request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.SessionToken, login.SessionToken);

        using HttpResponseMessage response = await http.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        ApiErrorResponse? error = await response.Content.ReadFromJsonAsync<ApiErrorResponse>(JsonOptions);
        Assert.NotNull(error);
        Assert.Equal("APP_VERSION_REQUIRED", error.Code);
    }

    [Fact]
    public async Task LiveSessionStopsWhenPasswordChangeBecomesRequired()
    {
        const string userName = "must-change-live";
        long userId = await CreateUserAsync(userName, mustChangePassword: false);
        using HttpClient http = _factory.CreateClient();
        LoginResponse login = await LoginAsync(http, userName);

        await SetMustChangePasswordAsync(userId, required: true);

        using HttpResponseMessage blocked = await SendMeAsync(http, login.SessionToken);
        Assert.Equal(HttpStatusCode.Forbidden, blocked.StatusCode);
        ApiErrorResponse? error = await blocked.Content.ReadFromJsonAsync<ApiErrorResponse>(JsonOptions);
        Assert.NotNull(error);
        Assert.Equal(LoginService.PasswordChangeRequiredCode, error.Code);

        await SetMustChangePasswordAsync(userId, required: false);
        using HttpResponseMessage revoked = await SendMeAsync(http, login.SessionToken);
        Assert.Equal(HttpStatusCode.Unauthorized, revoked.StatusCode);
    }

    [Fact]
    public async Task PasswordChangeRevokesSessionsIssuedBeforeTheChange()
    {
        const string userName = "must-change-revoke";
        long userId = await CreateUserAsync(userName, mustChangePassword: false);
        using HttpClient http = _factory.CreateClient();
        LoginResponse earlier = await LoginAsync(http, userName);

        await SetMustChangePasswordAsync(userId, required: true);
        using HttpResponseMessage changed = await http.PostAsJsonAsync(
            "/api/v1/auth/change-password",
            new ChangePasswordRequest(userName, Pencil2ServerTestFactory.TestPassword, "Replacement#2026"));
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        LoginResponse? replacement = await changed.Content.ReadFromJsonAsync<LoginResponse>(JsonOptions);
        Assert.NotNull(replacement);
        Assert.False(string.IsNullOrWhiteSpace(replacement.SessionToken));

        using HttpResponseMessage oldSession = await SendMeAsync(http, earlier.SessionToken);
        Assert.Equal(HttpStatusCode.Unauthorized, oldSession.StatusCode);

        using HttpResponseMessage newSession = await SendMeAsync(http, replacement.SessionToken);
        Assert.Equal(HttpStatusCode.OK, newSession.StatusCode);
    }

    private async Task<long> CreateUserAsync(string userName, bool mustChangePassword)
    {
        IPasswordHasher hasher = _factory.Services.GetRequiredService<IPasswordHasher>();
        await using Pencil2DbContext db = _factory.CreateDbContext();
        UserAccount user = new()
        {
            Name = userName,
            FullName = userName,
            Email = userName + "@school.local",
            Role = Roles.Directeur,
            PasswordHash = hasher.Hash(Pencil2ServerTestFactory.TestPassword),
            Disabled = false,
            MustChangePassword = mustChangePassword,
            CreatedAt = DateTime.UtcNow,
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user.Id;
    }

    private async Task SetMustChangePasswordAsync(long userId, bool required)
    {
        await using Pencil2DbContext db = _factory.CreateDbContext();
        UserAccount user = await db.Users.SingleAsync(row => row.Id == userId);
        user.MustChangePassword = required;
        await db.SaveChangesAsync();
    }

    private static async Task<LoginResponse> LoginAsync(HttpClient http, string userName)
    {
        using HttpResponseMessage response = await http.PostAsJsonAsync(
            "/api/v1/auth/login",
            new LoginRequest(userName, Pencil2ServerTestFactory.TestPassword));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        LoginResponse? login = await response.Content.ReadFromJsonAsync<LoginResponse>(JsonOptions);
        Assert.NotNull(login);
        return login;
    }

    private static async Task<HttpResponseMessage> SendMeAsync(HttpClient http, string sessionToken)
    {
        HttpRequestMessage request = new(HttpMethod.Get, "/api/v1/auth/me");
        request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.SessionToken, sessionToken);
        request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.CycleCode, CycleCodes.Collegial);
        return await http.SendAsync(request);
    }
}

public sealed class ProductionHealthDisclosureTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task ProductionHealthResponsesHideProviderAndConfigVersion()
    {
        await using ProductionHealthFactory factory = new();
        IDbContextFactory<Pencil2DbContext> dbFactory =
            factory.Services.GetRequiredService<IDbContextFactory<Pencil2DbContext>>();
        await using (Pencil2DbContext db = await dbFactory.CreateDbContextAsync())
        {
            await db.Database.EnsureCreatedAsync();
        }

        IDbContextFactory<ServerOperationalDbContext> operationalFactory =
            factory.Services.GetRequiredService<IDbContextFactory<ServerOperationalDbContext>>();
        await using (ServerOperationalDbContext operationalDb = await operationalFactory.CreateDbContextAsync())
        {
            await operationalDb.EnsureOperationalSchemaAsync();
        }

        using HttpClient http = factory.CreateClient();

        using HttpResponseMessage live = await http.GetAsync(new Uri("/healthz", UriKind.Relative));
        using HttpResponseMessage ready = await http.GetAsync(new Uri("/readyz", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
        Assert.False(live.Headers.Contains(Pencil2HttpHeaders.ConfigVersion));
        Assert.False(ready.Headers.Contains(Pencil2HttpHeaders.ConfigVersion));
        foreach (HttpResponseMessage probe in new[] { live, ready })
        {
            using JsonDocument json = JsonDocument.Parse(await probe.Content.ReadAsStringAsync());
            Assert.Equal(["configVersion", "provider", "serverTimeUtc", "status"],
                json.RootElement.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        }

        HealthStatusResponse? liveness = await live.Content.ReadFromJsonAsync<HealthStatusResponse>(JsonOptions);
        HealthStatusResponse? readiness = await ready.Content.ReadFromJsonAsync<HealthStatusResponse>(JsonOptions);
        Assert.NotNull(liveness);
        Assert.NotNull(readiness);
        Assert.Equal("ok", liveness.Status);
        Assert.Equal(string.Empty, liveness.Provider);
        Assert.Equal(0, liveness.ConfigVersion);
        Assert.Equal("ok", readiness.Status);
        Assert.Equal(string.Empty, readiness.Provider);
        Assert.Equal(0, readiness.ConfigVersion);
    }

    private sealed class ProductionHealthFactory : WebApplicationFactory<Program>
    {
        private readonly string _dbPath = Path.Combine(
            Path.GetTempPath(),
            $"pencil2-health-{Guid.NewGuid():N}.db");

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Production");
            builder.UseSetting("Database:Provider", "Sqlite");
            builder.UseSetting("Database:ConnectionString", _dbPath);
            builder.UseSetting("Database:AutoCreateOperationalSchema", "true");
            builder.UseSetting("Server:MinClientVersion", "0.1.0");
            builder.UseSetting("Server:AuthRateLimitPermitLimit", "10000");
        }

        public override async ValueTask DisposeAsync()
        {
            await base.DisposeAsync();
            SqliteConnection.ClearAllPools();
            if (File.Exists(_dbPath))
            {
                File.Delete(_dbPath);
            }
        }
    }
}
