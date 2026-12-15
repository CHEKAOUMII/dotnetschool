using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Connections.Features;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Npgsql;
using Pencil2.Contracts;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Realtime;
using Pencil2.Server.Security;
using Pencil2.Server.Tenancy;
using Pencil2.Server.Tenancy.Routing;
using Xunit;

namespace Pencil2.Server.Tests.MultiSchool;

/// <summary>
/// Wave-3 batch-08 unit evidence for tenant-pinned office subscriptions
/// (spec T15/T17/T24, server half): the first tick pins the tenant resolved
/// from the single routing header, every later tick re-resolves it live and
/// revalidates the session inside that tenant's scope, and suspension, access
/// generation changes or registry outages end the stream generically. The
/// router, session store and revision reader are synthetic seams; the live
/// PostgreSQL acceptance run belongs to batch 09.
/// </summary>
public sealed class TenantOfficeWatchTests
{
    private static readonly Guid TenantA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid TenantB = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private const string Cycle = "secondary_collegial";
    private const string Page = "absence-daily";
    private const string Year = "2026/2027";

    private static readonly OfficeWatch Target = new(OfficeScreen.StudentMovements);

    [Fact]
    public async Task T24FirstTickPinsTenantAndLaterTicksStayInPinnedTenant()
    {
        var scope = new TenantOperationScope();
        var store = new FakeSessionStore(scope);
        store.Register(TenantA, "token-a");
        store.Register(TenantB, "token-b");
        var router = new FakeRouter();
        router.ByLoginCode = code =>
        {
            Assert.Equal("DEMO-A", code);
            return Destination(TenantA, "tenant_a", 1);
        };
        router.ByTenantId = id =>
        {
            Assert.Equal(TenantA, id);
            return Destination(TenantA, "tenant_a", 1);
        };
        OfficeWatchGate gate = TenantGate(scope, store, router, out Func<int> revisionReads);

        (string revision, TenantOfficeWatchPin? pin) = await gate.TickAsync(
            Target, "token-a", Cycle, Page, Year, "demo-a", pinned: null, CancellationToken.None);
        Assert.Equal("rev-11111111", revision);
        Assert.NotNull(pin);
        Assert.Equal(TenantA, pin.TenantId);
        Assert.Equal("DEMO-A", pin.LoginCodeNormalized);
        Assert.Equal(1, pin.AccessGeneration);
        Assert.Equal("tenant_a", pin.DatabaseName);

        (revision, pin) = await gate.TickAsync(
            Target, "token-a", Cycle, Page, Year, loginCodeNormalized: null, pin, CancellationToken.None);
        Assert.Equal("rev-11111111", revision);
        Assert.Equal(2, revisionReads());
        Assert.Equal(1, router.LoginCalls);
        Assert.Equal(1, router.TenantCalls);
    }

    [Fact]
    public async Task T24SessionFromOtherTenantIsUnknownInsidePinnedTenant()
    {
        var scope = new TenantOperationScope();
        var store = new FakeSessionStore(scope);
        store.Register(TenantA, "token-a");
        store.Register(TenantB, "token-b");
        var router = new FakeRouter
        {
            ByLoginCode = _ => Destination(TenantB, "tenant_b", 1),
        };
        OfficeWatchGate gate = TenantGate(scope, store, router, out Func<int> revisionReads);

        // Subscription routed to B but presenting A's session token: the token is
        // unknown inside B's database, so no revision is ever read for it.
        HubException denied = await Assert.ThrowsAsync<HubException>(() => gate.TickAsync(
            Target, "token-a", Cycle, Page, Year, "DEMO-B", pinned: null, CancellationToken.None));
        Assert.Equal("Office watch access expired.", denied.Message);
        Assert.Equal(0, revisionReads());
    }

    [Fact]
    public async Task T17SuspensionEndsStreamAndGenerationBumpEndsStream()
    {
        var scope = new TenantOperationScope();
        var store = new FakeSessionStore(scope);
        store.Register(TenantA, "token-a");
        var router = new FakeRouter
        {
            ByLoginCode = _ => Destination(TenantA, "tenant_a", 1),
            ByTenantId = _ => throw new TenantNotActiveException("Tenant is not active.", TenantA, "Suspended"),
        };
        OfficeWatchGate gate = TenantGate(scope, store, router, out _);

        (_, TenantOfficeWatchPin? pin) = await gate.TickAsync(
            Target, "token-a", Cycle, Page, Year, "DEMO-A", pinned: null, CancellationToken.None);
        await Assert.ThrowsAsync<HubException>(() => gate.TickAsync(
            Target, "token-a", Cycle, Page, Year, loginCodeNormalized: null, pin, CancellationToken.None));

        // Restored with a bumped access generation: the old subscription does not
        // follow the tenant into its new generation; a fresh login is required.
        router.ByTenantId = _ => Destination(TenantA, "tenant_a", 2);
        await Assert.ThrowsAsync<HubException>(() => gate.TickAsync(
            Target, "token-a", Cycle, Page, Year, loginCodeNormalized: null, pin, CancellationToken.None));
    }

    [Fact]
    public async Task T19RegistryOutageEndsStreamWithoutReadingRevisions()
    {
        var scope = new TenantOperationScope();
        var store = new FakeSessionStore(scope);
        store.Register(TenantA, "token-a");
        var router = new FakeRouter
        {
            ByLoginCode = _ => throw new TenantRegistryUnavailableException(),
        };
        OfficeWatchGate gate = TenantGate(scope, store, router, out Func<int> revisionReads);

        await Assert.ThrowsAsync<HubException>(() => gate.TickAsync(
            Target, "token-a", Cycle, Page, Year, "DEMO-A", pinned: null, CancellationToken.None));
        Assert.Equal(0, revisionReads());
    }

    [Fact]
    public async Task T19SilentRegistryCancelsPinnedLookupAndEndsWatchWithinFiveSeconds()
    {
        var scope = new TenantOperationScope();
        var store = new FakeSessionStore(scope);
        store.Register(TenantA, "token-a");
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stalled = new TaskCompletionSource<TenantDestination>(TaskCreationOptions.RunContinuationsAsynchronously);
        var router = new FakeRouter
        {
            ByLoginCode = _ => Destination(TenantA, "tenant_a", 1),
            PendingLookup = async ct =>
            {
                using var registration = ct.Register(() => cancelled.TrySetResult());
                // Simulate a provider receiving cancellation but delaying cleanup.
                return await stalled.Task;
            },
        };
        OfficeWatchGate gate = TenantGate(scope, store, router, out Func<int> reads);
        var (_, pin) = await gate.TickAsync(Target, "token-a", Cycle, Page, Year, "DEMO-A", null, default);
        Assert.NotNull(pin);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            await Assert.ThrowsAsync<HubException>(() => gate.TickAsync(
                Target, "token-a", Cycle, Page, Year, null, pin, default).WaitAsync(limit.Token));
            await cancelled.Task.WaitAsync(limit.Token);
            Assert.Equal(1, router.TenantCalls);
            Assert.Equal(1, reads());
        }
        finally
        {
            stalled.TrySetCanceled();
        }
    }

    [Fact]
    public async Task TenantModeWithoutLoginCodeFailsBeforeRouting()
    {
        var scope = new TenantOperationScope();
        var store = new FakeSessionStore(scope);
        var router = new FakeRouter();
        OfficeWatchGate gate = TenantGate(scope, store, router, out _);

        await Assert.ThrowsAsync<HubException>(() => gate.TickAsync(
            Target, "token-a", Cycle, Page, Year, loginCodeNormalized: null, pinned: null, CancellationToken.None));
        await Assert.ThrowsAsync<HubException>(() => gate.TickAsync(
            Target, "token-a", Cycle, Page, Year, "bad code!", pinned: null, CancellationToken.None));
        Assert.Equal(0, router.LoginCalls);
        Assert.Equal(0, router.TenantCalls);
    }

    [Fact]
    public async Task SingleModePreservesLegacyTickWithoutSchoolHeader()
    {
        var scope = new TenantOperationScope();
        var store = new FakeSessionStore(scope);
        store.Register(Guid.Empty, "token-single");
        OfficeWatchGate gate = new(
            store,
            new ExplodingContextFactory(),
            new OfficeRevisionReader(new ExplodingContextFactory()),
            tenantRouter: null,
            tenantScope: null,
            liveAuthorization: new FakeLiveAuthorization(_ => true),
            revisionReader: (_, _, _, _) => Task.FromResult("rev-single"));

        (string revision, TenantOfficeWatchPin? pin) = await gate.TickAsync(
            Target, "token-single", Cycle, Page, Year, loginCodeNormalized: null, pinned: null, CancellationToken.None);
        Assert.Equal("rev-single", revision);
        Assert.Null(pin);

        await Assert.ThrowsAsync<HubException>(() => gate.TickAsync(
            Target, "token-unknown", Cycle, Page, Year, loginCodeNormalized: null, pinned: null, CancellationToken.None));

        OfficeWatchGate revokedRoleGate = new(
            store,
            new ExplodingContextFactory(),
            new OfficeRevisionReader(new ExplodingContextFactory()),
            tenantRouter: null,
            tenantScope: null,
            liveAuthorization: new FakeLiveAuthorization(_ => false),
            revisionReader: (_, _, _, _) => Task.FromResult("rev-single"));
        await Assert.ThrowsAsync<HubException>(() => revokedRoleGate.TickAsync(
            Target, "token-single", Cycle, Page, Year, loginCodeNormalized: null, pinned: null, CancellationToken.None));
    }

    [Theory]
    [InlineData(" demo-a ", true, "DEMO-A")]
    [InlineData("DEMO-12", true, "DEMO-12")]
    [InlineData("demo-١٢", true, "DEMO-12")]
    [InlineData("bad code!", false, "")]
    [InlineData("", false, "")]
    [InlineData("DEMO--A", false, "")]
    public void TryParseLoginCodeAcceptsExactlyOneNormalizedValue(string raw, bool expected, string normalized)
    {
        var context = new DefaultHttpContext();
        if (raw.Length > 0)
        {
            context.Request.Headers[Pencil2.Contracts.Pencil2HttpHeaders.SchoolCode] = raw;
        }

        Assert.Equal(expected, TenantOfficeWatchPin.TryParseLoginCode(context.Request.Headers, out string actual));
        Assert.Equal(normalized, actual);
    }

    [Fact]
    public void TryParseLoginCodeRejectsDuplicateAndCommaJoinedValues()
    {
        var duplicates = new DefaultHttpContext();
        duplicates.Request.Headers.Append(Pencil2.Contracts.Pencil2HttpHeaders.SchoolCode, "DEMO-A");
        duplicates.Request.Headers.Append(Pencil2.Contracts.Pencil2HttpHeaders.SchoolCode, "DEMO-B");
        Assert.False(TenantOfficeWatchPin.TryParseLoginCode(duplicates.Request.Headers, out _));

        var commaJoined = new DefaultHttpContext();
        commaJoined.Request.Headers[Pencil2.Contracts.Pencil2HttpHeaders.SchoolCode] = "DEMO-A, DEMO-B";
        Assert.False(TenantOfficeWatchPin.TryParseLoginCode(commaJoined.Request.Headers, out _));
    }

    [Fact]
    public async Task TenantSyncFilterRequiresHeaderOnlyInTenantMode()
    {
        // Single mode: no TenantRouter registered, connection proceeds untouched.
        var singleProvider = new ServiceCollection().BuildServiceProvider();
        var singleFilter = new TenantOfficeSyncFilter(singleProvider);
        bool nextCalled = false;
        await singleFilter.OnConnectedAsync(
            LifetimeContext(new DefaultHttpContext()),
            _ =>
            {
                nextCalled = true;
                return Task.CompletedTask;
            });
        Assert.True(nextCalled);

        // Tenant mode: missing header aborts before the hub, valid header is pinned into items.
        var tenantServices = new ServiceCollection();
        tenantServices.AddSingleton(new TenantRouter(
            NpgsqlDataSource.Create("Host=localhost;Database=pencil2_registry_synthetic;Username=router"),
            new StubCredentials()));
        using var tenantProvider = tenantServices.BuildServiceProvider();
        var tenantFilter = new TenantOfficeSyncFilter(tenantProvider);

        bool deniedNextCalled = false;
        await Assert.ThrowsAsync<HubException>(() => tenantFilter.OnConnectedAsync(
            LifetimeContext(new DefaultHttpContext()),
            _ =>
            {
                deniedNextCalled = true;
                return Task.CompletedTask;
            }));
        Assert.False(deniedNextCalled);

        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers[Pencil2.Contracts.Pencil2HttpHeaders.SchoolCode] = " demo-a ";
        HubLifetimeContext lifetime = LifetimeContext(httpContext);
        bool acceptedNextCalled = false;
        await tenantFilter.OnConnectedAsync(
            lifetime,
            _ =>
            {
                acceptedNextCalled = true;
                return Task.CompletedTask;
            });
        Assert.True(acceptedNextCalled);
        Assert.Equal("DEMO-A", lifetime.Context.Items[TenantOfficeWatchPin.LoginCodeItemKey]);
    }

    [Fact]
    public void HubActivatesWithAndWithoutTenantServices()
    {
        // Single mode: no TenantRouter/TenantOperationScope registered, the hub
        // must still activate (preserved single-school behavior).
        var singleServices = new ServiceCollection();
        singleServices.AddSingleton<IOpaqueSessionStore>(new FakeSessionStore(new TenantOperationScope()));
        singleServices.AddSingleton<IDbContextFactory<Pencil2DbContext>>(new ExplodingContextFactory());
        singleServices.AddTransient<OfficeRevisionReader>();
        using (var singleProvider = singleServices.BuildServiceProvider())
        {
            OfficeRealtimeHub hub = ActivatorUtilities.CreateInstance<OfficeRealtimeHub>(singleProvider);
            Assert.NotNull(hub);
        }

        // Tenant mode: both optional services registered, activation picks them up.
        var tenantServices = new ServiceCollection();
        tenantServices.AddSingleton<IOpaqueSessionStore>(new FakeSessionStore(new TenantOperationScope()));
        tenantServices.AddSingleton<IDbContextFactory<Pencil2DbContext>>(new ExplodingContextFactory());
        tenantServices.AddTransient<OfficeRevisionReader>();
        tenantServices.AddSingleton(new TenantRouter(
            NpgsqlDataSource.Create("Host=localhost;Database=pencil2_registry_synthetic;Username=router"),
            new StubCredentials()));
        tenantServices.AddSingleton<TenantOperationScope>();
        using var tenantProvider = tenantServices.BuildServiceProvider();
        OfficeRealtimeHub tenantHub = ActivatorUtilities.CreateInstance<OfficeRealtimeHub>(tenantProvider);
        Assert.NotNull(tenantHub);
    }

    [Fact]
    public void AddTenantSyncRegistersFilterAndRevisionReaderWithoutRegisteringTenantRouting()
    {
        var services = new ServiceCollection();
        services.AddTenantSync();
        using var provider = services.BuildServiceProvider();

        Assert.Contains(services, descriptor => descriptor.ServiceType == typeof(OfficeRevisionReader));
        Assert.Null(provider.GetService<TenantRouter>());
        HubOptions<OfficeRealtimeHub> options = provider.GetRequiredService<IOptions<HubOptions<OfficeRealtimeHub>>>().Value;
        Assert.NotNull(options);
        Assert.NotNull(provider.GetService<TenantOfficeSyncFilter>());
    }

    private static HubLifetimeContext LifetimeContext(HttpContext httpContext)
    {
        var features = new FeatureCollection
        {
            [typeof(IHttpContextFeature)] = new HttpFeature { HttpContext = httpContext },
        };
        return new HubLifetimeContext(new FakeCallerContext(features), httpContext.RequestServices!, new TestHub());
    }

    private sealed class TestHub : Hub;
    private sealed class HttpFeature : IHttpContextFeature
    {
        public HttpContext? HttpContext { get; set; }
    }

    private static TenantDestination Destination(Guid tenantId, string databaseName, long accessGeneration) =>
        new(
            tenantId,
            "synthetic",
            databaseName,
            accessGeneration,
            Revision: 1,
            CredentialVersion: 1,
            NpgsqlDataSource.Create(FormattableString.Invariant(
                $"Host=localhost;Database={databaseName};Username=synthetic")) );

    private static OfficeWatchGate TenantGate(
        TenantOperationScope scope,
        FakeSessionStore store,
        FakeRouter router,
        out Func<int> revisionReads)
    {
        int reads = 0;
        revisionReads = () => Volatile.Read(ref reads);
        return new OfficeWatchGate(
            store,
            new ExplodingContextFactory(),
            new OfficeRevisionReader(new ExplodingContextFactory()),
            router,
            scope,
            new FakeLiveAuthorization(_ => true),
            revisionReader: (_, _, _, _) =>
            {
                Interlocked.Increment(ref reads);
                // The revision is read inside the entered tenant scope, so it can
                // only ever fingerprint the pinned tenant's database (T15/T24).
                Guid tenantId = scope.RequireCurrent().TenantId;
                return Task.FromResult("rev-" + tenantId.ToString("N")[..8]);
            });
    }

    private sealed class FakeRouter : ITenantOfficeWatchRouter
    {
        internal Func<string, TenantDestination> ByLoginCode { get; set; } =
            _ => throw new InvalidOperationException("No login-code route configured.");
        internal Func<Guid, TenantDestination> ByTenantId { get; set; } =
            _ => throw new InvalidOperationException("No tenant route configured.");
        internal int LoginCalls;
        internal int TenantCalls;
        internal Func<CancellationToken, Task<TenantDestination>>? PendingLookup { get; init; }

        public Task<TenantDestination> ResolveAsync(string loginCode, CancellationToken ct = default)
        {
            Interlocked.Increment(ref LoginCalls);
            return Task.FromResult(ByLoginCode(loginCode));
        }

        public Task<TenantDestination> ResolveAsync(Guid tenantId, CancellationToken ct = default)
        {
            Interlocked.Increment(ref TenantCalls);
            return PendingLookup?.Invoke(ct) ?? Task.FromResult(ByTenantId(tenantId));
        }
    }

    private sealed class FakeSessionStore(TenantOperationScope scope) : IOpaqueSessionStore
    {
        private readonly Dictionary<(Guid Tenant, string Token), OpaqueSessionRecord> _sessions = [];

        internal void Register(Guid tenantId, string token)
        {
            var now = DateTimeOffset.UtcNow;
            _sessions[(tenantId, token)] = new OpaqueSessionRecord(
                "hash-" + token,
                UserId: 1,
                UserName: "directeur",
                Email: null,
                Role: "directeur",
                AllowedCycles: [Cycle],
                LoginGeneration: 0,
                CreatedAtUtc: now,
                AbsoluteExpiresAtUtc: now.AddHours(8),
                SlidingExpiresAtUtc: now.AddHours(8));
        }

        public Task<OpaqueSessionRecord?> ValidateWithoutTouchAsync(string rawToken, CancellationToken ct = default) =>
            Task.FromResult(Find(rawToken));

        public Task<OpaqueSessionRecord?> ValidateAndTouchAsync(string rawToken, CancellationToken ct = default) =>
            Task.FromResult(Find(rawToken));

        public Task<(string RawToken, OpaqueSessionRecord Session)> CreateAsync(
            long userId, string userName, string? email, string role, IReadOnlyList<string> allowedCycles, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task RevokeAsync(string rawToken, CancellationToken ct = default) => throw new NotSupportedException();

        public Task RevokeAllForUserAsync(long userId, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<(string RawToken, OpaqueSessionRecord Session)> ReplaceAllAsync(
            long userId, string userName, string? email, string role, IReadOnlyList<string> allowedCycles, CancellationToken ct = default) =>
            throw new NotSupportedException();

        private OpaqueSessionRecord? Find(string token)
        {
            Guid tenantId;
            try
            {
                tenantId = scope.RequireCurrent().TenantId;
            }
            catch (InvalidOperationException)
            {
                tenantId = Guid.Empty;
            }

            return _sessions.TryGetValue((tenantId, token), out OpaqueSessionRecord? session) ? session : null;
        }
    }

    private sealed class FakeLiveAuthorization(Func<OpaqueSessionRecord, bool> decide) : IOfficeWatchLiveAuthorization
    {
        public Task<bool> IsLiveAsync(OpaqueSessionRecord session, string cycle, string page, CancellationToken ct) =>
            Task.FromResult(decide(session));
    }

    private sealed class ExplodingContextFactory : IDbContextFactory<Pencil2DbContext>
    {
        public Pencil2DbContext CreateDbContext() =>
            throw new InvalidOperationException("The synthetic gate must not touch a real context factory.");

        public Task<Pencil2DbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromException<Pencil2DbContext>(new InvalidOperationException("The synthetic gate must not touch a real context factory."));
    }

    private sealed class StubCredentials : ITenantCredentialResolver
    {
        public Task<string> ResolveAsync(string clusterId, string credentialRef, long credentialVersion, CancellationToken ct) =>
            throw new NotSupportedException("The filter check must not resolve credentials.");
    }

    private sealed class FakeCallerContext(IFeatureCollection features) : HubCallerContext
    {
        public override string ConnectionId => "synthetic-connection";

        public override string? UserIdentifier => null;

        public override System.Security.Claims.ClaimsPrincipal? User => null;
        public override CancellationToken ConnectionAborted => CancellationToken.None;
        public override IDictionary<object, object?> Items { get; } = new Dictionary<object, object?>();

        public override IFeatureCollection Features { get; } = features;

        public override void Abort()
        {
        }
    }
}
