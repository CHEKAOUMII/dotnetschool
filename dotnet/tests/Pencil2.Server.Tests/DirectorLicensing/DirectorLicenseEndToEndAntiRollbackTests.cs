using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Logging;
using Npgsql;
using Pencil2.Application.Auth;
using Pencil2.Contracts;
using Pencil2.Contracts.Tenancy;
using Pencil2.Infrastructure.Auth;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.PostgreSql.Registry;
using Pencil2.Server.DirectorLicensing;
using Pencil2.Server.Tenancy;
using Pencil2.Server.Tenancy.Routing;
using Pencil2.Server.Tenancy.Subscriptions;
using Pencil2.Server.Tests.MultiSchool;
using Xunit;

namespace Pencil2.Server.Tests.DirectorLicensing;

/// <summary>
/// Unit 18 executable acceptance harness, anti-rollback slice (V22, V25,
/// V30 as available at this layer). Pins the one-governing-source contract
/// end to end across the three layers that exist today: the pure
/// <see cref="DirectorEntitlementEvaluator"/> (Legacy governs, Shadow
/// compares without granting, Personal ignores the legacy record, Frozen
/// and unknown modes fail closed; assignment cutoffs are effective by
/// stored instant and pinned assignment versions, never by a cached allow),
/// the live PostgreSQL 19 guards in the synthetic fixture registry
/// (monotonic <c>access_generation</c>/<c>credential_version</c>, exact
/// mode strings, append-only licence ledger, single granting assignment,
/// idempotent re-migration preserving a cutover), and the real
/// multi-school HTTP host with director licensing enabled (a registry
/// suspension is observed on the very next school request). Synthetic data
/// only, loopback PostgreSQL 19 via <see cref="MultiSchoolFixture"/>;
/// live cases skip only when that environment is not configured and
/// required mode is off -- the <c>Test-DirectorLicensing.ps1</c> harness
/// runs them with <c>PENCIL2_REQUIRE_POSTGRES_TESTS=1</c> and fails on any
/// skip. The evaluator is exercised directly here; wiring it into the
/// tenant request path is the parent's unit-11 integration, so HTTP-level
/// Personal-mode enforcement remains an explicit gap of this harness.
/// </summary>
public sealed class DirectorLicenseEndToEndAntiRollbackTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2027, 1, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly Guid TenantId = Guid.Parse("11111111-1111-4111-8111-111111111111");
    private static readonly Guid DirectorId = Guid.Parse("22222222-2222-4222-8222-222222222222");
    private static readonly Guid AssignmentId = Guid.Parse("33333333-3333-4333-8333-333333333333");

    private const string CodeA = "DEMO-A";
    private const string CodeB = "DEMO-B";
    private const string Version = Pencil2HttpHeaders.SyntheticTenantVersion;
    private const string DirectorPassword = "E2eDirector#2026";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly PasswordHasher Hasher = new();

    private readonly List<string> _tempRoots = [];

    public void Dispose()
    {
        foreach (string root in _tempRoots)
        {
            try
            {
                if (Directory.Exists(root))
                {
                    Directory.Delete(root, recursive: true);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    // ------------------------------------------------------------- pure V25

    [Fact]
    public void V25PureLegacyModeLegacyGovernsAndPersonalFactsGrantNothing()
    {
        DirectorEntitlementFacts personalValid = PersonalFacts(
            DirectorEntitlementMode.Legacy, licenseKind: "Paid", licenseEnd: Now.AddYears(1));
        RegistrySubscriptionRecord legacyExpired = LegacyRecord(expired: true);
        RegistrySubscriptionRecord legacyValid = LegacyRecord(expired: false);

        DirectorEntitlementDecision expiredLegacy = Decide(legacyExpired, personalValid, isWrite: true);
        Assert.False(expiredLegacy.Allowed);
        Assert.Equal(DirectorEntitlementMode.Legacy, expiredLegacy.Mode);
        Assert.Equal(DirectorEntitlementSource.Legacy, expiredLegacy.GoverningSource);
        Assert.True(expiredLegacy.PersonalAllowed);

        DirectorEntitlementDecision validLegacy = Decide(
            legacyValid, DirectorEntitlementFacts.Empty, isWrite: true);
        Assert.True(validLegacy.Allowed);
        Assert.Equal(DirectorEntitlementSource.Legacy, validLegacy.GoverningSource);
        Assert.False(validLegacy.ModeRowPresent);
    }

    [Fact]
    public void V25PureShadowModeLegacyGovernsPersonalIsComparisonOnly()
    {
        DirectorEntitlementFacts personalValid = PersonalFacts(
            DirectorEntitlementMode.Shadow, licenseKind: "Paid", licenseEnd: Now.AddYears(1));

        DirectorEntitlementDecision shadowDenied = Decide(
            LegacyRecord(expired: true), personalValid, isWrite: true);
        Assert.False(shadowDenied.Allowed);
        Assert.Equal(DirectorEntitlementSource.Legacy, shadowDenied.GoverningSource);
        Assert.True(shadowDenied.PersonalAllowed);
        Assert.True(shadowDenied.ShadowDiffers);

        var shadowWithoutPersonalFacts = new DirectorEntitlementFacts(
            new DirectorEntitlementModeSnapshot(
                RowPresent: true,
                Mode: DirectorEntitlementMode.Shadow,
                RawMode: "Shadow",
                Revision: 1,
                MigrationOperationId: Guid.NewGuid(),
                SwitchedAtUtc: Now),
            [],
            new Dictionary<Guid, DirectorLicenseSnapshot?>(),
            new Dictionary<Guid, DirectorTrialSnapshot?>());
        DirectorEntitlementDecision shadowAllowed = Decide(
            LegacyRecord(expired: false), shadowWithoutPersonalFacts, isWrite: true);
        Assert.True(shadowAllowed.Allowed);
        Assert.Equal(DirectorEntitlementSource.Legacy, shadowAllowed.GoverningSource);
        Assert.False(shadowAllowed.PersonalAllowed);
        Assert.True(shadowAllowed.ShadowDiffers);
    }

    // ------------------------------------------------------------- pure V22

    [Fact]
    public void V22PurePersonalModeLegacyRecordIsIgnoredEntirely()
    {
        DirectorEntitlementFacts personalValid = PersonalFacts(
            DirectorEntitlementMode.Personal, licenseKind: "Paid", licenseEnd: Now.AddYears(1));
        DirectorEntitlementFacts personalExpired = PersonalFacts(
            DirectorEntitlementMode.Personal, licenseKind: "Paid", licenseEnd: Now.AddDays(-30));

        DirectorEntitlementDecision allowed = Decide(
            LegacyRecord(expired: true), personalValid, isWrite: true);
        Assert.True(allowed.Allowed);
        Assert.Equal(DirectorEntitlementSource.Personal, allowed.GoverningSource);
        Assert.Equal(DirectorEntitlementReasonCodes.LicensePaidActive, allowed.ReasonCode);
        Assert.False(allowed.LegacyAllowed);

        DirectorEntitlementDecision legacyCannotRescue = Decide(
            LegacyRecord(expired: false), personalExpired, isWrite: true);
        Assert.False(legacyCannotRescue.Allowed);
        Assert.True(legacyCannotRescue.IsReadOnlyOutcome);
        Assert.Equal(DirectorEntitlementReasonCodes.LicenseExpired, legacyCannotRescue.ReasonCode);

        DirectorEntitlementDecision readStillAllowed = Decide(
            LegacyRecord(expired: false), personalExpired, isWrite: false);
        Assert.True(readStillAllowed.Allowed);
        Assert.Equal(DirectorEntitlementSource.Personal, readStillAllowed.GoverningSource);
    }

    [Fact]
    public void V22PureFrozenAndUnknownModesFailClosedWithValidFacts()
    {
        RegistrySubscriptionRecord legacyValid = LegacyRecord(expired: false);

        DirectorEntitlementDecision frozenWrite = Decide(
            legacyValid,
            PersonalFacts(DirectorEntitlementMode.Frozen, "Paid", Now.AddYears(1)),
            isWrite: true);
        Assert.False(frozenWrite.Allowed);
        Assert.Equal(DirectorEntitlementSource.Frozen, frozenWrite.GoverningSource);
        Assert.Equal(DirectorEntitlementReasonCodes.Frozen, frozenWrite.ReasonCode);

        DirectorEntitlementDecision frozenRead = Decide(
            legacyValid,
            PersonalFacts(DirectorEntitlementMode.Frozen, "Paid", Now.AddYears(1)),
            isWrite: false);
        Assert.False(frozenRead.Allowed);

        var unknownMode = new DirectorEntitlementModeSnapshot(
            RowPresent: true,
            Mode: DirectorEntitlementMode.Unknown,
            RawMode: "personal",
            Revision: 1,
            MigrationOperationId: Guid.NewGuid(),
            SwitchedAtUtc: Now);
        DirectorEntitlementFacts corrupt = PersonalFacts(
            DirectorEntitlementMode.Personal, "Paid", Now.AddYears(1)) with { Mode = unknownMode };

        DirectorEntitlementDecision unknown = Decide(legacyValid, corrupt, isWrite: true);
        Assert.False(unknown.Allowed);
        Assert.Equal(DirectorEntitlementSource.Unknown, unknown.GoverningSource);
        Assert.Equal(DirectorEntitlementReasonCodes.ModeUnknown, unknown.ReasonCode);
    }

    // ------------------------------------------------------------- pure V30

    [Fact]
    public void V30PureCutoffEffectiveByStoredInstantAndAssignmentVersionPin()
    {
        RegistrySubscriptionRecord legacyValid = LegacyRecord(expired: false);
        DateTimeOffset licenseEnd = Now.AddYears(1);

        DirectorEntitlementDecision justBeforeCutoff = Decide(
            legacyValid,
            PersonalFacts(DirectorEntitlementMode.Personal, "Paid", licenseEnd, assignmentEndsAt: Now.AddSeconds(1), assignmentStatus: "Ending"),
            isWrite: true);
        Assert.True(justBeforeCutoff.Allowed);

        DirectorEntitlementDecision atCutoff = Decide(
            legacyValid,
            PersonalFacts(DirectorEntitlementMode.Personal, "Paid", licenseEnd, assignmentEndsAt: Now, assignmentStatus: "Ending"),
            isWrite: true);
        Assert.False(atCutoff.Allowed);
        Assert.Equal(DirectorEntitlementReasonCodes.AssignmentEnded, atCutoff.ReasonCode);

        DirectorEntitlementDecision afterCutoff = Decide(
            legacyValid,
            PersonalFacts(DirectorEntitlementMode.Personal, "Paid", licenseEnd, assignmentEndsAt: Now.AddSeconds(-1), assignmentStatus: "Active"),
            isWrite: true);
        Assert.False(afterCutoff.Allowed);
        Assert.Equal(DirectorEntitlementReasonCodes.AssignmentEnded, afterCutoff.ReasonCode);

        DirectorEntitlementFacts valid = PersonalFacts(
            DirectorEntitlementMode.Personal, "Paid", licenseEnd);
        DirectorEntitlementDecision staleVersion = DirectorEntitlementEvaluator.Decide(
            Now, TenantOperationalState.Active, TenantId, legacyValid, legacyGateEnabled: true,
            valid, isWrite: true,
            new DirectorEntitlementEvaluationContext(ExpectedAssignmentVersion: 2));
        Assert.False(staleVersion.Allowed);
        Assert.Equal(DirectorEntitlementReasonCodes.AssignmentVersionMismatch, staleVersion.ReasonCode);

        DirectorEntitlementDecision pinnedVersion = DirectorEntitlementEvaluator.Decide(
            Now, TenantOperationalState.Active, TenantId, legacyValid, legacyGateEnabled: true,
            valid, isWrite: true,
            new DirectorEntitlementEvaluationContext(ExpectedAssignmentVersion: 3));
        Assert.True(pinnedVersion.Allowed);
    }

    [Fact]
    public void V30PureOperationalSuspensionWinsAndTrialNeverOpensSchool()
    {
        DirectorEntitlementFacts valid = PersonalFacts(
            DirectorEntitlementMode.Personal, "Paid", Now.AddYears(1));

        DirectorEntitlementDecision suspended = DirectorEntitlementEvaluator.Decide(
            Now, TenantOperationalState.Suspended, TenantId, LegacyRecord(expired: false),
            legacyGateEnabled: true, valid, isWrite: false);
        Assert.False(suspended.Allowed);

        DirectorEntitlementDecision trialLicense = Decide(
            LegacyRecord(expired: false),
            PersonalFacts(DirectorEntitlementMode.Personal, "Trial", Now.AddYears(1)),
            isWrite: false);
        Assert.False(trialLicense.Allowed);
        Assert.Equal(DirectorEntitlementReasonCodes.TrialDoesNotOpenSchool, trialLicense.ReasonCode);
    }

    // ------------------------------------------------------------ live V25

    [MultiSchoolPostgreSqlFact]
    public async Task V25LivePersonalTenantGovernsWhileLegacyNeighborStaysLegacy()
    {
        await using MultiSchoolFixture db = await MultiSchoolFixture.CreateAsync();
        await RegisterTenantAsync(db.RegistryAdmin, db.IdA, CodeA, db.SchoolA, "ref-a");
        await RegisterTenantAsync(db.RegistryAdmin, db.IdB, CodeB, db.SchoolB, "ref-b");
        await SeedLegacySubscriptionAsync(db.RegistryAdmin, db.IdA, expired: true);
        await SeedLegacySubscriptionAsync(db.RegistryAdmin, db.IdB, expired: false);
        await ApplyCoreSchemaAsync(db.RegistryAdmin);

        Guid directorA = Guid.NewGuid();
        await SeedDirectorAsync(db.RegistryAdmin, directorA);
        await SeedPersonalTenantAsync(db.RegistryAdmin, db.IdA, directorA, mode: "Personal");

        await using NpgsqlDataSource source = NpgsqlDataSource.Create(db.RegistryAdmin);
        var evaluator = new DirectorTenantEntitlementEvaluator(
            new RegistrySubscriptionStore(source),
            new DirectorEntitlementStore(source),
            new MutableTestClock(Now),
            legacyGateEnabled: true);

        DirectorEntitlementDecision a = await evaluator.EvaluateAsync(
            db.IdA, TenantOperationalState.Active, isWrite: true);
        Assert.True(a.Allowed);
        Assert.Equal(DirectorEntitlementMode.Personal, a.Mode);
        Assert.Equal(DirectorEntitlementSource.Personal, a.GoverningSource);
        Assert.False(a.LegacyAllowed);

        DirectorEntitlementDecision b = await evaluator.EvaluateAsync(
            db.IdB, TenantOperationalState.Active, isWrite: true);
        Assert.True(b.Allowed);
        Assert.Equal(DirectorEntitlementMode.Legacy, b.Mode);
        Assert.False(b.ModeRowPresent);
        Assert.Equal(DirectorEntitlementSource.Legacy, b.GoverningSource);

        // Shadow on the neighbour: legacy still governs, personal absence is
        // reported as a difference and grants nothing (V25 staging leg).
        await ExecuteAsync(db.RegistryAdmin, """
            INSERT INTO director.entitlement_sources (tenant_id, mode, revision, migration_operation_id, switched_at)
            VALUES (@tenant_id, 'Shadow', 1, @operation_id, @switched_at)
            """,
            ("tenant_id", db.IdB), ("operation_id", Guid.NewGuid()), ("switched_at", Now));
        DirectorEntitlementDecision bShadow = await evaluator.EvaluateAsync(
            db.IdB, TenantOperationalState.Active, isWrite: true);
        Assert.True(bShadow.Allowed);
        Assert.Equal(DirectorEntitlementSource.Legacy, bShadow.GoverningSource);
        Assert.True(bShadow.ShadowDiffers);

        // Freeze stops the cut-over school even though its personal licence
        // is valid (V22 settlement leg), on reads and writes alike.
        await ExecuteAsync(db.RegistryAdmin,
            "UPDATE director.entitlement_sources SET mode = 'Frozen' WHERE tenant_id = @tenant_id",
            ("tenant_id", db.IdA));
        Assert.False((await evaluator.EvaluateAsync(db.IdA, TenantOperationalState.Active, isWrite: true)).Allowed);
        DirectorEntitlementDecision aFrozenRead = await evaluator.EvaluateAsync(
            db.IdA, TenantOperationalState.Active, isWrite: false);
        Assert.False(aFrozenRead.Allowed);
        Assert.Equal(DirectorEntitlementReasonCodes.Frozen, aFrozenRead.ReasonCode);
    }

    // ------------------------------------------------------------ live V22

    [MultiSchoolPostgreSqlFact]
    public async Task V22LiveDbGuardsRejectRollbackRemigrationPreservesCutover()
    {
        await using MultiSchoolFixture db = await MultiSchoolFixture.CreateAsync();
        await RegisterTenantAsync(db.RegistryAdmin, db.IdA, CodeA, db.SchoolA, "ref-a");
        await SeedLegacySubscriptionAsync(db.RegistryAdmin, db.IdA, expired: false);
        await ApplyCoreSchemaAsync(db.RegistryAdmin);

        Guid director = Guid.NewGuid();
        await SeedDirectorAsync(db.RegistryAdmin, director);
        await SeedPersonalTenantAsync(db.RegistryAdmin, db.IdA, director, mode: "Personal");

        // Re-running the registry migration (the restore/rollback shape in
        // V22) must be a no-op for the cutover rows: mode, assignment and
        // licence survive untouched.
        await using (var connection = new NpgsqlConnection(db.RegistryAdmin))
        {
            await connection.OpenAsync();
            await RegistrySchema.MigrateAsync(connection);
        }

        Assert.Equal("Personal", await ScalarStringAsync(db.RegistryAdmin,
            "SELECT mode FROM director.entitlement_sources WHERE tenant_id = @tenant_id",
            ("tenant_id", db.IdA)));
        Assert.Equal(1L, await ScalarLongAsync(db.RegistryAdmin,
            "SELECT count(*) FROM director.assignments WHERE tenant_id = @tenant_id",
            ("tenant_id", db.IdA)));

        // access_generation / credential_version can never decrease (42501).
        long generation = await ScalarLongAsync(db.RegistryAdmin,
            "SELECT access_generation FROM registry.tenants WHERE tenant_id = @tenant_id",
            ("tenant_id", db.IdA));
        long credentialVersion = await ScalarLongAsync(db.RegistryAdmin,
            "SELECT credential_version FROM registry.tenants WHERE tenant_id = @tenant_id",
            ("tenant_id", db.IdA));
        PostgresException generationEx = await Assert.ThrowsAsync<PostgresException>(() =>
            ExecuteAsync(db.RegistryAdmin,
                "UPDATE registry.tenants SET access_generation = @value WHERE tenant_id = @tenant_id",
                ("value", generation - 1), ("tenant_id", db.IdA)));
        Assert.Equal("42501", generationEx.SqlState);
        PostgresException credentialEx = await Assert.ThrowsAsync<PostgresException>(() =>
            ExecuteAsync(db.RegistryAdmin,
                "UPDATE registry.tenants SET credential_version = @value WHERE tenant_id = @tenant_id",
                ("value", credentialVersion - 1), ("tenant_id", db.IdA)));
        Assert.Equal("42501", credentialEx.SqlState);
        Assert.Equal(generation, await ScalarLongAsync(db.RegistryAdmin,
            "SELECT access_generation FROM registry.tenants WHERE tenant_id = @tenant_id",
            ("tenant_id", db.IdA)));

        // Mode strings are exact and case-sensitive (23514 check violation).
        PostgresException modeEx = await Assert.ThrowsAsync<PostgresException>(() =>
            ExecuteAsync(db.RegistryAdmin,
                "UPDATE director.entitlement_sources SET mode = 'personal' WHERE tenant_id = @tenant_id",
                ("tenant_id", db.IdA)));
        Assert.Equal("23514", modeEx.SqlState);
        Assert.Equal("Personal", await ScalarStringAsync(db.RegistryAdmin,
            "SELECT mode FROM director.entitlement_sources WHERE tenant_id = @tenant_id",
            ("tenant_id", db.IdA)));

        // The licence ledger is append-only at the database (42501 trigger).
        Guid operationId = Guid.NewGuid();
        await ExecuteAsync(db.RegistryAdmin, """
            INSERT INTO director.license_ledger (operation_id, director_id, kind, starts_at, ends_at, payment_ref)
            VALUES (@operation_id, @director_id, 'Paid', @starts_at, @ends_at, @payment_ref)
            """,
            ("operation_id", operationId), ("director_id", director),
            ("starts_at", Now.AddDays(-365)), ("ends_at", Now.AddDays(365)),
            ("payment_ref", "synthetic-ref-" + operationId.ToString("N")[..8]));
        PostgresException updateEx = await Assert.ThrowsAsync<PostgresException>(() =>
            ExecuteAsync(db.RegistryAdmin,
                "UPDATE director.license_ledger SET kind = 'Grant' WHERE operation_id = @operation_id",
                ("operation_id", operationId)));
        Assert.Equal("42501", updateEx.SqlState);
        PostgresException deleteEx = await Assert.ThrowsAsync<PostgresException>(() =>
            ExecuteAsync(db.RegistryAdmin,
                "DELETE FROM director.license_ledger WHERE operation_id = @operation_id",
                ("operation_id", operationId)));
        Assert.Equal("42501", deleteEx.SqlState);
        Assert.Equal("Paid", await ScalarStringAsync(db.RegistryAdmin,
            "SELECT kind FROM director.license_ledger WHERE operation_id = @operation_id",
            ("operation_id", operationId)));

        // One granting assignment per tenant, enforced by partial unique index.
        Guid secondDirector = Guid.NewGuid();
        await SeedDirectorAsync(db.RegistryAdmin, secondDirector);
        PostgresException assignmentEx = await Assert.ThrowsAsync<PostgresException>(() =>
            ExecuteAsync(db.RegistryAdmin, """
                INSERT INTO director.assignments (id, director_id, tenant_id, local_user_id, status, version, starts_at, ends_at)
                VALUES (@id, @director_id, @tenant_id, 2, 'Active', 1, @starts_at, NULL)
                """,
                ("id", Guid.NewGuid()), ("director_id", secondDirector),
                ("tenant_id", db.IdA), ("starts_at", Now.AddDays(-30))));
        Assert.Equal("23505", assignmentEx.SqlState);
    }

    // ------------------------------------------------------------ live V30

    [MultiSchoolPostgreSqlFact]
    public async Task V30LiveEvaluatorRechecksAfterCutoffVersionBumpAndExpiryInstant()
    {
        await using MultiSchoolFixture db = await MultiSchoolFixture.CreateAsync();
        await ApplyCoreSchemaAsync(db.RegistryAdmin);

        Guid tenantId = Guid.NewGuid();
        Guid director = Guid.NewGuid();
        await SeedDirectorAsync(db.RegistryAdmin, director);
        await SeedPersonalTenantAsync(db.RegistryAdmin, tenantId, director, mode: "Personal");

        await using NpgsqlDataSource source = NpgsqlDataSource.Create(db.RegistryAdmin);
        var clock = new MutableTestClock(Now);
        var evaluator = new DirectorTenantEntitlementEvaluator(
            legacyStore: null,
            new DirectorEntitlementStore(source),
            clock,
            legacyGateEnabled: false);

        Assert.True((await evaluator.EvaluateAsync(
            tenantId, TenantOperationalState.Active, isWrite: true)).Allowed);

        // Cutoff recorded between calls: the same evaluator instance must
        // deny on the next call -- no cached allow crosses the barrier.
        await ExecuteAsync(db.RegistryAdmin,
            "UPDATE director.assignments SET status = 'Ended' WHERE tenant_id = @tenant_id",
            ("tenant_id", tenantId));
        Assert.False((await evaluator.EvaluateAsync(
            tenantId, TenantOperationalState.Active, isWrite: true)).Allowed);

        await ExecuteAsync(db.RegistryAdmin,
            "UPDATE director.assignments SET status = 'Active', version = 4 WHERE tenant_id = @tenant_id",
            ("tenant_id", tenantId));
        DirectorEntitlementDecision stalePin = await evaluator.EvaluateAsync(
            tenantId, TenantOperationalState.Active, isWrite: true,
            new DirectorEntitlementEvaluationContext(ExpectedAssignmentVersion: 3));
        Assert.False(stalePin.Allowed);
        Assert.Equal(DirectorEntitlementReasonCodes.AssignmentVersionMismatch, stalePin.ReasonCode);
        Assert.True((await evaluator.EvaluateAsync(
            tenantId, TenantOperationalState.Active, isWrite: true,
            new DirectorEntitlementEvaluationContext(ExpectedAssignmentVersion: 4))).Allowed);

        // Half-open licence period: at the exact end instant writes stop
        // (reads continue read-only), driven by the injected clock only.
        clock.Now = new DateTimeOffset(2028, 1, 1, 0, 0, 0, TimeSpan.Zero);
        DirectorEntitlementDecision atExpiryWrite = await evaluator.EvaluateAsync(
            tenantId, TenantOperationalState.Active, isWrite: true);
        Assert.False(atExpiryWrite.Allowed);
        Assert.True(atExpiryWrite.IsReadOnlyOutcome);
        Assert.True((await evaluator.EvaluateAsync(
            tenantId, TenantOperationalState.Active, isWrite: false)).Allowed);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task V30LiveSchoolSessionRecheckedPerRequestAfterRegistrySuspension()
    {
        await using MultiSchoolFixture db = await MultiSchoolFixture.CreateAsync();
        await RegisterTenantAsync(db.RegistryAdmin, db.IdA, CodeA, db.SchoolA, "ref-a");
        await RegisterTenantAsync(db.RegistryAdmin, db.IdB, CodeB, db.SchoolB, "ref-b");
        await SeedLegacySubscriptionAsync(db.RegistryAdmin, db.IdA, expired: false, relativeToRealNow: true);
        await SeedSchoolDataAsync(db.AdminA);
        await ApplyCoreSchemaAsync(db.RegistryAdmin);

        string storageRoot = NewStorageRoot();
        try
        {
            var builder = CompositionTestHost.CreateBuilder("Testing");
            builder.WebHost.UseTestServer();
            builder.Logging.ClearProviders();
            builder.Environment.EnvironmentName = "Testing";
            builder.Configuration["DirectorLicensing:Enabled"] = "true";
            builder.Configuration["Tenancy:SubscriptionEnforcementEnabled"] = "true";
            builder.Configuration["DirectorLicensing:Identity:Delivery"] = "Synthetic";
            builder.Configuration["DirectorLicensing:Identity:Environment"] = "Testing";
            builder.Configuration["PENCIL2_IDENTITY_CS"] = db.RegistryAdmin;
            builder.Configuration["PENCIL2_OWNER_CS"] = db.RegistryAdmin;
            builder.Configuration["PENCIL2_ENTITLEMENT_READER_CS"] = db.RegistryAdmin;
            builder.Configuration["PENCIL2_REPORTS_CS"] = db.RegistryAdmin;
            builder.Configuration["Server:AuthRateLimitPermitLimit"] = "100000";
            builder.Configuration["Server:AuthRateLimitWindowSeconds"] = "60";

            var credentials = new TestCredentials(db.SchoolA, db.SchoolB);
            // The fixture router role may read registry.routing only; the
            // gate-on subscription store shares the host registry source, so
            // (mirroring the Wave9 gate-on wiring) the synthetic lab host is
            // composed over the fixture administrator connection.
            await using WebApplication app = SyntheticSchoolHost.Build(
                builder, db.RegistryAdmin, credentials, storageRoot);
            await app.StartAsync();
            using HttpClient http = app.GetTestClient();

            // Discovery answers on the enabled host regardless of school state
            // (app-version header only; no school code or session needed).
            using (var capabilitiesRequest = new HttpRequestMessage(HttpMethod.Get, "/api/v1/capabilities"))
            {
                capabilitiesRequest.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.AppVersion, Version);
                Assert.Equal(
                    HttpStatusCode.OK,
                    (await http.SendAsync(capabilitiesRequest)).StatusCode);
            }

            LoginResponse login = await LoginOkAsync(http, CodeA);
            using (HttpResponseMessage me = await SendAsync(http, HttpMethod.Get, "/api/v1/auth/me", CodeA, login.SessionToken))
            {
                Assert.Equal(HttpStatusCode.OK, me.StatusCode);
            }

            // Registry suspension between requests: the very next request
            // must be refused by a fresh routing read (503 TenantNotActive),
            // even though the session token itself is untouched.
            await ExecuteAsync(db.RegistryAdmin,
                "UPDATE registry.tenants SET status = 'Suspended' WHERE tenant_id = @tenant_id",
                ("tenant_id", db.IdA));
            using (HttpResponseMessage me = await SendAsync(http, HttpMethod.Get, "/api/v1/auth/me", CodeA, login.SessionToken))
            {
                Assert.Equal(HttpStatusCode.ServiceUnavailable, me.StatusCode);
            }
        }
        finally
        {
            DeleteStorageRoot(storageRoot);
        }
    }

    // ------------------------------------------------------------ pure helpers

    private static DirectorEntitlementDecision Decide(
        RegistrySubscriptionRecord legacy,
        DirectorEntitlementFacts facts,
        bool isWrite) =>
        DirectorEntitlementEvaluator.Decide(
            Now, TenantOperationalState.Active, TenantId, legacy,
            legacyGateEnabled: true, facts, isWrite);

    private static RegistrySubscriptionRecord LegacyRecord(bool expired) => new(
        TenantId,
        SubscriptionState.Active,
        Now.AddYears(-2),
        expired ? Now.AddYears(-1) : Now.AddYears(1),
        graceEndUtc: null,
        retentionEndUtc: null,
        lastRenewalOperationId: null,
        lastSuspensionOperationId: null,
        revision: 1);

    private static DirectorEntitlementFacts PersonalFacts(
        DirectorEntitlementMode mode,
        string licenseKind,
        DateTimeOffset licenseEnd,
        DateTimeOffset? assignmentEndsAt = null,
        string assignmentStatus = "Active")
    {
        var assignment = new DirectorAssignmentSnapshot(
            AssignmentId, DirectorId, TenantId, 1,
            assignmentStatus, 3,
            Now.AddDays(-180), assignmentEndsAt);
        var license = new DirectorLicenseSnapshot(
            DirectorId, licenseKind, Now.AddDays(-180), licenseEnd,
            revision: 1, operationId: Guid.NewGuid());
        return new DirectorEntitlementFacts(
            new DirectorEntitlementModeSnapshot(
                RowPresent: true, Mode: mode, RawMode: mode.ToString(),
                Revision: 1, MigrationOperationId: Guid.NewGuid(), SwitchedAtUtc: Now),
            [assignment],
            new Dictionary<Guid, DirectorLicenseSnapshot?> { [DirectorId] = license },
            new Dictionary<Guid, DirectorTrialSnapshot?>());
    }

    private sealed class MutableTestClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    // ------------------------------------------------------------ live helpers

    [SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "Executes the shipped embedded 00-core.sql migration verbatim against the fixture-owned registry database; no external input reaches the SQL.")]
    private static async Task ApplyCoreSchemaAsync(string adminConnectionString)
    {
        string sql = ReadCoreSchemaSql();
        // Every live tenant request also checks whether the tenant is a trial slot.
        var assembly = typeof(DirectorLicenseHost).Assembly;
        foreach (string name in assembly.GetManifestResourceNames().Where(n =>
                     n.EndsWith(".TrialAllocation.sql", StringComparison.Ordinal) ||
                     n.EndsWith(".SchoolSessions.sql", StringComparison.Ordinal)))
        {
            using var reader = new StreamReader(assembly.GetManifestResourceStream(name)!);
            sql += Environment.NewLine + await reader.ReadToEndAsync();
        }
        await using var connection = new NpgsqlConnection(adminConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private static string ReadCoreSchemaSql()
    {
        // Preferred: the shipped embedded migration resource, which resolves
        // regardless of where the test output directory lives (for example
        // an isolated --artifacts-path outside the repository).
        System.Reflection.Assembly serverAssembly = typeof(DirectorLicenseHost).Assembly;
        string? resourceName = serverAssembly.GetManifestResourceNames()
            .FirstOrDefault(name => name.EndsWith("00-core.sql", StringComparison.Ordinal));
        if (resourceName is not null)
        {
            using Stream stream = serverAssembly.GetManifestResourceStream(resourceName)
                ?? throw new InvalidOperationException($"Embedded resource '{resourceName}' could not be opened.");
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }

        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            string[] roots =
            [
                Path.Combine(directory.FullName, "src", "Pencil2.Server", "DirectorLicensing", "Schema"),
                Path.Combine(directory.FullName, "dotnet", "src", "Pencil2.Server", "DirectorLicensing", "Schema"),
            ];
            foreach (string root in roots)
            {
                string candidate = Path.Combine(root, "00-core.sql");
                if (File.Exists(candidate))
                {
                    return File.ReadAllText(candidate);
                }
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("DirectorLicensing Schema/00-core.sql was not found above the test output directory.");
    }

    private static async Task ExecuteAsync(
        string connectionString, string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach ((string name, object value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await command.ExecuteNonQueryAsync();
    }

    private static async Task<string> ScalarStringAsync(
        string connectionString, string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach ((string name, object value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return Assert.IsType<string>(await command.ExecuteScalarAsync());
    }

    private static async Task<long> ScalarLongAsync(
        string connectionString, string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach ((string name, object value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return Convert.ToInt64(await command.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
    }

    private static async Task RegisterTenantAsync(
        string admin, Guid id, string code, string schoolConnection, string reference)
    {
        await using var connection = new NpgsqlConnection(admin);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("""
            INSERT INTO registry.tenants(tenant_id,login_code_normalized,tenant_kind,display_name,status,
                cluster_id,database_name,credential_ref,credential_version)
            VALUES (@id,@code,'Demo',@code,'Active','synthetic',@database,@reference,1)
            """, connection);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("code", LoginCode.Normalize(code));
        command.Parameters.AddWithValue("database", new NpgsqlConnectionStringBuilder(schoolConnection).Database!);
        command.Parameters.AddWithValue("reference", reference);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task SeedLegacySubscriptionAsync(
        string admin, Guid tenantId, bool expired, bool relativeToRealNow = false)
    {
        DateTimeOffset anchor = relativeToRealNow ? DateTimeOffset.UtcNow : Now;
        await ExecuteAsync(admin, """
            INSERT INTO registry.tenant_subscriptions
                (tenant_id, stored_state, period_start_utc, period_end_utc, revision)
            VALUES (@tenant_id, 'Active', @starts_at, @ends_at, 1)
            """,
            ("tenant_id", tenantId),
            ("starts_at", anchor.AddDays(-365)),
            ("ends_at", expired ? anchor.AddDays(-30) : anchor.AddDays(365)));
    }

    private static async Task SeedDirectorAsync(string admin, Guid directorId)
    {
        await ExecuteAsync(admin, """
            INSERT INTO director.accounts (id, full_name, contact, verified_at, password_hash, status)
            VALUES (@id, @full_name, @contact, @verified_at, 'synthetic-hash', 'Active')
            """,
            ("id", directorId),
            ("full_name", "Synthetic Director"),
            ("contact", "director-" + directorId.ToString("N")[..12] + "@e2e.synthetic"),
            ("verified_at", Now.AddDays(-180)));
    }

    private static async Task SeedPersonalTenantAsync(
        string admin, Guid tenantId, Guid directorId, string mode)
    {
        await ExecuteAsync(admin, """
            INSERT INTO director.licenses (director_id, kind, starts_at, ends_at, revision, operation_id)
            VALUES (@director_id, 'Paid', @starts_at, @ends_at, 1, @operation_id)
            """,
            ("director_id", directorId),
            ("starts_at", new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)),
            ("ends_at", new DateTimeOffset(2028, 1, 1, 0, 0, 0, TimeSpan.Zero)),
            ("operation_id", Guid.NewGuid()));
        await ExecuteAsync(admin, """
            INSERT INTO director.assignments (id, director_id, tenant_id, local_user_id, status, version, starts_at, ends_at)
            VALUES (@id, @director_id, @tenant_id, 1, 'Active', 3, @starts_at, NULL)
            """,
            ("id", Guid.NewGuid()), ("director_id", directorId), ("tenant_id", tenantId),
            ("starts_at", new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)));
        await ExecuteAsync(admin, """
            INSERT INTO director.entitlement_sources (tenant_id, mode, revision, migration_operation_id, switched_at)
            VALUES (@tenant_id, @mode, 1, @operation_id, @switched_at)
            """,
            ("tenant_id", tenantId), ("mode", mode),
            ("operation_id", Guid.NewGuid()), ("switched_at", Now));
    }

    private static async Task SeedSchoolDataAsync(string adminConnection)
    {
        await using var connection = new NpgsqlConnection(adminConnection);
        await connection.OpenAsync();

        await using (var insert = connection.CreateCommand())
        {
            insert.CommandText = """
                INSERT INTO users(id,name,full_name,email,role,password_hash,disabled,must_change_password,revision,created_at)
                VALUES (1,'directeur','directeur','directeur@school.local',@role,@hash,false,false,0,'2026-12-13T10:00:00.000Z')
                """;
            insert.Parameters.AddWithValue("role", Roles.Directeur);
            insert.Parameters.AddWithValue("hash", Hasher.Hash(DirectorPassword));
            await insert.ExecuteNonQueryAsync();
        }

        await using var seed = new NpgsqlCommand("""
            INSERT INTO school_identity(key,value) VALUES ('logo','logo-seed');
            INSERT INTO school_years(school_year,state,start_date,end_date,created_at,updated_at)
                VALUES ('2026/2027','active','2026-08-01','2027-07-31','2026-12-13T10:00:00.000Z','2026-12-13T10:00:00.000Z');
            INSERT INTO cycles(code,label_ar,sort_order,is_active,created_at,updated_at)
                VALUES ('secondary_collegial','إعدادي',2,true,'2026-12-13T10:00:00.000Z','2026-12-13T10:00:00.000Z');
            INSERT INTO education_levels(level_code,cycle_code,label_ar,sort_order,is_active,is_wildcard,created_at,updated_at)
                VALUES ('1AC','secondary_collegial','الأولى',1,true,false,'2026-12-13T10:00:00.000Z','2026-12-13T10:00:00.000Z');
            INSERT INTO sections(section_code,raw_name,normalized_name,cycle_code,level_code,school_year,is_active,
                                 normalizer_version,created_at,updated_at)
                VALUES ('1APIC-1','1APIC-1','1apic-1','secondary_collegial','1AC','2026/2027',true,1,'2026-12-13T10:00:00.000Z','2026-12-13T10:00:00.000Z')
            """, connection);
        await seed.ExecuteNonQueryAsync();
    }

    // -------------------------------------------------------------- http/API

    private sealed class TestCredentials(string schoolA, string schoolB) : ITenantCredentialResolver
    {
        public Task<string> ResolveAsync(
            string clusterId, string credentialRef, long credentialVersion, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult((clusterId, credentialRef, credentialVersion) switch
            {
                ("synthetic", "ref-a", 1) => schoolA,
                ("synthetic", "ref-b", 1) => schoolB,
                _ => throw new InvalidOperationException("Unknown synthetic credential reference."),
            });
        }
    }

    private string NewStorageRoot()
    {
        string root = Path.Combine(
            Path.GetTempPath(), "pencil2-e2e-antirollback-storage-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        _tempRoots.Add(root);
        return root;
    }

    private static void DeleteStorageRoot(string root)
    {
        try
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static HttpRequestMessage CredentialRequest(
        HttpMethod method, string path, string? code, string? token = null, object? body = null)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.AppVersion, Version);
        if (code is not null)
        {
            request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.SchoolCode, code);
        }

        if (token is not null)
        {
            request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.SessionToken, token);
        }

        request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.CycleCode, "secondary_collegial");
        if (body is not null)
        {
            request.Content = JsonContent.Create(body, options: JsonOptions);
        }

        return request;
    }

    private static Task<HttpResponseMessage> SendAsync(
        HttpClient http, HttpMethod method, string path, string? code, string? token) =>
        http.SendAsync(CredentialRequest(method, path, code, token));

    private static async Task<LoginResponse> LoginOkAsync(HttpClient http, string code)
    {
        using HttpRequestMessage request = CredentialRequest(
            HttpMethod.Post, "/api/v1/auth/login", code,
            body: new LoginRequest("directeur", DirectorPassword));
        using HttpResponseMessage response = await http.SendAsync(request);
        string responseBody = await response.Content.ReadAsStringAsync();
        Assert.True(
            response.StatusCode == HttpStatusCode.OK,
            $"Login for {code} returned {(int)response.StatusCode}: {responseBody}");
        LoginResponse? body = JsonSerializer.Deserialize<LoginResponse>(responseBody, JsonOptions);
        Assert.NotNull(body);
        Assert.False(string.IsNullOrWhiteSpace(body!.SessionToken));
        return body;
    }
}
