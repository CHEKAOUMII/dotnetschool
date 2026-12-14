using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Npgsql;
using NpgsqlTypes;
using Pencil2.Server.Tenancy;
using Pencil2.Server.Tenancy.Subscriptions;
using Pencil2.Server.Tenancy.Support;
using Xunit;

namespace Pencil2.Server.Tests.MultiSchool;

/// <summary>
/// Wave-10 path 5: permanent (durable) audit for the limited support-access
/// path, injected-clock expiry/revocation, two-tenant isolation over the
/// durable sink, fail-closed DI composition without a durable sink, and the
/// S2 support-role narrowing script exercised on this class's own synthetic
/// fixture only. Production application of the narrowing script and every
/// D01-D08 decision remain coordinator/owner work; nothing here claims a
/// human signature, a live endpoint, or a production deployment. The two
/// human O11 exercises (P12A-05 tabletop, P12A-06 notification decision)
/// stay open by name and are not executed here.
/// </summary>
public sealed class Wave10SupportDurableAuditTests(DisposableCluster cluster) : IClassFixture<DisposableCluster>
{
    private const string InsufficientPrivilegeSqlState = "42501";
    private static readonly DateTimeOffset T0 = new(2026, 12, 14, 10, 0, 0, TimeSpan.Zero);
    private static readonly Guid Requester = Guid.NewGuid();
    private static readonly Guid SecondApprover = Guid.NewGuid();
    private static readonly Guid SchoolApprover = Guid.NewGuid();

    private static PlatformSupportSessionOptions EnabledOptions() => new() { Enabled = true };

    private static PlatformSupportSessionRequest ValidRequest(Guid tenantId, DateTimeOffset now) => new(
        RequestingActor: ActorIdentityIsolated.FromPlatformOperator(new PlatformOperatorIdentityIsolated(Requester)),
        TenantId: tenantId,
        AccessGeneration: 3,
        IssuedAtUtc: now.AddMinutes(-1),
        ExpiresAtUtc: now.AddMinutes(29),
        MfaVerified: true,
        MfaVerifiedAtUtc: now.AddMinutes(-1),
        Approval: new SupportApprovalRecord(
            tenantId, SchoolApprover, SchoolRole.Directeur, SecondApprover,
            now.AddMinutes(-1), "Synthetic wave-10 support diagnosis"),
        EditApproval: null);

    private sealed class MutableClock(DateTimeOffset start) : TimeProvider
    {
        internal DateTimeOffset Now { get; set; } = start;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    // ------------------------------------------------------------------
    // Pure: fingerprint integrity (per-row; not a prev-linked chain - the
    // documented gap is in DurableSupportAccessAuditSink.cs).
    // ------------------------------------------------------------------

    [Fact]
    public void W10FingerprintVerifiesStoredTupleAndDetectsSingleFieldTampering()
    {
        Guid operationId = Guid.NewGuid();
        Guid tenantId = Guid.NewGuid();
        Guid sessionId = Guid.NewGuid();
        string actor = "platform-operator:" + Requester.ToString("D");
        string action = SupportAccessAuditKinds.Granted;
        string outcome = "Granted";
        string errorCode = PlatformSupportSessionDecision.AllowedCode;
        DateTimeOffset occurred = T0;
        DateTimeOffset expires = T0.AddMinutes(29);
        string detail = "Synthetic diagnosis; with semicolons";

        string fingerprint = SupportAccessAuditFingerprint.Compute(
            operationId, tenantId, actor, action, outcome, errorCode,
            occurred, sessionId, canEdit: false, expires, detail);
        string reason =
            $"fp={fingerprint};session={sessionId:D};canEdit=false;"
            + $"expires={SupportAccessAuditFingerprint.FormatInstant(expires)};detail={detail}";

        Assert.True(SupportAccessAuditFingerprint.Verify(
            operationId, tenantId, actor, action, outcome, errorCode, occurred, reason));
        Assert.True(SupportAccessAuditFingerprint.TryParseReason(
            reason, out string parsedFp, out Guid? parsedSession, out bool parsedCanEdit,
            out DateTimeOffset? parsedExpires, out string parsedDetail));
        Assert.Equal(fingerprint, parsedFp);
        Assert.Equal(sessionId, parsedSession);
        Assert.False(parsedCanEdit);
        Assert.Equal(expires, parsedExpires);
        Assert.Equal(detail, parsedDetail);

        // Any single-field edit that does not recompute the fingerprint fails.
        Assert.False(SupportAccessAuditFingerprint.Verify(
            operationId, tenantId, actor, action, outcome, errorCode, occurred,
            reason.Replace("diagnosis", "DIAGNOSIS", StringComparison.Ordinal)));
        Assert.False(SupportAccessAuditFingerprint.Verify(
            operationId, tenantId, "platform-operator:" + Guid.NewGuid().ToString("D"),
            action, outcome, errorCode, occurred, reason));
        Assert.False(SupportAccessAuditFingerprint.Verify(
            operationId, tenantId, actor, action, outcome, errorCode,
            occurred.AddMinutes(1), reason));
        Assert.False(SupportAccessAuditFingerprint.Verify(
            Guid.NewGuid(), tenantId, actor, action, outcome, errorCode, occurred, reason));
        Assert.False(SupportAccessAuditFingerprint.Verify(
            operationId, tenantId, actor, action, outcome, errorCode, occurred, "not-a-payload"));
        Assert.False(SupportAccessAuditFingerprint.TryParseReason(
            "fp=xyz;session=-", out _, out _, out _, out _, out _));

        // PostgreSQL timestamptz keeps microseconds: sub-microsecond ticks
        // are truncated before hashing, so stored rows recompute identically.
        Assert.Equal(
            SupportAccessAuditFingerprint.Compute(
                operationId, tenantId, actor, action, outcome, errorCode,
                occurred, sessionId, false, expires, detail),
            SupportAccessAuditFingerprint.Compute(
                operationId, tenantId, actor, action, outcome, errorCode,
                occurred.AddTicks(7), sessionId, false, expires.AddTicks(3), detail));
    }

    // ------------------------------------------------------------------
    // Pure: DI composition fails closed without a durable sink.
    // ------------------------------------------------------------------

    [Fact]
    public void W10RegistrationWithoutDurableSinkFailsClosedAtResolution()
    {
        // No sink at all: resolution must throw, never fall back to memory.
        using (ServiceProvider provider = new ServiceCollection()
            .AddSupportAccess()
            .BuildServiceProvider())
        {
            InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
                () => provider.GetRequiredService<SupportAccessService>());
            Assert.Contains("durable", Flatten(ex), StringComparison.OrdinalIgnoreCase);
        }

        // In-memory sink registered by hand + gate explicitly enabled: still
        // refused on the DI path (dev seam is direct-construction only).
        using (ServiceProvider provider = new ServiceCollection()
            .AddSingleton<ISupportAccessAuditSink>(_ => new InMemorySupportAccessAuditSink())
            .AddSupportAccess(options => options.Enabled = true)
            .BuildServiceProvider())
        {
            InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
                () => provider.GetRequiredService<SupportAccessService>());
            Assert.Contains("durable", Flatten(ex), StringComparison.OrdinalIgnoreCase);
        }

        // Durable sink registered (caller-owned source, no connection made
        // yet): resolution succeeds and the gate stays off by default.
        using NpgsqlDataSource source = NpgsqlDataSource.Create(
            "Host=127.0.0.1;Port=1;Database=synthetic;Username=synthetic;Pooling=false;Timeout=3");
        using (ServiceProvider provider = new ServiceCollection()
            .AddDurableSupportAccessAuditSink(source)
            .AddSupportAccess()
            .BuildServiceProvider())
        {
            SupportAccessService service = provider.GetRequiredService<SupportAccessService>();
            Assert.NotNull(service);
            Assert.False(
                provider.GetRequiredService<IOptions<PlatformSupportSessionOptions>>().Value.Enabled);
        }

        // One-call composition resolves too (still inert while disabled).
        using (ServiceProvider provider = new ServiceCollection()
            .AddSupportAccessWithDurableSink(
                "Host=127.0.0.1;Port=1;Database=synthetic;Username=synthetic;Pooling=false;Timeout=3")
            .BuildServiceProvider())
        {
            Assert.NotNull(provider.GetRequiredService<SupportAccessService>());
        }
    }

    private static string Flatten(Exception ex)
    {
        var parts = new List<string>();
        for (Exception? current = ex; current is not null; current = current.InnerException)
        {
            parts.Add(current.Message);
        }

        return string.Join(" | ", parts);
    }

    // ------------------------------------------------------------------
    // Pure (injected clock): expiry at the exact instant; next check
    // denied with the 401 mapping; revocation likewise; single Expired
    // audit event.
    // ------------------------------------------------------------------

    [Fact]
    public void W10ClockDrivenExpiryAndRevocationDenyNextCheckWithSingleExpiryAudit()
    {
        var clock = new MutableClock(T0);
        var audit = new InMemorySupportAccessAuditSink();
        var service = new SupportAccessService(EnabledOptions(), audit, clock);
        Guid tenantId = Guid.NewGuid();

        SupportAccessIssueResult issued = service.Issue(
            ValidRequest(tenantId, T0), TenantOperationalState.Active, 3);
        Assert.True(issued.Allowed);
        Assert.Equal(T0.AddMinutes(29), issued.ExpiresAtUtc);

        clock.Now = T0.AddMinutes(3);
        SupportAccessAuthorization beforeExpiry = service.AuthorizeRead(
            issued.Token, tenantId, TenantOperationalState.Active, 3);
        Assert.True(beforeExpiry.Allowed);
        Assert.Equal(SupportAccessAuthorizationHttp.AllowedStatusCode,
            SupportAccessAuthorizationHttp.StatusFor(beforeExpiry));

        // Existing gate semantics (documented in wave-9): MFA freshness is
        // re-evaluated on every check, so past the proposed 5-minute MFA
        // bound the check denies as stale while the session record itself
        // is still Active - the effective life is shorter than the window.
        clock.Now = T0.AddMinutes(10);
        SupportAccessAuthorization mfaStale = service.AuthorizeRead(
            issued.Token, tenantId, TenantOperationalState.Active, 3);
        Assert.False(mfaStale.Allowed);
        Assert.Equal("SupportMfaStale", mfaStale.ReasonCode);
        Assert.Equal(SupportAccessSessionState.Active,
            service.GetSession(issued.SessionId!.Value)!.State);

        // Exactly at the explicit expiry instant the next check is denied
        // as expired (service expiry branch precedes gate re-evaluation).
        clock.Now = issued.ExpiresAtUtc;
        SupportAccessAuthorization atExpiry = service.AuthorizeRead(
            issued.Token, tenantId, TenantOperationalState.Active, 3);
        Assert.False(atExpiry.Allowed);
        Assert.Equal(SupportAccessService.ExpiredCode, atExpiry.ReasonCode);
        Assert.Equal(SupportAccessAuthorizationHttp.DeniedStatusCode,
            SupportAccessAuthorizationHttp.StatusFor(atExpiry));

        clock.Now = issued.ExpiresAtUtc.AddMinutes(5);
        Assert.False(service.AuthorizeRead(
            issued.Token, tenantId, TenantOperationalState.Active, 3).Allowed);
        Assert.Single(audit.Snapshot(), e => e.Kind == SupportAccessAuditKinds.Expired);

        // Revocation through the clock: the very next check is denied (401).
        DateTimeOffset t1 = T0.AddMinutes(60);
        clock.Now = t1;
        SupportAccessIssueResult second = service.Issue(
            ValidRequest(tenantId, t1), TenantOperationalState.Active, 3);
        Assert.True(second.Allowed);
        clock.Now = t1.AddMinutes(1);
        Assert.True(service.Revoke(second.SessionId!.Value,
            SupportAccessRevoker.FromSchool(tenantId, SchoolApprover, SchoolRole.Directeur),
            "School closed the window").Revoked);
        SupportAccessAuthorization afterRevoke = service.AuthorizeRead(
            second.Token, tenantId, TenantOperationalState.Active, 3);
        Assert.False(afterRevoke.Allowed);
        Assert.Equal(SupportAccessService.RevokedCode, afterRevoke.ReasonCode);
        Assert.Equal(401, SupportAccessAuthorizationHttp.StatusFor(afterRevoke));
        Assert.Single(audit.Snapshot(), e => e.Kind == SupportAccessAuditKinds.Revoked);
    }

    // ------------------------------------------------------------------
    // Pure: an unreachable durable sink fails the issue closed - no token,
    // no stored session.
    // ------------------------------------------------------------------

    [Fact]
    public void W10UnreachableDurableSinkFailsIssueClosedWithoutTokenOrSession()
    {
        using var source = NpgsqlDataSource.Create(
            "Host=127.0.0.1;Port=1;Database=synthetic;Username=synthetic;Pooling=false;Timeout=3");
        var sink = new DurableSupportAccessAuditSink(source);
        var service = new SupportAccessService(EnabledOptions(), sink, new MutableClock(T0));
        Guid tenantId = Guid.NewGuid();

        // Connection refused on the closed loopback port: the Granted append
        // throws before any token is returned or session stored.
        Assert.ThrowsAny<NpgsqlException>(() => service.Issue(
            ValidRequest(tenantId, T0), TenantOperationalState.Active, 3));

        Assert.Empty(service.ListSessionsForTenant(tenantId));
    }

    // ------------------------------------------------------------------
    // Live: durable sink through the INSERT-only appender role; UPDATE /
    // DELETE / TRUNCATE / SELECT refused for that role; UPDATE refused for
    // the table owner too (append-only trigger); rows persist and verify.
    // ------------------------------------------------------------------

    [MultiSchoolPostgreSqlFact]
    public async Task W10DurableSinkAppendsThroughAppenderRoleAndEveryMutationIsRefusedLive()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        Guid tenantId = Guid.NewGuid();
        Guid sessionId = Guid.NewGuid();

        await using var appenderSource = NpgsqlDataSource.Create(db.RegistryAppender);
        var sink = new DurableSupportAccessAuditSink(appenderSource);
        sink.Append(new SupportAccessAuditEvent(
            T0, SupportAccessAuditKinds.Granted, PlatformSupportSessionDecision.AllowedCode,
            tenantId, sessionId, Requester, SchoolApprover,
            "Synthetic durable probe W10-PROBE", CanEdit: false, T0.AddMinutes(29)));
        sink.Append(new SupportAccessAuditEvent(
            T0.AddMinutes(1), SupportAccessAuditKinds.Authorized,
            PlatformSupportSessionDecision.AllowedCode,
            tenantId, sessionId, Requester, SchoolApprover,
            null, CanEdit: false, T0.AddMinutes(29)));

        IReadOnlyList<AuditRow> rows = await ReadAuditRowsAsync(db.RegistryAdmin, tenantId);
        Assert.Equal(2, rows.Count);
        Assert.Equal(SupportAccessAuditKinds.Granted, rows[0].Action);
        Assert.Equal("Granted", rows[0].Outcome);
        Assert.Contains("platform-operator:" + Requester.ToString("D"), rows[0].Actor, StringComparison.Ordinal);
        Assert.Contains("school-approver:" + SchoolApprover.ToString("D"), rows[0].Actor, StringComparison.Ordinal);
        Assert.Equal(SupportAccessAuditKinds.Authorized, rows[1].Action);
        foreach (AuditRow row in rows)
        {
            Assert.True(SupportAccessAuditFingerprint.Verify(
                row.OperationId, row.TenantId, row.Actor, row.Action, row.Outcome,
                row.ErrorCode, row.OccurredAtUtc, row.Reason));
        }

        Assert.True(SupportAccessAuditFingerprint.TryParseReason(
            rows[0].Reason, out string fp, out Guid? parsedSession, out bool parsedCanEdit,
            out DateTimeOffset? parsedExpires, out string parsedDetail));
        Assert.Equal(64, fp.Length);
        Assert.Equal(sessionId, parsedSession);
        Assert.False(parsedCanEdit);
        Assert.Equal(T0.AddMinutes(29), parsedExpires);
        Assert.Equal("Synthetic durable probe W10-PROBE", parsedDetail);

        // The appender role: INSERT only - every other verb is 42501.
        await AssertDeniedAsync(() => ExecuteAsync(db.RegistryAppender,
            "UPDATE registry.audit_events SET reason = 'tampered' WHERE tenant_id = $1",
            UuidParameter("tenant_id", tenantId)));
        await AssertDeniedAsync(() => ExecuteAsync(db.RegistryAppender,
            "DELETE FROM registry.audit_events WHERE tenant_id = $1",
            UuidParameter("tenant_id", tenantId)));
        await AssertDeniedAsync(() => ExecuteAsync(db.RegistryAppender,
            "TRUNCATE registry.audit_events"));
        await AssertDeniedAsync(() => ExecuteAsync(db.RegistryAppender,
            "SELECT count(*) FROM registry.audit_events WHERE tenant_id = $1",
            UuidParameter("tenant_id", tenantId)));

        // Even the registry administrator (table owner) cannot UPDATE: the
        // append-only trigger raises 42501. (An owner can still DISABLE the
        // trigger - the documented residual gap requiring owner separation.)
        await AssertDeniedAsync(() => ExecuteAsync(db.RegistryAdmin,
            "UPDATE registry.audit_events SET reason = 'owner-tamper' WHERE tenant_id = $1",
            UuidParameter("tenant_id", tenantId)));
        await AssertDeniedAsync(() => ExecuteAsync(db.RegistryAdmin,
            "DELETE FROM registry.audit_events WHERE tenant_id = $1",
            UuidParameter("tenant_id", tenantId)));

        // Nothing moved: both rows intact and still verifiable.
        IReadOnlyList<AuditRow> after = await ReadAuditRowsAsync(db.RegistryAdmin, tenantId);
        Assert.Equal(2, after.Count);
        Assert.DoesNotContain("tampered", string.Join("\n", after.Select(r => r.Reason)), StringComparison.Ordinal);
        Assert.DoesNotContain("owner-tamper", string.Join("\n", after.Select(r => r.Reason)), StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------
    // Live: full lifecycle over the durable sink with two tenants -
    // grant/use/rejection/revocation/expiry all permanently audited,
    // foreign-tenant use denied, tenant B unaffected by A's lifecycle.
    // ------------------------------------------------------------------

    [MultiSchoolPostgreSqlFact]
    public async Task W10SupportLifecycleIsPermanentlyAuditedAndIsolatedBetweenTwoOrgsLive()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        Guid tenantA = db.IdA;
        Guid tenantB = db.IdB;
        var clock = new MutableClock(T0);

        await using var appenderSource = NpgsqlDataSource.Create(db.RegistryAppender);
        var sink = new DurableSupportAccessAuditSink(appenderSource);
        var service = new SupportAccessService(EnabledOptions(), sink, clock);
        var allowingAdmission = new TenantWriteAdmissionDecision(
            true, "ok", SubscriptionState.Active, GateEnabled: true);

        // Grant for A only, then ordinary read use.
        SupportAccessIssueResult grantA = service.Issue(
            ValidRequest(tenantA, T0), TenantOperationalState.Active, 3);
        Assert.True(grantA.Allowed);
        clock.Now = T0.AddMinutes(1);
        Assert.True(service.AuthorizeRead(
            grantA.Token, tenantA, TenantOperationalState.Active, 3).Allowed);

        // The same token presented for B: denied, audited against B.
        clock.Now = T0.AddMinutes(2);
        SupportAccessAuthorization foreign = service.AuthorizeRead(
            grantA.Token, tenantB, TenantOperationalState.Active, 3);
        Assert.False(foreign.Allowed);
        Assert.Equal(SupportAccessService.TenantMismatchCode, foreign.ReasonCode);

        // Read-only session attempting a write even with an allowing
        // admission: denied (no separate edit approval).
        SupportAccessAuthorization writeAttempt = service.AuthorizeWrite(
            grantA.Token, tenantA, TenantOperationalState.Active, 3, allowingAdmission);
        Assert.False(writeAttempt.Allowed);
        Assert.Equal("SupportEditNotAuthorized", writeAttempt.ReasonCode);

        // Revocation by A's Directeur: next check denied as revoked (401).
        clock.Now = T0.AddMinutes(3);
        Assert.True(service.Revoke(grantA.SessionId!.Value,
            SupportAccessRevoker.FromSchool(tenantA, SchoolApprover, SchoolRole.Directeur),
            "School closed the window").Revoked);
        SupportAccessAuthorization afterRevoke = service.AuthorizeRead(
            grantA.Token, tenantA, TenantOperationalState.Active, 3);
        Assert.False(afterRevoke.Allowed);
        Assert.Equal(SupportAccessService.RevokedCode, afterRevoke.ReasonCode);
        Assert.Equal(401, SupportAccessAuthorizationHttp.StatusFor(afterRevoke));

        // Fresh grant for A; drive the injected clock to its exact expiry.
        DateTimeOffset t1 = T0.AddMinutes(10);
        clock.Now = t1;
        SupportAccessIssueResult grantA2 = service.Issue(
            ValidRequest(tenantA, t1), TenantOperationalState.Active, 3);
        Assert.True(grantA2.Allowed);
        clock.Now = grantA2.ExpiresAtUtc;
        SupportAccessAuthorization atExpiry = service.AuthorizeRead(
            grantA2.Token, tenantA, TenantOperationalState.Active, 3);
        Assert.False(atExpiry.Allowed);
        Assert.Equal(SupportAccessService.ExpiredCode, atExpiry.ReasonCode);
        Assert.Equal(401, SupportAccessAuthorizationHttp.StatusFor(atExpiry));
        clock.Now = grantA2.ExpiresAtUtc.AddMinutes(1);
        Assert.False(service.AuthorizeRead(
            grantA2.Token, tenantA, TenantOperationalState.Active, 3).Allowed);

        // Tenant B's own lifecycle proceeds independently afterwards.
        clock.Now = t1;
        SupportAccessIssueResult grantB = service.Issue(
            ValidRequest(tenantB, t1), TenantOperationalState.Active, 3);
        Assert.True(grantB.Allowed);
        Assert.True(service.AuthorizeRead(
            grantB.Token, tenantB, TenantOperationalState.Active, 3).Allowed);

        // Permanent audit completeness for A (per-kind counts over the
        // durable rows): 2 grants, 2 authorized reads (grantA read +
        // grantA2 was never read-authorized before expiry), 1 revocation,
        // 1 expiry transition, and denials for write-attempt / revoked
        // read / expired read x2.
        IReadOnlyList<AuditRow> rowsA = await ReadAuditRowsAsync(db.RegistryAdmin, tenantA);
        Assert.Equal(2, rowsA.Count(r => r.Action == SupportAccessAuditKinds.Granted));
        Assert.Equal(1, rowsA.Count(r => r.Action == SupportAccessAuditKinds.Authorized));
        Assert.Equal(1, rowsA.Count(r => r.Action == SupportAccessAuditKinds.Revoked));
        Assert.Equal(1, rowsA.Count(r => r.Action == SupportAccessAuditKinds.Expired));
        Assert.Equal(4, rowsA.Count(r => r.Action == SupportAccessAuditKinds.AccessDenied));
        Assert.Contains(rowsA, r => r.ErrorCode == "SupportEditNotAuthorized");
        Assert.Contains(rowsA, r => r.ErrorCode == SupportAccessService.RevokedCode);
        // The single Expired transition row plus its two denied reads all
        // carry the expired reason code.
        Assert.Equal(3, rowsA.Count(r => r.ErrorCode == SupportAccessService.ExpiredCode));
        Assert.Equal(1, rowsA.Count(r => r.Action == SupportAccessAuditKinds.Expired
            && r.ErrorCode == SupportAccessService.ExpiredCode));

        // B: exactly its own grant + authorized read + the audited foreign
        // mismatch attempt. No A grant ever authorized B.
        IReadOnlyList<AuditRow> rowsB = await ReadAuditRowsAsync(db.RegistryAdmin, tenantB);
        Assert.Equal(1, rowsB.Count(r => r.Action == SupportAccessAuditKinds.Granted));
        Assert.Equal(1, rowsB.Count(r => r.Action == SupportAccessAuditKinds.Authorized));
        Assert.Equal(1, rowsB.Count(r => r.Action == SupportAccessAuditKinds.AccessDenied));
        Assert.Contains(rowsB, r => r.ErrorCode == SupportAccessService.TenantMismatchCode);
        Assert.DoesNotContain(rowsB, r => r.Action == SupportAccessAuditKinds.Revoked);

        // Every durable row verifies; no raw token or token hash anywhere.
        string[] tokens = [grantA.Token!, grantA2.Token!, grantB.Token!];
        foreach (AuditRow row in rowsA.Concat(rowsB))
        {
            Assert.True(SupportAccessAuditFingerprint.Verify(
                row.OperationId, row.TenantId, row.Actor, row.Action, row.Outcome,
                row.ErrorCode, row.OccurredAtUtc, row.Reason));
            string joined = string.Join("\n", row.Actor, row.Action, row.Reason, row.Outcome, row.ErrorCode);
            foreach (string token in tokens)
            {
                Assert.DoesNotContain(token, joined, StringComparison.Ordinal);
                string hashHex = Convert.ToHexString(
                    System.Security.Cryptography.SHA256.HashData(
                        System.Text.Encoding.UTF8.GetBytes(token)));
                Assert.DoesNotContain(hashHex, joined, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    // ------------------------------------------------------------------
    // Live S2: the narrowing script (this class's synthetic support role
    // only) revokes the wide audit read, repeatably, keeps diagnostic
    // routing reads, and leaves the appender/durable-sink path working.
    // Production application remains a coordinator/D08 decision.
    // ------------------------------------------------------------------

    [MultiSchoolPostgreSqlFact]
    public async Task W10S2NarrowingScriptRevokesSupportAuditReadRepeatablyAndKeepsAppenderWorkingLive()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        string supportRole = new NpgsqlConnectionStringBuilder(db.RegistrySupport).Username
            ?? throw new InvalidOperationException("Synthetic support role name missing from fixture.");
        // Safety guard: only ever narrow the fixture's own synthetic role.
        Assert.StartsWith("p2ms_regsup_", supportRole, StringComparison.Ordinal);

        // Fresh tenant (not db.IdA): the class fixture is shared across
        // this class's tests, and the lifecycle test audits rows for IdA.
        Guid tenantId = Guid.NewGuid();
        await InsertTenantAsync(db.RegistryAdmin, tenantId, "W10S2-A");
        try
        {
            // Control BEFORE narrowing: the wide audit read exists today.
            Assert.Equal(0, await ScalarLongAsync(db.RegistrySupport,
                "SELECT count(*) FROM registry.audit_events WHERE tenant_id = $1",
                UuidParameter("tenant_id", tenantId)));

            string scriptPath = LocateNarrowingScript();
            string script = await File.ReadAllTextAsync(scriptPath);
            string quotedRole = "\"" + supportRole.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
            string prepared = script.Replace("__PENCIL2_SUPPORT_ROLE__", quotedRole, StringComparison.Ordinal);
            Assert.DoesNotContain("__PENCIL2_SUPPORT_ROLE__", prepared, StringComparison.Ordinal);

            // Apply twice: the second run must converge without error.
            await ExecuteScriptAsync(db.RegistryAdmin, prepared);
            await ExecuteScriptAsync(db.RegistryAdmin, prepared);

            // Audit read is gone for the support role; writes stay refused.
            await AssertDeniedAsync(() => ExecuteAsync(db.RegistrySupport,
                "SELECT count(*) FROM registry.audit_events WHERE tenant_id = $1",
                UuidParameter("tenant_id", tenantId)));
            await AssertDeniedAsync(() => ExecuteAsync(db.RegistrySupport,
                """
                INSERT INTO registry.audit_events (operation_id, tenant_id, actor, action, reason, outcome)
                VALUES ($1, $2, 'w10-s2-probe', 'support.probe', 'support must not append', 'Denied')
                """,
                UuidParameter("operation_id", Guid.NewGuid()),
                UuidParameter("tenant_id", tenantId)));
            Assert.False(await ScalarBoolAsync(db.RegistryAdmin,
                "SELECT has_table_privilege($1::text, 'registry.audit_events', 'SELECT')",
                TextParameter("role", supportRole)));

            // Diagnostic routing diagnosis survives, column-limited.
            Assert.True(await ScalarBoolAsync(db.RegistryAdmin,
                "SELECT has_column_privilege($1::text, 'registry.routing', 'tenant_id', 'SELECT')",
                TextParameter("role", supportRole)));
            Assert.True(await ScalarBoolAsync(db.RegistryAdmin,
                "SELECT has_column_privilege($1::text, 'registry.routing', 'access_generation', 'SELECT')",
                TextParameter("role", supportRole)));
            Assert.False(await ScalarBoolAsync(db.RegistryAdmin,
                "SELECT has_column_privilege($1::text, 'registry.routing', 'credential_ref', 'SELECT')",
                TextParameter("role", supportRole)));
            Assert.False(await ScalarBoolAsync(db.RegistryAdmin,
                "SELECT has_column_privilege($1::text, 'registry.routing', 'database_name', 'SELECT')",
                TextParameter("role", supportRole)));
            Assert.Equal(tenantId, await ScalarGuidAsync(db.RegistrySupport,
                "SELECT tenant_id FROM registry.routing WHERE tenant_id = $1",
                UuidParameter("tenant_id", tenantId)));

            // The durable audit path (appender INSERT) is unaffected.
            await using var appenderSource = NpgsqlDataSource.Create(db.RegistryAppender);
            var sink = new DurableSupportAccessAuditSink(appenderSource);
            sink.Append(new SupportAccessAuditEvent(
                T0, SupportAccessAuditKinds.Granted, PlatformSupportSessionDecision.AllowedCode,
                tenantId, Guid.NewGuid(), Requester, SchoolApprover,
                "Synthetic post-narrowing probe W10S2-MARKER", CanEdit: false, T0.AddMinutes(29)));
            Assert.Equal(1, await ScalarLongAsync(db.RegistryAdmin,
                "SELECT count(*) FROM registry.audit_events WHERE tenant_id = $1 AND reason LIKE '%W10S2-MARKER%'",
                UuidParameter("tenant_id", tenantId)));
        }
        finally
        {
            await ExecuteAsync(db.RegistryAdmin,
                "DELETE FROM registry.tenants WHERE tenant_id = $1",
                UuidParameter("tenant_id", tenantId));
        }
    }

    private static string LocateNarrowingScript(
        [System.Runtime.CompilerServices.CallerFilePath] string callerFile = "")
    {
        // Walk up from the compile-time source path first (works under an
        // isolated --artifacts-path whose output sits under %TEMP%), then
        // from the runtime directories as fallback.
        var starts = new List<string>();
        string? callerDir = Path.GetDirectoryName(callerFile);
        if (!string.IsNullOrEmpty(callerDir))
        {
            starts.Add(callerDir);
        }

        starts.Add(AppContext.BaseDirectory);
        starts.Add(Environment.CurrentDirectory);
        foreach (string start in starts)
        {
            DirectoryInfo? dir = new(start);
            for (int depth = 0; depth < 14 && dir is not null; depth++)
            {
                string candidate = Path.Combine(
                    dir.FullName, "deploy", "postgresql", "scripts", "narrow-support-role-grants.sql");
                if (File.Exists(candidate))
                {
                    return candidate;
                }

                dir = dir.Parent;
            }
        }

        throw new InvalidOperationException("Narrowing script not found above the test output directory.");
    }

    // ------------------------------------------------------------------
    // Helpers (same style as the Batch12a files)
    // ------------------------------------------------------------------

    private sealed record AuditRow(
        Guid OperationId, Guid TenantId, string Actor, string Action,
        string Reason, string Outcome, string ErrorCode, DateTimeOffset OccurredAtUtc);

    private static async Task<IReadOnlyList<AuditRow>> ReadAuditRowsAsync(string connectionString, Guid tenantId)
    {
        var rows = new List<AuditRow>();
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT operation_id, tenant_id, actor, action, reason, outcome, error_code, occurred_at_utc
            FROM registry.audit_events
            WHERE tenant_id = $1
            ORDER BY occurred_at_utc, action, error_code
            """;
        NpgsqlParameter parameter = UuidParameter("tenant_id", tenantId);
        parameter.ParameterName = string.Empty;
        command.Parameters.Add(parameter);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows.Add(new AuditRow(
                reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2), reader.GetString(3),
                reader.GetString(4), reader.GetString(5),
                reader.IsDBNull(6) ? string.Empty : reader.GetString(6),
                reader.GetFieldValue<DateTimeOffset>(7)));
        }

        return rows;
    }

    private static NpgsqlParameter UuidParameter(string name, Guid value) =>
        new(name, NpgsqlDbType.Uuid) { Value = value };

    private static NpgsqlParameter TextParameter(string name, string value) =>
        new(name, NpgsqlDbType.Text) { Value = value };

    private static async Task InsertTenantAsync(string connectionString, Guid tenantId, string loginCode)
    {
        await ExecuteAsync(
            connectionString,
            """
            INSERT INTO registry.tenants
                (tenant_id, login_code_normalized, tenant_kind, display_name, status, cluster_id, database_name, credential_ref)
            VALUES ($1, $2, 'Trial', 'Synthetic wave-10 school', 'Active', 'synthetic', $3, $4)
            """,
            UuidParameter("tenant_id", tenantId),
            TextParameter("login_code", loginCode),
            TextParameter("database_name", "w10_synthetic_" + loginCode.ToLowerInvariant().Replace('-', '_')),
            TextParameter("credential_ref", "vault://w10-synthetic"));
    }

    private static async Task AssertDeniedAsync(Func<Task> action)
    {
        PostgresException exception = await Assert.ThrowsAsync<PostgresException>(action);
        Assert.Equal(InsufficientPrivilegeSqlState, exception.SqlState);
    }

    [SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "Test-only helper; call sites pass fixed synthetic SQL (the S2 script is read from the repo file with only the fixture's own synthetic role substituted) and values go through parameters.")]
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

    [SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "Test-only helper for the repo's own S2 narrowing script executed on the synthetic fixture registry.")]
    private static async Task ExecuteScriptAsync(string connectionString, string script)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = script;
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
}
