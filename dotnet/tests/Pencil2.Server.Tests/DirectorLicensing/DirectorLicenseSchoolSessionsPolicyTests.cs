using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Pencil2.Application.Auth;
using Pencil2.Contracts.Tenancy;
using Pencil2.Domain.Common;
using Pencil2.Domain.Identity;
using Pencil2.Infrastructure.Auth;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Encryption;
using Pencil2.Infrastructure.Repositories;
using Pencil2.Server.DirectorLicensing;
using Pencil2.Server.Persistence;
using Pencil2.Server.Security;
using Pencil2.Server.Tenancy;
using Xunit;

namespace Pencil2.Server.Tests.DirectorLicensing;

/// <summary>
/// Stage 11 pure decisions plus the durable seams around them (V03/V10/V15/
/// V25/V28/V30 core): assignment open requires a verified director, an
/// enabled tenant with a school profile, a Personal entitlement mode and a
/// currently enabled Paid/Grant licence; ongoing access re-checks version,
/// window/cutoff, archive and licence live. Legacy/Shadow tenants pass
/// through untouched. Synthetic data only; reference cutoff
/// 2027-01-01T10:00:00Z from verification.md section 2.
/// </summary>
public sealed class DirectorLicenseSchoolSessionsPolicyTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Cutoff = new(2027, 1, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset LicenseEnd = new(2027, 6, 1, 10, 0, 0, TimeSpan.Zero);

    private static readonly Guid DirectorId = Guid.NewGuid();
    private static readonly Guid TenantId = Guid.NewGuid();
    private static readonly Guid AssignmentId = Guid.NewGuid();
    private const long LocalUserId = 7;
    private const long AssignmentVersion = 3;
    private const long AccessGeneration = 5;

    // ------------------------------------------------------------- open

    [Fact]
    public void OpenAllowedActiveAssignmentWithEnabledTenantProfileAndPaidLicense()
    {
        SchoolSessionDecision decision = SchoolSessionPolicy.DecideOpen(Now, OpenSnapshot());

        Assert.Equal(SchoolSessionDecisionKind.Allowed, decision.Kind);
    }

    [Fact]
    public void OpenDeniedUntilVerifiedAssignmentIsActivatedEvenWithGrantLicense()
    {
        SchoolSessionDecision decision = SchoolSessionPolicy.DecideOpen(
            Now,
            OpenSnapshot(assignment: Assignment(status: "Verified"), license: License(kind: "Grant")));

        Assert.Equal(SchoolSessionDecisionKind.Denied, decision.Kind);
        Assert.Equal(SchoolSessionDecisionKind.Denied, SchoolSessionPolicy.DecideOpen(
            Now, OpenSnapshot(account: new SchoolSessionAccountSnapshot(true, "Suspended"))).Kind);
    }

    [Fact]
    public void OpenAllowedEndingAssignmentBeforeProvenCutoff()
    {
        SchoolSessionDecision decision = SchoolSessionPolicy.DecideOpen(
            Now,
            OpenSnapshot(assignment: Assignment(status: "Ending")));

        Assert.Equal(SchoolSessionDecisionKind.Allowed, decision.Kind);
    }

    [Fact]
    public void OpenNotFoundWhenAssignmentMissingOrOwnedByAnotherDirector()
    {
        SchoolSessionDecision decision = SchoolSessionPolicy.DecideOpen(Now, snapshot: null);

        Assert.Equal(SchoolSessionDecisionKind.NotFound, decision.Kind);
        Assert.Equal("ASSIGNMENT_NOT_FOUND", decision.ReasonCode);
    }

    [Fact]
    public void OpenDeniedForUnverifiedOrClosedDirectorAccount()
    {
        SchoolSessionDecision unverified = SchoolSessionPolicy.DecideOpen(
            Now, OpenSnapshot(account: new SchoolSessionAccountSnapshot(Verified: false, Status: "Pending")));
        SchoolSessionDecision closed = SchoolSessionPolicy.DecideOpen(
            Now, OpenSnapshot(account: new SchoolSessionAccountSnapshot(Verified: true, Status: "Closed")));

        Assert.Equal("DIRECTOR_NOT_VERIFIED", unverified.ReasonCode);
        Assert.Equal("DIRECTOR_NOT_VERIFIED", closed.ReasonCode);
    }

    [Fact]
    public void OpenDeniedForEndedOrNonActiveAssignment()
    {
        SchoolSessionDecision ended = SchoolSessionPolicy.DecideOpen(
            Now, OpenSnapshot(assignment: Assignment(status: "Ended")));
        SchoolSessionDecision revoked = SchoolSessionPolicy.DecideOpen(
            Now, OpenSnapshot(assignment: Assignment(status: "Revoked")));

        Assert.Equal("ASSIGNMENT_ENDED", ended.ReasonCode);
        Assert.Equal("ASSIGNMENT_NOT_ACTIVE", revoked.ReasonCode);
    }

    [Fact]
    public void OpenDeniedAtCutoffInstantAllowedAtStartInstant()
    {
        var assignment = Assignment(startsAt: Now, endsAtUs: Cutoff);
        SchoolSessionDecision atCutoff = SchoolSessionPolicy.DecideOpen(
            Cutoff, OpenSnapshot(assignment: assignment));
        SchoolSessionDecision atStart = SchoolSessionPolicy.DecideOpen(
            Now, OpenSnapshot(assignment: assignment));
        SchoolSessionDecision beforeStart = SchoolSessionPolicy.DecideOpen(
            Now.AddSeconds(-1), OpenSnapshot(assignment: assignment));

        Assert.Equal("ASSIGNMENT_CUTOFF_PASSED", atCutoff.ReasonCode);
        Assert.Equal(SchoolSessionDecisionKind.Allowed, atStart.Kind);
        Assert.Equal("ASSIGNMENT_NOT_STARTED", beforeStart.ReasonCode);
    }

    [Fact]
    public void OpenDeniedWithoutLinkedLocalUserOrSchoolProfile()
    {
        SchoolSessionDecision unlinked = SchoolSessionPolicy.DecideOpen(
            Now, OpenSnapshot(assignment: Assignment(localUserId: null)));
        SchoolSessionDecision noProfile = SchoolSessionPolicy.DecideOpen(
            Now, OpenSnapshot(profileExists: false));

        Assert.Equal("LOCAL_USER_NOT_LINKED", unlinked.ReasonCode);
        Assert.Equal("SCHOOL_PROFILE_MISSING", noProfile.ReasonCode);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Legacy")]
    [InlineData("Shadow")]
    public void OpenDeniedWhenTenantNotMigratedToPersonal(string? mode)
    {
        SchoolSessionDecision decision = SchoolSessionPolicy.DecideOpen(Now, OpenSnapshot(mode: mode));

        Assert.Equal(SchoolSessionDecisionKind.Denied, decision.Kind);
        Assert.Equal("ENTITLEMENT_MODE_NOT_PERSONAL", decision.ReasonCode);
    }

    [Fact]
    public void OpenDeniedForFrozenTenant()
    {
        SchoolSessionDecision decision = SchoolSessionPolicy.DecideOpen(Now, OpenSnapshot(mode: "Frozen"));

        Assert.Equal("TENANT_FROZEN", decision.ReasonCode);
    }

    [Fact]
    public void OpenDeniedForArchivedSchoolAllowedAfterRestored()
    {
        SchoolSessionDecision sealedArchive = SchoolSessionPolicy.DecideOpen(
            Now,
            OpenSnapshot(archive: new SchoolSessionArchiveSnapshot("Sealed", 2, Cutoff.AddDays(90))));
        SchoolSessionDecision restored = SchoolSessionPolicy.DecideOpen(
            Now,
            OpenSnapshot(archive: new SchoolSessionArchiveSnapshot("Restored", 2, Cutoff.AddDays(90))));

        Assert.Equal("SCHOOL_ARCHIVED", sealedArchive.ReasonCode);
        Assert.Equal(SchoolSessionDecisionKind.Allowed, restored.Kind);
    }

    [Fact]
    public void OpenDeniedForTrialOrExpiredOrMissingLicense()
    {
        SchoolSessionDecision trial = SchoolSessionPolicy.DecideOpen(
            Now, OpenSnapshot(license: License(kind: "Trial")));
        SchoolSessionDecision expiredAtEnd = SchoolSessionPolicy.DecideOpen(
            LicenseEnd, OpenSnapshot());
        SchoolSessionDecision missing = SchoolSessionPolicy.DecideOpen(
            Now, OpenSnapshot(license: null, licenseSupplied: true));
        SchoolSessionDecision notStarted = SchoolSessionPolicy.DecideOpen(
            Now, OpenSnapshot(license: License(startsAt: Now.AddDays(1))));

        Assert.Equal("LICENSE_TRIAL_WORKSPACE_REQUIRED", trial.ReasonCode);
        Assert.Equal("LICENSE_EXPIRED", expiredAtEnd.ReasonCode);
        Assert.Equal("LICENSE_MISSING", missing.ReasonCode);
        Assert.Equal("LICENSE_NOT_STARTED", notStarted.ReasonCode);
    }

    // ------------------------------------------------------------- access

    [Theory]
    [InlineData(null)]
    [InlineData("Legacy")]
    [InlineData("Shadow")]
    public void AccessLegacyPassThroughForUnmigratedTenants(string? mode)
    {
        // Even a stale binding/version must not change today's behaviour
        // before migration (V25): comparison-only Shadow stays legacy.
        SchoolSessionDecision decision = SchoolSessionPolicy.DecideAccess(
            Now,
            AccessSnapshot(
                mode: mode,
                binding: Binding(assignmentVersion: 1),
                assignment: Assignment(version: 99, status: "Ended")));

        Assert.Equal(SchoolSessionDecisionKind.LegacyPassThrough, decision.Kind);
    }

    [Fact]
    public void AccessDeniedForFrozenTenantEvenForUnboundStaff()
    {
        SchoolSessionDecision decision = SchoolSessionPolicy.DecideAccess(
            Now, AccessSnapshot(mode: "Frozen", binding: null, bindingSupplied: true, directeur: false));

        Assert.Equal("TENANT_FROZEN", decision.ReasonCode);
    }

    [Fact]
    public void AccessDeniedForUnknownEntitlementMode()
    {
        SchoolSessionDecision decision = SchoolSessionPolicy.DecideAccess(
            Now, AccessSnapshot(mode: "Martian"));

        Assert.Equal("ENTITLEMENT_MODE_UNKNOWN", decision.ReasonCode);
    }

    [Fact]
    public void AccessStaffAllowedWithoutBindingDirecteurDeniedWithoutBindingInPersonalTenant()
    {
        // V15 core: staff keep local accounts in a migrated tenant; a
        // directeur session that did not come from assignment open (local
        // password, newly created or promoted local directeur) is refused.
        SchoolSessionDecision staff = SchoolSessionPolicy.DecideAccess(
            Now, AccessSnapshot(binding: null, bindingSupplied: true, directeur: false));
        SchoolSessionDecision directeur = SchoolSessionPolicy.DecideAccess(
            Now, AccessSnapshot(binding: null, bindingSupplied: true, directeur: true));

        Assert.Equal(SchoolSessionDecisionKind.Allowed, staff.Kind);
        Assert.Equal("ASSIGNMENT_SESSION_REQUIRED", directeur.ReasonCode);
    }

    [Fact]
    public void AccessBoundDirecteurAllowedWhenAssignmentVersionWindowAndLicenseCurrent()
    {
        SchoolSessionDecision decision = SchoolSessionPolicy.DecideAccess(Now, AccessSnapshot());

        Assert.Equal(SchoolSessionDecisionKind.Allowed, decision.Kind);
    }

    [Fact]
    public void AccessDeniedWhenAssignmentVersionAdvancedBeforeNextRequest()
    {
        SchoolSessionDecision decision = SchoolSessionPolicy.DecideAccess(
            Now,
            AccessSnapshot(
                binding: Binding(),
                assignment: Assignment(version: AssignmentVersion + 1)));

        Assert.Equal("ASSIGNMENT_VERSION_STALE", decision.ReasonCode);
    }

    [Fact]
    public void AccessDeniedAtAssignmentCutoffEvenWithoutLifecycleWorker()
    {
        var assignment = Assignment(endsAtUs: Cutoff);
        SchoolSessionDecision atCutoff = SchoolSessionPolicy.DecideAccess(
            Cutoff, AccessSnapshot(assignment: assignment));
        SchoolSessionDecision justBefore = SchoolSessionPolicy.DecideAccess(
            Cutoff.AddSeconds(-1), AccessSnapshot(assignment: assignment));

        Assert.Equal("ASSIGNMENT_CUTOFF_PASSED", atCutoff.ReasonCode);
        Assert.Equal(SchoolSessionDecisionKind.Allowed, justBefore.Kind);
    }

    [Fact]
    public void AccessDeniedWhenBindingGenerationOrIdentityMismatches()
    {
        SchoolSessionDecision generation = SchoolSessionPolicy.DecideAccess(
            Now, AccessSnapshot(binding: Binding(accessGeneration: AccessGeneration + 1)));
        SchoolSessionDecision localUser = SchoolSessionPolicy.DecideAccess(
            Now, AccessSnapshot(binding: Binding(localUserId: LocalUserId + 1)));
        SchoolSessionDecision tenant = SchoolSessionPolicy.DecideAccess(
            Now, AccessSnapshot(binding: Binding(tenantId: Guid.NewGuid())));
        SchoolSessionDecision assignmentOwned = SchoolSessionPolicy.DecideAccess(
            Now, AccessSnapshot(assignment: Assignment(directorId: Guid.NewGuid())));

        Assert.Equal("SESSION_GENERATION_STALE", generation.ReasonCode);
        Assert.Equal("SESSION_BINDING_MISMATCH", localUser.ReasonCode);
        Assert.Equal("SESSION_BINDING_MISMATCH", tenant.ReasonCode);
        Assert.Equal("ASSIGNMENT_BINDING_MISMATCH", assignmentOwned.ReasonCode);
    }

    [Fact]
    public void AccessDeniedWhenAssignmentMissingEndedOrAccountUnverified()
    {
        SchoolSessionDecision missing = SchoolSessionPolicy.DecideAccess(
            Now, AccessSnapshot(assignment: null, assignmentSupplied: true));
        SchoolSessionDecision ended = SchoolSessionPolicy.DecideAccess(
            Now, AccessSnapshot(assignment: Assignment(status: "Ended")));
        SchoolSessionDecision unverified = SchoolSessionPolicy.DecideAccess(
            Now, AccessSnapshot(account: null, accountSupplied: true));

        Assert.Equal("ASSIGNMENT_NOT_FOUND", missing.ReasonCode);
        Assert.Equal("ASSIGNMENT_ENDED", ended.ReasonCode);
        Assert.Equal("DIRECTOR_NOT_VERIFIED", unverified.ReasonCode);
    }

    [Fact]
    public void AccessDeniedWhenProfileMissingOrSchoolArchived()
    {
        SchoolSessionDecision noProfile = SchoolSessionPolicy.DecideAccess(
            Now, AccessSnapshot(profileExists: false));
        SchoolSessionDecision archived = SchoolSessionPolicy.DecideAccess(
            Now,
            AccessSnapshot(archive: new SchoolSessionArchiveSnapshot("Archiving", 1, Cutoff.AddDays(90))));

        Assert.Equal("SCHOOL_PROFILE_MISSING", noProfile.ReasonCode);
        Assert.Equal("SCHOOL_ARCHIVED", archived.ReasonCode);
    }

    [Fact]
    public void AccessLicenseExpiredReadOnlyWhileAssignmentStillValid()
    {
        // Spec section 7: expiry alone (assignment continuing, school open)
        // keeps reads/exports; the caller refuses inventory-gated writes.
        SchoolSessionDecision atEnd = SchoolSessionPolicy.DecideAccess(
            LicenseEnd, AccessSnapshot());
        SchoolSessionDecision beforeEnd = SchoolSessionPolicy.DecideAccess(
            LicenseEnd.AddSeconds(-1), AccessSnapshot());
        SchoolSessionDecision missing = SchoolSessionPolicy.DecideAccess(
            Now, AccessSnapshot(license: null, licenseSupplied: true));
        SchoolSessionDecision trial = SchoolSessionPolicy.DecideAccess(
            Now, AccessSnapshot(license: License(kind: "Trial")));

        Assert.Equal(SchoolSessionDecisionKind.ReadOnlyLicenseExpired, atEnd.Kind);
        Assert.Equal("LICENSE_EXPIRED", atEnd.ReasonCode);
        Assert.Equal(SchoolSessionDecisionKind.Allowed, beforeEnd.Kind);
        Assert.Equal("LICENSE_MISSING", missing.ReasonCode);
        Assert.Equal("LICENSE_NOT_ENABLED", trial.ReasonCode);
    }

    [Fact]
    public void DeletedArchiveAllowsOnlyStrictlyNewerGenerationForOpenAndAccess()
    {
        foreach (string status in new[] { "OperationallyDeleted", "BackupExpiryVerified" })
        {
            var deletedArchive = new SchoolSessionArchiveSnapshot(status, 42, Cutoff.AddDays(90), AccessGeneration + 1);
            Assert.Equal("SCHOOL_ARCHIVED", SchoolSessionPolicy.DecideOpen(Now,
                OpenSnapshot(archive: deletedArchive with { ReplacementAccessGeneration = null })).ReasonCode);

            SchoolSessionDecision openAllowed = SchoolSessionPolicy.DecideOpen(
                Now,
                OpenSnapshot(archive: deletedArchive));
            Assert.Equal(SchoolSessionDecisionKind.Allowed, openAllowed.Kind);

            SchoolSessionDecision staleGenerationAccess = SchoolSessionPolicy.DecideAccess(
                Now,
                AccessSnapshot(archive: deletedArchive));
            Assert.Equal("SCHOOL_ARCHIVED", staleGenerationAccess.ReasonCode);

            SchoolSessionDecision newerGenerationAccess = SchoolSessionPolicy.DecideAccess(
                Now,
                new SchoolSessionAccessSnapshot(
                    "Personal",
                    Binding(accessGeneration: AccessGeneration + 1),
                    LocalUserId,
                    true,
                    TenantId,
                    AccessGeneration + 1,
                    Assignment(),
                    new SchoolSessionAccountSnapshot(Verified: true, Status: "Active"),
                    true,
                    License(),
                    deletedArchive));
            Assert.Equal(SchoolSessionDecisionKind.Allowed, newerGenerationAccess.Kind);
        }
    }

    // ------------------------------------------------- snapshot factories

    private static SchoolSessionAssignmentSnapshot Assignment(
        string status = "Active",
        long version = AssignmentVersion,
        long? localUserId = LocalUserId,
        Guid directorId = default,
        Guid tenantId = default,
        DateTimeOffset? startsAt = null,
        DateTimeOffset? endsAtUs = null) =>
        new(
            AssignmentId,
            directorId == Guid.Empty ? DirectorId : directorId,
            tenantId == Guid.Empty ? TenantId : tenantId,
            localUserId,
            status,
            version,
            startsAt ?? Now.AddDays(-30),
            endsAtUs ?? Cutoff.AddYears(2));

    private static SchoolSessionLicenseSnapshot License(
        string kind = "Paid",
        DateTimeOffset? startsAt = null,
        DateTimeOffset? endsAt = null) =>
        new(kind, startsAt ?? Now.AddDays(-30), endsAt ?? LicenseEnd);

    private static SchoolSessionOpenSnapshot OpenSnapshot(
        SchoolSessionAccountSnapshot? account = null,
        SchoolSessionAssignmentSnapshot? assignment = null,
        bool profileExists = true,
        string? mode = "Personal",
        SchoolSessionLicenseSnapshot? license = null,
        SchoolSessionArchiveSnapshot? archive = null,
        bool licenseSupplied = false) =>
        new(
            account ?? new SchoolSessionAccountSnapshot(Verified: true, Status: "Active"),
            assignment ?? Assignment(),
            profileExists,
            mode,
            licenseSupplied ? license : license ?? License(),
            archive);

    private static SchoolSessionBindingRecord Binding(
        long assignmentVersion = AssignmentVersion,
        Guid tenantId = default,
        long localUserId = LocalUserId,
        long accessGeneration = AccessGeneration) =>
        new(
            "AB12",
            AssignmentId,
            assignmentVersion,
            DirectorId,
            tenantId == Guid.Empty ? TenantId : tenantId,
            localUserId,
            accessGeneration,
            Now);

    private static SchoolSessionAccessSnapshot AccessSnapshot(
        string? mode = "Personal",
        SchoolSessionBindingRecord? binding = null,
        bool bindingSupplied = false,
        bool directeur = true,
        SchoolSessionAssignmentSnapshot? assignment = null,
        bool assignmentSupplied = false,
        SchoolSessionAccountSnapshot? account = null,
        bool accountSupplied = false,
        bool profileExists = true,
        SchoolSessionLicenseSnapshot? license = null,
        bool licenseSupplied = false,
        SchoolSessionArchiveSnapshot? archive = null)
    {
        if (!bindingSupplied && binding is null)
        {
            binding = Binding();
        }

        return new SchoolSessionAccessSnapshot(
            mode,
            binding,
            LocalUserId,
            directeur,
            TenantId,
            AccessGeneration,
            assignmentSupplied ? assignment : assignment ?? Assignment(),
            accountSupplied ? account : account ?? new SchoolSessionAccountSnapshot(Verified: true, Status: "Active"),
            profileExists,
            licenseSupplied ? license : license ?? License(),
            archive);
    }

    // ---------------------------------------------- DbOpaqueSessionStore

    [Fact]
    public async Task CreateForAssignmentWithoutBindingStoreFailsClosedAndIssuesNothing()
    {
        (DbOpaqueSessionStore store, StubOperationalFactory factory, string path) =
            await CreateOperationalStoreAsync(bindingStore: null);
        try
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => store.CreateForAssignmentAsync(
                LocalUserId, "director", null, Roles.Directeur, ["collegial"],
                AssignmentId, AssignmentVersion, DirectorId));

            await using ServerOperationalDbContext db = factory.CreateDbContext();
            Assert.Equal(0, await db.Sessions.CountAsync());
        }
        finally
        {
            DeleteSqlite(path);
        }
    }

    [Fact]
    public async Task CreateForAssignmentWithBindingStoreRecordsBindingAndRevokeCleansBoth()
    {
        var bindings = new FakeBindingStore();
        (DbOpaqueSessionStore store, _, string path) = await CreateOperationalStoreAsync(bindings);
        try
        {
            (string rawToken, OpaqueSessionRecord session) = await store.CreateForAssignmentAsync(
                LocalUserId, "director", null, Roles.Directeur, ["collegial"],
                AssignmentId, AssignmentVersion, DirectorId);

            SchoolSessionBindingRecord? recorded = await bindings.FindByTokenHashAsync(session.TokenHash);
            Assert.NotNull(recorded);
            Assert.Equal(AssignmentId, recorded.AssignmentId);
            Assert.Equal(AssignmentVersion, recorded.AssignmentVersion);
            Assert.Equal(DirectorId, recorded.DirectorId);
            Assert.Equal(LocalUserId, recorded.LocalUserId);

            await store.RevokeAsync(rawToken);
            Assert.Null(await bindings.FindByTokenHashAsync(session.TokenHash));
            Assert.Null(await store.ValidateWithoutTouchAsync(rawToken));
            Assert.Equal(0, await store.RevokeAssignmentSessionsAsync(AssignmentId));
        }
        finally
        {
            DeleteSqlite(path);
        }
    }

    [Fact]
    public async Task CreateForAssignmentWhenBindingRecordFailsSessionIsRevokedAndFailurePropagates()
    {
        var bindings = new FakeBindingStore { FailOnRecord = true };
        (DbOpaqueSessionStore store, StubOperationalFactory factory, string path) =
            await CreateOperationalStoreAsync(bindings);
        try
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => store.CreateForAssignmentAsync(
                LocalUserId, "director", null, Roles.Directeur, ["collegial"],
                AssignmentId, AssignmentVersion, DirectorId));

            await using ServerOperationalDbContext db = factory.CreateDbContext();
            Assert.Equal(0, await db.Sessions.CountAsync());
        }
        finally
        {
            DeleteSqlite(path);
        }
    }

    private static async Task<(DbOpaqueSessionStore Store, StubOperationalFactory Factory, string Path)>
        CreateOperationalStoreAsync(ISchoolSessionBindingStore? bindingStore)
    {
        string path = Path.Combine(Path.GetTempPath(), $"pencil2-school-session-{Guid.NewGuid():N}.db");
        SqliteConnectionFactory.EnsureInitialized();
        DbContextOptions<ServerOperationalDbContext> options = new DbContextOptionsBuilder<ServerOperationalDbContext>()
            .UseSqlite(SqliteConnectionFactory.BuildConnectionString(path))
            .AddInterceptors(new SqlitePragmaInterceptor(static () => null, encryptionEnabled: false))
            .Options;
        var factory = new StubOperationalFactory(options);
        await using (ServerOperationalDbContext db = factory.CreateDbContext())
        {
            await db.EnsureOperationalSchemaAsync();
        }

        var store = new DbOpaqueSessionStore(
            factory,
            TimeProvider.System,
            Options.Create(new ServerOptions()),
            ambient: null,
            tenant: null,
            assignmentBindings: bindingStore);
        return (store, factory, path);
    }

    private sealed class StubOperationalFactory(DbContextOptions<ServerOperationalDbContext> options)
        : IDbContextFactory<ServerOperationalDbContext>
    {
        public ServerOperationalDbContext CreateDbContext() => new(options);

        public Task<ServerOperationalDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(CreateDbContext());
    }

    private sealed class FakeBindingStore : ISchoolSessionBindingStore
    {
        private readonly Dictionary<string, SchoolSessionBindingRecord> _byToken = new(StringComparer.Ordinal);

        internal bool FailOnRecord { get; init; }

        public Task RecordAsync(SchoolSessionBindingRecord binding, CancellationToken ct = default)
        {
            if (FailOnRecord)
            {
                throw new InvalidOperationException("Synthetic binding-store failure.");
            }

            _byToken[binding.TokenHash] = binding;
            return Task.CompletedTask;
        }

        public Task<SchoolSessionBindingRecord?> FindByTokenHashAsync(string tokenHash, CancellationToken ct = default) =>
            Task.FromResult(_byToken.TryGetValue(tokenHash, out SchoolSessionBindingRecord? value) ? value : null);

        public Task DeleteByTokenHashAsync(string tokenHash, CancellationToken ct = default)
        {
            _byToken.Remove(tokenHash);
            return Task.CompletedTask;
        }

        public Task<int> RevokeForAssignmentAsync(Guid assignmentId, CancellationToken ct = default)
        {
            List<string> keys = _byToken
                .Where(pair => pair.Value.AssignmentId == assignmentId)
                .Select(pair => pair.Key)
                .ToList();
            foreach (string key in keys)
            {
                _byToken.Remove(key);
            }

            return Task.FromResult(keys.Count);
        }
    }

    // ------------------------------------------- OfficeBindingStore (SQLite)

    [Fact]
    public async Task V17ReapproveRetiresPredecessorKeyAndAllowsExactlyOneRedemption()
    {
        var (path, factory, original, bindingId, secret) = await CreateOfficeSchoolAsync(personallyManaged: false);
        try
        {
            CancellationToken ct = CancellationToken.None;
            Assert.True(await original.SuspendBindingForAssignmentAsync(TenantId, bindingId, AssignmentId, 1, ct));
            Guid successor = Guid.NewGuid();
            var store = CreateOfficeStore(factory, new FakeValidator("Personal", successor));
            var denied = await store.ReapproveSuspendedOfficeAsync(TenantId, "DEMO-A", bindingId, 1, "director", AssignmentId, null, ct);
            Assert.Null(denied.Response);
            var issued = await store.ReapproveSuspendedOfficeAsync(TenantId, "DEMO-A", bindingId, 1, "director", successor, null, ct);
            Assert.NotNull(issued.Response);
            Assert.Equal(OfficeBindingValidationStatus.Revoked, (await store.ValidateBindingAsync(
                TenantId, bindingId, secret, includeSchoolIdentity: false, ct)).Status);
            string code = issued.Response.EnrollmentToken;
            var redeemed = await store.RedeemEnrollmentAsync(TenantId, "DEMO-A", code, "Office", ct);
            Assert.Equal(RedeemEnrollmentOutcomeKind.Succeeded, redeemed.Kind);
            Assert.NotNull(redeemed.Credentials);
            Assert.NotEqual(bindingId, redeemed.Credentials.BindingId);
            Assert.NotEqual(secret, redeemed.Credentials.BindingSecret);
            Assert.Equal(RedeemEnrollmentOutcomeKind.InvalidEnrollment,
                (await store.RedeemEnrollmentAsync(TenantId, "DEMO-A", code, "Office", ct)).Kind);
            Assert.Null((await store.ReapproveSuspendedOfficeAsync(TenantId, "DEMO-A", bindingId, 1, "director", successor, null, ct)).Response);
        }
        finally
        {
            DeleteSqlite(path);
        }
    }

    [Fact]
    public async Task SuspendedOfficeBindingDeniedUntilMatchingAssignmentClears()
    {
        (string path, Pencil2DbContextFactory factory, OfficeBindingStore store, Guid bindingId, string secret) =
            await CreateOfficeSchoolAsync(personallyManaged: false);
        try
        {
            Guid tenantId = TenantId;
            Assert.Equal(
                OfficeBindingValidationStatus.Active,
                (await store.ValidateBindingAsync(tenantId, bindingId, secret, includeSchoolIdentity: false, CancellationToken.None))
                    .Status);

            Assert.True(await store.SuspendBindingForAssignmentAsync(tenantId, bindingId, AssignmentId, actorUserId: 1, CancellationToken.None));
            Assert.Equal(
                OfficeBindingValidationStatus.Revoked,
                (await store.ValidateBindingAsync(tenantId, bindingId, secret, includeSchoolIdentity: false, CancellationToken.None))
                    .Status);

            string tokenHash = new string('A', 64);
            await SeedSessionPinAsync(factory, tenantId, tokenHash, bindingId);
            Assert.False(await store.ValidateSessionBindingAsync(
                tenantId, tokenHash, bindingId, requireBinding: false, CancellationToken.None));

            // Wrong assignment cannot clear another assignment's suspension.
            Assert.False(await store.ClearAssignmentSuspensionAsync(
                tenantId, bindingId, Guid.NewGuid(), actorUserId: 1, CancellationToken.None));
            Assert.Equal(
                OfficeBindingValidationStatus.Revoked,
                (await store.ValidateBindingAsync(tenantId, bindingId, secret, includeSchoolIdentity: false, CancellationToken.None))
                    .Status);

            Assert.True(await store.ClearAssignmentSuspensionAsync(tenantId, bindingId, AssignmentId, actorUserId: 1, CancellationToken.None));
            Assert.Equal(
                OfficeBindingValidationStatus.Active,
                (await store.ValidateBindingAsync(tenantId, bindingId, secret, includeSchoolIdentity: false, CancellationToken.None))
                    .Status);
            Assert.True(await store.ValidateSessionBindingAsync(
                tenantId, tokenHash, bindingId, requireBinding: false, CancellationToken.None));
        }
        finally
        {
            DeleteSqlite(path);
        }
    }

    [Fact]
    public async Task BindDirecteurPersonallyManagedDirectorMaskedAsInvalidCredentials()
    {
        (string path, _, OfficeBindingStore store, _, _) =
            await CreateOfficeSchoolAsync(personallyManaged: true);
        try
        {
            BindDirecteurOutcome outcome = await store.BindWithDirecteurAsync(
                TenantId, "DEMO-A", "Office", "director", "DirectorPassword#1", CancellationToken.None);

            Assert.Equal(BindDirecteurOutcomeKind.InvalidCredentials, outcome.Kind);
            Assert.Null(outcome.Credentials);
        }
        finally
        {
            DeleteSqlite(path);
        }
    }

    [Fact]
    public async Task BindDirecteurLegacyDirectorKeepsTodaysBehaviour()
    {
        (string path, _, OfficeBindingStore store, _, _) =
            await CreateOfficeSchoolAsync(personallyManaged: false);
        try
        {
            BindDirecteurOutcome outcome = await store.BindWithDirecteurAsync(
                TenantId, "DEMO-A", "Office", "director", "DirectorPassword#1", CancellationToken.None);

            Assert.Equal(BindDirecteurOutcomeKind.Succeeded, outcome.Kind);
            Assert.NotNull(outcome.Credentials);
        }
        finally
        {
            DeleteSqlite(path);
        }
    }

    [Fact]
    public async Task BindDirecteurPersonalModeTenantMaskedAsInvalidCredentials()
    {
        (string path, Pencil2DbContextFactory factory, _, _, _) =
            await CreateOfficeSchoolAsync(personallyManaged: false);
        try
        {
            OfficeBindingStore store = CreateOfficeStore(factory, new FakeValidator("Personal"));
            BindDirecteurOutcome outcome = await store.BindWithDirecteurAsync(
                TenantId, "DEMO-A", "Office", "director", "DirectorPassword#1", CancellationToken.None);

            Assert.Equal(BindDirecteurOutcomeKind.InvalidCredentials, outcome.Kind);
        }
        finally
        {
            DeleteSqlite(path);
        }
    }

    private sealed class FixedUser(long id) : ICurrentUser
    {
        public long? UserId => id;

        public string? UserName => "tester";
    }

    private static async Task<(string Path, Pencil2DbContextFactory Factory, OfficeBindingStore Store, Guid BindingId, string Secret)>
        CreateOfficeSchoolAsync(bool personallyManaged)
    {
        string path = Path.Combine(Path.GetTempPath(), $"pencil2-office-binding-{Guid.NewGuid():N}.db");
        var factory = new Pencil2DbContextFactory(
            path, () => null, encryptionEnabled: false, TimeProvider.System, new FixedUser(1));
        var hasher = new PasswordHasher();
        Guid bindingId = Guid.NewGuid();
        string secret = new string('s', 43);
        await using (Pencil2DbContext db = factory.CreateDbContext())
        {
            await db.Database.MigrateAsync();
            db.Users.Add(new UserAccount
            {
                Name = "director",
                FullName = "director",
                Email = "director@synthetic.local",
                Role = Roles.Directeur,
                PasswordHash = hasher.Hash("DirectorPassword#1"),
                Disabled = false,
                MustChangePassword = false,
                DirectorAccountId = personallyManaged ? DirectorId : null,
                IsPersonallyManagedDirector = personallyManaged,
                Revision = 0,
            });
            var stored = new OfficeBindingStore.StoredOfficeBinding(
                BindingId: bindingId,
                TenantId: TenantId,
                OfficeLabel: "Office",
                SecretHash: OfficeBindingToken.ComputeSha256Hex(secret),
                Status: OfficeBindingStatuses.Active,
                CreatedAtUtc: Now,
                CreatedByUserId: 1,
                CreatedByUserName: "director",
                LastUsedAtUtc: null,
                RevokedAtUtc: null,
                RevokedByUserId: null);
            db.Settings.Add(new SettingRow
            {
                Key = OfficeBindingStore.DeviceKeyPrefix + bindingId.ToString("N"),
                Value = JsonSerializer.Serialize(stored, JsonSerializerOptions.Web),
            });
            await db.SaveChangesAsync();
        }

        return (path, factory, CreateOfficeStore(factory, validator: null), bindingId, secret);
    }

    private static OfficeBindingStore CreateOfficeStore(
        Pencil2DbContextFactory factory, ISchoolSessionAssignmentValidator? validator)
    {
        var credentialStore = new EfUserCredentialStore(factory, TimeProvider.System, new AmbientDbScope(factory));
        return new OfficeBindingStore(
            new AmbientDbScope(factory),
            factory,
            new ThrowingOperationalFactory(),
            new PasswordHasher(),
            credentialStore,
            TimeProvider.System,
            Options.Create(new OfficeBindingOptions()),
            configVersion: null,
            tenantScope: null,
            assignmentValidator: validator);
    }

    private static async Task SeedSessionPinAsync(
        Pencil2DbContextFactory factory, Guid tenantId, string tokenHash, Guid bindingId)
    {
        await using Pencil2DbContext db = factory.CreateDbContext();
        string key = OfficeBindingStore.SessionKeyPrefix
            + Convert.ToBase64String(Convert.FromHexString(tokenHash));
        var pin = new OfficeBindingStore.StoredSessionBinding(bindingId, tenantId, Now);
        db.Settings.Add(new SettingRow
        {
            Key = key,
            Value = JsonSerializer.Serialize(pin, JsonSerializerOptions.Web),
        });
        await db.SaveChangesAsync();
    }

    private sealed class ThrowingOperationalFactory : IDbContextFactory<ServerOperationalDbContext>
    {
        public ServerOperationalDbContext CreateDbContext() =>
            throw new NotSupportedException("Operational contexts are not used by these cases.");

        public Task<ServerOperationalDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Operational contexts are not used by these cases.");
    }

    private sealed class FakeValidator(string? mode, Guid? sponsor = null) : ISchoolSessionAssignmentValidator
    {
        public Task<Guid?> CurrentOfficeSponsorAsync(Guid tenantId, long userId, CancellationToken ct) =>
            Task.FromResult(sponsor);

        public Task<SchoolSessionDecision> ValidateAsync(
            OpaqueSessionRecord session, Guid tenantId, long accessGeneration, CancellationToken ct) =>
            Task.FromResult(SchoolSessionDecision.Legacy());

        public Task<string?> GetModeAsync(Guid tenantId, CancellationToken ct) => Task.FromResult(mode);
    }

    private static void DeleteSqlite(string path)
    {
        SqliteConnection.ClearAllPools();
        foreach (string candidate in new[] { path, path + "-wal", path + "-shm" })
        {
            try
            {
                if (File.Exists(candidate))
                {
                    File.Delete(candidate);
                }
            }
            catch (IOException)
            {
                // Best-effort temp cleanup.
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
