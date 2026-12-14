using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;
using Pencil2.Application.Auth;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Tenancy;
using Pencil2.Server.Tenancy.Routing;
using Pencil2.Server.Tenancy.Subscriptions;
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
