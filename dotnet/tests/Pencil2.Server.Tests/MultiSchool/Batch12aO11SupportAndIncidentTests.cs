using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;
using Pencil2.Application.Auth;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Contracts.Tenancy;
using Pencil2.Domain.Grading;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Realtime;
using Pencil2.Server.Security;
using Pencil2.Server.Tenancy;
using Pencil2.Server.Tenancy.Routing;
using Pencil2.Server.Tenancy.Subscriptions;
using Pencil2.Server.Tenancy.Support;
using Xunit;
using Xunit.Abstractions;

namespace Pencil2.Server.Tests.MultiSchool;

/// <summary>
/// Batch 12a / O11 preparatory evidence on synthetic data only
/// (parallel-acceptance.md section 3), written against surfaces that already
/// exist. This file claims no independent review and no operational
/// acceptance.
///
/// P12A-01 (registry support role): the read-only support role
/// (<c>RegistrySupport</c> from <see cref="MultiSchoolFixture"/>) reads its
/// diagnostic columns and the audit log, and every write/delete/truncate
/// attempt plus every school-database connection is refused with 42501
/// without changing tenant, revision, generation or audit counters.
/// P12A-04/P12A-07 (live watch): suspension, access-generation change and
/// live-authorization revocation end an <see cref="OfficeWatchGate"/>
/// subscription at the next tick; the stop latency is measured and written
/// to test output only, never judged against the proposed (unapproved
/// D03) five-second target. P12A-02/P12A-03 have no platform support-session
/// or approval service in the current code, so they are covered only by
/// their existing-surface rejection equivalents (foreign/missing routing
/// context denied before any revision read; support writes denied above)
/// and are documented as gaps in the O11 evidence template, not invented
/// here. Repeated use after suspension/revocation stays denied
/// (P12A-07), including at the live <see cref="TenantRouter"/>.
///
/// Wave-10 path 5 automated extension (this file): bulk per-tenant support
/// revocation, full audit-kind completeness over a scripted
/// grant/use/reject/revoke sequence, over-privilege write rejections, and
/// an S9 per-session logout characterization. The two HUMAN O11 exercises
/// remain open and unexecuted by name: P12A-05 (human tabletop with an
/// incident lead) and P12A-06 (notification decision, D07). No human
/// signature is claimed or implied by the automated halves.
/// </summary>
public sealed class Batch12aO11SupportAndIncidentTests(
    DisposableCluster cluster,
    ITestOutputHelper output) : IClassFixture<DisposableCluster>
{
    private const string InsufficientPrivilegeSqlState = "42501";
    private const string DeniedMessage = "Office watch access expired.";

    private static readonly Guid TenantA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid TenantB = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private const string Cycle = "secondary_collegial";
    private const string Page = "absence-daily";
    private const string Year = "2026/2027";
    private static readonly OfficeWatch Target = new(OfficeScreen.StudentMovements);

    // ------------------------------------------------------------------
    // P12A-01: registry support role (live synthetic PostgreSQL 19)
    // ------------------------------------------------------------------

    [MultiSchoolPostgreSqlFact]
    public async Task P12A01SupportRoleReadsOnlyDiagnosticColumnsAndAuditAndEveryWriteIsDeniedWithoutEffect()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        string suffix = Guid.NewGuid().ToString("N")[..12].ToUpperInvariant();
        Guid tenantId = Guid.NewGuid();
        Guid operationId = Guid.NewGuid();
        string loginCode = "P12A01-" + suffix;
        string clusterId = "p12a01-" + suffix.ToLowerInvariant();
        string databaseName = "p12a01_school_" + suffix.ToLowerInvariant();

        try
        {
            await InsertTenantAsync(db.RegistryAdmin, tenantId, loginCode, "Provisioning", clusterId, databaseName);
            await InsertAuditEventAsync(db.RegistryAdmin, operationId, tenantId);

            // Before-snapshot through the administrator connection.
            long revisionBefore = await ScalarLongAsync(
                db.RegistryAdmin, "SELECT revision FROM registry.tenants WHERE tenant_id = $1", UuidParameter("tenant_id", tenantId));
            long generationBefore = await ScalarLongAsync(
                db.RegistryAdmin, "SELECT access_generation FROM registry.tenants WHERE tenant_id = $1", UuidParameter("tenant_id", tenantId));
            string statusBefore = await ScalarStringAsync(
                db.RegistryAdmin, "SELECT status FROM registry.tenants WHERE tenant_id = $1", UuidParameter("tenant_id", tenantId));
            long auditBefore = await ScalarLongAsync(
                db.RegistryAdmin, "SELECT count(*) FROM registry.audit_events WHERE operation_id = $1", UuidParameter("operation_id", operationId));
            Assert.Equal(1, auditBefore);

            // Diagnostic reads succeed inside the support role's grants:
            // (tenant_id, status, revision, access_generation) on the routing
            // view and all audit rows (RegistrySchema.GrantAsync).
            Assert.Equal(tenantId, await ScalarGuidAsync(
                db.RegistrySupport,
                "SELECT tenant_id FROM registry.routing WHERE tenant_id = $1",
                UuidParameter("tenant_id", tenantId)));
            Assert.Equal(statusBefore, await ScalarStringAsync(
                db.RegistrySupport,
                "SELECT status FROM registry.routing WHERE tenant_id = $1",
                UuidParameter("tenant_id", tenantId)));
            Assert.Equal(revisionBefore, await ScalarLongAsync(
                db.RegistrySupport,
                "SELECT revision FROM registry.routing WHERE tenant_id = $1",
                UuidParameter("tenant_id", tenantId)));
            Assert.Equal(generationBefore, await ScalarLongAsync(
                db.RegistrySupport,
                "SELECT access_generation FROM registry.routing WHERE tenant_id = $1",
                UuidParameter("tenant_id", tenantId)));
            Assert.Equal(1, await ScalarLongAsync(
                db.RegistrySupport,
                "SELECT count(*) FROM registry.audit_events WHERE operation_id = $1",
                UuidParameter("operation_id", operationId)));

            // Everything outside the diagnostic read scope is refused.
            await AssertDeniedAsync(() => ExecuteAsync(
                db.RegistrySupport,
                "SELECT database_name FROM registry.routing WHERE tenant_id = $1",
                UuidParameter("tenant_id", tenantId)));
            await AssertDeniedAsync(() => ExecuteAsync(
                db.RegistrySupport,
                "SELECT credential_ref FROM registry.routing WHERE tenant_id = $1",
                UuidParameter("tenant_id", tenantId)));
            await AssertDeniedAsync(() => ExecuteAsync(
                db.RegistrySupport, "SELECT count(*) FROM registry.tenants"));
            await AssertDeniedAsync(() => ExecuteAsync(
                db.RegistrySupport,
                """
                INSERT INTO registry.audit_events
                    (operation_id, tenant_id, actor, action, reason, outcome)
                VALUES ($1, $2, 'p12a01-support-probe', 'o11.probe', 'support write must be denied', 'Failed')
                """,
                UuidParameter("operation_id", Guid.NewGuid()),
                UuidParameter("tenant_id", tenantId)));
            await AssertDeniedAsync(() => ExecuteAsync(
                db.RegistrySupport,
                "UPDATE registry.tenants SET status = 'Suspended' WHERE tenant_id = $1",
                UuidParameter("tenant_id", tenantId)));
            await AssertDeniedAsync(() => ExecuteAsync(
                db.RegistrySupport,
                "DELETE FROM registry.audit_events WHERE operation_id = $1",
                UuidParameter("operation_id", operationId)));
            await AssertDeniedAsync(() => ExecuteAsync(
                db.RegistrySupport, "TRUNCATE registry.audit_events"));

            // After-snapshot: no row, revision, generation or audit counter moved.
            Assert.Equal(revisionBefore, await ScalarLongAsync(
                db.RegistryAdmin, "SELECT revision FROM registry.tenants WHERE tenant_id = $1", UuidParameter("tenant_id", tenantId)));
            Assert.Equal(generationBefore, await ScalarLongAsync(
                db.RegistryAdmin, "SELECT access_generation FROM registry.tenants WHERE tenant_id = $1", UuidParameter("tenant_id", tenantId)));
            Assert.Equal(statusBefore, await ScalarStringAsync(
                db.RegistryAdmin, "SELECT status FROM registry.tenants WHERE tenant_id = $1", UuidParameter("tenant_id", tenantId)));
            Assert.Equal(auditBefore, await ScalarLongAsync(
                db.RegistryAdmin, "SELECT count(*) FROM registry.audit_events WHERE operation_id = $1", UuidParameter("operation_id", operationId)));
        }
        finally
        {
            await ExecuteAsync(
                db.RegistryAdmin,
                "DELETE FROM registry.tenants WHERE tenant_id = $1",
                UuidParameter("tenant_id", tenantId));
        }
    }

    [MultiSchoolPostgreSqlFact]
    public async Task P12A01RegistrySupportRoleCannotConnectToEitherSchoolDatabase()
    {
        MultiSchoolFixture db = await cluster.GetAsync();

        await AssertConnectDeniedAsync(WithDatabase(db.RegistrySupport, db.SchoolADatabaseName));
        await AssertConnectDeniedAsync(WithDatabase(db.RegistrySupport, db.SchoolBDatabaseName));

        // Neither school identity moved as a side effect of the attempts.
        Assert.Equal(db.IdA, await ScalarGuidAsync(db.AdminA, "SELECT tenant_id FROM school_identity.identity"));
        Assert.Equal(db.IdB, await ScalarGuidAsync(db.AdminB, "SELECT tenant_id FROM school_identity.identity"));
    }

    // ------------------------------------------------------------------
    // P12A-07 at the live router: suspension refuses every later use
    // ------------------------------------------------------------------

    [MultiSchoolPostgreSqlFact]
    public async Task P12A07SuspendedTenantRoutingRejectsEveryLaterResolveWithoutResolvingCredentials()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        string suffix = Guid.NewGuid().ToString("N")[..12].ToUpperInvariant();
        Guid tenantId = Guid.NewGuid();
        string loginCode = "P12A07-" + suffix;

        try
        {
            await InsertTenantAsync(
                db.RegistryAdmin, tenantId, loginCode, "Suspended",
                "p12a07-" + suffix.ToLowerInvariant(),
                "p12a07_school_" + suffix.ToLowerInvariant());

            await using NpgsqlDataSource registrySource = NpgsqlDataSource.Create(db.RegistryReader);
            var resolver = new CountingCredentialResolver(db.SchoolA);
            var router = new TenantRouter(registrySource, resolver);

            // Repeated later use stays denied, by login code and by tenant id,
            // and no credential is ever resolved for a suspended tenant.
            for (int attempt = 0; attempt < 3; attempt++)
            {
                TenantNotActiveException byCode = await Assert.ThrowsAsync<TenantNotActiveException>(
                    () => router.ResolveAsync(loginCode));
                Assert.Equal("Suspended", byCode.Status);
                Assert.Equal(tenantId, byCode.TenantId);
            }

            TenantNotActiveException byId = await Assert.ThrowsAsync<TenantNotActiveException>(
                () => router.ResolveAsync(tenantId));
            Assert.Equal("Suspended", byId.Status);
            Assert.Empty(resolver.Calls);
        }
        finally
        {
            await ExecuteAsync(
                db.RegistryAdmin,
                "DELETE FROM registry.tenants WHERE tenant_id = $1",
                UuidParameter("tenant_id", tenantId));
        }
    }

    // ------------------------------------------------------------------
    // P12A-04: live watch stop on suspension / generation change.
    // Stop latency is measured and reported, never judged: the proposed
    // five-second closure target belongs to D03, which is not approved,
    // so no assertion in this file compares it against any threshold.
    // The 30-second WaitAsync below is only a harness liveness guard so a
    // hung tick fails the test instead of hanging the run.
    // ------------------------------------------------------------------

    [Fact]
    public async Task P12A04SuspensionDuringLiveWatchEndsStreamAtNextTickAndStopLatencyIsMeasuredNotJudged()
    {
        var scope = new TenantOperationScope();
        var store = new P12aSessionStore(scope);
        store.Register(TenantA, "token-a");
        var router = new P12aRouter
        {
            ByLoginCode = _ => Destination(TenantA, "tenant_a", 1),
            ByTenantId = _ => Destination(TenantA, "tenant_a", 1),
        };
        OfficeWatchGate gate = TenantGate(scope, store, router, new P12aLiveAuthorization(), out Func<int> revisionReads);

        (_, TenantOfficeWatchPin? pin) = await gate.TickAsync(
            Target, "token-a", Cycle, Page, Year, "DEMO-A", pinned: null, CancellationToken.None);
        Assert.NotNull(pin);
        int readsBeforeSuspension = revisionReads();

        // Suspension becomes effective between ticks (the gate re-reads the
        // registry live on every tick; there is no cached decision).
        router.ByTenantId = _ => throw new TenantNotActiveException("Tenant is not active.", TenantA, "Suspended");
        Stopwatch stopwatch = Stopwatch.StartNew();
        HubException denied = await Assert.ThrowsAsync<HubException>(() => gate.TickAsync(
            Target, "token-a", Cycle, Page, Year, loginCodeNormalized: null, pin, CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(30)));
        stopwatch.Stop();

        Assert.Equal(DeniedMessage, denied.Message);
        Assert.Equal(readsBeforeSuspension, revisionReads());
        output.WriteLine(FormattableString.Invariant(
            $"P12A04 suspension stop latency (synthetic gate tick, recorded only; D03 threshold not approved, not judged): {stopwatch.Elapsed.TotalMilliseconds:F3} ms"));
    }

    [Fact]
    public async Task P12A04AccessGenerationBumpDuringLiveWatchEndsStreamAtNextTickAndStopLatencyIsMeasuredNotJudged()
    {
        var scope = new TenantOperationScope();
        var store = new P12aSessionStore(scope);
        store.Register(TenantA, "token-a");
        var router = new P12aRouter
        {
            ByLoginCode = _ => Destination(TenantA, "tenant_a", 1),
            ByTenantId = _ => Destination(TenantA, "tenant_a", 1),
        };
        OfficeWatchGate gate = TenantGate(scope, store, router, new P12aLiveAuthorization(), out Func<int> revisionReads);

        (_, TenantOfficeWatchPin? pin) = await gate.TickAsync(
            Target, "token-a", Cycle, Page, Year, "DEMO-A", pinned: null, CancellationToken.None);
        Assert.NotNull(pin);
        int readsBeforeBump = revisionReads();

        // The tenant returns under a new access generation (suspend/reactivate
        // or restore raises it in the registry trigger): the old pin must not
        // follow the tenant into the new generation.
        router.ByTenantId = _ => Destination(TenantA, "tenant_a", 2);
        Stopwatch stopwatch = Stopwatch.StartNew();
        HubException denied = await Assert.ThrowsAsync<HubException>(() => gate.TickAsync(
            Target, "token-a", Cycle, Page, Year, loginCodeNormalized: null, pin, CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(30)));
        stopwatch.Stop();

        Assert.Equal(DeniedMessage, denied.Message);
        Assert.Equal(readsBeforeBump, revisionReads());
        output.WriteLine(FormattableString.Invariant(
            $"P12A04 generation-bump stop latency (synthetic gate tick, recorded only; D03 threshold not approved, not judged): {stopwatch.Elapsed.TotalMilliseconds:F3} ms"));
    }

    // ------------------------------------------------------------------
    // P12A-07: revocation/expiry refuses every later use of the old pin.
    // P12A-02 gap equivalent: there is no platform support-session service
    // today, so the missing/foreign routing context is refused on the
    // existing gate surface before any revision is read.
    // ------------------------------------------------------------------

    [Fact]
    public async Task P12A07RevokedLiveAuthorizationEndsWatchAndEveryLaterTickWithOldPinIsDenied()
    {
        var scope = new TenantOperationScope();
        var store = new P12aSessionStore(scope);
        store.Register(TenantA, "token-a");
        var live = new P12aLiveAuthorization();
        var router = new P12aRouter
        {
            ByLoginCode = _ => Destination(TenantA, "tenant_a", 1),
            ByTenantId = _ => Destination(TenantA, "tenant_a", 1),
        };
        OfficeWatchGate gate = TenantGate(scope, store, router, live, out Func<int> revisionReads);

        (_, TenantOfficeWatchPin? pin) = await gate.TickAsync(
            Target, "token-a", Cycle, Page, Year, "DEMO-A", pinned: null, CancellationToken.None);
        Assert.NotNull(pin);

        // Support-style revocation: the live account/capability check flips.
        live.IsLive = false;
        int readsAfterRevocation = revisionReads();
        for (int attempt = 0; attempt < 3; attempt++)
        {
            HubException denied = await Assert.ThrowsAsync<HubException>(() => gate.TickAsync(
                Target, "token-a", Cycle, Page, Year, loginCodeNormalized: null, pin, CancellationToken.None));
            Assert.Equal(DeniedMessage, denied.Message);
        }

        Assert.Equal(readsAfterRevocation, revisionReads());
    }

    [Fact]
    public async Task P12A07ForeignTenantSessionAndMissingLoginCodeAreDeniedBeforeRevisionReadGapEquivalentForMissingSupportSessionService()
    {
        var scope = new TenantOperationScope();
        var store = new P12aSessionStore(scope);
        store.Register(TenantA, "token-a");
        store.Register(TenantB, "token-b");
        var router = new P12aRouter
        {
            ByLoginCode = _ => Destination(TenantB, "tenant_b", 1),
            ByTenantId = _ => Destination(TenantB, "tenant_b", 1),
        };
        OfficeWatchGate gate = TenantGate(scope, store, router, new P12aLiveAuthorization(), out Func<int> revisionReads);

        // A session issued by school A presented against school B's routing
        // context is simply unknown inside B: denied, no revision published.
        HubException foreign = await Assert.ThrowsAsync<HubException>(() => gate.TickAsync(
            Target, "token-a", Cycle, Page, Year, "DEMO-B", pinned: null, CancellationToken.None));
        Assert.Equal(DeniedMessage, foreign.Message);

        // Without any routing context (the state a not-yet-issued support
        // session would be in) tenant mode refuses before routing at all.
        await Assert.ThrowsAsync<HubException>(() => gate.TickAsync(
            Target, "token-a", Cycle, Page, Year, loginCodeNormalized: null, pinned: null, CancellationToken.None));

        Assert.Equal(0, revisionReads());
        Assert.Equal(1, router.LoginCalls);
        Assert.Equal(0, router.TenantCalls);
    }

    // ------------------------------------------------------------------
    // P12A-05 (wave-7 security review): tabletop sequence on the existing
    // gate surface. A synthetic marker token issued by school A is presented
    // to school B's surface, school B is then quarantined (suspension) and
    // later restored under a new access generation. Pass criteria: the wrong-
    // surface presentation is blocked with the generic denial and no revision
    // read; quarantine is scoped to B only (A keeps serving throughout, so
    // evidence and origin work are preserved); no privilege migrates across
    // tenants (A's token still fails in B, B's old pin fails after restore);
    // every denial is the same generic message with no marker, code, tenant
    // id or database name in it.
    // ------------------------------------------------------------------

    [Fact]
    public async Task P12A05SyntheticMarkerTokenPresentedToWrongSchoolSurfaceIsBlockedQuarantineStaysScopedAndOriginSchoolStillServes()
    {
        var scope = new TenantOperationScope();
        var store = new P12aSessionStore(scope);
        store.Register(TenantA, "token-a");
        store.Register(TenantB, "token-b");
        int generationB = 1;
        bool schoolBSuspended = false;
        var router = new P12aRouter
        {
            ByLoginCode = code =>
            {
                if (code == "DEMO-B" && schoolBSuspended)
                {
                    throw new TenantNotActiveException("Tenant is not active.", TenantB, "Suspended");
                }

                return code == "DEMO-A"
                    ? Destination(TenantA, "tenant_a", 1)
                    : Destination(TenantB, "tenant_b", generationB);
            },
            ByTenantId = id =>
            {
                if (id == TenantB && schoolBSuspended)
                {
                    throw new TenantNotActiveException("Tenant is not active.", TenantB, "Suspended");
                }

                return id == TenantA
                    ? Destination(TenantA, "tenant_a", 1)
                    : Destination(TenantB, "tenant_b", generationB);
            },
        };
        OfficeWatchGate gate = TenantGate(scope, store, router, new P12aLiveAuthorization(), out Func<int> revisionReads);

        // Baseline: each synthetic school serves its own session.
        (_, TenantOfficeWatchPin? pinB) = await gate.TickAsync(
            Target, "token-b", Cycle, Page, Year, "DEMO-B", pinned: null, CancellationToken.None);
        Assert.NotNull(pinB);
        (_, TenantOfficeWatchPin? pinA) = await gate.TickAsync(
            Target, "token-a", Cycle, Page, Year, "DEMO-A", pinned: null, CancellationToken.None);
        Assert.NotNull(pinA);
        Assert.Equal(2, revisionReads());

        // Wrong-surface marker presentation: A's token against B's routing.
        HubException wrongSurface = await Assert.ThrowsAsync<HubException>(() => gate.TickAsync(
            Target, "token-a", Cycle, Page, Year, "DEMO-B", pinned: null, CancellationToken.None));
        AssertGenericDenialWithoutMarker(wrongSurface);
        Assert.Equal(2, revisionReads());

        // Scoped quarantine of B: fresh and pinned B ticks are refused at
        // routing, while A keeps serving on its existing pin.
        schoolBSuspended = true;
        AssertGenericDenialWithoutMarker(await Assert.ThrowsAsync<HubException>(() => gate.TickAsync(
            Target, "token-b", Cycle, Page, Year, loginCodeNormalized: null, pinB, CancellationToken.None)));
        AssertGenericDenialWithoutMarker(await Assert.ThrowsAsync<HubException>(() => gate.TickAsync(
            Target, "token-b", Cycle, Page, Year, "DEMO-B", pinned: null, CancellationToken.None)));
        Assert.Equal(2, revisionReads());

        (_, TenantOfficeWatchPin? pinAAfterQuarantine) = await gate.TickAsync(
            Target, "token-a", Cycle, Page, Year, loginCodeNormalized: null, pinA, CancellationToken.None);
        Assert.Equal(pinA, pinAAfterQuarantine);
        Assert.Equal(3, revisionReads());

        // Restore under a new access generation: B's old pin must not follow,
        // a fresh B subscription is required, and A is untouched throughout.
        schoolBSuspended = false;
        generationB = 2;
        AssertGenericDenialWithoutMarker(await Assert.ThrowsAsync<HubException>(() => gate.TickAsync(
            Target, "token-b", Cycle, Page, Year, loginCodeNormalized: null, pinB, CancellationToken.None)));
        Assert.Equal(3, revisionReads());

        (_, TenantOfficeWatchPin? pinB2) = await gate.TickAsync(
            Target, "token-b", Cycle, Page, Year, "DEMO-B", pinned: null, CancellationToken.None);
        Assert.NotNull(pinB2);
        Assert.Equal(2, pinB2!.AccessGeneration);
        Assert.NotEqual(pinB, pinB2);
        Assert.Equal(4, revisionReads());

        (_, TenantOfficeWatchPin? pinAFinal) = await gate.TickAsync(
            Target, "token-a", Cycle, Page, Year, loginCodeNormalized: null, pinA, CancellationToken.None);
        Assert.Equal(pinA, pinAFinal);
        Assert.Equal(5, revisionReads());
    }

    private static void AssertGenericDenialWithoutMarker(HubException denied)
    {
        Assert.Equal(DeniedMessage, denied.Message);
        Assert.DoesNotContain("token-a", denied.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("token-b", denied.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("DEMO-A", denied.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("DEMO-B", denied.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(TenantA.ToString("D"), denied.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(TenantB.ToString("D"), denied.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("tenant_a", denied.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("tenant_b", denied.Message, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------
    // Wave-8 track 1 (live SCRAM proof): on a SCRAM-configured PostgreSQL 19
    // lab the fixture's limited roles authenticate with their generated
    // passwords and a wrong password is refused with 28P01. On a trust lab
    // this test fails by design — that failure is the point (it proves the
    // authentication method actually in force instead of assuming it).
    // ------------------------------------------------------------------

    [MultiSchoolPostgreSqlFact]
    public async Task W8LiveScramClusterRejectsWrongPasswordForLimitedRoleWith28P01()
    {
        MultiSchoolFixture db = await cluster.GetAsync();

        // Control: the generated limited-role credential connects.
        Assert.Equal(1, await ScalarLongAsync(db.SchoolA, "SELECT 1"));

        string wrongPassword = new NpgsqlConnectionStringBuilder(db.SchoolA)
        {
            Password = "definitely-wrong-synthetic-password",
            Pooling = false,
        }.ConnectionString;
        await using var connection = new NpgsqlConnection(wrongPassword);
        PostgresException denied = await Assert.ThrowsAsync<PostgresException>(() => connection.OpenAsync());
        Assert.Equal("28P01", denied.SqlState);
    }

    // ------------------------------------------------------------------
    // Wave-8 track 1: S9 characterization (live HTTP, honest anchor of
    // CURRENT behaviour — update this test when the desktop-coordinated fix
    // lands: the client must revoke the origin-school session under its
    // ORIGINAL school code/snapshot before switching schools, because the
    // server can only revoke inside the routed school). Today a logout
    // presented under school B's code is refused (401, token unknown in B)
    // and the origin school-A session survives; a logout under A revokes.
    // ------------------------------------------------------------------

    private const string S9Password = "Synthetic-W8-S9-Logout-902!";
    private const string S9CodeA = "W8S9-A";
    private const string S9CodeB = "W8S9-B";

    [MultiSchoolPostgreSqlFact]
    public async Task W8S9CharacterizationLogoutUnderForeignSchoolCodeDoesNotRevokeOriginSession()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        var root = Directory.CreateTempSubdirectory("pencil2-w8s9-host-");
        WebApplication? host = null;
        try
        {
            var credentials = new MapCredentialResolver(new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["vault://w8s9-a"] = db.SchoolA,
                ["vault://w8s9-b"] = db.SchoolB,
            });
            var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
            builder.WebHost.UseTestServer();
            builder.Configuration["InputProtection:DeploymentId"] = Guid.NewGuid().ToString();
            builder.Configuration["InputProtection:MasterKey"] = Convert.ToBase64String(
                System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
            builder.Configuration["InputProtection:Enabled:students-movement"] = "true";
            builder.Logging.ClearProviders();
            builder.Services.AddSingleton<TimeProvider>(new FixedClock());
            host = SyntheticSchoolHost.Build(builder, db.RegistryReader, credentials, root.FullName);
            await host.StartAsync();
            try
            {
                // The class fixture is shared between the S9 host tests,
                // which use the same tenant ids/codes: clear any rows a
                // sibling host test left behind before inserting.
                await ExecuteAsync(db.RegistryAdmin,
                    "DELETE FROM registry.tenants WHERE tenant_id = $1 OR tenant_id = $2",
                    UuidParameter("tenant_id", db.IdA), UuidParameter("tenant_id", db.IdB));
                await InsertTenantWithRefAsync(db.RegistryAdmin, db.IdA, S9CodeA, db.SchoolA, "vault://w8s9-a");
                await InsertTenantWithRefAsync(db.RegistryAdmin, db.IdB, S9CodeB, db.SchoolB, "vault://w8s9-b");
                string hash = host.Services.GetRequiredService<IPasswordHasher>().Hash(S9Password);
                // The shared class fixture's school databases may already
                // carry the seeded directeur from a sibling S9 host test.
                if (await ScalarLongAsync(db.AdminA, "SELECT count(*) FROM users WHERE id = 1") == 0)
                {
                    await SeedDirectorAsync(db.AdminA, hash);
                }

                if (await ScalarLongAsync(db.AdminB, "SELECT count(*) FROM users WHERE id = 1") == 0)
                {
                    await SeedDirectorAsync(db.AdminB, hash);
                }
            }
            catch
            {
                await host.DisposeAsync();
                host = null;
                throw;
            }

            using var http = host.GetTestClient();
            var pilotA = new Pencil2HttpPilotClient(http)
            {
                AppVersion = Pencil2HttpHeaders.SyntheticTenantVersion,
                SchoolCode = S9CodeA,
            };
            LoginResponse login = await pilotA.LoginAsync(new LoginRequest("directeur", S9Password));
            Assert.Equal(db.IdA, login.Session.School?.TenantId);
            string tokenA = login.SessionToken;
            Assert.False(string.IsNullOrWhiteSpace(tokenA));

            // Logout presented under school B's code: the token is unknown
            // inside B, so the request is refused before the endpoint.
            using (HttpResponseMessage foreignLogout = await SendLogoutAsync(http, S9CodeB, tokenA))
            {
                Assert.Equal(System.Net.HttpStatusCode.Unauthorized, foreignLogout.StatusCode);
            }

            // Characterization of the gap: the origin session is still live.
            using (HttpResponseMessage meAfterForeignLogout = await SendMeAsync(http, S9CodeA, tokenA))
            {
                Assert.Equal(System.Net.HttpStatusCode.OK, meAfterForeignLogout.StatusCode);
            }

            // Control: logout under the origin code revokes the session.
            using (HttpResponseMessage ownLogout = await SendLogoutAsync(http, S9CodeA, tokenA))
            {
                Assert.Equal(System.Net.HttpStatusCode.NoContent, ownLogout.StatusCode);
            }

            using (HttpResponseMessage meAfterOwnLogout = await SendMeAsync(http, S9CodeA, tokenA))
            {
                Assert.Equal(System.Net.HttpStatusCode.Unauthorized, meAfterOwnLogout.StatusCode);
            }
        }
        finally
        {
            if (host is not null)
            {
                await host.DisposeAsync();
            }

            try { root.Delete(recursive: true); } catch (IOException) { /* best-effort temp cleanup */ }
        }
    }

    private static async Task<HttpResponseMessage> SendLogoutAsync(HttpClient http, string code, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/logout");
        request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.SchoolCode, code);
        request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.AppVersion, Pencil2HttpHeaders.SyntheticTenantVersion);
        request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.SessionToken, token);
        request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.CycleCode, CycleCodes.Collegial);
        return await http.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> SendMeAsync(HttpClient http, string code, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/auth/me");
        request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.SchoolCode, code);
        request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.AppVersion, Pencil2HttpHeaders.SyntheticTenantVersion);
        request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.SessionToken, token);
        request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.CycleCode, CycleCodes.Collegial);
        return await http.SendAsync(request);
    }

    private static async Task InsertTenantWithRefAsync(
        string connectionString, Guid tenantId, string loginCode, string schoolConnectionString, string credentialRef)
    {
        await ExecuteAsync(
            connectionString,
            """
            INSERT INTO registry.tenants
                (tenant_id, login_code_normalized, tenant_kind, display_name, status, cluster_id, database_name, credential_ref)
            VALUES ($1, $2, 'Demo', 'Synthetic W8S9 school', 'Active', 'synthetic', $3, $4)
            """,
            UuidParameter("tenant_id", tenantId),
            TextParameter("login_code", LoginCode.Normalize(loginCode)),
            TextParameter("database_name", new NpgsqlConnectionStringBuilder(schoolConnectionString).Database!),
            TextParameter("credential_ref", credentialRef));
    }

    private static async Task SeedDirectorAsync(string adminConnectionString, string passwordHash)
    {
        // One statement per call: Npgsql cannot prepare multi-command SQL
        // with parameters (42601).
        await ExecuteAsync(
            adminConnectionString,
            """
            INSERT INTO users(id,name,role,disabled,must_change_password,created_at,password_hash)
                VALUES (1,'directeur','directeur',false,false,$1,$2)
            """,
            TextParameter("now", "2026-12-13T10:00:00.000Z"),
            TextParameter("hash", passwordHash));
        await ExecuteAsync(
            adminConnectionString,
            """
            INSERT INTO school_years(school_year,state,start_date,end_date,created_at,updated_at)
                VALUES ('2026/2027','active','2026-08-01','2027-07-31',$1,$1)
            """,
            TextParameter("now", "2026-12-13T10:00:00.000Z"));
        await ExecuteAsync(
            adminConnectionString,
            """
            INSERT INTO cycles(code,label_ar,sort_order,is_active,created_at,updated_at)
                VALUES ('secondary_collegial','إعدادي',2,true,$1,$1)
            """,
            TextParameter("now", "2026-12-13T10:00:00.000Z"));
    }

    private sealed class MapCredentialResolver(IReadOnlyDictionary<string, string> byReference) : ITenantCredentialResolver
    {
        public Task<string> ResolveAsync(string clusterId, string credentialRef, long credentialVersion, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return byReference.TryGetValue(credentialRef, out string? connectionString)
                ? Task.FromResult(connectionString)
                : throw new InvalidOperationException("Unknown synthetic credential reference.");
        }
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 12, 13, 10, 0, 0, TimeSpan.Zero);
    }

    // ------------------------------------------------------------------
    // Wave-10 path 5, O11 automated half: bulk revocation, audit
    // completeness and over-privilege rejection over the limited
    // support-access service (pure, in-memory sink; the durable-sink
    // permanent-audit halves live in Wave10SupportDurableAuditTests).
    // P12A-05 (human tabletop) and P12A-06 (notification decision / D07)
    // remain OPEN human items - named here, never claimed as executed.
    // ------------------------------------------------------------------

    private static readonly DateTimeOffset W10Now = new(2026, 12, 14, 10, 0, 0, TimeSpan.Zero);
    private static readonly Guid W10Requester = Guid.NewGuid();
    private static readonly Guid W10SecondApprover = Guid.NewGuid();
    private static readonly Guid W10SchoolApprover = Guid.NewGuid();

    private static PlatformSupportSessionRequest W10ValidRequest(Guid tenantId) => new(
        RequestingActor: ActorIdentityIsolated.FromPlatformOperator(new PlatformOperatorIdentityIsolated(W10Requester)),
        TenantId: tenantId,
        AccessGeneration: 3,
        IssuedAtUtc: W10Now.AddMinutes(-1),
        ExpiresAtUtc: W10Now.AddMinutes(29),
        MfaVerified: true,
        MfaVerifiedAtUtc: W10Now.AddMinutes(-1),
        Approval: new SupportApprovalRecord(
            tenantId, W10SchoolApprover, SchoolRole.Directeur, W10SecondApprover,
            W10Now.AddMinutes(-1), "Synthetic wave-10 O11 support exercise"),
        EditApproval: null);

    private static SupportAccessService W10Service(ISupportAccessAuditSink sink) =>
        new(new PlatformSupportSessionOptions { Enabled = true }, sink, new MutableClock(W10Now));

    [Fact]
    public void W10O11BulkRevocationRevokesEverySessionOfOneTenantAndLeavesTheOtherTenantWorking()
    {
        var audit = new InMemorySupportAccessAuditSink();
        SupportAccessService service = W10Service(audit);
        Guid tenantA = Guid.NewGuid();
        Guid tenantB = Guid.NewGuid();

        SupportAccessIssueResult a1 = service.Issue(W10ValidRequest(tenantA), TenantOperationalState.Active, 3, W10Now);
        SupportAccessIssueResult a2 = service.Issue(W10ValidRequest(tenantA), TenantOperationalState.Active, 3, W10Now);
        SupportAccessIssueResult b1 = service.Issue(W10ValidRequest(tenantB), TenantOperationalState.Active, 3, W10Now);
        Assert.True(a1.Allowed && a2.Allowed && b1.Allowed);
        Assert.True(service.AuthorizeRead(a1.Token, tenantA, TenantOperationalState.Active, 3, W10Now).Allowed);
        Assert.True(service.AuthorizeRead(a2.Token, tenantA, TenantOperationalState.Active, 3, W10Now).Allowed);

        // Bulk revocation by A's Directeur: both A sessions die at once,
        // each individually audited; B is untouched.
        SupportAccessBulkRevocation bulk = service.RevokeAllForTenant(
            tenantA,
            SupportAccessRevoker.FromSchool(tenantA, W10SchoolApprover, SchoolRole.Directeur),
            "Incident exercise: close tenant A support window",
            W10Now.AddMinutes(2));
        Assert.Equal(tenantA, bulk.TenantId);
        Assert.Equal(2, bulk.RevokedCount);
        Assert.Equal(0, bulk.ExpiredCount);
        Assert.Equal(0, bulk.SkippedCount);
        Assert.Equal(2, audit.Snapshot().Count(e => e.Kind == SupportAccessAuditKinds.Revoked));

        foreach (string? token in new[] { a1.Token, a2.Token })
        {
            SupportAccessAuthorization denied = service.AuthorizeRead(
                token, tenantA, TenantOperationalState.Active, 3, W10Now.AddMinutes(2));
            Assert.False(denied.Allowed);
            Assert.Equal(SupportAccessService.RevokedCode, denied.ReasonCode);
            Assert.Equal(401, SupportAccessAuthorizationHttp.StatusFor(denied));
        }

        Assert.True(service.AuthorizeRead(b1.Token, tenantB, TenantOperationalState.Active, 3, W10Now.AddMinutes(2)).Allowed);

        // Repeating the bulk revocation revokes nothing new and never
        // overwrites the first revocations (skipped, audited as denials).
        SupportAccessBulkRevocation repeat = service.RevokeAllForTenant(
            tenantA,
            SupportAccessRevoker.FromPlatformOperator(W10SecondApprover),
            "repeat bulk revocation",
            W10Now.AddMinutes(3));
        Assert.Equal(0, repeat.RevokedCount);
        Assert.Equal(2, repeat.SkippedCount);
        Assert.Equal(2, audit.Snapshot().Count(e => e.Kind == SupportAccessAuditKinds.Revoked));

        // A foreign Directeur cannot bulk-revoke another tenant's session,
        // and that session stays live; the denial is audited.
        Guid tenantC = Guid.NewGuid();
        SupportAccessIssueResult c1 = service.Issue(W10ValidRequest(tenantC), TenantOperationalState.Active, 3, W10Now);
        Assert.True(c1.Allowed);
        SupportAccessBulkRevocation foreignBulk = service.RevokeAllForTenant(
            tenantC,
            SupportAccessRevoker.FromSchool(tenantB, Guid.NewGuid(), SchoolRole.Directeur),
            "foreign bulk revocation attempt",
            W10Now.AddMinutes(4));
        Assert.Equal(0, foreignBulk.RevokedCount);
        Assert.Equal(1, foreignBulk.SkippedCount);
        Assert.True(service.AuthorizeRead(c1.Token, tenantC, TenantOperationalState.Active, 3, W10Now.AddMinutes(4)).Allowed);
        Assert.Contains(audit.Snapshot(), e => e.Kind == SupportAccessAuditKinds.RevokeDenied
            && e.ReasonCode == "SupportAccessRevokerNotAuthorized");
    }

    [Fact]
    public void W10O11AuditCompletenessEveryGrantUseRejectionAndRevocationIsRecordedInOrder()
    {
        var audit = new InMemorySupportAccessAuditSink();
        SupportAccessService service = W10Service(audit);
        Guid tenantId = Guid.NewGuid();
        PlatformSupportSessionRequest valid = W10ValidRequest(tenantId);
        var allowingAdmission = new TenantWriteAdmissionDecision(
            true, "ok", SubscriptionState.Active, GateEnabled: true);
        var denyingAdmission = new TenantWriteAdmissionDecision(
            false, "SubscriptionReadOnly", SubscriptionState.ReadOnly, GateEnabled: true);

        // Four rejected issues (over-privilege / forged shapes): each is an
        // audited Denied and stores no session.
        Assert.False(service.Issue(valid with
        {
            Approval = valid.Approval! with { OpsApproverOperatorId = W10Requester },
        }, TenantOperationalState.Active, 3, W10Now).Allowed);
        Assert.False(service.Issue(valid with { MfaVerifiedAtUtc = W10Now.AddMinutes(-6) },
            TenantOperationalState.Active, 3, W10Now).Allowed);
        Assert.False(service.Issue(valid with
        {
            Approval = valid.Approval! with { SchoolApproverRole = SchoolRole.Censeur },
        }, TenantOperationalState.Active, 3, W10Now).Allowed);
        Assert.False(service.Issue(valid with
        {
            RequestingActor = ActorIdentityIsolated.FromSchool(
                new SchoolActorIdentityIsolated(tenantId, W10SchoolApprover, SchoolRole.Directeur)),
        }, TenantOperationalState.Active, 3, W10Now).Allowed);
        Assert.Empty(service.ListSessionsForTenant(tenantId));

        // Read-only grant: write denied even with an allowing admission.
        SupportAccessIssueResult readOnly = service.Issue(valid, TenantOperationalState.Active, 3, W10Now);
        Assert.True(readOnly.Allowed);
        SupportAccessAuthorization writeDenied = service.AuthorizeWrite(
            readOnly.Token, tenantId, TenantOperationalState.Active, 3, W10Now, allowingAdmission);
        Assert.False(writeDenied.Allowed);
        Assert.Equal("SupportEditNotAuthorized", writeDenied.ReasonCode);

        // Edit-approved grant: write denied without admission, then denied
        // by a denying admission; only the composition of both allows.
        SupportAccessIssueResult edit = service.Issue(
            valid with
            {
                EditApproval = new SupportEditApprovalRecord(
                    "synthetic-rollback-w10", W10SchoolApprover, W10SecondApprover, W10Now),
            },
            TenantOperationalState.Active, 3, W10Now);
        Assert.True(edit.Allowed);
        Assert.True(edit.CanEdit);
        Assert.False(service.AuthorizeWrite(
            edit.Token, tenantId, TenantOperationalState.Active, 3, W10Now, admission: null).Allowed);
        Assert.False(service.AuthorizeWrite(
            edit.Token, tenantId, TenantOperationalState.Active, 3, W10Now, denyingAdmission).Allowed);
        Assert.True(service.AuthorizeWrite(
            edit.Token, tenantId, TenantOperationalState.Active, 3, W10Now, allowingAdmission).Allowed);

        // Revoke, then reuse is denied - all audited, in this exact order.
        Assert.True(service.Revoke(edit.SessionId!.Value,
            SupportAccessRevoker.FromPlatformOperator(W10SecondApprover),
            "O11 exercise closed", W10Now.AddMinutes(1)).Revoked);
        Assert.False(service.AuthorizeRead(
            edit.Token, tenantId, TenantOperationalState.Active, 3, W10Now.AddMinutes(1)).Allowed);

        string[] expectedKinds =
        [
            SupportAccessAuditKinds.Denied, SupportAccessAuditKinds.Denied,
            SupportAccessAuditKinds.Denied, SupportAccessAuditKinds.Denied,
            SupportAccessAuditKinds.Granted, SupportAccessAuditKinds.AccessDenied,
            SupportAccessAuditKinds.Granted, SupportAccessAuditKinds.AccessDenied,
            SupportAccessAuditKinds.AccessDenied, SupportAccessAuditKinds.Authorized,
            SupportAccessAuditKinds.Revoked, SupportAccessAuditKinds.AccessDenied,
        ];
        Assert.Equal(expectedKinds, audit.Snapshot().Select(e => e.Kind).ToArray());

        string joined = string.Join("\n", audit.Snapshot().Select(e => e.ToString()));
        Assert.DoesNotContain(readOnly.Token!, joined, StringComparison.Ordinal);
        Assert.DoesNotContain(edit.Token!, joined, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------
    // Wave-10 S9 extension (live): after a foreign-code logout refusal
    // the origin session still works; logging out the origin token
    // revokes only that session - a second live session stays valid.
    // ------------------------------------------------------------------

    [MultiSchoolPostgreSqlFact]
    public async Task W10S9LogoutRevokesOnlyThePresentedOriginSessionAfterForeignCodeRefusal()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        var root = Directory.CreateTempSubdirectory("pencil2-w10s9-host-");
        WebApplication? host = null;
        try
        {
            var credentials = new MapCredentialResolver(new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["vault://w8s9-a"] = db.SchoolA,
                ["vault://w8s9-b"] = db.SchoolB,
            });
            var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
            builder.WebHost.UseTestServer();
            builder.Configuration["InputProtection:DeploymentId"] = Guid.NewGuid().ToString();
            builder.Configuration["InputProtection:MasterKey"] = Convert.ToBase64String(
                System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
            builder.Configuration["InputProtection:Enabled:students-movement"] = "true";
            builder.Logging.ClearProviders();
            builder.Services.AddSingleton<TimeProvider>(new FixedClock());
            host = SyntheticSchoolHost.Build(builder, db.RegistryReader, credentials, root.FullName);
            await host.StartAsync();
            try
            {
                // The class fixture is shared between the S9 host tests,
                // which use the same tenant ids/codes: clear any rows a
                // sibling host test left behind before inserting.
                await ExecuteAsync(db.RegistryAdmin,
                    "DELETE FROM registry.tenants WHERE tenant_id = $1 OR tenant_id = $2",
                    UuidParameter("tenant_id", db.IdA), UuidParameter("tenant_id", db.IdB));
                await InsertTenantWithRefAsync(db.RegistryAdmin, db.IdA, S9CodeA, db.SchoolA, "vault://w8s9-a");
                await InsertTenantWithRefAsync(db.RegistryAdmin, db.IdB, S9CodeB, db.SchoolB, "vault://w8s9-b");
                string hash = host.Services.GetRequiredService<IPasswordHasher>().Hash(S9Password);
                // The shared class fixture's school databases may already
                // carry the seeded directeur from a sibling S9 host test.
                if (await ScalarLongAsync(db.AdminA, "SELECT count(*) FROM users WHERE id = 1") == 0)
                {
                    await SeedDirectorAsync(db.AdminA, hash);
                }

                if (await ScalarLongAsync(db.AdminB, "SELECT count(*) FROM users WHERE id = 1") == 0)
                {
                    await SeedDirectorAsync(db.AdminB, hash);
                }
            }
            catch
            {
                await host.DisposeAsync();
                host = null;
                throw;
            }

            using var http = host.GetTestClient();
            var pilotA = new Pencil2HttpPilotClient(http)
            {
                AppVersion = Pencil2HttpHeaders.SyntheticTenantVersion,
                SchoolCode = S9CodeA,
            };
            string token1 = (await pilotA.LoginAsync(new LoginRequest("directeur", S9Password))).SessionToken;
            string token2 = (await pilotA.LoginAsync(new LoginRequest("directeur", S9Password))).SessionToken;
            Assert.False(string.IsNullOrWhiteSpace(token1));
            Assert.False(string.IsNullOrWhiteSpace(token2));
            Assert.NotEqual(token1, token2);

            // Foreign-code logout: refused (401), both origin sessions live.
            using (HttpResponseMessage foreign = await SendLogoutAsync(http, S9CodeB, token1))
            {
                Assert.Equal(System.Net.HttpStatusCode.Unauthorized, foreign.StatusCode);
            }

            using (HttpResponseMessage me1 = await SendMeAsync(http, S9CodeA, token1))
            {
                Assert.Equal(System.Net.HttpStatusCode.OK, me1.StatusCode);
            }

            // Origin-code logout revokes only the presented session.
            using (HttpResponseMessage own = await SendLogoutAsync(http, S9CodeA, token1))
            {
                Assert.Equal(System.Net.HttpStatusCode.NoContent, own.StatusCode);
            }

            using (HttpResponseMessage me1After = await SendMeAsync(http, S9CodeA, token1))
            {
                Assert.Equal(System.Net.HttpStatusCode.Unauthorized, me1After.StatusCode);
            }

            using (HttpResponseMessage me2After = await SendMeAsync(http, S9CodeA, token2))
            {
                Assert.Equal(System.Net.HttpStatusCode.OK, me2After.StatusCode);
            }
        }
        finally
        {
            if (host is not null)
            {
                await host.DisposeAsync();
            }

            // Leave the shared class fixture clean for the sibling S9 test.
            try
            {
                await ExecuteAsync(db.RegistryAdmin,
                    "DELETE FROM registry.tenants WHERE tenant_id = $1 OR tenant_id = $2",
                    UuidParameter("tenant_id", db.IdA), UuidParameter("tenant_id", db.IdB));
            }
            catch (NpgsqlException) { /* best-effort fixture cleanup */ }

            try { root.Delete(recursive: true); } catch (IOException) { /* best-effort temp cleanup */ }
        }
    }

    private sealed class MutableClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    // ------------------------------------------------------------------
    // Helpers (same style as Batch11O08EmptyClusterRebuildTests)
    // ------------------------------------------------------------------

    private static TenantDestination Destination(Guid tenantId, string databaseName, long accessGeneration) =>
        new(
            tenantId,
            "synthetic",
            databaseName,
            accessGeneration,
            Revision: 1,
            CredentialVersion: 1,
            NpgsqlDataSource.Create(FormattableString.Invariant(
                $"Host=localhost;Database={databaseName};Username=synthetic")));

    private static OfficeWatchGate TenantGate(
        TenantOperationScope scope,
        P12aSessionStore store,
        P12aRouter router,
        P12aLiveAuthorization liveAuthorization,
        out Func<int> revisionReads)
    {
        int reads = 0;
        revisionReads = () => Volatile.Read(ref reads);
        return new OfficeWatchGate(
            store,
            new P12aExplodingContextFactory(),
            new OfficeRevisionReader(new P12aExplodingContextFactory()),
            router,
            scope,
            liveAuthorization,
            revisionReader: (_, _, _, _) =>
            {
                Interlocked.Increment(ref reads);
                Guid tenantId = scope.RequireCurrent().TenantId;
                return Task.FromResult("rev-" + tenantId.ToString("N")[..8]);
            });
    }

    private static string WithDatabase(string connectionString, string databaseName)
    {
        var builder = new NpgsqlConnectionStringBuilder(connectionString) { Database = databaseName };
        return builder.ConnectionString;
    }

    private static NpgsqlParameter UuidParameter(string name, Guid value) =>
        new(name, NpgsqlDbType.Uuid) { Value = value };

    private static NpgsqlParameter TextParameter(string name, string value) =>
        new(name, NpgsqlDbType.Text) { Value = value };

    private static async Task InsertTenantAsync(
        string connectionString,
        Guid tenantId,
        string loginCode,
        string status,
        string clusterId,
        string databaseName)
    {
        await ExecuteAsync(
            connectionString,
            """
            INSERT INTO registry.tenants
                (tenant_id, login_code_normalized, tenant_kind, display_name, status, cluster_id, database_name, credential_ref)
            VALUES ($1, $2, 'Trial', 'Synthetic P12A school', $3, $4, $5, $6)
            """,
            UuidParameter("tenant_id", tenantId),
            TextParameter("login_code", loginCode),
            TextParameter("status", status),
            TextParameter("cluster_id", clusterId),
            TextParameter("database_name", databaseName),
            TextParameter("credential_ref", "vault://p12a-synthetic"));
    }

    private static async Task InsertAuditEventAsync(string connectionString, Guid operationId, Guid tenantId)
    {
        await ExecuteAsync(
            connectionString,
            """
            INSERT INTO registry.audit_events
                (operation_id, tenant_id, actor, action, reason, outcome, error_code)
            VALUES ($1, $2, $3, $4, $5, $6, $7)
            """,
            UuidParameter("operation_id", operationId),
            UuidParameter("tenant_id", tenantId),
            TextParameter("actor", "batch12a-o11-test"),
            TextParameter("action", "o11.probe"),
            TextParameter("reason", "synthetic support-role verification"),
            TextParameter("outcome", "o11-probe-outcome"),
            new NpgsqlParameter("error_code", NpgsqlDbType.Text) { Value = DBNull.Value });
    }

    private static async Task AssertDeniedAsync(Func<Task> action)
    {
        PostgresException exception = await Assert.ThrowsAsync<PostgresException>(action);
        Assert.Equal(InsufficientPrivilegeSqlState, exception.SqlState);
    }

    private static async Task AssertConnectDeniedAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        PostgresException exception = await Assert.ThrowsAsync<PostgresException>(() => connection.OpenAsync());
        Assert.Equal(InsufficientPrivilegeSqlState, exception.SqlState);
    }

    [SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "Test-only helper; call sites pass fixed synthetic SQL and values go through parameters.")]
    private static async Task ExecuteAsync(
        string connectionString, string sql, params NpgsqlParameter[] parameters)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (NpgsqlParameter parameter in parameters)
        {
            parameter.ParameterName = string.Empty;
            command.Parameters.Add(parameter);
        }
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<long> ScalarLongAsync(
        string connectionString, string sql, params NpgsqlParameter[] parameters) =>
        Convert.ToInt64(await ExecuteScalarAsync(connectionString, sql, parameters), CultureInfo.InvariantCulture);

    private static async Task<Guid> ScalarGuidAsync(
        string connectionString, string sql, params NpgsqlParameter[] parameters) =>
        Assert.IsType<Guid>(await ExecuteScalarAsync(connectionString, sql, parameters));

    private static async Task<string> ScalarStringAsync(
        string connectionString, string sql, params NpgsqlParameter[] parameters) =>
        Assert.IsType<string>(await ExecuteScalarAsync(connectionString, sql, parameters));

    [SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "Test-only helper; every call site passes a fixed synthetic SQL string and values go through parameters.")]
    private static async Task<object?> ExecuteScalarAsync(
        string connectionString, string sql, NpgsqlParameter[] parameters)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (NpgsqlParameter parameter in parameters)
        {
            parameter.ParameterName = string.Empty;
            command.Parameters.Add(parameter);
        }
        return await command.ExecuteScalarAsync();
    }

    private sealed class CountingCredentialResolver(string connectionString) : ITenantCredentialResolver
    {
        public List<(string ClusterId, string CredentialRef, long CredentialVersion)> Calls { get; } = [];

        public Task<string> ResolveAsync(
            string clusterId, string credentialRef, long credentialVersion, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Calls.Add((clusterId, credentialRef, credentialVersion));
            return Task.FromResult(connectionString);
        }
    }

    private sealed class P12aRouter : ITenantOfficeWatchRouter
    {
        internal Func<string, TenantDestination> ByLoginCode { get; set; } =
            _ => throw new InvalidOperationException("No login-code route configured.");
        internal Func<Guid, TenantDestination> ByTenantId { get; set; } =
            _ => throw new InvalidOperationException("No tenant route configured.");
        internal int LoginCalls;
        internal int TenantCalls;

        public Task<TenantDestination> ResolveAsync(string loginCode, CancellationToken ct = default)
        {
            Interlocked.Increment(ref LoginCalls);
            return Task.FromResult(ByLoginCode(loginCode));
        }

        public Task<TenantDestination> ResolveAsync(Guid tenantId, CancellationToken ct = default)
        {
            Interlocked.Increment(ref TenantCalls);
            return Task.FromResult(ByTenantId(tenantId));
        }
    }

    private sealed class P12aSessionStore(TenantOperationScope scope) : IOpaqueSessionStore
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

    private sealed class P12aLiveAuthorization : IOfficeWatchLiveAuthorization
    {
        internal bool IsLive { get; set; } = true;

        public Task<bool> IsLiveAsync(OpaqueSessionRecord session, string cycle, string page, CancellationToken ct) =>
            Task.FromResult(IsLive);
    }

    private sealed class P12aExplodingContextFactory : IDbContextFactory<Pencil2DbContext>
    {
        public Pencil2DbContext CreateDbContext() =>
            throw new InvalidOperationException("The synthetic gate must not touch a real context factory.");

        public Task<Pencil2DbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromException<Pencil2DbContext>(new InvalidOperationException("The synthetic gate must not touch a real context factory."));
    }
}
