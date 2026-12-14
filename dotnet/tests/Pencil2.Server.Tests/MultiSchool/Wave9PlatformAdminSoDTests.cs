using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Npgsql;
using NpgsqlTypes;
using Pencil2.Server.Tenancy.Subscriptions;
using Xunit;

namespace Pencil2.Server.Tests.MultiSchool;

/// <summary>
/// Wave-9 agent-5 tests: platform panel separation of duties (dual control),
/// unified platform-admin audit (including denials, views and MFA
/// login/logout), and the default-off MFA login endpoints. Synthetic data
/// only; live cases run on the disposable loopback PostgreSQL 19 fixture.
/// No contractual subscription value is asserted as decided — every date is
/// an explicit synthetic parameter.
/// </summary>
public sealed class Wave9PlatformAdminSoDTests(DisposableCluster cluster) : IClassFixture<DisposableCluster>
{
    private static readonly Guid TenantA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid TenantB = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid UserId = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid OperatorAId = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private static readonly Guid OperatorBId = Guid.Parse("55555555-5555-5555-5555-555555555555");

    private static readonly DateTimeOffset PeriodStart = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset PeriodEnd = new(2026, 6, 30, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset GraceEnd = new(2026, 7, 14, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset RetentionEnd = new(2026, 12, 31, 0, 0, 0, TimeSpan.Zero);

    // ------------------------------------------------------------ helpers

    private static string MakePasswordHash(string password)
    {
        byte[] salt = RandomNumberGenerator.GetBytes(16);
        Span<byte> hash = stackalloc byte[32];
        Rfc2898DeriveBytes.Pbkdf2(password.AsSpan(), salt, hash, 600_000, HashAlgorithmName.SHA256);
        return Convert.ToBase64String(salt) + "." + Convert.ToBase64String(hash);
    }

    [SuppressMessage(
        "Security",
        "CA5350:Do not use weak cryptographic algorithms",
        Justification = "Test-only RFC 6238 TOTP computation mirroring the production HMAC-SHA1 verifier; synthetic secrets only.")]
    private static string TotpCode(string base32Secret, DateTimeOffset now)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        byte[] key = new byte[20];
        int buffer = 0;
        int bufferedBits = 0;
        int output = 0;
        foreach (char digit in base32Secret)
        {
            int value = alphabet.IndexOf(digit);
            buffer = (buffer << 5) | value;
            bufferedBits += 5;
            if (bufferedBits >= 8)
            {
                bufferedBits -= 8;
                key[output++] = (byte)(buffer >> bufferedBits);
                buffer &= (1 << bufferedBits) - 1;
            }
        }

        Span<byte> counter = stackalloc byte[8];
        Span<byte> digest = stackalloc byte[20];
        long step = now.ToUnixTimeSeconds() / 30;
        BinaryPrimitives.WriteInt64BigEndian(counter, step);
        HMACSHA1.HashData(key, counter, digest);
        int offset = digest[^1] & 0x0f;
        int codeValue = (BinaryPrimitives.ReadInt32BigEndian(digest[offset..]) & int.MaxValue) % 1_000_000;
        return codeValue.ToString("D6", CultureInfo.InvariantCulture);
    }

    private static (PlatformOperatorMfaService Service, string PasswordA, string SecretA, string PasswordB, string SecretB)
        MakeMfaService(bool enabled = true)
    {
        const string secretA = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        const string secretB = "ZYXWVUTSRQPONMLKJIHGFEDCBA765432";
        string passwordA = "synthetic-operator-a-password";
        string passwordB = "synthetic-operator-b-password";
        var store = new InMemoryPlatformOperatorCredentialStore();
        store.Add(new PlatformOperatorCredentialMaterial(OperatorAId, "operator-a", MakePasswordHash(passwordA), secretA, Enabled: true));
        store.Add(new PlatformOperatorCredentialMaterial(OperatorBId, "operator-b", MakePasswordHash(passwordB), secretB, Enabled: true));
        var options = new PlatformOperatorMfaOptions { Enabled = enabled };
        return (new PlatformOperatorMfaService(store, TimeProvider.System, options), passwordA, secretA, passwordB, secretB);
    }

    private static PlatformOperatorSession Login(
        PlatformOperatorMfaService mfa, string username, string password, string secret)
    {
        PlatformOperatorSession? session = mfa.Authenticate(username, password, TotpCode(secret, DateTimeOffset.UtcNow));
        Assert.NotNull(session);
        return session!;
    }

    private static async Task<NpgsqlDataSource> OfflineSourceAsync() =>
        new NpgsqlDataSourceBuilder("Host=127.0.0.1;Port=1;Database=postgres;Username=postgres").Build();

    private sealed class MutableClock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan duration) => _now += duration;
    }

    private static async Task<(PlatformDualControlService Dual, PlatformAdminService Admin)>
        MakeDualControlAsync(PlatformOperatorMfaService mfa, IPlatformAdminAuditSink sink,
            TimeProvider? clock = null, bool panelEnabled = true)
    {
        NpgsqlDataSource offline = await OfflineSourceAsync();
        var admin = new PlatformAdminService(new RegistrySubscriptionStore(offline));
        var dual = new PlatformDualControlService(admin, mfa, store: null, sink, clock, panelEnabled);
        return (dual, admin);
    }

    // ------------------------------------------------- pure dual-control

    [Fact]
    public async Task RequestWithoutLiveMfaSessionIsDeniedAndAudited()
    {
        (PlatformOperatorMfaService mfa, _, _, _, _) = MakeMfaService();
        var sink = new InMemoryPlatformAdminAuditSink();
        (PlatformDualControlService dual, _) = await MakeDualControlAsync(mfa, sink);
        (PlatformDualControlService disabledDual, _) =
            await MakeDualControlAsync(mfa, sink, panelEnabled: false);
        Guid operationId = Guid.NewGuid();

        PlatformDualControlDeniedException noSession = await Assert.ThrowsAsync<PlatformDualControlDeniedException>(() =>
            dual.RequestRenewAsync(OperatorAId, "bogus-token", TenantA, operationId,
                PeriodStart, PeriodEnd, GraceEnd, RetentionEnd, "synthetic request"));
        Assert.Equal(PlatformDualControlDeniedException.NoSessionCode, noSession.ReasonCode);

        PlatformDualControlDeniedException disabled = await Assert.ThrowsAsync<PlatformDualControlDeniedException>(() =>
            disabledDual.RequestRenewAsync(OperatorAId, "bogus-token", TenantA, operationId,
                PeriodStart, PeriodEnd, GraceEnd, RetentionEnd, "synthetic request"));
        Assert.Equal(PlatformDualControlDeniedException.DisabledCode, disabled.ReasonCode);

        Assert.Equal(2, sink.Snapshot.Count(e =>
            e.Action == PlatformAdminAuditActions.DualControlDenied
            && e.Outcome == PlatformAdminAuditOutcomes.Denied));
    }

    [Fact]
    public async Task SelfApprovalIsDeniedAuditedAndRequestStaysPending()
    {
        (PlatformOperatorMfaService mfa, string passwordA, string secretA, _, _) = MakeMfaService();
        var sink = new InMemoryPlatformAdminAuditSink();
        (PlatformDualControlService dual, _) = await MakeDualControlAsync(mfa, sink);
        PlatformOperatorSession sessionA = Login(mfa, "operator-a", passwordA, secretA);
        Guid operationId = Guid.NewGuid();

        PlatformDualControlRequestView pending = await dual.RequestRenewAsync(
            OperatorAId, sessionA.Token, TenantA, operationId,
            PeriodStart, PeriodEnd, GraceEnd, RetentionEnd, "synthetic renewal");
        Assert.Equal(PlatformDualControlStatus.Pending, pending.Status);
        Assert.Equal(OperatorAId, pending.RequesterOperatorId);

        PlatformDualControlDeniedException self = await Assert.ThrowsAsync<PlatformDualControlDeniedException>(() =>
            dual.ApproveAndExecuteAsync(OperatorAId, sessionA.Token, TenantA, operationId, "self approval"));
        Assert.Equal(PlatformDualControlDeniedException.SelfApprovalCode, self.ReasonCode);

        PlatformDualControlRequestView after = await dual.GetStatusAsync(OperatorAId, sessionA.Token, operationId);
        Assert.Equal(PlatformDualControlStatus.Pending, after.Status);
        Assert.Contains(sink.Snapshot, e =>
            e.Action == PlatformAdminAuditActions.DualControlDenied
            && e.ErrorCode == PlatformDualControlDeniedException.SelfApprovalCode
            && e.Actor == PlatformAdminAuditActors.ForOperator(OperatorAId));
        Assert.DoesNotContain(sink.Snapshot, e => e.Action == PlatformAdminAuditActions.DualControlApproved);
    }

    [Fact]
    public async Task ExpiredPendingRequestCannotBeApproved()
    {
        (PlatformOperatorMfaService mfa, string passwordA, string secretA, string passwordB, string secretB) =
            MakeMfaService();
        var sink = new InMemoryPlatformAdminAuditSink();
        var clock = new MutableClock(DateTimeOffset.UtcNow);
        (PlatformDualControlService dual, _) = await MakeDualControlAsync(mfa, sink, clock);
        PlatformOperatorSession sessionA = Login(mfa, "operator-a", passwordA, secretA);
        PlatformOperatorSession sessionB = Login(mfa, "operator-b", passwordB, secretB);
        Guid operationId = Guid.NewGuid();

        await dual.RequestSuspendAsync(OperatorAId, sessionA.Token, TenantA, operationId, "synthetic suspension");
        clock.Advance(TimeSpan.FromMinutes(31));

        PlatformDualControlDeniedException expired = await Assert.ThrowsAsync<PlatformDualControlDeniedException>(() =>
            dual.ApproveAndExecuteAsync(OperatorBId, sessionB.Token, TenantA, operationId, "too late"));
        Assert.Equal(PlatformDualControlDeniedException.ExpiredCode, expired.ReasonCode);

        PlatformDualControlRequestView after = await dual.GetStatusAsync(OperatorBId, sessionB.Token, operationId);
        Assert.Equal(PlatformDualControlStatus.Expired, after.Status);
        Assert.Contains(sink.Snapshot, e =>
            e.Action == PlatformAdminAuditActions.DualControlExpired
            && e.Outcome == PlatformAdminAuditOutcomes.Expired);
    }

    [Fact]
    public async Task RejectBySecondOperatorIsTerminalAndAudited()
    {
        (PlatformOperatorMfaService mfa, string passwordA, string secretA, string passwordB, string secretB) =
            MakeMfaService();
        var sink = new InMemoryPlatformAdminAuditSink();
        (PlatformDualControlService dual, _) = await MakeDualControlAsync(mfa, sink);
        PlatformOperatorSession sessionA = Login(mfa, "operator-a", passwordA, secretA);
        PlatformOperatorSession sessionB = Login(mfa, "operator-b", passwordB, secretB);
        Guid operationId = Guid.NewGuid();

        await dual.RequestSuspendAsync(OperatorAId, sessionA.Token, TenantA, operationId, "synthetic suspension");
        PlatformDualControlRequestView rejected = await dual.RejectAsync(
            OperatorBId, sessionB.Token, TenantA, operationId, "rejected by second operator");
        Assert.Equal(PlatformDualControlStatus.Rejected, rejected.Status);
        Assert.Contains(sink.Snapshot, e =>
            e.Action == PlatformAdminAuditActions.DualControlRejected
            && e.Actor == PlatformAdminAuditActors.ForOperator(OperatorBId));

        PlatformDualControlDeniedException notPending = await Assert.ThrowsAsync<PlatformDualControlDeniedException>(() =>
            dual.ApproveAndExecuteAsync(OperatorBId, sessionB.Token, TenantA, operationId, "approve after reject"));
        Assert.Equal(PlatformDualControlDeniedException.NotPendingCode, notPending.ReasonCode);
    }

    [Fact]
    public async Task SameOperationIdDifferentPayloadConflictsSamePayloadReplays()
    {
        (PlatformOperatorMfaService mfa, string passwordA, string secretA, _, _) = MakeMfaService();
        var sink = new InMemoryPlatformAdminAuditSink();
        (PlatformDualControlService dual, _) = await MakeDualControlAsync(mfa, sink);
        PlatformOperatorSession sessionA = Login(mfa, "operator-a", passwordA, secretA);
        Guid operationId = Guid.NewGuid();

        PlatformDualControlRequestView first = await dual.RequestRenewAsync(
            OperatorAId, sessionA.Token, TenantA, operationId,
            PeriodStart, PeriodEnd, GraceEnd, RetentionEnd, "synthetic renewal");
        PlatformDualControlRequestView replay = await dual.RequestRenewAsync(
            OperatorAId, sessionA.Token, TenantA, operationId,
            PeriodStart, PeriodEnd, GraceEnd, RetentionEnd, "synthetic renewal");
        Assert.Equal(first, replay);
        Assert.Equal(1, sink.Snapshot.Count(e => e.Action == PlatformAdminAuditActions.DualControlRequested));

        PlatformDualControlDeniedException conflict = await Assert.ThrowsAsync<PlatformDualControlDeniedException>(() =>
            dual.RequestRenewAsync(OperatorAId, sessionA.Token, TenantA, operationId,
                PeriodStart, PeriodEnd.AddYears(1), GraceEnd.AddYears(1), RetentionEnd.AddYears(1),
                "different payload"));
        Assert.Equal(PlatformDualControlDeniedException.PayloadConflictCode, conflict.ReasonCode);
        Assert.Contains(sink.Snapshot, e =>
            e.Action == PlatformAdminAuditActions.DualControlDenied
            && e.ErrorCode == PlatformDualControlDeniedException.PayloadConflictCode);
    }

    [Fact]
    public async Task SchoolActorAndPanelDenialsAreAudited()
    {
        (PlatformOperatorMfaService mfa, _, _, _, _) = MakeMfaService();
        var sink = new InMemoryPlatformAdminAuditSink();
        NpgsqlDataSource offline = await OfflineSourceAsync();
        var admin = new PlatformAdminService(new RegistrySubscriptionStore(offline));
        var panel = new PlatformPanelService(
            new RegistrySubscriptionStore(offline), admin, mfa, TimeProvider.System,
            panelEnabled: true, auditSink: sink);
        (PlatformDualControlService dual, _) = await MakeDualControlAsync(mfa, sink);

        // A school user's guid has no operator session anywhere.
        PlatformDualControlDeniedException renied = await Assert.ThrowsAsync<PlatformDualControlDeniedException>(() =>
            dual.RequestRenewAsync(UserId, "bogus-token", TenantA, Guid.NewGuid(),
                PeriodStart, PeriodEnd, GraceEnd, RetentionEnd, "school actor attempt"));
        Assert.Equal(PlatformDualControlDeniedException.NoSessionCode, renied.ReasonCode);

        await Assert.ThrowsAsync<PlatformPanelAccessDeniedException>(() =>
            panel.RenewAsync(UserId, "bogus-token", TenantA, Guid.NewGuid(),
                PeriodStart, PeriodEnd, GraceEnd, RetentionEnd, "school actor attempt"));
        Assert.Contains(sink.Snapshot, e =>
            e.Action == PlatformAdminAuditActions.SubscriptionRenew
            && e.Outcome == PlatformAdminAuditOutcomes.Denied);

        // Directeur cannot even open the gate conceptually (wave-8 pinned the
        // admin-service layer; here the panel/dual paths deny identically).
        ActorIdentityIsolated directeur = ActorIdentityIsolated.FromSchool(TenantA, UserId, SchoolRole.Directeur);
        Assert.False(PlatformSchoolIdentityGateIsolated.CanAccessPlatformAdministration(directeur));
    }

    // ------------------------------------------------------ HTTP endpoints

    private static async Task<WebApplication> StartAppAsync(
        PlatformOperatorMfaService mfa, IPlatformAdminAuditSink sink,
        bool authEnabled, bool panelEnabled, bool withDualControl)
    {
        NpgsqlDataSource offline = await OfflineSourceAsync();
        var store = new RegistrySubscriptionStore(offline);
        var admin = new PlatformAdminService(store);
        var panel = new PlatformPanelService(
            store, admin, mfa, TimeProvider.System, panelEnabled, auditSink: sink);
        PlatformDualControlService? dual = withDualControl
            ? new PlatformDualControlService(admin, mfa, store: null, sink, TimeProvider.System, panelEnabled)
            : null;

        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        WebApplication app = builder.Build();
        app.MapPlatformOperatorAuthEndpoints(mfa, new PlatformOperatorAuthOptions { Enabled = authEnabled }, sink);
        app.MapPlatformPanelEndpoints(panel, new PlatformPanelOptions { Enabled = panelEnabled }, mfa,
            operationalResolver: null, dualControl: dual);
        await app.StartAsync();
        return app;
    }

    private static HttpClient CreateClient(WebApplication app)
    {
        HttpClient client = app.GetTestClient();
        client.BaseAddress = new Uri("http://localhost");
        return client;
    }

    [Fact]
    public async Task AuthAndPanelEndpointsMapNothingWhenDisabledByDefault()
    {
        (PlatformOperatorMfaService mfa, _, _, _, _) = MakeMfaService(enabled: false);
        var sink = new InMemoryPlatformAdminAuditSink();
        await using WebApplication app = await StartAppAsync(mfa, sink, authEnabled: false, panelEnabled: false, withDualControl: false);
        using HttpClient http = CreateClient(app);

        using HttpResponseMessage login = await http.PostAsJsonAsync("/api/v1/platform/auth/login",
            new PlatformOperatorLoginRequest("operator-a", "whatever", "000000"));
        Assert.Equal(HttpStatusCode.NotFound, login.StatusCode);

        using HttpResponseMessage panel = await http.GetAsync($"/api/v1/platform/subscriptions/{TenantA}");
        Assert.Equal(HttpStatusCode.NotFound, panel.StatusCode);
    }

    [Fact]
    public async Task MfaLoginOverHttpWrongTotp401ValidTokenThenPendingAndSelfApprove403()
    {
        (PlatformOperatorMfaService mfa, string passwordA, string secretA, _, _) = MakeMfaService();
        var sink = new InMemoryPlatformAdminAuditSink();
        await using WebApplication app = await StartAppAsync(mfa, sink, authEnabled: true, panelEnabled: true, withDualControl: true);
        using HttpClient http = CreateClient(app);
        string code = TotpCode(secretA, DateTimeOffset.UtcNow);

        using HttpResponseMessage wrong = await http.PostAsJsonAsync("/api/v1/platform/auth/login",
            new PlatformOperatorLoginRequest("operator-a", passwordA, "000000"));
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        Assert.Contains(sink.Snapshot, e =>
            e.Action == PlatformAdminAuditActions.PlatformAuthLogin
            && e.Outcome == PlatformAdminAuditOutcomes.Denied
            && e.Actor == PlatformAdminAuditActors.Unauthenticated);

        using HttpResponseMessage login = await http.PostAsJsonAsync("/api/v1/platform/auth/login",
            new PlatformOperatorLoginRequest("operator-a", passwordA, code));
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        PlatformOperatorLoginResponse loginBody = (await login.Content.ReadFromJsonAsync<PlatformOperatorLoginResponse>())!;
        Assert.Equal(OperatorAId, loginBody.OperatorId);
        Assert.False(string.IsNullOrEmpty(loginBody.Token));
        Assert.Contains(sink.Snapshot, e =>
            e.Action == PlatformAdminAuditActions.PlatformAuthLogin
            && e.Outcome == PlatformAdminAuditOutcomes.Authenticated);

        http.DefaultRequestHeaders.Add(PlatformPanelOptions.SessionHeaderName, loginBody.Token);
        Guid operationId = Guid.NewGuid();
        var renewBody = new PlatformPanelContractRequest(operationId, PeriodStart, PeriodEnd, GraceEnd, RetentionEnd, "http synthetic renewal");

        using HttpResponseMessage created = await http.PostAsJsonAsync(
            $"/api/v1/platform/subscriptions/{TenantA}/renew", renewBody);
        Assert.Equal(HttpStatusCode.Accepted, created.StatusCode);
        PlatformPanelDualControlResponse pendingBody =
            (await created.Content.ReadFromJsonAsync<PlatformPanelDualControlResponse>())!;
        Assert.Equal("Pending", pendingBody.Status);
        Assert.Equal(operationId, pendingBody.OperationId);

        using HttpResponseMessage selfApprove = await http.PostAsJsonAsync(
            $"/api/v1/platform/subscriptions/{TenantA}/dual-control/{operationId}/approve",
            new PlatformPanelApprovalRequest("self approve over http"));
        Assert.Equal(HttpStatusCode.Forbidden, selfApprove.StatusCode);

        // A second client without the session header: permanently denied.
        using HttpClient bare = CreateClient(app);
        using HttpResponseMessage denied = await bare.PostAsJsonAsync(
            $"/api/v1/platform/subscriptions/{TenantB}/renew", renewBody);
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);

        using HttpResponseMessage logout = await http.PostAsync("/api/v1/platform/auth/logout", null);
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        Assert.Contains(sink.Snapshot, e =>
            e.Action == PlatformAdminAuditActions.PlatformAuthLogout
            && e.Outcome == PlatformAdminAuditOutcomes.LoggedOut);

        using HttpResponseMessage afterLogout = await http.PostAsJsonAsync(
            $"/api/v1/platform/subscriptions/{TenantA}/renew",
            renewBody with { OperationId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Unauthorized, afterLogout.StatusCode);
    }

    // --------------------------------------------------------- live SCRAM

    [MultiSchoolPostgreSqlFact]
    public async Task DualControlDistinctApproverExecutesOnceWithFullAuditTrailOnScram()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await ApplyMigrationAsync(db);
        Guid tenantId = await InsertTenantAsync(db.RegistryAdmin, "Active", "W9DC");
        (long RevisionBefore, long GenerationBefore) = await TenantCountersAsync(db.RegistryAdmin, tenantId);

        await using NpgsqlDataSource source = new NpgsqlDataSourceBuilder(db.RegistryAdmin).Build();
        var store = new RegistrySubscriptionStore(source);
        var admin = new PlatformAdminService(store);
        var auditSink = new RegistryPlatformAdminAuditSink(source);
        (PlatformOperatorMfaService mfa, string passwordA, string secretA, string passwordB, string secretB) =
            MakeMfaService();
        var dual = new PlatformDualControlService(admin, mfa, store: null, auditSink, TimeProvider.System, panelEnabled: true);
        PlatformOperatorSession sessionA = Login(mfa, "operator-a", passwordA, secretA);
        PlatformOperatorSession sessionB = Login(mfa, "operator-b", passwordB, secretB);

        // No session: denied, audited, nothing created.
        Guid deniedOperation = Guid.NewGuid();
        await Assert.ThrowsAsync<PlatformDualControlDeniedException>(() =>
            dual.RequestRenewAsync(OperatorAId, null, tenantId, deniedOperation,
                PeriodStart, PeriodEnd, GraceEnd, RetentionEnd, "no session"));
        Assert.Null(await store.GetAsync(tenantId));
        Assert.Equal(1, await AuditCountAsync(db.RegistryAdmin, tenantId, deniedOperation));

        Guid operationId = Guid.NewGuid();
        await dual.RequestRenewAsync(OperatorAId, sessionA.Token, tenantId, operationId,
            PeriodStart, PeriodEnd, GraceEnd, RetentionEnd, "synthetic wave9 renewal");

        // Requester alone cannot approve: denied, still no subscription.
        PlatformDualControlDeniedException self = await Assert.ThrowsAsync<PlatformDualControlDeniedException>(() =>
            dual.ApproveAndExecuteAsync(OperatorAId, sessionA.Token, tenantId, operationId, "self"));
        Assert.Equal(PlatformDualControlDeniedException.SelfApprovalCode, self.ReasonCode);
        Assert.Null(await store.GetAsync(tenantId));

        // Second operator approves: executes exactly once, actor = approver.
        PlatformSubscriptionMutationResult applied = await dual.ApproveAndExecuteAsync(
            OperatorBId, sessionB.Token, tenantId, operationId, "second operator approval");
        Assert.False(applied.AlreadyApplied);
        Assert.Equal(SubscriptionState.Active, applied.Subscription.StoredState);

        PlatformSubscriptionMutationResult replay = await dual.ApproveAndExecuteAsync(
            OperatorBId, sessionB.Token, tenantId, operationId, "second operator approval");
        Assert.Equal(applied.Subscription, replay.Subscription);
        Assert.Equal(1, await AuditCountByActionAsync(db.RegistryAdmin, tenantId, operationId, "subscription.renew", "Applied"));

        string auditText = await ScalarStringAsync(db.RegistryAdmin,
            "SELECT string_agg(action || '|' || actor || '|' || outcome || '|' || coalesce(error_code, ''), ';') FROM registry.audit_events WHERE tenant_id = @tenant_id AND operation_id = @operation_id",
            new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId },
            new NpgsqlParameter("operation_id", NpgsqlDbType.Uuid) { Value = operationId });
        Assert.Contains("platform.dualcontrol.requested|platform-operator:" + OperatorAId.ToString("D"), auditText);
        Assert.Contains("platform.dualcontrol.approved|platform-operator:" + OperatorBId.ToString("D"), auditText);
        Assert.Contains("platform.dualcontrol.executed|platform-operator:" + OperatorBId.ToString("D"), auditText);
        Assert.Contains("subscription.renew|platform-operator:" + OperatorBId.ToString("D"), auditText);
        Assert.Contains("DualControlSelfApproval", auditText);

        // Suspension likewise needs the second operator.
        Guid suspendOperation = Guid.NewGuid();
        await dual.RequestSuspendAsync(OperatorAId, sessionA.Token, tenantId, suspendOperation, "synthetic wave9 suspension");
        PlatformSubscriptionMutationResult suspended = await dual.ApproveAndExecuteAsync(
            OperatorBId, sessionB.Token, tenantId, suspendOperation, "second operator suspension approval");
        Assert.Equal(SubscriptionState.ReadOnly, suspended.Subscription.StoredState);

        (long revisionAfter, long generationAfter) = await TenantCountersAsync(db.RegistryAdmin, tenantId);
        Assert.Equal(RevisionBefore, revisionAfter);
        Assert.Equal(GenerationBefore, generationAfter);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task PanelViewAndDirectDenialAreAuditedOnScram()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await ApplyMigrationAsync(db);
        Guid tenantId = await InsertTenantAsync(db.RegistryAdmin, "Active", "W9PV");

        await using NpgsqlDataSource source = new NpgsqlDataSourceBuilder(db.RegistryAdmin).Build();
        var store = new RegistrySubscriptionStore(source);
        var admin = new PlatformAdminService(store);
        var auditSink = new RegistryPlatformAdminAuditSink(source);
        (PlatformOperatorMfaService mfa, string passwordA, string secretA, _, _) = MakeMfaService();
        var panel = new PlatformPanelService(store, admin, mfa, TimeProvider.System,
            panelEnabled: true, auditSink: auditSink);
        PlatformOperatorSession sessionA = Login(mfa, "operator-a", passwordA, secretA);

        PlatformPanelSubscriptionView view = await panel.GetSubscriptionViewAsync(
            OperatorAId, sessionA.Token, tenantId, TenantOperationalState.Active);
        Assert.Equal(tenantId, view.TenantId);
        Assert.Equal(1, await AuditCountByActionAsync(db.RegistryAdmin, tenantId, null, "subscription.view", "Viewed"));

        Guid deniedOperation = Guid.NewGuid();
        await Assert.ThrowsAsync<PlatformPanelAccessDeniedException>(() =>
            panel.RenewAsync(OperatorAId, "bogus-token", tenantId, deniedOperation,
                PeriodStart, PeriodEnd, GraceEnd, RetentionEnd, "bogus session renew"));
        Assert.Null(await store.GetAsync(tenantId));
        Assert.Equal(1, await AuditCountByActionAsync(db.RegistryAdmin, tenantId, deniedOperation, "subscription.renew", "Denied"));
    }

    // ------------------------------------------------------------ PG helpers

    [SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "Test-only migration application; the SQL text is the owned subscription-registry-migration.sql.txt file and values are parameterized.")]
    private static async Task ApplyMigrationAsync(MultiSchoolFixture db)
    {
        string sql = await ReadMigrationSqlAsync();
        await using var connection = new NpgsqlConnection(db.RegistryAdmin);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<string> ReadMigrationSqlAsync([CallerFilePath] string callerFilePath = "")
    {
        string? overridePath = Environment.GetEnvironmentVariable("PENCIL2_SUBSCRIPTION_MIGRATION_PATH");
        if (!string.IsNullOrWhiteSpace(overridePath))
        {
            return await File.ReadAllTextAsync(overridePath.Trim());
        }

        DirectoryInfo? directory = string.IsNullOrEmpty(callerFilePath)
            ? null
            : new DirectoryInfo(Path.GetDirectoryName(callerFilePath) ?? string.Empty);
        for (int depth = 0; depth < 16 && directory is not null; depth++)
        {
            string candidate = Path.Combine(
                directory.FullName,
                "dotnet", "src", "Pencil2.Server", "Tenancy", "Subscriptions",
                "subscription-registry-migration.sql.txt");
            if (File.Exists(candidate))
            {
                return await File.ReadAllTextAsync(candidate);
            }

            directory = directory.Parent;
        }

        throw new FileNotFoundException("Could not locate subscription-registry-migration.sql.txt from the test source directory.");
    }

    private static async Task<Guid> InsertTenantAsync(string connectionString, string status, string loginCodePrefix)
    {
        Guid tenantId = Guid.NewGuid();
        string suffix = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        await ExecuteAsync(
            connectionString,
            """
            INSERT INTO registry.tenants
                (tenant_id, login_code_normalized, tenant_kind, display_name, status,
                 cluster_id, database_name, credential_ref)
            VALUES (@tenant_id, @login_code, 'Trial', 'Synthetic wave9 school', @status,
                    @cluster_id, @database_name, 'vault://synthetic-wave9')
            """,
            new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId },
            new NpgsqlParameter("login_code", NpgsqlDbType.Text) { Value = loginCodePrefix + "-" + suffix },
            new NpgsqlParameter("status", NpgsqlDbType.Text) { Value = status },
            new NpgsqlParameter("cluster_id", NpgsqlDbType.Text) { Value = "w9-" + suffix.ToLowerInvariant() },
            new NpgsqlParameter("database_name", NpgsqlDbType.Text) { Value = "w9_school_" + suffix.ToLowerInvariant() });
        return tenantId;
    }

    private static async Task<(long Revision, long Generation)> TenantCountersAsync(string connectionString, Guid tenantId)
    {
        long revision = Convert.ToInt64(await ExecuteScalarAsync(
            connectionString,
            "SELECT revision FROM registry.tenants WHERE tenant_id = @tenant_id",
            new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId }), CultureInfo.InvariantCulture);
        long generation = Convert.ToInt64(await ExecuteScalarAsync(
            connectionString,
            "SELECT access_generation FROM registry.tenants WHERE tenant_id = @tenant_id",
            new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId }), CultureInfo.InvariantCulture);
        return (revision, generation);
    }

    private static async Task<long> AuditCountAsync(string connectionString, Guid tenantId, Guid operationId) =>
        Convert.ToInt64(await ExecuteScalarAsync(
            connectionString,
            "SELECT count(*) FROM registry.audit_events WHERE tenant_id = @tenant_id AND operation_id = @operation_id",
            new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId },
            new NpgsqlParameter("operation_id", NpgsqlDbType.Uuid) { Value = operationId }), CultureInfo.InvariantCulture);

    private static async Task<long> AuditCountByActionAsync(
        string connectionString, Guid tenantId, Guid? operationId, string action, string outcome)
    {
        string sql = operationId.HasValue
            ? "SELECT count(*) FROM registry.audit_events WHERE tenant_id = @tenant_id AND operation_id = @operation_id AND action = @action AND outcome = @outcome"
            : "SELECT count(*) FROM registry.audit_events WHERE tenant_id = @tenant_id AND action = @action AND outcome = @outcome";
        var parameters = new List<NpgsqlParameter>
        {
            new("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId },
            new("action", NpgsqlDbType.Text) { Value = action },
            new("outcome", NpgsqlDbType.Text) { Value = outcome },
        };
        if (operationId.HasValue)
        {
            parameters.Insert(1, new NpgsqlParameter("operation_id", NpgsqlDbType.Uuid) { Value = operationId.Value });
        }

        return Convert.ToInt64(await ExecuteScalarAsync(connectionString, sql, parameters.ToArray()), CultureInfo.InvariantCulture);
    }

    private static async Task<string> ScalarStringAsync(
        string connectionString, string sql, params NpgsqlParameter[] parameters) =>
        Assert.IsType<string>(await ExecuteScalarAsync(connectionString, sql, parameters));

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
            command.Parameters.Add(parameter);
        }

        await command.ExecuteNonQueryAsync();
    }

    [SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "Test-only helper; call sites pass fixed synthetic SQL and values go through parameters.")]
    private static async Task<object?> ExecuteScalarAsync(
        string connectionString, string sql, params NpgsqlParameter[] parameters)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (NpgsqlParameter parameter in parameters)
        {
            command.Parameters.Add(parameter);
        }

        return await command.ExecuteScalarAsync();
    }
}
