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
/// Wave-9 contract tests for the first-setup progress HTTP surface
/// (feature 14): default-off gate, header/query/If-Match validation before
/// any store contact, outcome-to-status mapping (200+ETag / 404 / 409
/// mismatch / 409 conflict / 403 / 400 / 503), and secret hygiene. The store
/// is an in-memory fake here; durable school-database behaviour (pin,
/// activation proof, revision, resume, isolation) is covered live in
/// <c>FirstSetupProgressPostgreSqlTests</c>. No PostgreSQL in this file.
/// </summary>
public sealed class FirstSetupProgressEndpointContractTests
{
    private const string SessionSentinel = "synthetic-session-token-marker";
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);
    private static readonly Guid TenantA = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly DateTimeOffset T0 = new(2026, 12, 14, 8, 0, 0, TimeSpan.Zero);

    private const string ProgressPath = "/api/v1/auth/invitations/first-setup/progress";

    // Wave 10: both switches are off by default; an absent
    // FirstSetupProgress section therefore keeps wave-9 behaviour literally
    // (no routes, activation tier unless a legacy authorizer is registered).
    [Fact]
    public void ProgressOptionsDefaultToDisabledWithBoundSessionOff()
    {
        var options = new FirstSetupProgressOptions();
        Assert.False(options.Enabled);
        Assert.False(options.SessionBindingEnabled);
    }

    [Fact]
    public async Task DisabledByDefaultMapsNoProgressRoutes()
    {
        var store = new FakeProgressStore();
        await using WebApplication app = await CreateHostAsync(enabled: false, store, registerStore: true);
        using HttpClient client = app.GetTestServer().CreateClient();

        HttpResponseMessage get = await client.SendAsync(GetRequest("DEMO-A", TenantA));
        HttpResponseMessage put = await client.SendAsync(PutRequest("DEMO-A", Wire()));

        Assert.Equal(HttpStatusCode.NotFound, get.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, put.StatusCode);
        Assert.Equal(0, store.LoadCalls);
        Assert.Equal(0, store.SaveCalls);
    }

    [Fact]
    public async Task GetWithNoProgressReturns404()
    {
        var store = new FakeProgressStore
        {
            LoadResult = new FirstSetupProgressResult(FirstSetupProgressOutcome.NotFound),
        };
        await using WebApplication app = await CreateHostAsync(enabled: true, store, registerStore: true);
        using HttpClient client = app.GetTestServer().CreateClient();

        HttpResponseMessage response = await client.SendAsync(GetRequest("DEMO-A", TenantA));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        ApiErrorResponse error = await ReadErrorAsync(response);
        Assert.Equal(FirstSetupProgressErrorCodes.NotFound, error.Code);
        Assert.Equal(1, store.LoadCalls);
        Assert.Equal(TenantA, store.LastTenantId);
        Assert.Equal("DEMO-A", store.LastLoginCode);
    }

    [Fact]
    public async Task GetFoundReturns200WireWithETag()
    {
        var store = new FakeProgressStore
        {
            LoadResult = new FirstSetupProgressResult(
                FirstSetupProgressOutcome.Found, Wire(), Revision: 3),
        };
        await using WebApplication app = await CreateHostAsync(enabled: true, store, registerStore: true);
        using HttpClient client = app.GetTestServer().CreateClient();

        HttpResponseMessage response = await client.SendAsync(GetRequest("demo-a", TenantA));
        string body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("\"v3\"", response.Headers.ETag?.Tag);
        FirstSetupProgressWire wire = JsonSerializer.Deserialize<FirstSetupProgressWire>(body, WebJson)!;
        Assert.Equal(TenantA, wire.TenantId);
        Assert.Equal("CalendarAndCycles", wire.CurrentStep);
        Assert.Equal("DEMO-A", store.LastLoginCode);
    }

    [Theory]
    [InlineData(FirstSetupProgressOutcome.SchoolMismatch, HttpStatusCode.Conflict, FirstSetupProgressErrorCodes.SchoolMismatch)]
    [InlineData(FirstSetupProgressOutcome.Forbidden, HttpStatusCode.Forbidden, FirstSetupProgressErrorCodes.Forbidden)]
    [InlineData(FirstSetupProgressOutcome.Unavailable, HttpStatusCode.ServiceUnavailable, FirstSetupProgressErrorCodes.Unavailable)]
    public async Task GetOutcomeMappingIsStable(
        FirstSetupProgressOutcome outcome, HttpStatusCode expectedStatus, string expectedCode)
    {
        var store = new FakeProgressStore
        {
            LoadResult = new FirstSetupProgressResult(outcome),
        };
        await using WebApplication app = await CreateHostAsync(enabled: true, store, registerStore: true);
        using HttpClient client = app.GetTestServer().CreateClient();

        HttpResponseMessage response = await client.SendAsync(GetRequest("DEMO-A", TenantA));

        Assert.Equal(expectedStatus, response.StatusCode);
        Assert.Equal(expectedCode, (await ReadErrorAsync(response)).Code);
    }

    [Fact]
    public async Task GetWithoutSchoolCodeIs400BeforeStore()
    {
        var store = new FakeProgressStore();
        await using WebApplication app = await CreateHostAsync(enabled: true, store, registerStore: true);
        using HttpClient client = app.GetTestServer().CreateClient();

        HttpResponseMessage response = await client.SendAsync(GetRequest(null, TenantA));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("SCHOOL_CODE_REQUIRED", (await ReadErrorAsync(response)).Code);
        Assert.Equal(0, store.LoadCalls);
    }

    [Fact]
    public async Task GetWithDuplicateSchoolCodeIs400BeforeStore()
    {
        var store = new FakeProgressStore();
        await using WebApplication app = await CreateHostAsync(enabled: true, store, registerStore: true);
        using HttpClient client = app.GetTestServer().CreateClient();

        using HttpRequestMessage request = GetRequest("DEMO-A", TenantA);
        request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.SchoolCode, "DEMO-B");
        HttpResponseMessage response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("SCHOOL_CODE_CONFLICT", (await ReadErrorAsync(response)).Code);
        Assert.Equal(0, store.LoadCalls);
    }

    [Fact]
    public async Task GetWithInvalidSchoolCodeIs400BeforeStore()
    {
        var store = new FakeProgressStore();
        await using WebApplication app = await CreateHostAsync(enabled: true, store, registerStore: true);
        using HttpClient client = app.GetTestServer().CreateClient();

        HttpResponseMessage response = await client.SendAsync(GetRequest("not a code!", TenantA));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("SCHOOL_CODE_INVALID", (await ReadErrorAsync(response)).Code);
        Assert.Equal(0, store.LoadCalls);
    }

    // Wave-9 coordinator contract decision: tenantId is OPTIONAL. Absent or
    // blank is the by-code variant (desktop LoadByLoginCodeAsync) and reaches
    // the store with Guid.Empty; a present malformed/empty GUID is still 400.
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task GetByCodeWithoutTenantIdReachesStoreWithEmptyTenant(string? tenantId)
    {
        var store = new FakeProgressStore();
        await using WebApplication app = await CreateHostAsync(enabled: true, store, registerStore: true);
        using HttpClient client = app.GetTestServer().CreateClient();

        using HttpRequestMessage request = GetRequest("DEMO-A", tenantId);
        HttpResponseMessage response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(1, store.LoadCalls);
        Assert.Equal(Guid.Empty, store.LastTenantId);
    }

    [Theory]
    [InlineData("not-a-guid")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public async Task GetWithInvalidTenantIdIs400BeforeStore(string? tenantId)
    {
        var store = new FakeProgressStore();
        await using WebApplication app = await CreateHostAsync(enabled: true, store, registerStore: true);
        using HttpClient client = app.GetTestServer().CreateClient();

        using HttpRequestMessage request = GetRequest("DEMO-A", tenantId);
        HttpResponseMessage response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(FirstSetupProgressErrorCodes.InvalidProgress, (await ReadErrorAsync(response)).Code);
        Assert.Equal(0, store.LoadCalls);
    }

    [Fact]
    public async Task PutSavedReturns200StoredWireWithNewETagAndForwardsIfMatch()
    {
        var store = new FakeProgressStore
        {
            SaveResult = new FirstSetupProgressResult(
                FirstSetupProgressOutcome.Saved, Wire(currentStep: "Team"), Revision: 4),
        };
        await using WebApplication app = await CreateHostAsync(enabled: true, store, registerStore: true);
        using HttpClient client = app.GetTestServer().CreateClient();

        HttpResponseMessage response = await client.SendAsync(
            PutRequest("DEMO-A", Wire(), ifMatch: "\"v3\""));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("\"v4\"", response.Headers.ETag?.Tag);
        Assert.Equal(1, store.SaveCalls);
        Assert.True(store.LastExpected.HasValue);
        Assert.Equal(3, store.LastExpected.Revision);
        AddressSessionNeverEchoed(await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task PutWithoutIfMatchForwardsNoExpectedRevision()
    {
        var store = new FakeProgressStore
        {
            SaveResult = new FirstSetupProgressResult(
                FirstSetupProgressOutcome.Saved, Wire(), Revision: 1),
        };
        await using WebApplication app = await CreateHostAsync(enabled: true, store, registerStore: true);
        using HttpClient client = app.GetTestServer().CreateClient();

        HttpResponseMessage response = await client.SendAsync(PutRequest("DEMO-A", Wire()));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(FirstSetupProgressExpectedRevision.None, store.LastExpected);
    }

    [Theory]
    [InlineData(FirstSetupProgressOutcome.SchoolMismatch, FirstSetupProgressErrorCodes.SchoolMismatch)]
    [InlineData(FirstSetupProgressOutcome.Conflict, FirstSetupProgressErrorCodes.ProgressConflict)]
    [InlineData(FirstSetupProgressOutcome.Forbidden, FirstSetupProgressErrorCodes.Forbidden)]
    [InlineData(FirstSetupProgressOutcome.Invalid, FirstSetupProgressErrorCodes.InvalidProgress)]
    public async Task PutOutcomeMappingIsStable(FirstSetupProgressOutcome outcome, string expectedCode)
    {
        var store = new FakeProgressStore
        {
            SaveResult = new FirstSetupProgressResult(outcome),
        };
        await using WebApplication app = await CreateHostAsync(enabled: true, store, registerStore: true);
        using HttpClient client = app.GetTestServer().CreateClient();

        HttpResponseMessage response = await client.SendAsync(PutRequest("DEMO-A", Wire()));

        Assert.Equal(
            outcome is FirstSetupProgressOutcome.Invalid ? HttpStatusCode.BadRequest
            : outcome is FirstSetupProgressOutcome.Forbidden ? HttpStatusCode.Forbidden
            : HttpStatusCode.Conflict,
            response.StatusCode);
        Assert.Equal(expectedCode, (await ReadErrorAsync(response)).Code);
    }

    [Fact]
    public async Task PutWithMalformedIfMatchIs400BeforeStore()
    {
        var store = new FakeProgressStore();
        await using WebApplication app = await CreateHostAsync(enabled: true, store, registerStore: true);
        using HttpClient client = app.GetTestServer().CreateClient();

        HttpResponseMessage response = await client.SendAsync(
            PutRequest("DEMO-A", Wire(), ifMatch: "banana"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(FirstSetupProgressErrorCodes.InvalidProgress, (await ReadErrorAsync(response)).Code);
        Assert.Equal(0, store.SaveCalls);
    }

    [Fact]
    public async Task PutSessionTokenIsForwardedToStoreAndNeverEchoed()
    {
        var store = new FakeProgressStore
        {
            SaveResult = new FirstSetupProgressResult(
                FirstSetupProgressOutcome.Saved, Wire(), Revision: 1),
        };
        await using WebApplication app = await CreateHostAsync(enabled: true, store, registerStore: true);
        using HttpClient client = app.GetTestServer().CreateClient();

        using HttpRequestMessage request = PutRequest("DEMO-A", Wire());
        request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.SessionToken, SessionSentinel);
        HttpResponseMessage response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(SessionSentinel, store.LastSessionToken);
        AddressSessionNeverEchoed(await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task EnabledWithoutStoreFailsClosed503()
    {
        await using WebApplication app = await CreateHostAsync(
            enabled: true, store: null, registerStore: false, registerRealStore: false);
        using HttpClient client = app.GetTestServer().CreateClient();

        HttpResponseMessage get = await client.SendAsync(GetRequest("DEMO-A", TenantA));
        HttpResponseMessage put = await client.SendAsync(PutRequest("DEMO-A", Wire()));

        // No store and no destination resolver: the default store composition
        // fails closed as unavailable rather than throwing or falling back.
        Assert.Equal(HttpStatusCode.ServiceUnavailable, get.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, put.StatusCode);
        Assert.Equal(FirstSetupProgressErrorCodes.Unavailable, (await ReadErrorAsync(get)).Code);
    }

    private static void AddressSessionNeverEchoed(string body) =>
        Assert.DoesNotContain(SessionSentinel, body, StringComparison.Ordinal);

    private static async Task<ApiErrorResponse> ReadErrorAsync(HttpResponseMessage response) =>
        JsonSerializer.Deserialize<ApiErrorResponse>(
            await response.Content.ReadAsStringAsync(), WebJson)!;

    private static FirstSetupProgressWire Wire(
        string currentStep = "CalendarAndCycles", Guid? tenantId = null) => new(
        tenantId ?? TenantA,
        "DEMO-A",
        currentStep,
        ["VerifyAndActivate", "DocumentIdentity"],
        ["activation-op-1"],
        ImportDeferred: false,
        TeamMembers: [],
        DocumentAcademy: "Academy Synthetic",
        DocumentDirectorate: "Directorate Synthetic",
        DocumentSchoolName: "Demo A School",
        DocumentCommune: "Commune Synthetic",
        DocumentDirectorName: "Demo Director",
        CurrentSchoolYear: "2026/2027",
        SelectedCycleCodes: ["collegial"],
        UpdatedAtUtc: T0);

    private static HttpRequestMessage GetRequest(string? schoolCode, Guid tenantId) =>
        GetRequest(schoolCode, tenantId.ToString("D"));

    private static HttpRequestMessage GetRequest(string? schoolCode, string? tenantId)
    {
        string query = tenantId is null ? string.Empty : $"?tenantId={tenantId}";
        var request = new HttpRequestMessage(HttpMethod.Get, ProgressPath + query);
        if (schoolCode is not null)
        {
            request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.SchoolCode, schoolCode);
        }

        return request;
    }

    private static HttpRequestMessage PutRequest(
        string? schoolCode, FirstSetupProgressWire wire, string? ifMatch = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, ProgressPath)
        {
            Content = JsonContent.Create(wire, options: WebJson),
        };
        if (schoolCode is not null)
        {
            request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.SchoolCode, schoolCode);
        }

        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        return request;
    }

    private static async Task<WebApplication> CreateHostAsync(
        bool enabled, FakeProgressStore? store, bool registerStore, bool registerRealStore = true)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Configuration["Server:AuthRateLimitPermitLimit"] = "100000";
        builder.Configuration["Server:AuthRateLimitWindowSeconds"] = "60";
        AuthEndpointProtection.Add(builder);
        builder.Services.AddInvitationActivationServices();
        if (registerStore && store is not null)
        {
            builder.Services.AddSingleton<IFirstSetupProgressStore>(store);
        }

        if (registerRealStore)
        {
            builder.Services.AddFirstSetupProgressServices(options => options.Enabled = enabled);
        }
        else
        {
            builder.Services.Configure<FirstSetupProgressOptions>(options => options.Enabled = enabled);
        }

        builder.Services.AddProblemDetails();
        WebApplication app = builder.Build();
        app.UseExceptionHandler();
        app.UseRateLimiter();
        app.MapFirstSetupProgressEndpoints();
        await app.StartAsync();
        return app;
    }

    private sealed class FakeProgressStore : IFirstSetupProgressStore
    {
        public FirstSetupProgressResult LoadResult =
            new(FirstSetupProgressOutcome.NotFound);

        public FirstSetupProgressResult SaveResult =
            new(FirstSetupProgressOutcome.Saved, Wire(), Revision: 1);

        public int LoadCalls;

        public int SaveCalls;

        public Guid LastTenantId;

        public string? LastLoginCode;

        public string? LastSessionToken;

        public FirstSetupProgressExpectedRevision LastExpected;

        public Task<FirstSetupProgressResult> LoadAsync(
            string normalizedLoginCode, Guid tenantId, string? sessionToken, CancellationToken ct)
        {
            LoadCalls++;
            LastLoginCode = normalizedLoginCode;
            LastTenantId = tenantId;
            LastSessionToken = sessionToken;
            return Task.FromResult(LoadResult);
        }

        public Task<FirstSetupProgressResult> SaveAsync(
            string normalizedLoginCode, FirstSetupProgressWire wire,
            FirstSetupProgressExpectedRevision expectedRevision, string? sessionToken, CancellationToken ct)
        {
            SaveCalls++;
            LastLoginCode = normalizedLoginCode;
            LastTenantId = wire.TenantId;
            LastSessionToken = sessionToken;
            LastExpected = expectedRevision;
            return Task.FromResult(SaveResult);
        }
    }
}

/// <summary>
/// Pure validator coverage for the server wire canonicalization (no host, no
/// database): unknown steps, bounds, control characters, school-year shape
/// and the team-role rule fail closed before any persistence.
/// </summary>
public sealed class FirstSetupProgressWireValidatorTests
{
    private static readonly Guid TenantA = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly TimeProvider Clock = TimeProvider.System;

    private static FirstSetupProgressWire Valid() => new(
        TenantA, "DEMO-A", "Team",
        ["VerifyAndActivate"], ["activation-op-1"], ImportDeferred: false,
        TeamMembers: [new FirstSetupProgressWireTeamMember("Supervisor Synthetic", "censeur1", "censeur", "team-op-1")],
        DocumentAcademy: "Academy", DocumentDirectorate: "Directorate",
        DocumentSchoolName: "Demo A School", DocumentCommune: "Commune",
        DocumentDirectorName: "Demo Director", CurrentSchoolYear: "2026/2027",
        SelectedCycleCodes: ["collegial"],
        UpdatedAtUtc: new DateTimeOffset(2026, 12, 14, 8, 0, 0, TimeSpan.Zero));

    [Fact]
    public void ValidWireCanonicalizesAndTrims()
    {
        FirstSetupProgressWire wire = Valid() with
        {
            DocumentSchoolName = "  Demo A School  ",
            RecordedOperationIds = ["activation-op-1", " activation-op-1 "],
        };

        Assert.True(FirstSetupProgressWireValidator.TryCanonicalize(
            wire, "DEMO-A", Clock, out FirstSetupProgressWire canonical));
        Assert.Equal("Demo A School", canonical.DocumentSchoolName);
        Assert.Equal(["activation-op-1"], canonical.RecordedOperationIds);
    }

    [Fact]
    public void UnknownCurrentStepIsRejected()
    {
        FirstSetupProgressWire wire = Valid() with { CurrentStep = "FromTheFuture" };
        Assert.False(FirstSetupProgressWireValidator.TryCanonicalize(wire, "DEMO-A", Clock, out _));
    }

    [Fact]
    public void UnknownCompletedStepIsRejected()
    {
        FirstSetupProgressWire wire = Valid() with { CompletedSteps = ["Teleport"] };
        Assert.False(FirstSetupProgressWireValidator.TryCanonicalize(wire, "DEMO-A", Clock, out _));
    }

    [Fact]
    public void TooManyRecordedOperationIdsIsRejected()
    {
        FirstSetupProgressWire wire = Valid() with
        {
            RecordedOperationIds = Enumerable.Range(0, 1025).Select(i => $"op-{i}").ToArray(),
        };
        Assert.False(FirstSetupProgressWireValidator.TryCanonicalize(wire, "DEMO-A", Clock, out _));
    }

    [Fact]
    public void ControlCharactersAreRejected()
    {
        FirstSetupProgressWire wire = Valid() with { DocumentSchoolName = "Bad\u0001Name" };
        Assert.False(FirstSetupProgressWireValidator.TryCanonicalize(wire, "DEMO-A", Clock, out _));
    }

    [Fact]
    public void InvalidSchoolYearShapeIsRejected()
    {
        FirstSetupProgressWire wire = Valid() with { CurrentSchoolYear = "2026-27" };
        Assert.False(FirstSetupProgressWireValidator.TryCanonicalize(wire, "DEMO-A", Clock, out _));
    }

    [Fact]
    public void DirecteurTeamRoleIsRejected()
    {
        FirstSetupProgressWire wire = Valid() with
        {
            TeamMembers = [new FirstSetupProgressWireTeamMember("Boss", "boss", "directeur", "team-op-9")],
        };
        Assert.False(FirstSetupProgressWireValidator.TryCanonicalize(wire, "DEMO-A", Clock, out _));
    }

    [Fact]
    public void EmptyTenantIdIsRejected()
    {
        FirstSetupProgressWire wire = Valid() with { TenantId = Guid.Empty };
        Assert.False(FirstSetupProgressWireValidator.TryCanonicalize(wire, "DEMO-A", Clock, out _));
    }
}
