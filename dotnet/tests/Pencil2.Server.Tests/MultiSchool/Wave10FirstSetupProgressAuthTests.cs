using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using NpgsqlTypes;
using Pencil2.Contracts;
using Pencil2.Domain.Identity;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Auth;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Persistence;
using Pencil2.Server.Security;
using Pencil2.Server.Tenancy.Invitations;
using Pencil2.Server.Tenancy.Routing;
using Xunit;

namespace Pencil2.Server.Tests.MultiSchool;

/// <summary>
/// Wave-10 live tests for the two first-setup progress auth tiers on
/// PostgreSQL 19 (SCRAM loopback lab, synthetic DEMO-A/DEMO-B only): the
/// activation-proof tier before first sign-in and — only when
/// <c>FirstSetupProgress:SessionBindingEnabled</c> is explicitly true — the
/// strict bound-session tier after sign-in (same tenant, same enabled
/// directeur account, no fallback to the activation proof when a presented
/// token is rejected). Sessions are real <see cref="DbOpaqueSessionStore"/>
/// rows issued inside real <see cref="TenantOperationScope"/> operations;
/// the production <see cref="OpaqueSessionFirstSetupProgressAuthorizer"/>
/// validates them through a per-destination session-store adapter (the
/// composition seam documented on that authorizer). With the switch absent
/// (default) the wave-9 behaviour is asserted literally, including the
/// legacy registered-authorizer session tier. No test here treats a non-500
/// or a bare non-403 as success: every expectation pins the exact status,
/// the exact error code where one exists, and the stored-row state.
/// </summary>
public sealed class Wave10FirstSetupProgressAuthTests
{
    private const string PasswordSentinel = "Wave10SyntheticPasswordA1!";
    private const string ActivationOpA = "w10-op-activate-a";
    private const string ActivationOpB = "w10-op-activate-b";
    private const string ProgressPath = "/api/v1/auth/invitations/first-setup/progress";
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);
    private static readonly DateTimeOffset T0 = new(2026, 12, 14, 8, 0, 0, TimeSpan.Zero);

    [MultiSchoolPostgreSqlFact]
    public async Task BindingEnabledWithoutTokenKeepsActivationTierBeforeFirstSignIn()
    {
        await using Scenario scenario = await Scenario.CreateAsync(
            sessionBindingEnabled: true, registerSessionStore: true);
        await scenario.ActivateSchoolAsync("DEMO-A", ActivationOpA);

        FirstSetupProgressWire wire = scenario.Wire(
            "DEMO-A", "DocumentIdentity", ["VerifyAndActivate"], [ActivationOpA]);
        HttpResponseMessage put = await scenario.PutProgressAsync("DEMO-A", wire);
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        Assert.Equal("\"v1\"", put.Headers.ETag?.Tag);

        (HttpStatusCode status, FirstSetupProgressWire? got, _) =
            await scenario.GetWireAsync("DEMO-A", scenario.TenantA);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("DocumentIdentity", got!.CurrentStep);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task BindingEnabledValidBoundSessionSucceedsWithoutActivationPayloadProof()
    {
        await using Scenario scenario = await Scenario.CreateAsync(
            sessionBindingEnabled: true, registerSessionStore: true);
        await scenario.ActivateSchoolAsync("DEMO-A", ActivationOpA);
        UserAccount directeur = Assert.Single(await Scenario.UsersAsync(scenario.FactoryA));
        string token = await scenario.IssueSessionAsync("DEMO-A", directeur);

        // No activation operation id in the payload: the activation tier
        // would forbid this write, the bound session tier allows it.
        FirstSetupProgressWire wire = scenario.Wire(
            "DEMO-A", "DocumentIdentity", ["VerifyAndActivate"], ["w10-op-session-only"]);
        HttpResponseMessage put = await scenario.PutProgressAsync("DEMO-A", wire, sessionToken: token);
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        Assert.Equal("\"v1\"", put.Headers.ETag?.Tag);
        Assert.DoesNotContain(token, await put.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        (HttpStatusCode status, FirstSetupProgressWire? got, string? etag) =
            await scenario.GetWireAsync("DEMO-A", scenario.TenantA, sessionToken: token);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("\"v1\"", etag);
        Assert.Equal("DocumentIdentity", got!.CurrentStep);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task BindingEnabledOtherSchoolSessionIsForbiddenWithoutActivationFallback()
    {
        await using Scenario scenario = await Scenario.CreateAsync(
            sessionBindingEnabled: true, registerSessionStore: true);
        await scenario.ActivateSchoolAsync("DEMO-A", ActivationOpA);
        await scenario.ActivateSchoolAsync("DEMO-B", ActivationOpB);

        HttpResponseMessage seed = await scenario.PutProgressAsync("DEMO-A", scenario.Wire(
            "DEMO-A", "DocumentIdentity", ["VerifyAndActivate"], [ActivationOpA],
            schoolName: "Progress School A"));
        Assert.Equal(HttpStatusCode.OK, seed.StatusCode);

        UserAccount directeurB = Assert.Single(await Scenario.UsersAsync(scenario.FactoryB));
        string foreignToken = await scenario.IssueSessionAsync("DEMO-B", directeurB);

        // B's session presented for A, even with a payload carrying A's valid
        // activation proof: strict tier, no fallback, stored row stands.
        HttpResponseMessage put = await scenario.PutProgressAsync(
            "DEMO-A",
            scenario.Wire("DEMO-A", "Team", ["VerifyAndActivate"], [ActivationOpA],
                schoolName: "Foreign Overwrite"),
            sessionToken: foreignToken);
        Assert.Equal(HttpStatusCode.Forbidden, put.StatusCode);
        Assert.Equal(FirstSetupProgressErrorCodes.Forbidden, (await ReadErrorAsync(put)).Code);

        HttpResponseMessage get = await scenario.GetProgressAsync(
            "DEMO-A", scenario.TenantA, sessionToken: foreignToken);
        Assert.Equal(HttpStatusCode.Forbidden, get.StatusCode);

        (_, FirstSetupProgressWire? got, string? etag) =
            await scenario.GetWireAsync("DEMO-A", scenario.TenantA);
        Assert.Equal("\"v1\"", etag);
        Assert.Equal("Progress School A", got!.DocumentSchoolName);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task BindingEnabledOtherAccountSessionInSameSchoolIsForbidden()
    {
        await using Scenario scenario = await Scenario.CreateAsync(
            sessionBindingEnabled: true, registerSessionStore: true);
        await scenario.ActivateSchoolAsync("DEMO-A", ActivationOpA);
        UserAccount censeur = await scenario.AddUserAsync("DEMO-A", "censeur-w10", "censeur");
        string token = await scenario.IssueSessionAsync("DEMO-A", censeur);

        HttpResponseMessage put = await scenario.PutProgressAsync(
            "DEMO-A",
            scenario.Wire("DEMO-A", "DocumentIdentity", ["VerifyAndActivate"], [ActivationOpA]),
            sessionToken: token);
        Assert.Equal(HttpStatusCode.Forbidden, put.StatusCode);
        Assert.Equal(FirstSetupProgressErrorCodes.Forbidden, (await ReadErrorAsync(put)).Code);
        Assert.Equal(0, await Scenario.ProgressSettingsCountAsync(scenario.FactoryA));
    }

    [MultiSchoolPostgreSqlFact]
    public async Task BindingEnabledRevokedSessionIsForbiddenWithoutActivationFallback()
    {
        await using Scenario scenario = await Scenario.CreateAsync(
            sessionBindingEnabled: true, registerSessionStore: true);
        await scenario.ActivateSchoolAsync("DEMO-A", ActivationOpA);
        UserAccount directeur = Assert.Single(await Scenario.UsersAsync(scenario.FactoryA));
        string token = await scenario.IssueSessionAsync("DEMO-A", directeur);
        await scenario.RevokeSessionAsync("DEMO-A", token);

        HttpResponseMessage put = await scenario.PutProgressAsync(
            "DEMO-A",
            scenario.Wire("DEMO-A", "DocumentIdentity", ["VerifyAndActivate"], [ActivationOpA]),
            sessionToken: token);
        Assert.Equal(HttpStatusCode.Forbidden, put.StatusCode);
        Assert.Equal(FirstSetupProgressErrorCodes.Forbidden, (await ReadErrorAsync(put)).Code);
        Assert.Equal(0, await Scenario.ProgressSettingsCountAsync(scenario.FactoryA));

        // Strict tier authorizes before the stored-row read: revoked token
        // is 403 even though no progress exists (never a bare 404-as-ok).
        HttpResponseMessage get = await scenario.GetProgressAsync(
            "DEMO-A", scenario.TenantA, sessionToken: token);
        Assert.Equal(HttpStatusCode.Forbidden, get.StatusCode);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task BindingEnabledExpiredSessionIsForbiddenWithoutActivationFallback()
    {
        await using Scenario scenario = await Scenario.CreateAsync(
            sessionBindingEnabled: true, registerSessionStore: true);
        await scenario.ActivateSchoolAsync("DEMO-A", ActivationOpA);
        UserAccount directeur = Assert.Single(await Scenario.UsersAsync(scenario.FactoryA));
        string token = await scenario.IssueSessionAsync("DEMO-A", directeur);

        // Issued at T0 with the default 60-minute sliding window: at T0+61m
        // the production session store itself reports it expired.
        scenario.SessionClock.Now = T0.AddMinutes(61);

        HttpResponseMessage put = await scenario.PutProgressAsync(
            "DEMO-A",
            scenario.Wire("DEMO-A", "DocumentIdentity", ["VerifyAndActivate"], [ActivationOpA]),
            sessionToken: token);
        Assert.Equal(HttpStatusCode.Forbidden, put.StatusCode);
        Assert.Equal(FirstSetupProgressErrorCodes.Forbidden, (await ReadErrorAsync(put)).Code);
        Assert.Equal(0, await Scenario.ProgressSettingsCountAsync(scenario.FactoryA));
    }

    [MultiSchoolPostgreSqlFact]
    public async Task BindingEnabledTokenWithoutAnySessionAuthorizerFailsClosed()
    {
        // Binding on, but the host registered neither an authorizer nor a
        // session store: a presented token can never fall back to the
        // activation proof.
        await using Scenario scenario = await Scenario.CreateAsync(
            sessionBindingEnabled: true, registerSessionStore: false);
        await scenario.ActivateSchoolAsync("DEMO-A", ActivationOpA);

        HttpResponseMessage put = await scenario.PutProgressAsync(
            "DEMO-A",
            scenario.Wire("DEMO-A", "DocumentIdentity", ["VerifyAndActivate"], [ActivationOpA]),
            sessionToken: "synthetic-unverifiable-token");
        Assert.Equal(HttpStatusCode.Forbidden, put.StatusCode);
        Assert.Equal(0, await Scenario.ProgressSettingsCountAsync(scenario.FactoryA));

        HttpResponseMessage allowed = await scenario.PutProgressAsync(
            "DEMO-A",
            scenario.Wire("DEMO-A", "DocumentIdentity", ["VerifyAndActivate"], [ActivationOpA]));
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task BindingDisabledIsWave9LiterallyEvenWhenSessionStoreIsRegistered()
    {
        // Switch absent/false: a registered session store alone changes
        // nothing — no authorizer is composed, tokens are ignored, and the
        // activation tier governs every call exactly as in wave 9.
        await using Scenario scenario = await Scenario.CreateAsync(
            sessionBindingEnabled: false, registerSessionStore: true);
        await scenario.ActivateSchoolAsync("DEMO-A", ActivationOpA);

        HttpResponseMessage withGarbageToken = await scenario.PutProgressAsync(
            "DEMO-A",
            scenario.Wire("DEMO-A", "DocumentIdentity", ["VerifyAndActivate"], [ActivationOpA]),
            sessionToken: "synthetic-garbage-token");
        Assert.Equal(HttpStatusCode.OK, withGarbageToken.StatusCode);

        HttpResponseMessage unproven = await scenario.PutProgressAsync(
            "DEMO-A",
            scenario.Wire("DEMO-A", "Team", ["VerifyAndActivate"], ["w10-op-no-proof"]),
            sessionToken: "synthetic-garbage-token");
        Assert.Equal(HttpStatusCode.Forbidden, unproven.StatusCode);

        (_, FirstSetupProgressWire? got, string? etag) =
            await scenario.GetWireAsync("DEMO-A", scenario.TenantA);
        Assert.Equal("\"v1\"", etag);
        Assert.Equal("DocumentIdentity", got!.CurrentStep);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task BindingDisabledKeepsLegacyRegisteredAuthorizerSessionTier()
    {
        // Wave-9 legacy tier: switch off + host-registered authorizer =
        // session required for every call, activation proof replaced, and a
        // principal without tenant binding still accepted (literal legacy).
        await using Scenario scenario = await Scenario.CreateAsync(
            sessionBindingEnabled: false, registerSessionStore: false,
            legacyAuthorizer: new LegacySentinelAuthorizer());
        await scenario.ActivateSchoolAsync("DEMO-A", ActivationOpA);

        HttpResponseMessage allowed = await scenario.PutProgressAsync(
            "DEMO-A",
            scenario.Wire("DEMO-A", "DocumentIdentity", ["VerifyAndActivate"], ["w10-op-no-proof"]),
            sessionToken: LegacySentinelAuthorizer.Sentinel);
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);

        HttpResponseMessage tokenless = await scenario.PutProgressAsync(
            "DEMO-A",
            scenario.Wire("DEMO-A", "Team", ["VerifyAndActivate"], [ActivationOpA]));
        Assert.Equal(HttpStatusCode.Forbidden, tokenless.StatusCode);

        (_, FirstSetupProgressWire? got, string? etag) =
            await scenario.GetWireAsync("DEMO-A", scenario.TenantA, sessionToken: LegacySentinelAuthorizer.Sentinel);
        Assert.Equal("\"v1\"", etag);
        Assert.Equal("DocumentIdentity", got!.CurrentStep);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task BindingEnabledStaleAndConcurrentPutsYieldOneWinnerAndOneConflictNever500()
    {
        await using Scenario scenario = await Scenario.CreateAsync(
            sessionBindingEnabled: true, registerSessionStore: true);
        await scenario.ActivateSchoolAsync("DEMO-A", ActivationOpA);
        UserAccount directeur = Assert.Single(await Scenario.UsersAsync(scenario.FactoryA));
        string token = await scenario.IssueSessionAsync("DEMO-A", directeur);

        HttpResponseMessage seed = await scenario.PutProgressAsync(
            "DEMO-A",
            scenario.Wire("DEMO-A", "DocumentIdentity", ["VerifyAndActivate"], [ActivationOpA]),
            sessionToken: token);
        Assert.Equal(HttpStatusCode.OK, seed.StatusCode);

        // Sequential stale expectation: exact 409 + conflict code, row stands.
        HttpResponseMessage stale = await scenario.PutProgressAsync(
            "DEMO-A",
            scenario.Wire("DEMO-A", "Team", ["VerifyAndActivate"], [ActivationOpA],
                schoolName: "Stale Writer"),
            ifMatch: "\"v0\"", sessionToken: token);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal(FirstSetupProgressErrorCodes.ProgressConflict, (await ReadErrorAsync(stale)).Code);

        // Two concurrent writers on the same expectation: exactly one wins
        // (200), the other conflicts (409) — never 500, never two winners.
        static async Task<(HttpStatusCode Status, string? Code, string Name)> RaceAsync(
            Scenario s, string name, string token, string ifMatch)
        {
            HttpResponseMessage response = await s.PutProgressAsync(
                "DEMO-A",
                s.Wire("DEMO-A", "Team", ["VerifyAndActivate"], [ActivationOpA], schoolName: name),
                ifMatch: ifMatch, sessionToken: token);
            string? code = response.StatusCode == HttpStatusCode.Conflict
                ? (await ReadErrorAsync(response)).Code
                : null;
            return (response.StatusCode, code, name);
        }

        // Sequential pair on the same expectation: first wins (v2), second
        // conflicts — the baseline the concurrent pair below must also meet.
        (HttpStatusCode Status, string? Code, string Name)[] sequential =
        [
            await RaceAsync(scenario, "Sequential Writer One", token, "\"v1\""),
            await RaceAsync(scenario, "Sequential Writer Two", token, "\"v1\""),
        ];
        Assert.Equal(1, sequential.Count(r => r.Status == HttpStatusCode.OK));
        Assert.Equal(1, sequential.Count(r => r.Status == HttpStatusCode.Conflict));

        // The true concurrent pair against the now-current expectation (v2):
        // exactly one winner (v3), exactly one conflict, never 500.
        Task<(HttpStatusCode Status, string? Code, string Name)> first =
            RaceAsync(scenario, "Concurrent Writer One", token, "\"v2\"");
        Task<(HttpStatusCode Status, string? Code, string Name)> second =
            RaceAsync(scenario, "Concurrent Writer Two", token, "\"v2\"");
        (HttpStatusCode Status, string? Code, string Name)[] raced = await Task.WhenAll(first, second);

        Assert.Equal(1, raced.Count(r => r.Status == HttpStatusCode.OK));
        Assert.Equal(1, raced.Count(r => r.Status == HttpStatusCode.Conflict));
        Assert.All(raced, r => Assert.NotEqual(HttpStatusCode.InternalServerError, r.Status));
        Assert.Equal(
            FirstSetupProgressErrorCodes.ProgressConflict,
            Assert.Single(raced, r => r.Status == HttpStatusCode.Conflict).Code);
        string winnerName = Assert.Single(raced, r => r.Status == HttpStatusCode.OK).Name;

        (HttpStatusCode finalStatus, FirstSetupProgressWire? final, string? finalEtag) =
            await scenario.GetWireAsync("DEMO-A", scenario.TenantA, sessionToken: token);
        Assert.Equal(HttpStatusCode.OK, finalStatus);
        Assert.Equal("\"v3\"", finalEtag);
        Assert.Equal(winnerName, final!.DocumentSchoolName);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task MalformedTenantIdIs400BeforeAnyProgressRowExists()
    {
        await using Scenario scenario = await Scenario.CreateAsync(
            sessionBindingEnabled: true, registerSessionStore: true);
        await scenario.ActivateSchoolAsync("DEMO-A", ActivationOpA);

        using HttpRequestMessage request = new(
            HttpMethod.Get, $"{ProgressPath}?tenantId=not-a-guid");
        request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.SchoolCode, "DEMO-A");
        request.Headers.TryAddWithoutValidation(
            Pencil2HttpHeaders.SessionToken, "synthetic-any-token");
        using HttpResponseMessage response =
            await scenario.App.GetTestServer().CreateClient().SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(FirstSetupProgressErrorCodes.InvalidProgress, (await ReadErrorAsync(response)).Code);
        Assert.Equal(0, await Scenario.ProgressSettingsCountAsync(scenario.FactoryA));
    }

    // D08 residue characterization (no decision taken): the by-code probe
    // distinction from wave 9 is unchanged in bound-session mode — an empty
    // school answers 404 (even with no activation at all) while an existing
    // row whose activation proof was revoked answers 403 to a token-less
    // caller. Whoever knows a login code can still tell those apart; the
    // masking decision (and any uniform-response contract) stays with D08.
    [MultiSchoolPostgreSqlFact]
    public async Task ByCodeProbe404Versus403DistinctionRemainsUnchangedUnderBinding()
    {
        await using Scenario scenario = await Scenario.CreateAsync(
            sessionBindingEnabled: true, registerSessionStore: true);

        HttpResponseMessage empty = await scenario.GetProgressByCodeAsync("DEMO-B");
        Assert.Equal(HttpStatusCode.NotFound, empty.StatusCode);
        Assert.Equal(FirstSetupProgressErrorCodes.NotFound, (await ReadErrorAsync(empty)).Code);

        await scenario.ActivateSchoolAsync("DEMO-A", ActivationOpA);
        HttpResponseMessage seeded = await scenario.PutProgressAsync("DEMO-A", scenario.Wire(
            "DEMO-A", "DocumentIdentity", ["VerifyAndActivate"], [ActivationOpA]));
        Assert.Equal(HttpStatusCode.OK, seeded.StatusCode);

        await Scenario.DisableDirecteurAsync(scenario.FactoryA);
        HttpResponseMessage guarded = await scenario.GetProgressByCodeAsync("DEMO-A");
        Assert.Equal(HttpStatusCode.Forbidden, guarded.StatusCode);
        Assert.Equal(FirstSetupProgressErrorCodes.Forbidden, (await ReadErrorAsync(guarded)).Code);
    }

    private static async Task<ApiErrorResponse> ReadErrorAsync(HttpResponseMessage response) =>
        JsonSerializer.Deserialize<ApiErrorResponse>(
            await response.Content.ReadAsStringAsync(), WebJson)!;

    /// <summary>Wave-9 legacy fake: approves one sentinel token with a tenant-less principal.</summary>
    private sealed class LegacySentinelAuthorizer : IFirstSetupProgressAuthorizer
    {
        public const string Sentinel = "synthetic-legacy-session-token";

        public async Task<FirstSetupProgressPrincipal?> AuthorizeAsync(
            FirstSetupProgressAuthorizationContext context, CancellationToken ct)
        {
            if (!string.Equals(context.SessionToken, Sentinel, StringComparison.Ordinal))
            {
                return null;
            }

            await using Pencil2DbContext db =
                await context.Destination.SchoolFactory.CreateDbContextAsync(ct);
            UserAccount? directeur = await db.Users.AsNoTracking()
                .FirstOrDefaultAsync(u => !u.Disabled, ct);
            return directeur is null
                ? null
                : new FirstSetupProgressPrincipal(directeur.Id, directeur.Name, directeur.Role);
        }
    }

    private sealed class MutableClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class FakeCredentialResolver(IReadOnlyDictionary<string, string> byReference)
        : ITenantCredentialResolver
    {
        public Task<string> ResolveAsync(
            string clusterId, string credentialRef, long credentialVersion, CancellationToken ct) =>
            byReference.TryGetValue(credentialRef, out string? cs)
                ? Task.FromResult(cs)
                : throw new InvalidOperationException("Unknown synthetic credential reference.");
    }

    /// <summary>
    /// Test composition seam for the production authorizer: validates a token
    /// against each destination's real <see cref="DbOpaqueSessionStore"/>
    /// inside a real entered <see cref="TenantOperationScope"/> (the store
    /// under test is the production one; only the per-destination factory
    /// binding, which the coordinator must compose for the progress endpoint,
    /// is supplied here). A token valid in exactly one school returns that
    /// school's record — tenant binding is then enforced by
    /// <see cref="OpaqueSessionFirstSetupProgressAuthorizer"/> itself.
    /// </summary>
    private sealed class PerDestinationSessionStore(Scenario scenario) : IOpaqueSessionStore
    {
        public Task<(string RawToken, OpaqueSessionRecord Session)> CreateAsync(
            long userId, string userName, string? email, string role,
            IReadOnlyList<string> allowedCycles, CancellationToken ct = default) =>
            scenario.InTenantScopeAsync(scenario.TenantA, Scenario.SessionIssueClock(),
                store => store.CreateAsync(userId, userName, email, role, allowedCycles, ct), ct);

        public async Task<OpaqueSessionRecord?> ValidateAndTouchAsync(
            string rawToken, CancellationToken ct = default)
        {
            foreach (Guid tenantId in new[] { scenario.TenantA, scenario.TenantB })
            {
                OpaqueSessionRecord? session = await scenario.InTenantScopeAsync(
                    tenantId, scenario.SessionClock,
                    store => store.ValidateAndTouchAsync(rawToken, ct), ct).ConfigureAwait(false);
                if (session is not null)
                {
                    return session;
                }
            }

            return null;
        }

        public async Task<OpaqueSessionRecord?> ValidateWithoutTouchAsync(
            string rawToken, CancellationToken ct = default)
        {
            foreach (Guid tenantId in new[] { scenario.TenantA, scenario.TenantB })
            {
                OpaqueSessionRecord? session = await scenario.InTenantScopeAsync(
                    tenantId, scenario.SessionClock,
                    store => store.ValidateWithoutTouchAsync(rawToken, ct), ct).ConfigureAwait(false);
                if (session is not null)
                {
                    return session;
                }
            }

            return null;
        }

        public async Task RevokeAsync(string rawToken, CancellationToken ct = default)
        {
            foreach (Guid tenantId in new[] { scenario.TenantA, scenario.TenantB })
            {
                await scenario.InTenantScopeAsync(
                    tenantId, scenario.SessionClock,
                    async store => { await store.RevokeAsync(rawToken, ct).ConfigureAwait(false); return true; },
                    ct).ConfigureAwait(false);
            }
        }

        public async Task RevokeAllForUserAsync(long userId, CancellationToken ct = default)
        {
            foreach (Guid tenantId in new[] { scenario.TenantA, scenario.TenantB })
            {
                await scenario.InTenantScopeAsync(
                    tenantId, scenario.SessionClock,
                    async store => { await store.RevokeAllForUserAsync(userId, ct).ConfigureAwait(false); return true; },
                    ct).ConfigureAwait(false);
            }
        }

        public Task<(string RawToken, OpaqueSessionRecord Session)> ReplaceAllAsync(
            long userId, string userName, string? email, string role,
            IReadOnlyList<string> allowedCycles, CancellationToken ct = default) =>
            scenario.InTenantScopeAsync(scenario.TenantA, Scenario.SessionIssueClock(),
                store => store.ReplaceAllAsync(userId, userName, email, role, allowedCycles, ct), ct);
    }

    private sealed class Scenario(
        MultiSchoolFixture fixture, WebApplication app, MutableClock clock,
        bool sessionBindingEnabled, bool registerSessionStore,
        IFirstSetupProgressAuthorizer? legacyAuthorizer) : IAsyncDisposable
    {
        private readonly HashSet<Guid> _schemaEnsured = [];
        private readonly object _schemaGate = new();

        public MultiSchoolFixture Fixture { get; } = fixture;

        public WebApplication App { get; private set; } = app;

        public MutableClock Clock { get; } = clock;

        /// <summary>Validation-time clock for issued sessions; advancing it expires them.</summary>
        public MutableClock SessionClock { get; } = new(T0);

        public static MutableClock SessionIssueClock() => new(T0);

        public Pencil2DbContextFactory FactoryA { get; } =
            Pencil2DbContextFactory.CreatePostgreSql(fixture.AdminA);

        public Pencil2DbContextFactory FactoryB { get; } =
            Pencil2DbContextFactory.CreatePostgreSql(fixture.AdminB);

        public Guid TenantA => Fixture.IdA;

        public Guid TenantB => Fixture.IdB;

        public static async Task<Scenario> CreateAsync(
            bool sessionBindingEnabled = false,
            bool registerSessionStore = false,
            IFirstSetupProgressAuthorizer? legacyAuthorizer = null)
        {
            MultiSchoolFixture fixture = await MultiSchoolFixture.CreateAsync();
            try
            {
                await SeedTenantAsync(fixture, fixture.IdA, "DEMO-A", "Demo A School",
                    fixture.SchoolADatabaseName, "w10-ref-a");
                await SeedTenantAsync(fixture, fixture.IdB, "DEMO-B", "Demo B School",
                    fixture.SchoolBDatabaseName, "w10-ref-b");
                await ApplyInvitationsMigrationAsync(fixture.RegistryAdmin);

                var clock = new MutableClock(T0);
                // Single scenario instance: the per-destination session-store
                // adapter registered in the host captures this same instance
                // (and therefore the same SessionClock the tests advance).
                var scenario = new Scenario(
                    fixture, app: null!, clock, sessionBindingEnabled, registerSessionStore, legacyAuthorizer);
                scenario.App = await scenario.CreateHostAsync();
                return scenario;
            }
            catch
            {
                await fixture.DisposeAsync();
                throw;
            }
        }

        public async ValueTask DisposeAsync()
        {
            await App.DisposeAsync();
            await Fixture.DisposeAsync();
        }

        internal async Task<T> InTenantScopeAsync<T>(
            Guid tenantId, TimeProvider clock, Func<DbOpaqueSessionStore, Task<T>> action, CancellationToken ct)
        {
            (string connectionString, string databaseName) = tenantId == TenantA
                ? (Fixture.AdminA, Fixture.SchoolADatabaseName)
                : (Fixture.AdminB, Fixture.SchoolBDatabaseName);
            var scope = new TenantOperationScope();
            // Pooling off keeps every scoped validation on its own physical
            // connection to the intended school database.
            string scopedCs = new NpgsqlConnectionStringBuilder(connectionString) { Pooling = false }.ConnectionString;
            await using NpgsqlDataSource dataSource = NpgsqlDataSource.Create(scopedCs);
            var destination = new TenantDestination(
                tenantId, MultiSchoolFixture.SyntheticClusterId, databaseName,
                AccessGeneration: 1, Revision: 1, CredentialVersion: 1, DataSource: dataSource);
            using (scope.Enter(destination, ct))
            {
                var factory = new TenantServerOperationalDbContextFactory(scope);
                await EnsureOperationalSchemaAsync(factory, tenantId, ct).ConfigureAwait(false);
                var store = new DbOpaqueSessionStore(
                    factory, clock, Options.Create(new ServerOptions()), ambient: null, tenant: scope);
                return await action(store).ConfigureAwait(false);
            }
        }

        private async Task EnsureOperationalSchemaAsync(
            TenantServerOperationalDbContextFactory factory, Guid tenantId, CancellationToken ct)
        {
            lock (_schemaGate)
            {
                if (!_schemaEnsured.Add(tenantId))
                {
                    return;
                }
            }

            await using ServerOperationalDbContext db =
                await factory.CreateDbContextAsync(ct).ConfigureAwait(false);
            await db.EnsureOperationalSchemaAsync(ct).ConfigureAwait(false);
        }

        public async Task<string> IssueSessionAsync(string schoolCode, UserAccount user)
        {
            Guid tenantId = schoolCode == "DEMO-A" ? TenantA : TenantB;
            (string rawToken, _) = await InTenantScopeAsync(
                tenantId, SessionIssueClock(),
                store => store.CreateAsync(
                    user.Id, user.Name, user.Email, user.Role, ["collegial"]),
                CancellationToken.None).ConfigureAwait(false);
            return rawToken;
        }

        public async Task RevokeSessionAsync(string schoolCode, string rawToken)
        {
            Guid tenantId = schoolCode == "DEMO-A" ? TenantA : TenantB;
            await InTenantScopeAsync(
                tenantId, SessionClock,
                async store => { await store.RevokeAsync(rawToken).ConfigureAwait(false); return true; },
                CancellationToken.None).ConfigureAwait(false);
        }

        public async Task<UserAccount> AddUserAsync(string schoolCode, string userName, string role)
        {
            Pencil2DbContextFactory factory = schoolCode == "DEMO-A" ? FactoryA : FactoryB;
            await using Pencil2DbContext db = factory.CreateDbContext();
            var user = new UserAccount
            {
                Name = userName,
                FullName = userName,
                Role = role,
                PasswordHash = "synthetic-hash",
                Disabled = false,
            };
            db.Users.Add(user);
            using (AuditSaveChangesInterceptor.WithReason("wave10-test-add-user"))
            {
                await db.SaveChangesAsync();
            }

            return await db.Users.AsNoTracking().SingleAsync(u => u.Name == userName);
        }

        public FirstSetupProgressWire Wire(
            string loginCode, string currentStep, string[] completed, string[] recorded,
            string schoolName = "Demo School") => new(
            loginCode == "DEMO-A" ? TenantA : TenantB,
            loginCode,
            currentStep,
            completed,
            recorded,
            ImportDeferred: false,
            TeamMembers: [],
            DocumentAcademy: "Academy Synthetic",
            DocumentDirectorate: "Directorate Synthetic",
            DocumentSchoolName: schoolName,
            DocumentCommune: "Commune Synthetic",
            DocumentDirectorName: "Demo Director",
            CurrentSchoolYear: "2026/2027",
            SelectedCycleCodes: ["collegial"],
            UpdatedAtUtc: T0);

        public async Task ActivateSchoolAsync(string schoolCode, string operationId)
        {
            string token = await IssueTokenAsync(schoolCode == "DEMO-A" ? TenantA : TenantB, Clock.Now);
            using HttpRequestMessage request = JsonRequest(
                "/api/v1/auth/invitations/activate",
                new InvitationActivationRequest(
                    token, operationId, "directeur", "Demo Director", null, PasswordSentinel),
                schoolCode);
            using HttpResponseMessage response =
                await App.GetTestServer().CreateClient().SendAsync(request);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        public async Task<HttpResponseMessage> GetProgressAsync(
            string schoolCode, Guid tenantId, string? sessionToken = null)
        {
            using HttpRequestMessage request = ProgressRequest(
                HttpMethod.Get, $"{ProgressPath}?tenantId={tenantId:D}", schoolCode, sessionToken);
            return await App.GetTestServer().CreateClient().SendAsync(request);
        }

        public async Task<HttpResponseMessage> GetProgressByCodeAsync(string schoolCode)
        {
            using HttpRequestMessage request = ProgressRequest(HttpMethod.Get, ProgressPath, schoolCode, null);
            return await App.GetTestServer().CreateClient().SendAsync(request);
        }

        public async Task<(HttpStatusCode Status, FirstSetupProgressWire? Wire, string? ETag)> GetWireAsync(
            string schoolCode, Guid tenantId, string? sessionToken = null)
        {
            using HttpResponseMessage response =
                await GetProgressAsync(schoolCode, tenantId, sessionToken);
            FirstSetupProgressWire? wire = response.IsSuccessStatusCode
                ? JsonSerializer.Deserialize<FirstSetupProgressWire>(
                    await response.Content.ReadAsStringAsync(), WebJson)
                : null;
            return (response.StatusCode, wire, response.Headers.ETag?.Tag);
        }

        public async Task<HttpResponseMessage> PutProgressAsync(
            string schoolCode, FirstSetupProgressWire wire,
            string? ifMatch = null, string? sessionToken = null)
        {
            using HttpRequestMessage request = ProgressRequest(
                HttpMethod.Put, ProgressPath, schoolCode, sessionToken, ifMatch);
            request.Content = JsonContent.Create(wire, options: WebJson);
            return await App.GetTestServer().CreateClient().SendAsync(request);
        }

        public static async Task<List<UserAccount>> UsersAsync(Pencil2DbContextFactory factory)
        {
            await using Pencil2DbContext db = factory.CreateDbContext();
            return await db.Users.AsNoTracking().ToListAsync();
        }

        public static async Task<int> ProgressSettingsCountAsync(Pencil2DbContextFactory factory)
        {
            await using Pencil2DbContext db = factory.CreateDbContext();
            return await db.Settings.AsNoTracking()
                .CountAsync(s => s.Key.StartsWith("first_setup."));
        }

        public static async Task DisableDirecteurAsync(Pencil2DbContextFactory factory)
        {
            await using Pencil2DbContext db = factory.CreateDbContext();
            UserAccount directeur = Assert.Single(await db.Users.ToListAsync());
            directeur.Disabled = true;
            using (AuditSaveChangesInterceptor.WithReason("wave10-test-disable-directeur"))
            {
                await db.SaveChangesAsync();
            }
        }

        private static HttpRequestMessage ProgressRequest(
            HttpMethod method, string path, string schoolCode,
            string? sessionToken = null, string? ifMatch = null)
        {
            var request = new HttpRequestMessage(method, path);
            request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.SchoolCode, schoolCode);
            if (sessionToken is not null)
            {
                request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.SessionToken, sessionToken);
            }

            if (ifMatch is not null)
            {
                request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
            }

            return request;
        }

        private static HttpRequestMessage JsonRequest(string path, object body, string schoolCode)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, path)
            {
                Content = JsonContent.Create(body, options: WebJson),
            };
            request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.SchoolCode, schoolCode);
            return request;
        }

        public async Task<string> IssueTokenAsync(Guid tenantId, DateTimeOffset issuedAtUtc)
        {
            byte[] tokenBytes = RandomNumberGenerator.GetBytes(32);
            string token = EncodeToken(tokenBytes);
            string fingerprint = Convert.ToHexString(SHA256.HashData(tokenBytes)).ToLowerInvariant();
            string loginCode = tenantId == TenantA ? "DEMO-A" : "DEMO-B";
            await using var connection = new NpgsqlConnection(Fixture.RegistryAdmin);
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO registry.invitations (
                    invitation_id, tenant_id, login_code_normalized, school_display_name,
                    delegator_reference, purpose, token_fingerprint_hex, status,
                    issued_at_utc, expires_at_utc)
                VALUES (@id, @tenant, @code, @name, 'wave10-delegator', 'first-director-activation',
                    @fp, 'Issued', @issued, @expires)
                """;
            command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = Guid.NewGuid() });
            command.Parameters.Add(new NpgsqlParameter("tenant", NpgsqlDbType.Uuid) { Value = tenantId });
            command.Parameters.Add(new NpgsqlParameter("code", NpgsqlDbType.Text) { Value = loginCode });
            command.Parameters.Add(new NpgsqlParameter("name", NpgsqlDbType.Text)
            {
                Value = loginCode == "DEMO-A" ? "Demo A School" : "Demo B School",
            });
            command.Parameters.Add(new NpgsqlParameter("fp", NpgsqlDbType.Text) { Value = fingerprint });
            command.Parameters.Add(new NpgsqlParameter("issued", NpgsqlDbType.TimestampTz) { Value = issuedAtUtc });
            command.Parameters.Add(new NpgsqlParameter("expires", NpgsqlDbType.TimestampTz) { Value = issuedAtUtc.AddHours(24) });
            await command.ExecuteNonQueryAsync();
            return token;
        }

        private async Task<WebApplication> CreateHostAsync()
        {
            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseTestServer();
            builder.Logging.ClearProviders();
            builder.Configuration["Server:AuthRateLimitPermitLimit"] = "100000";
            builder.Configuration["Server:AuthRateLimitWindowSeconds"] = "60";
            AuthEndpointProtection.Add(builder);
            if (registerSessionStore)
            {
                // No explicit authorizer: with SessionBindingEnabled the
                // store factory auto-composes the production
                // OpaqueSessionFirstSetupProgressAuthorizer from this
                // session store; with the switch off it stays uncomposed
                // (wave-9 literal behaviour, asserted by a dedicated test).
                builder.Services.AddSingleton<IOpaqueSessionStore>(
                    new PerDestinationSessionStore(this));
            }

            builder.Services.AddInvitationActivationServices(options => options.Enabled = true);
            if (legacyAuthorizer is not null)
            {
                builder.Services.AddSingleton<IFirstSetupProgressAuthorizer>(legacyAuthorizer);
            }

            builder.Services.AddFirstSetupProgressServices(options =>
            {
                options.Enabled = true;
                options.SessionBindingEnabled = sessionBindingEnabled;
            });
            var credentials = new FakeCredentialResolver(
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["w10-ref-a"] = Fixture.AdminA,
                    ["w10-ref-b"] = Fixture.AdminB,
                });
            builder.Services.AddSingleton<ITenantCredentialResolver>(credentials);
            var registrySource = NpgsqlDataSource.Create(WithPoolingOff(Fixture.RegistryAdmin));
            IInvitationTenantDestinationResolver resolver = new LimitedInvitationDestinationResolver(
                registrySource,
                credentials,
                (_, _) => Task.FromResult(true));
            builder.Services.AddSingleton<IInvitationTenantDestinationResolver>(resolver);
            builder.Services.AddSingleton<IInvitationActivationPort>(
                new InvitationActivationPortAdapter(
                    resolver, registrySource, new PasswordHasher(), Clock));
            builder.Services.AddProblemDetails();
            WebApplication app = builder.Build();
            app.UseExceptionHandler();
            app.UseRateLimiter();
            app.MapInvitationEndpoints();
            app.MapFirstSetupProgressEndpoints();
            await app.StartAsync();
            return app;

            static string WithPoolingOff(string connectionString)
            {
                var builder2 = new NpgsqlConnectionStringBuilder(connectionString) { Pooling = false };
                return builder2.ConnectionString;
            }
        }

        private static string EncodeToken(byte[] tokenBytes) =>
            Convert.ToBase64String(tokenBytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        private static async Task SeedTenantAsync(
            MultiSchoolFixture fixture, Guid tenantId, string loginCode,
            string displayName, string databaseName, string credentialRef)
        {
            await using var connection = new NpgsqlConnection(fixture.RegistryAdmin);
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO registry.tenants (
                    tenant_id, login_code_normalized, tenant_kind, display_name,
                    status, cluster_id, database_name, credential_ref, credential_version)
                VALUES (@tenant_id, @login_code, 'Demo', @display_name,
                    'AwaitingActivation', @cluster, @database_name, @ref, 1)
                """;
            command.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });
            command.Parameters.Add(new NpgsqlParameter("login_code", NpgsqlDbType.Text) { Value = loginCode });
            command.Parameters.Add(new NpgsqlParameter("display_name", NpgsqlDbType.Text) { Value = displayName });
            command.Parameters.Add(new NpgsqlParameter("cluster", NpgsqlDbType.Text)
            {
                Value = MultiSchoolFixture.SyntheticClusterId,
            });
            command.Parameters.Add(new NpgsqlParameter("database_name", NpgsqlDbType.Text) { Value = databaseName });
            command.Parameters.Add(new NpgsqlParameter("ref", NpgsqlDbType.Text) { Value = credentialRef });
            await command.ExecuteNonQueryAsync();
        }

        private static async Task ApplyInvitationsMigrationAsync(string registryAdmin)
        {
            string sql = File.ReadAllText(FindInvitationsMigration());
            await using var connection = new NpgsqlConnection(registryAdmin);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }

        private static string FindInvitationsMigration()
        {
            string? overridePath = Environment.GetEnvironmentVariable("PENCIL2_INVITATIONS_MIGRATION_SQL");
            if (!string.IsNullOrWhiteSpace(overridePath) && File.Exists(overridePath))
            {
                return overridePath;
            }

            foreach (string start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
            {
                DirectoryInfo? dir = new(start);
                while (dir is not null)
                {
                    string candidate = Path.Combine(
                        dir.FullName, "src", "Pencil2.Migrator", "Schools", "Invitations",
                        "registry-invitations-migration.sql.txt");
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }

                    string dotnetCandidate = Path.Combine(
                        dir.FullName, "dotnet", "src", "Pencil2.Migrator", "Schools", "Invitations",
                        "registry-invitations-migration.sql.txt");
                    if (File.Exists(dotnetCandidate))
                    {
                        return dotnetCandidate;
                    }

                    dir = dir.Parent;
                }
            }

            throw new InvalidOperationException("registry-invitations-migration.sql.txt was not found above the test output directory.");
        }
    }
}
