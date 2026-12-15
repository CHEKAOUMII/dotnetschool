using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using NpgsqlTypes;
using Pencil2.Application.Auth;
using Pencil2.Contracts.Tenancy;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Tenancy;
using Pencil2.Server.Tenancy.Routing;
using Pencil2.Server.Tenancy.Subscriptions;
using Pencil2.Server.Tenancy.Support;
using Xunit;

namespace Pencil2.Server.Tests.MultiSchool;

/// <summary>
/// Wave-7 independent security-review defensive tests (track 3) on synthetic
/// data only. Scope is deliberately the rejection halves that exist on today's
/// surfaces; no platform support-session service, approval store or
/// notification service is invented here, and nothing in this file grants or
/// claims any D01-D08 decision or reviewer signature.
///
/// P12A-02: there is no support-session/dual-approval service in the current
/// code. What exists is (a) the isolated platform/school identity gate
/// (<see cref="PlatformSchoolIdentityGateIsolated"/>, which takes no approval
/// parameter at all, so no approval record can be presented today), (b) the
/// registry support/router/appender database roles, and (c) live tenant
/// routing. The tests below prove the existing-surface halves: a platform
/// operator opens no school session and reads no tenant business rows; a
/// school Directeur of one tenant reaches neither platform administration nor
/// another tenant's rows; registry roles cannot forge tenant or audit rows,
/// the support role cannot read routing columns beyond its diagnostic grant,
/// and the limited roles carry no dangerous role attributes or memberships
/// and cannot read <c>pg_authid</c> password hashes.
/// P12A-03: the isolated subscription decision layer
/// (<see cref="SubscriptionDecisionIsolated"/>) rejecting business writes
/// under a read-only/expired subscription and under security suspension,
/// including renewal-during-suspension. That layer is NOT wired into
/// TenantRouter or any endpoint today, so these tests prove decision-layer
/// semantics only; live enforcement remains a documented gap (see the wave-7
/// agent-3 report). One test
/// (<c>P12A03StoredGraceWithoutGraceEndMustFailClosedNotBecomeActive</c>) is an
/// intentional repro: it asserts the fail-closed outcome the decision layer
/// should produce and fails against the current code, which derives Active
/// for a stored Grace contract without a grace end. The owning track should
/// fix the derivation (treat grace-without-end as an invalid contract) rather
/// than weaken the test.
/// P12A-05: pin/destination mismatch halves here; the full tabletop sequence
/// on the office-watch gate lives in Batch12aO11SupportAndIncidentTests.
/// P12A-06: a test-local-only synthetic notification-decision template
/// validator (fields, chronological ordering, no legal claim, no real
/// notification). No production notification code exists or is created; the
/// D07 decision itself remains open.
/// Timing: the locked-account test is a deterministic code-path repro (the
/// locked reply is produced without any password-verification work and with a
/// distinct code); no wall-clock timing is asserted anywhere in this file and
/// no D08 threshold is assumed.
/// </summary>
public sealed class Batch12aSecurityDefensiveTests(DisposableCluster cluster) : IClassFixture<DisposableCluster>
{
    private const string InsufficientPrivilegeSqlState = "42501";
    private static readonly DateTimeOffset PeriodStart = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset PeriodEnd = new(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset GraceEnd = new(2027, 2, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset RetentionEnd = new(2027, 6, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset NowInsidePeriod = new(2026, 6, 1, 0, 0, 0, TimeSpan.Zero);

    // ------------------------------------------------------------------
    // P12A-02: identity-gate rejection halves (isolated concept, not wired)
    // ------------------------------------------------------------------

    [Fact]
    public void P12A02PlatformOperatorWithoutAnyApprovalRecordCannotOpenSchoolSessionOrReadTenantBusinessRows()
    {
        Guid tenantA = Guid.NewGuid();
        Guid tenantB = Guid.NewGuid();
        ActorIdentityIsolated platformOperator =
            ActorIdentityIsolated.FromPlatformOperator(new PlatformOperatorIdentityIsolated(Guid.NewGuid()));

        // Control: the platform side of the gate is reachable by the operator.
        Assert.True(PlatformSchoolIdentityGateIsolated.CanAccessPlatformAdministration(platformOperator));

        // Without any approval record - and the gate accepts no approval
        // parameter at all today - no school session opens and no tenant
        // business row is readable, for either synthetic tenant.
        Assert.False(PlatformSchoolIdentityGateIsolated.CanOpenSchoolSession(platformOperator));
        Assert.False(PlatformSchoolIdentityGateIsolated.CanReadTenantBusinessRows(platformOperator, tenantA));
        Assert.False(PlatformSchoolIdentityGateIsolated.CanReadTenantBusinessRows(platformOperator, tenantB));
        Assert.False(PlatformSchoolIdentityGateIsolated.CanReadTenantBusinessRows(platformOperator, Guid.Empty));
    }

    [Fact]
    public void P12A02SchoolDirecteurCannotMigrateToPlatformAdministrationOrOtherTenantRows()
    {
        Guid tenantA = Guid.NewGuid();
        Guid tenantB = Guid.NewGuid();
        ActorIdentityIsolated directeurA = ActorIdentityIsolated.FromSchool(
            new SchoolActorIdentityIsolated(tenantA, Guid.NewGuid(), SchoolRole.Directeur));
        ActorIdentityIsolated specialisteA = ActorIdentityIsolated.FromSchool(
            new SchoolActorIdentityIsolated(tenantA, Guid.NewGuid(), SchoolRole.Specialiste));

        // Controls: own-tenant school work is open to the school actor.
        Assert.True(PlatformSchoolIdentityGateIsolated.CanOpenSchoolSession(directeurA));
        Assert.True(PlatformSchoolIdentityGateIsolated.CanReadTenantBusinessRows(directeurA, tenantA));
        Assert.True(PlatformSchoolIdentityGateIsolated.CanAuthorizeFullExport(directeurA, tenantA));

        // No privilege migration in either direction of the boundary.
        Assert.False(PlatformSchoolIdentityGateIsolated.CanAccessPlatformAdministration(directeurA));
        Assert.False(PlatformSchoolIdentityGateIsolated.CanReadTenantBusinessRows(directeurA, tenantB));
        Assert.False(PlatformSchoolIdentityGateIsolated.CanAuthorizeFullExport(directeurA, tenantB));
        Assert.False(PlatformSchoolIdentityGateIsolated.CanAuthorizeFullExport(specialisteA, tenantA));
    }

    // ------------------------------------------------------------------
    // P12A-03: read-only / suspended posture rejects writes (decision layer)
    // ------------------------------------------------------------------

    [Fact]
    public void P12A03ReadOnlySubscriptionRejectsEveryBusinessWriteKindWhileReadsAndAuthenticationContinue()
    {
        var snapshot = new SubscriptionSnapshotIsolated(
            Guid.NewGuid(), SubscriptionState.ReadOnly, PeriodStart, PeriodEnd, GraceEnd, RetentionEnd);

        SubscriptionDecisionResultIsolated probe = SubscriptionDecisionIsolated.Evaluate(
            NowInsidePeriod, TenantOperationalState.Active, snapshot, SubscriptionOperationKind.Read);
        Assert.Equal(SubscriptionState.ReadOnly, probe.EffectiveSubscriptionState);
        Assert.Equal(SubscriptionAccessOutcome.ReadOnly, probe.Outcome);
        Assert.False(probe.DeletesDataAutomatically);

        foreach (SubscriptionOperationKind kind in new[]
        {
            SubscriptionOperationKind.BusinessWrite,
            SubscriptionOperationKind.ImportPreview,
            SubscriptionOperationKind.ImportCommit,
            SubscriptionOperationKind.Approval,
            SubscriptionOperationKind.BackgroundWrite,
            SubscriptionOperationKind.SideEffectRead,
        })
        {
            SubscriptionDecisionResultIsolated decision = SubscriptionDecisionIsolated.Evaluate(
                NowInsidePeriod, TenantOperationalState.Active, snapshot, kind);
            Assert.False(decision.CanPerform, $"Read-only tenant must not perform {kind}.");
        }

        foreach (SubscriptionOperationKind kind in new[]
        {
            SubscriptionOperationKind.Read,
            SubscriptionOperationKind.AuthorizedExport,
            SubscriptionOperationKind.FullExport,
            SubscriptionOperationKind.Authentication,
        })
        {
            SubscriptionDecisionResultIsolated decision = SubscriptionDecisionIsolated.Evaluate(
                NowInsidePeriod, TenantOperationalState.Active, snapshot, kind);
            Assert.True(decision.CanPerform, $"Read-only tenant must still perform {kind}.");
        }
    }

    [Fact]
    public void P12A03ExpiredSubscriptionDerivesReadOnlyRejectsWritesAndNeverDeletesData()
    {
        var snapshot = new SubscriptionSnapshotIsolated(
            Guid.NewGuid(), SubscriptionState.Active, PeriodStart, PeriodEnd, graceEndUtc: null, RetentionEnd);

        SubscriptionDecisionResultIsolated expired = SubscriptionDecisionIsolated.Evaluate(
            PeriodEnd.AddDays(1), TenantOperationalState.Active, snapshot, SubscriptionOperationKind.BusinessWrite);
        Assert.Equal(SubscriptionState.ReadOnly, expired.EffectiveSubscriptionState);
        // Derived expiry (stored Active, past period end, no grace) surfaces
        // as the ReadOnly outcome and reason; SubscriptionExpired is the
        // reason for a contract stored as Expired.
        Assert.Equal(SubscriptionDecisionReason.SubscriptionReadOnly, expired.Reason);
        Assert.False(expired.CanPerform);
        Assert.False(expired.DeletesDataAutomatically);

        SubscriptionDecisionResultIsolated read = SubscriptionDecisionIsolated.Evaluate(
            PeriodEnd.AddDays(1), TenantOperationalState.Active, snapshot, SubscriptionOperationKind.Read);
        Assert.True(read.CanPerform);
    }

    [Fact]
    public void P12A03RenewalDuringSecuritySuspensionDoesNotReactivateTenantOrReviveSessions()
    {
        DateTimeOffset renewalStart = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var expired = new SubscriptionSnapshotIsolated(
            Guid.NewGuid(), SubscriptionState.Active,
            new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
            graceEndUtc: null, RetentionEnd);

        SubscriptionRenewalResultIsolated renewed = SubscriptionDecisionIsolated.ApplyRenewal(
            expired, TenantOperationalState.Suspended, "renewal-sec03-1",
            renewalStart, PeriodEnd, GraceEnd, RetentionEnd);
        Assert.False(renewed.AlreadyApplied);
        Assert.Equal(TenantOperationalState.Suspended, renewed.OperationalState);
        Assert.False(renewed.RevivesExistingSessions);
        Assert.False(renewed.ReactivatesOperationalState);
        Assert.Equal(PeriodEnd, renewed.Subscription.PeriodEndUtc);

        // The renewed subscription is effective, yet suspension still blocks
        // tenant work and authentication; only the documented system
        // continuations (audit/backup/operator procedure) stay performable at
        // the decision layer. Those grant no endpoint by themselves.
        SubscriptionDecisionResultIsolated write = SubscriptionDecisionIsolated.Evaluate(
            NowInsidePeriod, renewed.OperationalState, renewed.Subscription, SubscriptionOperationKind.BusinessWrite);
        Assert.Equal(SubscriptionState.Active, write.EffectiveSubscriptionState);
        Assert.Equal(SubscriptionDecisionReason.OperationalSuspended, write.Reason);
        Assert.False(write.CanPerform);

        SubscriptionDecisionResultIsolated authentication = SubscriptionDecisionIsolated.Evaluate(
            NowInsidePeriod, renewed.OperationalState, renewed.Subscription, SubscriptionOperationKind.Authentication);
        Assert.False(authentication.CanPerform);

        SubscriptionDecisionResultIsolated audit = SubscriptionDecisionIsolated.Evaluate(
            NowInsidePeriod, renewed.OperationalState, renewed.Subscription, SubscriptionOperationKind.AuditWrite);
        Assert.True(audit.CanPerform, "Audit continuation is a system path, not tenant work.");

        // Replaying the same renewal operation id extends nothing further.
        SubscriptionRenewalResultIsolated replay = SubscriptionDecisionIsolated.ApplyRenewal(
            renewed.Subscription, TenantOperationalState.Suspended, "renewal-sec03-1",
            renewalStart, PeriodEnd.AddYears(1), GraceEnd.AddYears(1), RetentionEnd.AddYears(1));
        Assert.True(replay.AlreadyApplied);
        Assert.Equal(PeriodEnd, replay.Subscription.PeriodEndUtc);
    }

    [Fact]
    public void P12A03StoredGraceWithoutGraceEndMustFailClosedNotBecomeActive()
    {
        // Intentional repro (see class summary): a stored Grace restriction
        // with no grace end is a corrupt contract. The decision layer's own
        // principle is to never widen access beyond the stored contract, so
        // the secure outcome is fail-closed Unknown/FullBlock. The current
        // derivation falls through to Active instead.
        var snapshot = new SubscriptionSnapshotIsolated(
            Guid.NewGuid(), SubscriptionState.Grace, PeriodStart, PeriodEnd,
            graceEndUtc: null, RetentionEnd);

        SubscriptionDecisionResultIsolated decision = SubscriptionDecisionIsolated.Evaluate(
            NowInsidePeriod, TenantOperationalState.Active, snapshot, SubscriptionOperationKind.BusinessWrite);

        Assert.Equal(SubscriptionState.Unknown, decision.EffectiveSubscriptionState);
        Assert.Equal(SubscriptionDecisionReason.SubscriptionContractInvalid, decision.Reason);
        Assert.False(decision.CanPerform);
    }

    // ------------------------------------------------------------------
    // P12A-05 (pin half): a pin never follows a foreign tenant or a new
    // access generation. The full gate tabletop is in the O11 file.
    // ------------------------------------------------------------------

    [Fact]
    public async Task P12A05OfficeWatchPinRejectsForeignTenantAndNewGenerationWithoutFollowingDestination()
    {
        Guid tenantA = Guid.NewGuid();
        Guid tenantB = Guid.NewGuid();
        var pin = new TenantOfficeWatchPin(tenantA, "DEMO-A", accessGeneration: 1, "synthetic", "tenant_a");

        await using var ownSource = SourceFor("tenant_a");
        await using var foreignSource = SourceFor("tenant_b");
        await using var newGenerationSource = SourceFor("tenant_a");

        var ownDestination = new TenantDestination(tenantA, "synthetic", "tenant_a", 1, 1, 1, ownSource);
        var foreignDestination = new TenantDestination(tenantB, "synthetic", "tenant_b", 1, 1, 1, foreignSource);
        var newGenerationDestination = new TenantDestination(tenantA, "synthetic", "tenant_a", 2, 2, 1, newGenerationSource);

        Assert.True(pin.Matches(ownDestination));
        Assert.False(pin.Matches(foreignDestination));
        Assert.False(pin.Matches(newGenerationDestination));
    }

    private static NpgsqlDataSource SourceFor(string databaseName) =>
        NpgsqlDataSource.Create(FormattableString.Invariant(
            $"Host=localhost;Database={databaseName};Username=synthetic"));

    // ------------------------------------------------------------------
    // Timing/code oracle repro (recorded only; no D08 threshold assumed):
    // a locked account is answered LOCKED_OUT without any password
    // verification work, while unknown/wrong-password attempts pay one
    // verification and return the uniform invalid-credentials outcome.
    // Deterministic code-path evidence, not a wall-clock measurement. If the
    // owning track makes the locked path uniform, this repro must be updated.
    // ------------------------------------------------------------------

    [Fact]
    public async Task TimingLockedAccountIsAnsweredWithoutPasswordVerificationWhileUnknownAccountPaysUniformInvalidCredentialsWork()
    {
        var now = new DateTimeOffset(2026, 12, 14, 0, 0, 0, TimeSpan.Zero);
        long nowMs = now.ToUnixTimeMilliseconds();
        var hasher = new CountingHasher();
        var credential = new UserCredential(
            Id: 1, Name: "directeur", Email: null, Role: "directeur", PasswordHash: "hash:correct-horse");
        var lockedAttempts = new LockoutPolicy.AttemptRecord(
            Attempts: LockoutPolicy.MaxAttemptsBeforeLock,
            LockedUntilMs: nowMs + 30_000,
            UpdatedAtMs: nowMs);
        var store = new FakeCredentialStore(credential, lockedAttempts);
        var service = new LoginService(hasher, store, new SessionContext(), new FixedClock(now));

        LoginResult locked = await service.LoginAsync("directeur", "any-password");
        Assert.False(locked.Succeeded);
        Assert.Equal("LOCKED_OUT", locked.ErrorCode);
        Assert.Equal(0, hasher.VerifyCalls);

        // Control: unknown account pays exactly one (dummy) verification and
        // returns the uniform code.
        hasher.VerifyCalls = 0;
        LoginResult unknown = await service.LoginAsync("ghost-account", "any-password");
        Assert.False(unknown.Succeeded);
        Assert.Equal("INVALID_CREDENTIALS", unknown.ErrorCode);
        Assert.Equal(1, hasher.VerifyCalls);

        // Control: unlocked known account with a wrong password also pays one
        // verification, returns the same uniform code and registers a failure.
        var unlockedStore = new FakeCredentialStore(credential, null);
        var unlockedService = new LoginService(hasher, unlockedStore, new SessionContext(), new FixedClock(now));
        hasher.VerifyCalls = 0;
        LoginResult wrong = await unlockedService.LoginAsync("directeur", "wrong-password");
        Assert.False(wrong.Succeeded);
        Assert.Equal("INVALID_CREDENTIALS", wrong.ErrorCode);
        Assert.Equal(1, hasher.VerifyCalls);
        Assert.Equal(1, unlockedStore.RegisteredFailures);
    }

    // ------------------------------------------------------------------
    // P12A-06: synthetic notification-decision template completeness.
    // Test-local validator only - no production notification service exists
    // or is created here, and the D07 decision remains open.
    // ------------------------------------------------------------------

    [Fact]
    public void P12A06NotificationDecisionTemplateRejectsIncompleteOutOfOrderAndLegalClaimRecords()
    {
        DateTimeOffset start = new(2026, 12, 14, 9, 0, 0, TimeSpan.Zero);
        NotificationDecisionTemplateRecord valid = ValidTemplate(start);

        Assert.Null(ValidateTemplate(valid));

        // Field order is part of the template contract.
        string[] expectedOrder =
        [
            nameof(NotificationDecisionTemplateRecord.IncidentLeadSyntheticName),
            nameof(NotificationDecisionTemplateRecord.ExerciseStartedUtc),
            nameof(NotificationDecisionTemplateRecord.ExerciseEndedUtc),
            nameof(NotificationDecisionTemplateRecord.QuarantineScopeAndReason),
            nameof(NotificationDecisionTemplateRecord.NotificationAssessmentBasis),
            nameof(NotificationDecisionTemplateRecord.SyntheticRecipientCategories),
            nameof(NotificationDecisionTemplateRecord.ActionsTaken),
            nameof(NotificationDecisionTemplateRecord.ReopenConditions),
            nameof(NotificationDecisionTemplateRecord.CorrectiveActions),
            nameof(NotificationDecisionTemplateRecord.LegalClaimMade),
            nameof(NotificationDecisionTemplateRecord.RealNotificationSent),
        ];
        Assert.Equal(expectedOrder, typeof(NotificationDecisionTemplateRecord).GetProperties().Select(p => p.Name).ToArray());

        Assert.NotNull(ValidateTemplate(valid with { IncidentLeadSyntheticName = " " }));
        Assert.NotNull(ValidateTemplate(valid with { ExerciseEndedUtc = start.AddMinutes(-1) }));
        Assert.NotNull(ValidateTemplate(valid with { QuarantineScopeAndReason = "" }));
        Assert.NotNull(ValidateTemplate(valid with { NotificationAssessmentBasis = "" }));
        Assert.NotNull(ValidateTemplate(valid with { SyntheticRecipientCategories = [] }));
        Assert.NotNull(ValidateTemplate(valid with { SyntheticRecipientCategories = ["external-regulator"] }));
        Assert.NotNull(ValidateTemplate(valid with { ActionsTaken = "" }));
        Assert.NotNull(ValidateTemplate(valid with { ReopenConditions = "" }));
        Assert.NotNull(ValidateTemplate(valid with { CorrectiveActions = [] }));
        Assert.NotNull(ValidateTemplate(valid with
        {
            CorrectiveActions = [new CorrectiveActionTemplate("Fix marker routing", " ", start.AddDays(7))],
        }));
        Assert.NotNull(ValidateTemplate(valid with
        {
            CorrectiveActions = [new CorrectiveActionTemplate("Fix marker routing", "synthetic-owner", start.AddMinutes(-1))],
        }));
        Assert.NotNull(ValidateTemplate(valid with { LegalClaimMade = true }));
        Assert.NotNull(ValidateTemplate(valid with { RealNotificationSent = true }));
    }

    private static NotificationDecisionTemplateRecord ValidTemplate(DateTimeOffset start) => new(
        IncidentLeadSyntheticName: "synthetic-incident-lead",
        ExerciseStartedUtc: start,
        ExerciseEndedUtc: start.AddHours(2),
        QuarantineScopeAndReason: "synthetic DEMO-B routing quarantined after marker mismatch",
        NotificationAssessmentBasis: "synthetic exercise only; real assessment is the open D07 decision",
        SyntheticRecipientCategories: ["internal-exercise-leads"],
        ActionsTaken: "synthetic marker blocked at wrong surface; before/after snapshots preserved",
        ReopenConditions: "cause reproduced and regression test green on synthetic data",
        CorrectiveActions: [new CorrectiveActionTemplate("Add wrong-surface regression", "synthetic-owner", start.AddDays(7))],
        LegalClaimMade: false,
        RealNotificationSent: false);

    private static string? ValidateTemplate(NotificationDecisionTemplateRecord record)
    {
        if (string.IsNullOrWhiteSpace(record.IncidentLeadSyntheticName))
        {
            return "incident lead is required";
        }

        if (record.ExerciseEndedUtc < record.ExerciseStartedUtc)
        {
            return "exercise end precedes start";
        }

        if (string.IsNullOrWhiteSpace(record.QuarantineScopeAndReason)
            || string.IsNullOrWhiteSpace(record.NotificationAssessmentBasis)
            || string.IsNullOrWhiteSpace(record.ActionsTaken)
            || string.IsNullOrWhiteSpace(record.ReopenConditions))
        {
            return "quarantine scope, assessment basis, actions and reopen conditions are required";
        }

        string[] allowedCategories = ["internal-exercise-leads", "synthetic-school-contacts"];
        if (record.SyntheticRecipientCategories.Count == 0
            || record.SyntheticRecipientCategories.Any(category => !allowedCategories.Contains(category, StringComparer.Ordinal)))
        {
            return "recipient categories must be non-empty synthetic internal categories only";
        }

        if (record.CorrectiveActions.Count == 0
            || record.CorrectiveActions.Any(action =>
                string.IsNullOrWhiteSpace(action.Action)
                || string.IsNullOrWhiteSpace(action.OwnerSyntheticName)
                || action.DueUtc < record.ExerciseEndedUtc))
        {
            return "every corrective action needs an action, a synthetic owner and a due time at or after exercise end";
        }

        if (record.LegalClaimMade || record.RealNotificationSent)
        {
            return "the synthetic template makes no legal claim and sends no real notification";
        }

        return null;
    }

    private sealed record CorrectiveActionTemplate(string Action, string OwnerSyntheticName, DateTimeOffset DueUtc);

    private sealed record NotificationDecisionTemplateRecord(
        string IncidentLeadSyntheticName,
        DateTimeOffset ExerciseStartedUtc,
        DateTimeOffset ExerciseEndedUtc,
        string QuarantineScopeAndReason,
        string NotificationAssessmentBasis,
        IReadOnlyList<string> SyntheticRecipientCategories,
        string ActionsTaken,
        string ReopenConditions,
        IReadOnlyList<CorrectiveActionTemplate> CorrectiveActions,
        bool LegalClaimMade,
        bool RealNotificationSent);

    // ------------------------------------------------------------------
    // P12A-02 (live): registry role halves not already covered by P12A-01 /
    // O08 - forging tenants/audit rows and reading routing columns beyond
    // the diagnostic grant are refused without effect.
    // ------------------------------------------------------------------

    [MultiSchoolPostgreSqlFact]
    public async Task P12A02RegistryRolesCannotForgeTenantsOrAuditRowsAndSupportCannotReadRoutingColumnsBeyondDiagnosis()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        Guid probeTenantId = Guid.NewGuid();
        Guid probeOperationId = Guid.NewGuid();
        string loginCode = "SEC05-FORGE";
        try
        {
            Assert.Equal(0, await ScalarLongAsync(
                db.RegistryAdmin,
                "SELECT count(*) FROM registry.tenants WHERE tenant_id = $1",
                UuidParameter("tenant_id", probeTenantId)));

            // Support: INSERT into tenants refused; routing columns outside
            // (tenant_id, status, revision, access_generation) refused.
            await AssertDeniedAsync(() => ExecuteAsync(
                db.RegistrySupport,
                """
                INSERT INTO registry.tenants
                    (tenant_id, login_code_normalized, tenant_kind, display_name, status, cluster_id, database_name, credential_ref)
                VALUES ($1, $2, 'Trial', 'Synthetic forged school', 'Active', 'sec05-forge-cluster', 'sec05_forge_db', 'vault://sec05-forge')
                """,
                UuidParameter("tenant_id", probeTenantId),
                TextParameter("login_code", loginCode)));
            foreach (string column in new[] { "login_code_normalized", "cluster_id", "tenant_kind", "credential_version" })
            {
                await AssertDeniedAsync(() => ExecuteAsync(
                    db.RegistrySupport,
                    $"SELECT {column} FROM registry.routing WHERE tenant_id = $1",
                    UuidParameter("tenant_id", probeTenantId)));
            }

            // Router: routing-view SELECT only - no audit insertion, no
            // tenant insertion.
            await AssertDeniedAsync(() => ExecuteAsync(
                db.RegistryReader,
                """
                INSERT INTO registry.audit_events
                    (operation_id, tenant_id, actor, action, reason, outcome)
                VALUES ($1, $2, 'sec05-router-probe', 'o11.probe', 'router must not append audit', 'Failed')
                """,
                UuidParameter("operation_id", probeOperationId),
                UuidParameter("tenant_id", probeTenantId)));
            await AssertDeniedAsync(() => ExecuteAsync(
                db.RegistryReader,
                "INSERT INTO registry.tenants (tenant_id, login_code_normalized, tenant_kind, display_name, status, cluster_id, database_name, credential_ref) VALUES ($1, $2, 'Trial', 'Synthetic forged school', 'Active', 'sec05-forge-cluster', 'sec05_forge_db', 'vault://sec05-forge')",
                UuidParameter("tenant_id", probeTenantId),
                TextParameter("login_code", loginCode)));

            // Appender: audit INSERT only - no tenant writes, no routing reads.
            await AssertDeniedAsync(() => ExecuteAsync(
                db.RegistryAppender,
                "INSERT INTO registry.tenants (tenant_id, login_code_normalized, tenant_kind, display_name, status, cluster_id, database_name, credential_ref) VALUES ($1, $2, 'Trial', 'Synthetic forged school', 'Active', 'sec05-forge-cluster', 'sec05_forge_db', 'vault://sec05-forge')",
                UuidParameter("tenant_id", probeTenantId),
                TextParameter("login_code", loginCode)));
            await AssertDeniedAsync(() => ExecuteAsync(
                db.RegistryAppender,
                "UPDATE registry.tenants SET status = 'Suspended' WHERE tenant_id = $1",
                UuidParameter("tenant_id", probeTenantId)));
            await AssertDeniedAsync(() => ExecuteAsync(
                db.RegistryAppender,
                "SELECT tenant_id FROM registry.routing WHERE tenant_id = $1",
                UuidParameter("tenant_id", probeTenantId)));

            // Nothing was forged: no tenant row, no audit row.
            Assert.Equal(0, await ScalarLongAsync(
                db.RegistryAdmin,
                "SELECT count(*) FROM registry.tenants WHERE tenant_id = $1",
                UuidParameter("tenant_id", probeTenantId)));
            Assert.Equal(0, await ScalarLongAsync(
                db.RegistryAdmin,
                "SELECT count(*) FROM registry.audit_events WHERE operation_id = $1",
                UuidParameter("operation_id", probeOperationId)));
        }
        finally
        {
            await ExecuteAsync(
                db.RegistryAdmin,
                "DELETE FROM registry.tenants WHERE tenant_id = $1",
                UuidParameter("tenant_id", probeTenantId));
        }
    }

    [MultiSchoolPostgreSqlFact]
    public async Task P12A02LimitedRolesHaveNoDangerousRoleAttributesOrMembershipsAndCannotReadAuthidHashes()
    {
        MultiSchoolFixture db = await cluster.GetAsync();

        foreach (string connectionString in new[] { db.RegistryReader, db.RegistryAppender, db.RegistrySupport, db.SchoolA, db.SchoolB })
        {
            Assert.False(await ScalarBoolAsync(
                connectionString,
                "SELECT rolsuper FROM pg_roles WHERE rolname = current_user::text"));
            Assert.False(await ScalarBoolAsync(
                connectionString,
                "SELECT rolcreatedb FROM pg_roles WHERE rolname = current_user::text"));
            Assert.False(await ScalarBoolAsync(
                connectionString,
                "SELECT rolcreaterole FROM pg_roles WHERE rolname = current_user::text"));
            Assert.False(await ScalarBoolAsync(
                connectionString,
                "SELECT rolreplication FROM pg_roles WHERE rolname = current_user::text"));
            Assert.False(await ScalarBoolAsync(
                connectionString,
                "SELECT rolbypassrls FROM pg_roles WHERE rolname = current_user::text"));
            Assert.Equal(0, await ScalarLongAsync(
                connectionString,
                "SELECT count(*) FROM pg_auth_members WHERE member = (SELECT oid FROM pg_roles WHERE rolname = current_user::text)"));

            await AssertDeniedAsync(() => ExecuteAsync(
                connectionString, "SELECT rolpassword FROM pg_authid"));
        }
    }

    // ------------------------------------------------------------------
    // P12A-05 / T25 (live): a registry row pointing at the wrong school's
    // physical database is blocked by destination verification, the failure
    // is logged with routing identifiers only (no marker login code, cluster,
    // database name or credential reference), both school identities are
    // preserved, and the correctly routed synthetic school still resolves.
    // ------------------------------------------------------------------

    [MultiSchoolPostgreSqlFact]
    public async Task P12A05MismatchedDestinationIsBlockedAndRouterLogsContainNoMarkerLoginCodeDatabaseOrCredentialRef()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        Guid markerTenantId = Guid.NewGuid();
        const string markerLoginCode = "SEC05-MARKER";
        const string markerCluster = "sec05-marker-cluster";
        const string markerCredentialRef = "vault://sec05-marker-ref";
        var logs = new CapturingLogger();
        try
        {
            await InsertTenantAsync(
                db.RegistryAdmin, db.IdA, "SEC05-OKA", "Active",
                MultiSchoolFixture.SyntheticClusterId, db.SchoolADatabaseName, "sec05-ref-a");
            await InsertTenantAsync(
                db.RegistryAdmin, markerTenantId, markerLoginCode, "Active",
                markerCluster, db.SchoolBDatabaseName, markerCredentialRef);

            var resolver = new MapCredentialResolver(new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["sec05-ref-a"] = db.SchoolA,
                [markerCredentialRef] = db.SchoolB,
            });
            await using var registrySource = NpgsqlDataSource.Create(db.RegistryReader);
            var router = new TenantRouter(registrySource, resolver, logs);

            TenantDestinationVerificationException denied = await Assert.ThrowsAsync<TenantDestinationVerificationException>(
                () => router.ResolveAsync(markerLoginCode));
            Assert.Equal("Tenant destination could not be verified.", denied.Message);
            Assert.Equal(markerTenantId, denied.TenantId);
            Assert.Equal("TENANT_DESTINATION_UNVERIFIED", denied.ErrorCode);
            Assert.DoesNotContain(markerLoginCode, denied.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(markerCredentialRef, denied.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(db.SchoolBDatabaseName, denied.Message, StringComparison.Ordinal);

            string captured = string.Join("\n", logs.Lines);
            Assert.Contains(markerTenantId.ToString("D"), captured, StringComparison.Ordinal);
            Assert.Contains("identity", captured, StringComparison.Ordinal);
            Assert.DoesNotContain(markerLoginCode, captured, StringComparison.Ordinal);
            Assert.DoesNotContain(markerCluster, captured, StringComparison.Ordinal);
            Assert.DoesNotContain(markerCredentialRef, captured, StringComparison.Ordinal);
            Assert.DoesNotContain(db.SchoolBDatabaseName, captured, StringComparison.Ordinal);
            Assert.DoesNotContain(db.IdB.ToString("D"), captured, StringComparison.Ordinal);

            // Evidence preserved on both physical databases.
            Assert.Equal(db.IdA, await ScalarGuidAsync(db.AdminA, "SELECT tenant_id FROM school_identity.identity"));
            Assert.Equal(db.IdB, await ScalarGuidAsync(db.AdminB, "SELECT tenant_id FROM school_identity.identity"));

            // Scoped failure: the correctly routed synthetic school resolves.
            TenantDestination destinationA = await router.ResolveAsync("SEC05-OKA");
            try
            {
                Assert.Equal(db.IdA, destinationA.TenantId);
                Assert.Equal(db.SchoolADatabaseName, destinationA.DatabaseName);
            }
            finally
            {
                await destinationA.DataSource.DisposeAsync();
            }
        }
        finally
        {
            await ExecuteAsync(
                db.RegistryAdmin,
                "DELETE FROM registry.tenants WHERE tenant_id = $1",
                UuidParameter("tenant_id", db.IdA));
            await ExecuteAsync(
                db.RegistryAdmin,
                "DELETE FROM registry.tenants WHERE tenant_id = $1",
                UuidParameter("tenant_id", markerTenantId));
        }
    }

    // ------------------------------------------------------------------
    // Wave-8 track 1: S1 source guard + routing-failure masking. The guard
    // throttles every tenant path BEFORE routing when the coordinator
    // enables it (default off, unwired today); masking collapses every
    // routing failure for not-yet-proven callers to one generic response.
    // These tests prove the owned components only — they do not claim the
    // coordinator patch is applied.
    // ------------------------------------------------------------------

    [Fact]
    public async Task W8S1SourceGuardDisabledPassesThroughAndBypassPathsNeverConsumePermits()
    {
        int downstream = 0;
        RequestDelegate next = context =>
        {
            downstream++;
            context.Response.StatusCode = StatusCodes.Status200OK;
            return Task.CompletedTask;
        };
        using var limiter = new TenantSourceLimiter(2, TimeSpan.FromMinutes(1));

        var disabled = new TenantSourceGuardMiddleware(
            next, Options.Create(new TenantSourceGuardOptions { Enabled = false }));
        for (int i = 0; i < 5; i++)
        {
            DefaultHttpContext context = GuardContext("/api/v1/auth/me", "203.0.113.10");
            await disabled.InvokeAsync(context, limiter);
            Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
        }

        Assert.Equal(5, downstream);

        var enabled = new TenantSourceGuardMiddleware(
            next, Options.Create(new TenantSourceGuardOptions { Enabled = true, PermitLimit = 2, WindowSeconds = 60 }));
        for (int i = 0; i < 5; i++)
        {
            DefaultHttpContext context = GuardContext("/readyz", "203.0.113.10");
            await enabled.InvokeAsync(context, limiter);
            Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
        }

        Assert.Equal(10, downstream);
    }

    [Fact]
    public async Task W8S1SourceGuardEnabledRejectsOverLimitBeforeDownstreamWithGeneric429AndOtherSourcesUnaffected()
    {
        int downstream = 0;
        RequestDelegate next = context =>
        {
            downstream++;
            context.Response.StatusCode = StatusCodes.Status200OK;
            return Task.CompletedTask;
        };
        using var limiter = new TenantSourceLimiter(3, TimeSpan.FromMinutes(1));
        var guard = new TenantSourceGuardMiddleware(
            next, Options.Create(new TenantSourceGuardOptions { Enabled = true, PermitLimit = 3, WindowSeconds = 60 }));

        for (int i = 0; i < 3; i++)
        {
            DefaultHttpContext admitted = GuardContext("/api/v1/students", "198.51.100.7");
            await guard.InvokeAsync(admitted, limiter);
            Assert.Equal(StatusCodes.Status200OK, admitted.Response.StatusCode);
        }

        DefaultHttpContext rejected = GuardContext("/api/v1/students", "198.51.100.7");
        await guard.InvokeAsync(rejected, limiter);
        Assert.Equal(StatusCodes.Status429TooManyRequests, rejected.Response.StatusCode);
        Assert.Equal(3, downstream);
        string body = await ReadBodyAsync(rejected);
        Assert.Contains("RATE_LIMITED", body, StringComparison.Ordinal);
        Assert.DoesNotContain("TENANT_NOT_FOUND", body, StringComparison.Ordinal);
        Assert.DoesNotContain("TENANT_NOT_ACTIVE", body, StringComparison.Ordinal);

        // A different source keeps its own budget.
        DefaultHttpContext otherSource = GuardContext("/api/v1/students", "198.51.100.8");
        await guard.InvokeAsync(otherSource, limiter);
        Assert.Equal(StatusCodes.Status200OK, otherSource.Response.StatusCode);
        Assert.Equal(4, downstream);
    }

    [Fact]
    public void W8S1RoutingFailureMaskingCollapsesEveryFailureForUnauthenticatedCallersAndPreservesAuthenticatedMapping()
    {
        Guid tenantId = Guid.NewGuid();
        Exception[] failures =
        [
            new TenantNotFoundException("Tenant was not found.", tenantId, "DEMO-X"),
            new TenantNotActiveException("Tenant is not active.", tenantId, "Suspended"),
            new TenantRegistryUnavailableException(),
            new TenantCredentialResolutionException(),
            new TenantDestinationVerificationException(),
            new InvalidOperationException("synthetic-marker-secret"),
        ];

        TenantRoutingFailureResponse generic = TenantRoutingFailureMasking.ForUnauthenticated(failures[0]);
        Assert.Equal(StatusCodes.Status401Unauthorized, generic.StatusCode);
        Assert.Equal("UNAUTHENTICATED", generic.Code);
        foreach (Exception failure in failures)
        {
            Assert.Equal(generic, TenantRoutingFailureMasking.ForUnauthenticated(failure));
            Assert.DoesNotContain("Suspended", generic.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("DEMO-X", generic.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(tenantId.ToString("D"), generic.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("synthetic-marker-secret", generic.Message, StringComparison.Ordinal);
        }

        Assert.True(TenantRoutingFailureMasking.IsRoutingFailure(failures[1]));
        Assert.False(TenantRoutingFailureMasking.IsRoutingFailure(failures[5]));

        // Proven callers (coordinator downstream of session validation) keep detail.
        Assert.Equal(404, TenantRoutingFailureMasking.ForAuthenticated(failures[0]).StatusCode);
        Assert.Equal(503, TenantRoutingFailureMasking.ForAuthenticated(failures[1]).StatusCode);
        Assert.Equal("TENANT_NOT_ACTIVE", TenantRoutingFailureMasking.ForAuthenticated(failures[1]).Code);
        Assert.Equal(503, TenantRoutingFailureMasking.ForAuthenticated(failures[4]).StatusCode);
    }

    private static DefaultHttpContext GuardContext(string path, string remoteIp)
    {
        var context = new DefaultHttpContext
        {
            TraceIdentifier = "wave8-s1-synthetic",
        };
        context.Request.Path = path;
        context.Connection.RemoteIpAddress = IPAddress.Parse(remoteIp);
        context.Response.Body = new MemoryStream();
        return context;
    }

    private static async Task<string> ReadBodyAsync(DefaultHttpContext context)
    {
        context.Response.Body.Position = 0;
        using var reader = new StreamReader(context.Response.Body, leaveOpen: true);
        return await reader.ReadToEndAsync();
    }

    // ------------------------------------------------------------------
    // Wave-8 track 1: S2 / P12A-02 support-session model (pure decision
    // model, disabled by default, issues nothing). Rejection halves plus
    // the single valid read-only control; no full service is faked.
    // ------------------------------------------------------------------

    private static readonly DateTimeOffset SupportNow = new(2026, 12, 14, 10, 0, 0, TimeSpan.Zero);
    private static readonly Guid SupportRequester = Guid.NewGuid();
    private static readonly Guid SupportSecondApprover = Guid.NewGuid();
    private static readonly Guid SupportSchoolApprover = Guid.NewGuid();

    private static PlatformSupportSessionRequest ValidSupportRequest(Guid tenantId) =>
        new(
            RequestingActor: ActorIdentityIsolated.FromPlatformOperator(new PlatformOperatorIdentityIsolated(SupportRequester)),
            TenantId: tenantId,
            AccessGeneration: 3,
            IssuedAtUtc: SupportNow.AddMinutes(-1),
            ExpiresAtUtc: SupportNow.AddMinutes(29),
            MfaVerified: true,
            MfaVerifiedAtUtc: SupportNow.AddMinutes(-1),
            Approval: new SupportApprovalRecord(
                tenantId, SupportSchoolApprover, SchoolRole.Directeur, SupportSecondApprover,
                SupportNow.AddMinutes(-1), "Synthetic support diagnosis for DEMO-A"),
            EditApproval: null);

    private static PlatformSupportSessionOptions SupportOptions(bool enabled = true) =>
        new() { Enabled = enabled };

    [Fact]
    public void W8P12A02SupportGateDisabledByDefaultDeniesEvenCompleteDualApproval()
    {
        Guid tenantId = Guid.NewGuid();
        PlatformSupportSessionDecision decision = PlatformSupportSessionGate.Evaluate(
            ValidSupportRequest(tenantId), TenantOperationalState.Active, liveAccessGeneration: 3,
            SupportNow, new PlatformSupportSessionOptions());
        Assert.False(decision.Allowed);
        Assert.Equal("SupportGateDisabled", decision.ReasonCode);
        Assert.False(PlatformSupportSessionGate.CanReadTenant(decision, tenantId, SupportNow));
    }

    [Fact]
    public void W8P12A02ValidSupportSessionIsReadOnlySingleTenantAndGenerationBound()
    {
        Guid tenantId = Guid.NewGuid();
        PlatformSupportSessionRequest request = ValidSupportRequest(tenantId);
        PlatformSupportSessionDecision decision = PlatformSupportSessionGate.Evaluate(
            request, TenantOperationalState.Active, liveAccessGeneration: 3, SupportNow, SupportOptions());

        Assert.True(decision.Allowed);
        Assert.Equal(PlatformSupportSessionDecision.AllowedCode, decision.ReasonCode);
        Assert.True(decision.IsReadOnly);
        Assert.False(decision.CanEdit);
        Assert.True(PlatformSupportSessionGate.CanReadTenant(decision, tenantId, SupportNow));
        Assert.False(PlatformSupportSessionGate.CanReadTenant(decision, Guid.NewGuid(), SupportNow));
        Assert.False(PlatformSupportSessionGate.CanEditTenant(decision, tenantId, SupportNow));
        Assert.False(PlatformSupportSessionGate.CanReadTenant(decision, tenantId, request.ExpiresAtUtc));
    }

    [Fact]
    public void W8P12A02SupportGateRejectsMissingApprovalSelfApprovalStaleMfaWrongTenantGenerationAndSuspension()
    {
        Guid tenantId = Guid.NewGuid();
        PlatformSupportSessionRequest valid = ValidSupportRequest(tenantId);

        void ExpectDeny(PlatformSupportSessionRequest request, string reason,
            TenantOperationalState operational = TenantOperationalState.Active, long liveGeneration = 3)
        {
            PlatformSupportSessionDecision decision = PlatformSupportSessionGate.Evaluate(
                request, operational, liveGeneration, SupportNow, SupportOptions());
            Assert.False(decision.Allowed);
            Assert.Equal(reason, decision.ReasonCode);
        }

        ExpectDeny(valid with { Approval = null }, "SupportMissingDualApproval");
        ExpectDeny(valid with
        {
            Approval = valid.Approval! with { TenantId = Guid.NewGuid() },
        }, "SupportApprovalTenantMismatch");
        ExpectDeny(valid with
        {
            Approval = valid.Approval! with { SchoolApproverRole = SchoolRole.Censeur },
        }, "SupportSchoolApproverNotDirecteur");
        ExpectDeny(valid with
        {
            Approval = valid.Approval! with { SchoolApproverRole = (SchoolRole)999 },
        }, "SupportSchoolApproverNotDirecteur");
        ExpectDeny(valid with
        {
            Approval = valid.Approval! with { OpsApproverOperatorId = SupportRequester },
        }, "SupportApproversNotIndependent");
        ExpectDeny(valid with
        {
            Approval = valid.Approval! with { ProblemStatement = " " },
        }, "SupportMissingProblemStatement");
        ExpectDeny(valid with
        {
            Approval = valid.Approval! with { ApprovedAtUtc = SupportNow.AddMinutes(-16) },
        }, "SupportApprovalStale");
        ExpectDeny(valid with { MfaVerified = false }, "SupportMfaNotVerified");
        ExpectDeny(valid with { MfaVerifiedAtUtc = SupportNow.AddMinutes(-6) }, "SupportMfaStale");
        ExpectDeny(valid with { MfaVerifiedAtUtc = SupportNow.AddMinutes(1) }, "SupportMfaInFuture");
        ExpectDeny(valid, "SupportGenerationMismatch", liveGeneration: 4);
        ExpectDeny(valid with { ExpiresAtUtc = valid.IssuedAtUtc.AddMinutes(31) }, "SupportInvalidWindow");
        ExpectDeny(valid with { ExpiresAtUtc = SupportNow }, "SupportExpired");
        ExpectDeny(valid, "SupportOperationalNotActive", operational: TenantOperationalState.Suspended);
        ExpectDeny(valid, "SupportOperationalNotActive", operational: (TenantOperationalState)999);
        ExpectDeny(valid with
        {
            RequestingActor = ActorIdentityIsolated.FromSchool(
                new SchoolActorIdentityIsolated(tenantId, SupportSchoolApprover, SchoolRole.Directeur)),
        }, "SupportRequesterNotPlatformOperator");
    }

    // ------------------------------------------------------------------
    // Wave-8 track 1: S5 / P12A-03 live write admission. Composes the
    // coordinator-aligned enforcement (Expired = read-only outcome) with
    // isWrite: true; gate-off parity and isolation priority are pinned.
    // Live HTTP write-path wiring remains coordinator work (S5 residual).
    // ------------------------------------------------------------------

    private static RegistrySubscriptionRecord SubscriptionRecord(
        Guid tenantId, SubscriptionState storedState, DateTimeOffset? periodEnd = null) =>
        new(tenantId, storedState, PeriodStart, periodEnd ?? PeriodEnd, GraceEnd, RetentionEnd, null, null, revision: 1);

    [Fact]
    public void W8P12A03WriteAdmissionDeniesReadOnlyAndExpiredWritesWhileExpiredReadsContinue()
    {
        Guid tenantId = Guid.NewGuid();
        var readOnly = SubscriptionRecord(tenantId, SubscriptionState.ReadOnly);
        TenantWriteAdmissionDecision readOnlyWrite = TenantWriteAdmission.DecideWrite(
            TenantOperationalState.Active, readOnly, tenantId, NowInsidePeriod, subscriptionGateEnabled: true);
        Assert.False(readOnlyWrite.Allowed);

        // Stored Active past its period end with no grace derives Expired,
        // whose coordinator-aligned outcome is read-only: writes denied.
        var expiredRecord = new RegistrySubscriptionRecord(
            tenantId, SubscriptionState.Active, PeriodStart, PeriodEnd,
            graceEndUtc: null, RetentionEnd, null, null, revision: 1);
        DateTimeOffset afterEnd = PeriodEnd.AddDays(1);
        TenantWriteAdmissionDecision expiredWrite = TenantWriteAdmission.DecideWrite(
            TenantOperationalState.Active, expiredRecord, tenantId, afterEnd, subscriptionGateEnabled: true);
        Assert.False(expiredWrite.Allowed);
        Assert.Equal(SubscriptionState.ReadOnly, expiredWrite.EffectiveSubscriptionState);

        SubscriptionEnforcementDecision expiredRead = SubscriptionEnforcement.Decide(
            TenantOperationalState.Active, expiredRecord, tenantId, afterEnd,
            isWrite: false, gateEnabled: true);
        Assert.True(expiredRead.Allowed);
    }

    [Fact]
    public void W8P12A03WriteAdmissionGateOffParitySuspensionPriorityAndTenantMismatch()
    {
        Guid tenantId = Guid.NewGuid();
        var readOnly = SubscriptionRecord(tenantId, SubscriptionState.ReadOnly);
        var active = SubscriptionRecord(tenantId, SubscriptionState.Active);

        TenantWriteAdmissionDecision gateOff = TenantWriteAdmission.DecideWrite(
            TenantOperationalState.Active, readOnly, tenantId, NowInsidePeriod, subscriptionGateEnabled: false);
        Assert.True(gateOff.Allowed);
        Assert.False(gateOff.GateEnabled);

        TenantWriteAdmissionDecision gateOffSuspended = TenantWriteAdmission.DecideWrite(
            TenantOperationalState.Suspended, active, tenantId, NowInsidePeriod, subscriptionGateEnabled: false);
        Assert.False(gateOffSuspended.Allowed);
        Assert.Equal(TenantWriteAdmission.OperationalNotActiveCode, gateOffSuspended.ReasonCode);

        TenantWriteAdmissionDecision gateOnSuspended = TenantWriteAdmission.DecideWrite(
            TenantOperationalState.Suspended, active, tenantId, NowInsidePeriod, subscriptionGateEnabled: true);
        Assert.False(gateOnSuspended.Allowed);
        Assert.Equal(TenantWriteAdmission.OperationalNotActiveCode, gateOnSuspended.ReasonCode);

        TenantWriteAdmissionDecision wrongTenant = TenantWriteAdmission.DecideWrite(
            TenantOperationalState.Active, active, Guid.NewGuid(), NowInsidePeriod, subscriptionGateEnabled: true);
        Assert.False(wrongTenant.Allowed);
        Assert.Equal(SubscriptionEnforcement.SubscriptionTenantMismatchCode, wrongTenant.ReasonCode);
    }

    [Fact]
    public void W8P12A03SupportWriteNeedsLiveEditApprovalAndAllowingWriteAdmission()
    {
        Guid tenantId = Guid.NewGuid();
        PlatformSupportSessionRequest request = ValidSupportRequest(tenantId);
        PlatformSupportSessionDecision readOnlySession = PlatformSupportSessionGate.Evaluate(
            request, TenantOperationalState.Active, 3, SupportNow, SupportOptions());
        Assert.True(readOnlySession.Allowed);
        Assert.False(readOnlySession.CanEdit);

        var allowingAdmission = new TenantWriteAdmissionDecision(
            Allowed: true, "ok", SubscriptionState.Active, GateEnabled: true);
        Assert.False(TenantWriteAdmission.DecideSupportWrite(
            readOnlySession, allowingAdmission, tenantId, SupportNow).Allowed);

        var editRequest = request with
        {
            EditApproval = new SupportEditApprovalRecord(
                "synthetic-rollback-1", SupportSchoolApprover, SupportSecondApprover, SupportNow),
        };
        PlatformSupportSessionDecision editSession = PlatformSupportSessionGate.Evaluate(
            editRequest, TenantOperationalState.Active, 3, SupportNow, SupportOptions());
        Assert.True(editSession.CanEdit);

        TenantWriteAdmissionDecision allowed = TenantWriteAdmission.DecideSupportWrite(
            editSession, allowingAdmission, tenantId, SupportNow);
        Assert.True(allowed.Allowed);

        var denyingAdmission = new TenantWriteAdmissionDecision(
            Allowed: false, "SubscriptionReadOnly", SubscriptionState.ReadOnly, GateEnabled: true);
        TenantWriteAdmissionDecision denied = TenantWriteAdmission.DecideSupportWrite(
            editSession, denyingAdmission, tenantId, SupportNow);
        Assert.False(denied.Allowed);
        Assert.Equal("SubscriptionReadOnly", denied.ReasonCode);

        // A blanket edit approval minted before the session was issued is void.
        var earlyEditRequest = request with
        {
            EditApproval = new SupportEditApprovalRecord(
                "synthetic-rollback-early", SupportSchoolApprover, SupportSecondApprover,
                request.IssuedAtUtc.AddMinutes(-5)),
        };
        PlatformSupportSessionDecision earlyEdit = PlatformSupportSessionGate.Evaluate(
            earlyEditRequest, TenantOperationalState.Active, 3, SupportNow, SupportOptions());
        Assert.True(earlyEdit.Allowed);
        Assert.False(earlyEdit.CanEdit);
    }

    // ------------------------------------------------------------------
    // Wave-8 track 1: S8 account-throttle model. Attacker-source failures
    // must never delay or deny the legitimate source; delay is per source,
    // the account-global counter only raises an alert flag.
    // ------------------------------------------------------------------

    [Fact]
    public void W8S8AttackerSourceFailuresNeverDelayOrDenyLegitimateSourceButRaiseAccountAlert()
    {
        var throttle = new AccountLoginThrottle();
        Guid tenantId = Guid.NewGuid();
        DateTimeOffset now = SupportNow;
        const string attacker = "198.51.100.66";
        const string legitimate = "192.0.2.10";

        for (int i = 0; i < 25; i++)
        {
            throttle.RecordFailure(tenantId, "directeur", attacker, now);
        }

        AccountLoginThrottleDecision legitimateView = throttle.Evaluate(tenantId, "directeur", legitimate, now);
        Assert.True(legitimateView.Allowed);
        Assert.Equal(TimeSpan.Zero, legitimateView.Delay);
        Assert.True(legitimateView.AccountAlert);

        AccountLoginThrottleDecision attackerView = throttle.Evaluate(tenantId, "directeur", attacker, now);
        Assert.True(attackerView.Allowed);
        Assert.True(attackerView.Delay > TimeSpan.Zero);

        // Other accounts and other tenants are independent.
        Assert.Equal(TimeSpan.Zero, throttle.Evaluate(tenantId, "censeur", attacker, now).Delay);
        Assert.Equal(TimeSpan.Zero, throttle.Evaluate(Guid.NewGuid(), "directeur", attacker, now).Delay);
    }

    [Fact]
    public void W8S8SourceDelayGrowsAfterFreeFailuresSuccessResetsOnlyThatSourceAndMalformedContextDenies()
    {
        var throttle = new AccountLoginThrottle();
        Guid tenantId = Guid.NewGuid();
        DateTimeOffset now = SupportNow;

        for (int failures = 1; failures <= 3; failures++)
        {
            throttle.RecordFailure(tenantId, " DIRECTEUR ", "203.0.113.5", now);
        }

        Assert.Equal(TimeSpan.Zero, throttle.Evaluate(tenantId, "directeur", "203.0.113.5", now).Delay);
        throttle.RecordFailure(tenantId, "directeur", "203.0.113.5", now);
        Assert.Equal(TimeSpan.FromSeconds(1), throttle.Evaluate(tenantId, "directeur", "203.0.113.5", now).Delay);
        throttle.RecordFailure(tenantId, "directeur", "203.0.113.5", now);
        Assert.Equal(TimeSpan.FromSeconds(2), throttle.Evaluate(tenantId, "directeur", "203.0.113.5", now).Delay);

        throttle.RecordSuccess(tenantId, "directeur", "203.0.113.5");
        Assert.Equal(TimeSpan.Zero, throttle.Evaluate(tenantId, "directeur", "203.0.113.5", now).Delay);

        Assert.False(throttle.Evaluate(Guid.Empty, "directeur", "203.0.113.5", now).Allowed);
        Assert.False(throttle.Evaluate(tenantId, " ", "203.0.113.5", now).Allowed);
        Assert.False(throttle.Evaluate(tenantId, "directeur", null, now).Allowed);
    }

    // ------------------------------------------------------------------
    // Wave-8 track 1: S3 extension. Only the LOCKED_OUT reply is a
    // zero-work/distinct oracle (existing test above); the must-change and
    // temporary-expired replies are correct-credential signals produced
    // AFTER one verification — pinned here so the S3 re-grade rests on
    // evidence, not on the endpoint mapping alone.
    // ------------------------------------------------------------------

    [Fact]
    public async Task W8S3MustChangeAndTemporaryExpiredRepliesRequireOneCorrectVerification()
    {
        var now = new DateTimeOffset(2026, 12, 14, 0, 0, 0, TimeSpan.Zero);
        var hasher = new CountingHasher();

        var mustChange = new UserCredential(
            Id: 1, Name: "directeur", Email: null, Role: "directeur",
            PasswordHash: "hash:correct-horse", MustChangePassword: true);
        var mustChangeService = new LoginService(
            hasher, new FakeCredentialStore(mustChange, null), new SessionContext(), new FixedClock(now));

        LoginResult correct = await mustChangeService.LoginAsync("directeur", "correct-horse");
        Assert.False(correct.Succeeded);
        Assert.Equal(LoginService.PasswordChangeRequiredCode, correct.ErrorCode);
        Assert.Equal(1, hasher.VerifyCalls);

        hasher.VerifyCalls = 0;
        LoginResult wrong = await mustChangeService.LoginAsync("directeur", "wrong-password");
        Assert.Equal("INVALID_CREDENTIALS", wrong.ErrorCode);
        Assert.Equal(1, hasher.VerifyCalls);

        var tempExpired = new UserCredential(
            Id: 2, Name: "censeur", Email: null, Role: "censeur",
            PasswordHash: "hash:correct-horse", MustChangePassword: true,
            TemporaryPasswordExpiresAtUtc: now.AddHours(-1));
        var tempService = new LoginService(
            hasher, new FakeCredentialStore(tempExpired, null), new SessionContext(), new FixedClock(now));
        hasher.VerifyCalls = 0;
        LoginResult expired = await tempService.LoginAsync("censeur", "correct-horse");
        Assert.False(expired.Succeeded);
        Assert.Equal(LoginService.TemporaryPasswordExpiredCode, expired.ErrorCode);
        Assert.Equal(1, hasher.VerifyCalls);
    }

    // ------------------------------------------------------------------
    // Wave-8 track 1: S10 pure re-verification (destination redaction and
    // login-code error hygiene). Live log hygiene is already proven by
    // P12A05MismatchedDestination... above.
    // ------------------------------------------------------------------

    [Fact]
    public async Task W8S10TenantDestinationToStringRedactsDataSourceAndLoginCodeErrorsEchoNoInput()
    {
        Guid tenantId = Guid.NewGuid();
        await using NpgsqlDataSource source = NpgsqlDataSource.Create(
            "Host=localhost;Database=synthetic_db;Username=synthetic;Password=marker-secret-value");
        var destination = new TenantDestination(
            tenantId, "synthetic-cluster", "synthetic_db", 1, 1, 1, source);
        string text = destination.ToString();
        Assert.Contains("<redacted>", text, StringComparison.Ordinal);
        Assert.DoesNotContain("marker-secret-value", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Password=", text, StringComparison.Ordinal);

        ArgumentException loginCodeError = Assert.Throws<ArgumentException>(
            () => LoginCode.Normalize("bad code synthetic-marker!"));
        Assert.DoesNotContain("synthetic-marker", loginCodeError.Message, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------
    // Wave-9 track 6: limited support-access service (S2 / P12A-02 + O11).
    // Service-level halves on the wave-8 pure gate: default-off denial,
    // single-tenant read-only issue, immediate revocation, expiry /
    // generation / suspension kills, edit-approval + write-admission
    // composition, forged-input rejection, and a secret-free audit trail.
    // Live HTTP wiring and the registry-role grant remain coordinator/D08
    // work and are NOT claimed here (see the wave-9 agent-6 report).
    // ------------------------------------------------------------------

    private static SupportAccessService NewSupportService(bool enabled, out InMemorySupportAccessAuditSink audit)
    {
        audit = new InMemorySupportAccessAuditSink();
        return new SupportAccessService(SupportOptions(enabled), audit);
    }

    [Fact]
    public void W9SupportAccessDisabledByDefaultDeniesIssueAndAuthorizationAndAuditsBoth()
    {
        var audit = new InMemorySupportAccessAuditSink();
        var service = new SupportAccessService(new PlatformSupportSessionOptions(), audit);
        Guid tenantId = Guid.NewGuid();

        SupportAccessIssueResult issued = service.Issue(
            ValidSupportRequest(tenantId), TenantOperationalState.Active, 3, SupportNow);
        Assert.False(issued.Allowed);
        Assert.Equal("SupportGateDisabled", issued.ReasonCode);
        Assert.Null(issued.Token);
        Assert.Null(issued.SessionId);
        Assert.Empty(service.ListSessionsForTenant(tenantId));

        SupportAccessAuthorization check = service.AuthorizeRead(
            "synthetic-token", tenantId, TenantOperationalState.Active, 3, SupportNow);
        Assert.False(check.Allowed);
        Assert.Equal(SupportAccessService.UnknownTokenCode, check.ReasonCode);

        IReadOnlyList<SupportAccessAuditEvent> events = audit.Snapshot();
        Assert.Equal(2, events.Count);
        Assert.Equal(SupportAccessAuditKinds.Denied, events[0].Kind);
        Assert.Equal(SupportAccessAuditKinds.AccessDenied, events[1].Kind);
    }

    [Fact]
    public void W9SupportAccessValidIssueIsReadOnlySingleTenantAndFullyAuditedWithoutSecrets()
    {
        SupportAccessService service = NewSupportService(enabled: true, out InMemorySupportAccessAuditSink audit);
        Guid tenantId = Guid.NewGuid();
        PlatformSupportSessionRequest request = ValidSupportRequest(tenantId);

        SupportAccessIssueResult issued = service.Issue(request, TenantOperationalState.Active, 3, SupportNow);
        Assert.True(issued.Allowed);
        Assert.Equal(PlatformSupportSessionDecision.AllowedCode, issued.ReasonCode);
        Assert.False(issued.CanEdit);
        Assert.False(string.IsNullOrWhiteSpace(issued.Token));
        Assert.Equal(request.ExpiresAtUtc, issued.ExpiresAtUtc);

        SupportAccessAuthorization allowed = service.AuthorizeRead(
            issued.Token, tenantId, TenantOperationalState.Active, 3, SupportNow);
        Assert.True(allowed.Allowed);
        Assert.True(allowed.IsReadOnly);

        SupportAccessAuthorization wrongTenant = service.AuthorizeRead(
            issued.Token, Guid.NewGuid(), TenantOperationalState.Active, 3, SupportNow);
        Assert.False(wrongTenant.Allowed);
        Assert.Equal(SupportAccessService.TenantMismatchCode, wrongTenant.ReasonCode);

        SupportAccessAuthorization wrongToken = service.AuthorizeRead(
            "not-the-issued-token", tenantId, TenantOperationalState.Active, 3, SupportNow);
        Assert.False(wrongToken.Allowed);
        Assert.Equal(SupportAccessService.UnknownTokenCode, wrongToken.ReasonCode);

        SupportAccessSessionInfo? info = service.GetSession(issued.SessionId!.Value);
        Assert.NotNull(info);
        Assert.False(info.CanEdit);
        Assert.Equal(SupportAccessSessionState.Active, info.State);
        Assert.Equal("Synthetic support diagnosis for DEMO-A", info.ProblemStatement);

        IReadOnlyList<SupportAccessAuditEvent> events = audit.Snapshot();
        Assert.Equal(
            [SupportAccessAuditKinds.Granted, SupportAccessAuditKinds.Authorized,
             SupportAccessAuditKinds.AccessDenied, SupportAccessAuditKinds.AccessDenied],
            events.Select(e => e.Kind).ToArray());
        string joined = string.Join("\n", events.Select(e => e.ToString()));
        Assert.DoesNotContain(issued.Token!, joined, StringComparison.Ordinal);
    }

    [Fact]
    public void W9SupportAccessRevocationByTenantDirecteurKillsImmediatelyAndPreservesFirstRevocation()
    {
        SupportAccessService service = NewSupportService(enabled: true, out InMemorySupportAccessAuditSink audit);
        Guid tenantId = Guid.NewGuid();
        SupportAccessIssueResult issued = service.Issue(
            ValidSupportRequest(tenantId), TenantOperationalState.Active, 3, SupportNow);
        Assert.True(issued.Allowed);
        Guid sessionId = issued.SessionId!.Value;

        // A Directeur of ANOTHER tenant, a non-Directeur of this tenant, and a
        // reason-less revocation are all denied without touching the session.
        Assert.False(service.Revoke(sessionId,
            SupportAccessRevoker.FromSchool(Guid.NewGuid(), Guid.NewGuid(), SchoolRole.Directeur),
            "foreign revocation", SupportNow).Revoked);
        Assert.False(service.Revoke(sessionId,
            SupportAccessRevoker.FromSchool(tenantId, Guid.NewGuid(), SchoolRole.Specialiste),
            "specialiste revocation", SupportNow).Revoked);
        SupportAccessRevocation noReason = service.Revoke(sessionId,
            SupportAccessRevoker.FromPlatformOperator(Guid.NewGuid()), "  ", SupportNow);
        Assert.False(noReason.Revoked);
        Assert.Equal("SupportAccessMissingRevocationReason", noReason.ReasonCode);
        Assert.True(service.AuthorizeRead(issued.Token, tenantId, TenantOperationalState.Active, 3, SupportNow).Allowed);

        SupportAccessRevocation revoked = service.Revoke(sessionId,
            SupportAccessRevoker.FromSchool(tenantId, SupportSchoolApprover, SchoolRole.Directeur),
            "School closed the support window", SupportNow.AddMinutes(1));
        Assert.True(revoked.Revoked);
        Assert.Equal(SupportAccessService.RevokedCode, revoked.ReasonCode);

        SupportAccessAuthorization afterRevoke = service.AuthorizeRead(
            issued.Token, tenantId, TenantOperationalState.Active, 3, SupportNow.AddMinutes(1));
        Assert.False(afterRevoke.Allowed);
        Assert.Equal(SupportAccessService.RevokedCode, afterRevoke.ReasonCode);

        // A second revocation is redundant and must not overwrite the first.
        SupportAccessRevocation second = service.Revoke(sessionId,
            SupportAccessRevoker.FromPlatformOperator(Guid.NewGuid()),
            "second revocation", SupportNow.AddMinutes(2));
        Assert.False(second.Revoked);
        Assert.True(second.AlreadyRevoked);

        SupportAccessSessionInfo? info = service.GetSession(sessionId);
        Assert.NotNull(info);
        Assert.Equal(SupportAccessSessionState.Revoked, info.State);
        Assert.Equal(SupportSchoolApprover, info.RevokedBySchoolUserId);
        Assert.Null(info.RevokedByOperatorId);
        Assert.Equal("School closed the support window", info.RevocationReason);

        IReadOnlyList<SupportAccessAuditEvent> events = audit.Snapshot();
        Assert.Single(events, e => e.Kind == SupportAccessAuditKinds.Revoked);
        Assert.True(events.Count(e => e.Kind == SupportAccessAuditKinds.RevokeDenied) >= 4);
    }

    [Fact]
    public void W9SupportAccessExpiryGenerationAndSuspensionKillAccessWithSingleExpiryAudit()
    {
        SupportAccessService service = NewSupportService(enabled: true, out InMemorySupportAccessAuditSink audit);
        Guid tenantId = Guid.NewGuid();
        PlatformSupportSessionRequest request = ValidSupportRequest(tenantId);
        SupportAccessIssueResult issued = service.Issue(request, TenantOperationalState.Active, 3, SupportNow);
        Assert.True(issued.Allowed);

        SupportAccessAuthorization generation = service.AuthorizeRead(
            issued.Token, tenantId, TenantOperationalState.Active, 4, SupportNow);
        Assert.False(generation.Allowed);
        Assert.Equal("SupportGenerationMismatch", generation.ReasonCode);

        SupportAccessAuthorization suspended = service.AuthorizeRead(
            issued.Token, tenantId, TenantOperationalState.Suspended, 3, SupportNow);
        Assert.False(suspended.Allowed);
        Assert.Equal("SupportOperationalNotActive", suspended.ReasonCode);

        DateTimeOffset atExpiry = request.ExpiresAtUtc;
        SupportAccessAuthorization expired = service.AuthorizeRead(
            issued.Token, tenantId, TenantOperationalState.Active, 3, atExpiry);
        Assert.False(expired.Allowed);
        Assert.Equal(SupportAccessService.ExpiredCode, expired.ReasonCode);

        SupportAccessAuthorization expiredAgain = service.AuthorizeRead(
            issued.Token, tenantId, TenantOperationalState.Active, 3, atExpiry.AddMinutes(1));
        Assert.False(expiredAgain.Allowed);
        Assert.Single(audit.Snapshot(), e => e.Kind == SupportAccessAuditKinds.Expired);
        Assert.Equal(SupportAccessSessionState.Expired, service.GetSession(issued.SessionId!.Value)!.State);

        // Extension needs a FRESH approval: the spent request cannot re-issue
        // (its approvals are stale first under the gate's check order).
        SupportAccessIssueResult reissue = service.Issue(
            request, TenantOperationalState.Active, 3, atExpiry.AddMinutes(1));
        Assert.False(reissue.Allowed);
        Assert.Equal("SupportApprovalStale", reissue.ReasonCode);
        Assert.Null(reissue.Token);
    }

    [Fact]
    public void W9SupportAccessWriteNeedsSeparateEditApprovalAndAllowingWriteAdmission()
    {
        SupportAccessService service = NewSupportService(enabled: true, out _);
        Guid tenantId = Guid.NewGuid();
        PlatformSupportSessionRequest request = ValidSupportRequest(tenantId);
        var allowing = new TenantWriteAdmissionDecision(true, "ok", SubscriptionState.Active, GateEnabled: true);
        var denying = new TenantWriteAdmissionDecision(false, "SubscriptionReadOnly", SubscriptionState.ReadOnly, GateEnabled: true);

        SupportAccessIssueResult readOnly = service.Issue(request, TenantOperationalState.Active, 3, SupportNow);
        Assert.True(readOnly.Allowed);
        Assert.False(readOnly.CanEdit);
        SupportAccessAuthorization readOnlyWrite = service.AuthorizeWrite(
            readOnly.Token, tenantId, TenantOperationalState.Active, 3, SupportNow, allowing);
        Assert.False(readOnlyWrite.Allowed);
        Assert.Equal("SupportEditNotAuthorized", readOnlyWrite.ReasonCode);

        SupportAccessIssueResult edit = service.Issue(
            request with
            {
                EditApproval = new SupportEditApprovalRecord(
                    "synthetic-rollback-1", SupportSchoolApprover, SupportSecondApprover, SupportNow),
            },
            TenantOperationalState.Active, 3, SupportNow);
        Assert.True(edit.Allowed);
        Assert.True(edit.CanEdit);

        Assert.True(service.AuthorizeWrite(
            edit.Token, tenantId, TenantOperationalState.Active, 3, SupportNow, allowing).Allowed);
        SupportAccessAuthorization deniedBySubscription = service.AuthorizeWrite(
            edit.Token, tenantId, TenantOperationalState.Active, 3, SupportNow, denying);
        Assert.False(deniedBySubscription.Allowed);
        Assert.Equal("SubscriptionReadOnly", deniedBySubscription.ReasonCode);

        SupportAccessAuthorization missingAdmission = service.AuthorizeWrite(
            edit.Token, tenantId, TenantOperationalState.Active, 3, SupportNow, admission: null);
        Assert.False(missingAdmission.Allowed);
        Assert.Equal(SupportAccessService.MissingWriteAdmissionCode, missingAdmission.ReasonCode);

        // An edit approval minted before the session existed stays read-only.
        SupportAccessIssueResult earlyEdit = service.Issue(
            request with
            {
                EditApproval = new SupportEditApprovalRecord(
                    "synthetic-rollback-early", SupportSchoolApprover, SupportSecondApprover,
                    request.IssuedAtUtc.AddMinutes(-5)),
            },
            TenantOperationalState.Active, 3, SupportNow);
        Assert.True(earlyEdit.Allowed);
        Assert.False(earlyEdit.CanEdit);
    }

    [Fact]
    public void W9SupportAccessIssueRejectsSelfApprovalStaleApprovalStaleMfaAndForgedEnumsWithoutStoringSessions()
    {
        SupportAccessService service = NewSupportService(enabled: true, out InMemorySupportAccessAuditSink audit);
        Guid tenantId = Guid.NewGuid();
        PlatformSupportSessionRequest valid = ValidSupportRequest(tenantId);

        void ExpectDeny(SupportAccessIssueResult result, string reason)
        {
            Assert.False(result.Allowed);
            Assert.Equal(reason, result.ReasonCode);
            Assert.Null(result.Token);
            Assert.Null(result.SessionId);
        }

        ExpectDeny(service.Issue(valid with
        {
            Approval = valid.Approval! with { OpsApproverOperatorId = SupportRequester },
        }, TenantOperationalState.Active, 3, SupportNow), "SupportApproversNotIndependent");
        ExpectDeny(service.Issue(valid with
        {
            Approval = valid.Approval! with { ApprovedAtUtc = SupportNow.AddMinutes(-16) },
        }, TenantOperationalState.Active, 3, SupportNow), "SupportApprovalStale");
        ExpectDeny(service.Issue(valid with { MfaVerified = false },
            TenantOperationalState.Active, 3, SupportNow), "SupportMfaNotVerified");
        ExpectDeny(service.Issue(valid with { MfaVerifiedAtUtc = SupportNow.AddMinutes(-6) },
            TenantOperationalState.Active, 3, SupportNow), "SupportMfaStale");
        ExpectDeny(service.Issue(valid with
        {
            Approval = valid.Approval! with { SchoolApproverRole = (SchoolRole)999 },
        }, TenantOperationalState.Active, 3, SupportNow), "SupportSchoolApproverNotDirecteur");
        ExpectDeny(service.Issue(valid,
            (TenantOperationalState)999, 3, SupportNow), "SupportOperationalNotActive");

        Assert.Empty(service.ListSessionsForTenant(tenantId));
        Assert.Equal(6, audit.Snapshot().Count(e => e.Kind == SupportAccessAuditKinds.Denied));
        Assert.DoesNotContain(audit.Snapshot(), e => e.Kind == SupportAccessAuditKinds.Granted);
    }

    [Fact]
    public void W9SupportAccessAuditAndSessionInfoNeverContainTokenHashControlsOrOverlongFreeText()
    {
        SupportAccessService service = NewSupportService(enabled: true, out InMemorySupportAccessAuditSink audit);
        Guid tenantId = Guid.NewGuid();
        string dirtyProblem = "Synthetic diagnosis\t" + new string('x', 400);
        SupportAccessIssueResult issued = service.Issue(
            ValidSupportRequest(tenantId) with
            {
                Approval = ValidSupportRequest(tenantId).Approval! with { ProblemStatement = dirtyProblem },
            },
            TenantOperationalState.Active, 3, SupportNow);
        Assert.True(issued.Allowed);

        SupportAccessRevocation revoked = service.Revoke(issued.SessionId!.Value,
            SupportAccessRevoker.FromPlatformOperator(SupportRequester),
            "Closed now" + new string('y', 400), SupportNow.AddMinutes(1));
        Assert.True(revoked.Revoked);

        SupportAccessSessionInfo info = service.GetSession(issued.SessionId!.Value)!;
        Assert.True(info.ProblemStatement.Length <= 256);
        Assert.DoesNotContain(info.ProblemStatement, c => char.IsControl(c));
        Assert.True(info.RevocationReason!.Length <= 256);
        Assert.DoesNotContain(info.RevocationReason, c => char.IsControl(c));

        string tokenHashHex = Convert.ToHexString(
            System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(issued.Token!)));
        string joined = string.Join("\n", audit.Snapshot().Select(e => e.ToString()));
        Assert.DoesNotContain(issued.Token!, joined, StringComparison.Ordinal);
        Assert.DoesNotContain(tokenHashHex, joined, StringComparison.Ordinal);
        Assert.DoesNotContain(Convert.ToBase64String(
            System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(issued.Token!))), joined, StringComparison.Ordinal);
    }

    [Fact]
    public void W9O11RevokedOrExpiredSupportReuseStaysDeniedAndExtensionNeedsFreshDualApproval()
    {
        // O11 automated half (spec section 3.5): a revoked/expired support
        // token presented again is denied, and lifetime extension requires a
        // new dual approval rather than reviving the spent window. The human
        // tabletop (P12A-05) and notification decision (P12A-06/D07) remain
        // unexecuted by design and are not claimed here.
        SupportAccessService service = NewSupportService(enabled: true, out _);
        Guid tenantId = Guid.NewGuid();
        PlatformSupportSessionRequest request = ValidSupportRequest(tenantId);

        SupportAccessIssueResult first = service.Issue(request, TenantOperationalState.Active, 3, SupportNow);
        Assert.True(first.Allowed);
        Assert.True(service.Revoke(first.SessionId!.Value,
            SupportAccessRevoker.FromPlatformOperator(SupportSecondApprover),
            "Incident exercise window closed", SupportNow.AddMinutes(2)).Revoked);
        Assert.False(service.AuthorizeRead(
            first.Token, tenantId, TenantOperationalState.Active, 3, SupportNow.AddMinutes(3)).Allowed);
        Assert.False(service.AuthorizeWrite(
            first.Token, tenantId, TenantOperationalState.Active, 3, SupportNow.AddMinutes(3),
            new TenantWriteAdmissionDecision(true, "ok", SubscriptionState.Active, GateEnabled: true)).Allowed);

        // A fresh dual approval issues a NEW session; the revoked one stays dead.
        DateTimeOffset later = SupportNow.AddMinutes(10);
        PlatformSupportSessionRequest freshRequest = request with
        {
            IssuedAtUtc = later.AddMinutes(-1),
            ExpiresAtUtc = later.AddMinutes(29),
            MfaVerifiedAtUtc = later.AddMinutes(-1),
            Approval = request.Approval! with { ApprovedAtUtc = later.AddMinutes(-1) },
        };
        SupportAccessIssueResult second = service.Issue(freshRequest, TenantOperationalState.Active, 3, later);
        Assert.True(second.Allowed);
        Assert.NotEqual(first.SessionId, second.SessionId);
        Assert.NotEqual(first.Token, second.Token);
        Assert.True(service.AuthorizeRead(second.Token, tenantId, TenantOperationalState.Active, 3, later).Allowed);
        Assert.False(service.AuthorizeRead(first.Token, tenantId, TenantOperationalState.Active, 3, later).Allowed);
        Assert.Equal(2, service.ListSessionsForTenant(tenantId).Count);
    }

    // ------------------------------------------------------------------
    // Wave-10 path 5 extensions (defensive/fail-closed only; the S3/S6/S8
    // policy shapes themselves remain D08/coordinator decisions - see the
    // wave-10 agent-5 report):
    //  * S3: while locked, correct and wrong passwords are
    //    indistinguishable (both LOCKED_OUT, zero verification work).
    //  * S8: a success from the legitimate source never clears another
    //    source's delay (per-source isolation in both directions).
    //  * Support gate: non-positive duration options, future approvals,
    //    inverted windows and zero generations fail closed; a forged
    //    edit approval naming the requester as ops approver degrades to
    //    read-only instead of widening access.
    // ------------------------------------------------------------------

    [Fact]
    public async Task W10S3LockedAccountIsIndistinguishableForCorrectAndWrongPasswordWithZeroVerification()
    {
        var now = new DateTimeOffset(2026, 12, 14, 0, 0, 0, TimeSpan.Zero);
        long nowMs = now.ToUnixTimeMilliseconds();
        var hasher = new CountingHasher();
        var credential = new UserCredential(
            Id: 1, Name: "directeur", Email: null, Role: "directeur", PasswordHash: "hash:correct-horse");
        var lockedAttempts = new LockoutPolicy.AttemptRecord(
            Attempts: LockoutPolicy.MaxAttemptsBeforeLock,
            LockedUntilMs: nowMs + 30_000,
            UpdatedAtMs: nowMs);
        var service = new LoginService(
            hasher, new FakeCredentialStore(credential, lockedAttempts), new SessionContext(), new FixedClock(now));

        LoginResult correctWhileLocked = await service.LoginAsync("directeur", "correct-horse");
        Assert.False(correctWhileLocked.Succeeded);
        Assert.Equal("LOCKED_OUT", correctWhileLocked.ErrorCode);
        Assert.Equal(0, hasher.VerifyCalls);

        LoginResult wrongWhileLocked = await service.LoginAsync("directeur", "wrong-password");
        Assert.False(wrongWhileLocked.Succeeded);
        Assert.Equal(correctWhileLocked.ErrorCode, wrongWhileLocked.ErrorCode);
        Assert.Equal(0, hasher.VerifyCalls);
    }

    [Fact]
    public void W10S8SuccessFromOneSourceNeverClearsAnotherSourcesDelay()
    {
        var throttle = new AccountLoginThrottle();
        Guid tenantId = Guid.NewGuid();
        DateTimeOffset now = SupportNow;
        const string attacker = "198.51.100.99";
        const string legitimate = "192.0.2.20";

        for (int i = 0; i < 5; i++)
        {
            throttle.RecordFailure(tenantId, "directeur", attacker, now);
        }

        Assert.True(throttle.Evaluate(tenantId, "directeur", attacker, now).Delay > TimeSpan.Zero);

        // The legitimate source succeeds: only its own (zero) counter is
        // touched; the attacker's delay must survive untouched.
        throttle.RecordSuccess(tenantId, "directeur", legitimate);
        Assert.Equal(TimeSpan.Zero, throttle.Evaluate(tenantId, "directeur", legitimate, now).Delay);
        Assert.True(throttle.Evaluate(tenantId, "directeur", attacker, now).Delay > TimeSpan.Zero);

        // And the attacker's own later success clears only the attacker.
        throttle.RecordSuccess(tenantId, "directeur", attacker);
        Assert.Equal(TimeSpan.Zero, throttle.Evaluate(tenantId, "directeur", attacker, now).Delay);
    }

    [Fact]
    public void W10SupportGateInvalidOptionsFutureApprovalAndForgedEditApprovalFailClosed()
    {
        Guid tenantId = Guid.NewGuid();
        PlatformSupportSessionRequest valid = ValidSupportRequest(tenantId);

        PlatformSupportSessionDecision zeroBound = PlatformSupportSessionGate.Evaluate(
            valid, TenantOperationalState.Active, 3, SupportNow,
            new PlatformSupportSessionOptions { Enabled = true, MaxApprovalAge = TimeSpan.Zero });
        Assert.False(zeroBound.Allowed);
        Assert.Equal("SupportOptionsInvalid", zeroBound.ReasonCode);

        PlatformSupportSessionDecision negativeWindow = PlatformSupportSessionGate.Evaluate(
            valid, TenantOperationalState.Active, 3, SupportNow,
            new PlatformSupportSessionOptions { Enabled = true, MaxDuration = TimeSpan.FromMinutes(-1) });
        Assert.False(negativeWindow.Allowed);
        Assert.Equal("SupportOptionsInvalid", negativeWindow.ReasonCode);

        PlatformSupportSessionDecision futureApproval = PlatformSupportSessionGate.Evaluate(
            valid with { Approval = valid.Approval! with { ApprovedAtUtc = SupportNow.AddMinutes(1) } },
            TenantOperationalState.Active, 3, SupportNow, SupportOptions());
        Assert.False(futureApproval.Allowed);
        Assert.Equal("SupportApprovalInFuture", futureApproval.ReasonCode);

        PlatformSupportSessionDecision invertedWindow = PlatformSupportSessionGate.Evaluate(
            valid with { ExpiresAtUtc = valid.IssuedAtUtc.AddMinutes(-1) },
            TenantOperationalState.Active, 3, SupportNow, SupportOptions());
        Assert.False(invertedWindow.Allowed);
        Assert.Equal("SupportInvalidWindow", invertedWindow.ReasonCode);

        PlatformSupportSessionDecision zeroGeneration = PlatformSupportSessionGate.Evaluate(
            valid with { AccessGeneration = 0 },
            TenantOperationalState.Active, 3, SupportNow, SupportOptions());
        Assert.False(zeroGeneration.Allowed);
        Assert.Equal("SupportGenerationMismatch", zeroGeneration.ReasonCode);

        // Over-privilege attempt: an edit approval whose ops approver is the
        // requester himself never widens the session beyond read-only.
        PlatformSupportSessionDecision forgedEdit = PlatformSupportSessionGate.Evaluate(
            valid with
            {
                EditApproval = new SupportEditApprovalRecord(
                    "synthetic-rollback-forged", SupportSchoolApprover, SupportRequester, SupportNow),
            },
            TenantOperationalState.Active, 3, SupportNow, SupportOptions());
        Assert.True(forgedEdit.Allowed);
        Assert.True(forgedEdit.IsReadOnly);
        Assert.False(forgedEdit.CanEdit);
        Assert.False(PlatformSupportSessionGate.CanEditTenant(forgedEdit, tenantId, SupportNow));
    }

    // ------------------------------------------------------------------
    // Helpers (same style as Batch12aO11SupportAndIncidentTests)
    // ------------------------------------------------------------------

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
        string databaseName,
        string credentialRef)
    {
        await ExecuteAsync(
            connectionString,
            """
            INSERT INTO registry.tenants
                (tenant_id, login_code_normalized, tenant_kind, display_name, status, cluster_id, database_name, credential_ref)
            VALUES ($1, $2, 'Trial', 'Synthetic P12A05 school', $3, $4, $5, $6)
            """,
            UuidParameter("tenant_id", tenantId),
            TextParameter("login_code", loginCode),
            TextParameter("status", status),
            TextParameter("cluster_id", clusterId),
            TextParameter("database_name", databaseName),
            TextParameter("credential_ref", credentialRef));
    }

    private static async Task AssertDeniedAsync(Func<Task> action)
    {
        PostgresException exception = await Assert.ThrowsAsync<PostgresException>(action);
        Assert.Equal(InsufficientPrivilegeSqlState, exception.SqlState);
    }

    [SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "Test-only helper; call sites pass fixed synthetic SQL (column names from a fixed allowlist) and values go through parameters.")]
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

    private static async Task<bool> ScalarBoolAsync(
        string connectionString, string sql, params NpgsqlParameter[] parameters) =>
        Assert.IsType<bool>(await ExecuteScalarAsync(connectionString, sql, parameters));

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

    private sealed class CapturingLogger : ILogger<TenantRouter>
    {
        internal List<string> Lines { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            Lines.Add(formatter(state, exception));
        }
    }

    private sealed class CountingHasher : IPasswordHasher
    {
        internal int VerifyCalls;

        public string Hash(string password) => "hash:" + password;

        public bool Verify(string password, string? storedHash)
        {
            Interlocked.Increment(ref VerifyCalls);
            return string.Equals(storedHash, "hash:" + password, StringComparison.Ordinal);
        }

        public bool NeedsRehash(string? storedHash) => false;
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class FakeCredentialStore(
        UserCredential credential,
        LockoutPolicy.AttemptRecord? attempts) : IUserCredentialStore
    {
        internal int RegisteredFailures;

        public Task<IReadOnlyList<UserCredential>> FindByNameAsync(string userName, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<UserCredential>>(
                string.Equals(userName, credential.Name, StringComparison.Ordinal) ? [credential] : []);

        public Task<UserCredential?> FindByIdAsync(long userId, CancellationToken ct = default) =>
            Task.FromResult<UserCredential?>(userId == credential.Id ? credential : null);

        public Task<LockoutPolicy.AttemptRecord?> GetAttemptsAsync(long userId, CancellationToken ct = default) =>
            Task.FromResult(attempts);

        public Task SaveAttemptsAsync(long userId, LockoutPolicy.AttemptRecord? record, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task<LockoutPolicy.AttemptRecord> RegisterFailedAttemptAsync(long userId, long nowMs, CancellationToken ct = default)
        {
            Interlocked.Increment(ref RegisteredFailures);
            attempts = LockoutPolicy.BuildFailedAttemptUpdate(attempts, nowMs);
            return Task.FromResult(attempts);
        }

        public Task UpdatePasswordHashAsync(long userId, string newHash, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task UpdatePasswordAsync(long userId, string newHash, bool mustChange, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task TouchLastLoginAsync(long userId, CancellationToken ct = default) =>
            Task.CompletedTask;
    }
}
