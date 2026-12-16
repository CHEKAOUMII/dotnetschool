using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Npgsql;
using NpgsqlTypes;
using Pencil2.Server.Tenancy.Subscriptions;
using Xunit;

namespace Pencil2.Server.Tests.MultiSchool;

/// <summary>
/// Wave-10 agent-4 tests: per-operator MFA provider binding for the
/// platform panel — an operator A's factor proof never verifies for
/// operator B, revoking one operator's factor rejects its verification
/// and session immediately without touching the other operator,
/// spent/expired TOTP codes are rejected, dual-control approval on a
/// provider-composed service requires a CURRENT and FRESH assertion
/// bound to the second (distinct) operator, and every event (login,
/// denial, revocation, approval) is audited without secrets. Synthetic
/// secrets are generated per test and injected through enrollment;
/// none is hardcoded, printed or audited. Live execution runs on the
/// disposable loopback PostgreSQL 19 fixture (SCRAM).
/// </summary>
public sealed class Wave10PlatformOperatorMfaTests(DisposableCluster cluster) : IClassFixture<DisposableCluster>
{
    private static readonly Guid TenantA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid OperatorAId = Guid.Parse("66666666-6666-6666-6666-666666666666");
    private static readonly Guid OperatorBId = Guid.Parse("77777777-7777-7777-7777-777777777777");

    private static readonly DateTimeOffset PeriodStart = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset PeriodEnd = new(2026, 6, 30, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset GraceEnd = new(2026, 7, 14, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset RetentionEnd = new(2026, 12, 31, 0, 0, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset ClockStart = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    // ------------------------------------------------------------ helpers

    private static string RandomPassword() =>
        Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();

    private static string RandomBase32Secret()
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        byte[] bytes = RandomNumberGenerator.GetBytes(20);
        char[] chars = new char[32];
        for (int i = 0; i < chars.Length; i++)
        {
            chars[i] = alphabet[bytes[i % bytes.Length] % alphabet.Length];
        }

        return new string(chars);
    }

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
        Justification = "Test-only RFC 6238 TOTP computation mirroring the production HMAC-SHA1 verifier; synthetic generated secrets only.")]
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

    private sealed class FakeClock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;

        public DateTimeOffset Now => _now;

        public override DateTimeOffset GetUtcNow() => _now;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => _now.Ticks;

        public void Advance(TimeSpan duration) => _now += duration;
    }

    private static (SyntheticPlatformOperatorMfaProvider Provider, FakeClock Clock,
        string PasswordA, string SecretA, string PasswordB, string SecretB)
        MakeProvider(bool enabled = true)
    {
        var clock = new FakeClock(ClockStart);
        string passwordA = RandomPassword();
        string passwordB = RandomPassword();
        string secretA = RandomBase32Secret();
        string secretB = RandomBase32Secret();
        var store = new InMemoryPlatformOperatorCredentialStore();
        var provider = new SyntheticPlatformOperatorMfaProvider(
            store, clock, new PlatformOperatorMfaOptions { Enabled = enabled });
        Assert.True(provider.TryEnrollOperator(new PlatformOperatorCredentialMaterial(
            OperatorAId, "operator-a", MakePasswordHash(passwordA), secretA, Enabled: true)));
        Assert.True(provider.TryEnrollOperator(new PlatformOperatorCredentialMaterial(
            OperatorBId, "operator-b", MakePasswordHash(passwordB), secretB, Enabled: true)));
        return (provider, clock, passwordA, secretA, passwordB, secretB);
    }

    private static PlatformOperatorSession Login(
        SyntheticPlatformOperatorMfaProvider provider, FakeClock clock,
        string username, string password, string secret)
    {
        PlatformOperatorSession? session =
            provider.MfaService.Authenticate(username, password, TotpCode(secret, clock.Now));
        Assert.NotNull(session);
        return session!;
    }

    [Fact]
    public void DirectorLicenseV20ExplicitLiveReaderCanOnlyAccessBeneficiarySummary()
    {
        var (provider, clock, password, secret, _, _) = MakeProvider();
        PlatformOperatorSession session = Login(provider, clock, "operator-a", password, secret);
        var config = new Microsoft.Extensions.Configuration.ConfigurationManager();
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
        Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions.AddSingleton<Microsoft.Extensions.Configuration.IConfiguration>(services, config);
        Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions.AddSingleton(services, provider.MfaService);
        using var sp = Microsoft.Extensions.DependencyInjection.ServiceCollectionContainerBuilderExtensions.BuildServiceProvider(services);
        var context = new Microsoft.AspNetCore.Http.DefaultHttpContext { RequestServices = sp };
        context.Request.Method = "GET";
        context.Request.Headers[PlatformPanelOptions.SessionHeaderName] = session.Token;
        const string summary = "/api/v1/platform/beneficiaries/summary";
        Guid? Resolve(string route) => Pencil2.Server.DirectorLicensing.DirectorLicenseHost.ResolveSummaryReader(context, route);
        Assert.Null(Resolve(summary));
        config["DirectorLicensing:SummaryReaders:0"] = session.OperatorId.ToString("D");
        Assert.Equal(session.OperatorId, Resolve(summary));
        Assert.Null(Resolve("/api/v1/platform/beneficiaries"));
        Assert.Null(Resolve("/api/v1/platform/beneficiaries/{tenantId:guid}"));
        Assert.Null(Resolve("/api/v1/platform/subscription-requests"));
        context.Request.Method = "POST";
        Assert.Null(Resolve(summary));
        context.Request.Method = "GET";
        provider.RevokeOperatorFactor(session.OperatorId);
        Assert.Null(Resolve(summary));
    }

    private static async Task<NpgsqlDataSource> OfflineSourceAsync() =>
        new NpgsqlDataSourceBuilder("Host=127.0.0.1;Port=1;Database=postgres;Username=postgres").Build();

    private static async Task<PlatformDualControlService> MakeOfflineDualAsync(
        SyntheticPlatformOperatorMfaProvider provider, FakeClock clock, IPlatformAdminAuditSink sink)
    {
        NpgsqlDataSource offline = await OfflineSourceAsync();
        var admin = new PlatformAdminService(new RegistrySubscriptionStore(offline));
        return provider.CreateDualControl(admin, provider.MfaService, sink, clock, panelEnabled: true);
    }

    private static string AuditText(IPlatformAdminAuditSink sink) =>
        sink is InMemoryPlatformAdminAuditSink memory
            ? string.Join("\n", memory.Snapshot.Select(e =>
                string.Join("|", e.Actor, e.Action, e.Reason, e.Outcome, e.ErrorCode ?? string.Empty)))
            : string.Empty;

    private static void AssertNoSecrets(IPlatformAdminAuditSink sink, params string[] secrets)
    {
        string text = AuditText(sink);
        foreach (string secret in secrets)
        {
            if (!string.IsNullOrEmpty(secret))
            {
                Assert.DoesNotContain(secret, text, StringComparison.Ordinal);
            }
        }
    }

    // ------------------------------------------------- provider isolation

    [Fact]
    public void OperatorAFactorProofDoesNotVerifyForOperatorBIdentity()
    {
        (SyntheticPlatformOperatorMfaProvider provider, FakeClock clock,
            string passwordA, string secretA, string passwordB, string secretB) = MakeProvider();

        string codeA = TotpCode(secretA, clock.Now);
        string codeB = TotpCode(secretB, clock.Now);

        // A's proof presented for B's identity: rejected, no assertion.
        Assert.False(provider.TryVerifyOperatorFactor(OperatorBId, codeA, out PlatformOperatorMfaAssertion? wrong));
        Assert.Null(wrong);
        // B's proof presented for A: rejected symmetrically.
        Assert.False(provider.TryVerifyOperatorFactor(OperatorAId, codeB, out _));

        // Each proof verifies only for its own operator (B's failed cross
        // attempts did not consume A's step).
        Assert.True(provider.TryVerifyOperatorFactor(OperatorBId, codeB, out PlatformOperatorMfaAssertion? assertionB));
        Assert.True(provider.TryVerifyOperatorFactor(OperatorAId, codeA, out PlatformOperatorMfaAssertion? assertionA));
        Assert.Equal(OperatorBId, assertionB!.OperatorId);
        Assert.Equal(OperatorAId, assertionA!.OperatorId);
        Assert.True(provider.IsAssertionCurrent(assertionA));
        Assert.True(PlatformAdminMfaBindingExtensions.IsFreshAssertion(
            assertionA, OperatorAId, clock.Now, PlatformDualControlService.DefaultAssertionMaxAge));
        Assert.False(PlatformAdminMfaBindingExtensions.IsFreshAssertion(
            assertionA, OperatorBId, clock.Now, PlatformDualControlService.DefaultAssertionMaxAge));

        // Sessions are likewise bound to exactly one operator.
        clock.Advance(TimeSpan.FromSeconds(31));
        PlatformOperatorSession sessionA = Login(provider, clock, "operator-a", passwordA, secretA);
        PlatformOperatorSession sessionB = Login(provider, clock, "operator-b", passwordB, secretB);
        Assert.False(provider.MfaService.IsAuthenticated(OperatorBId, sessionA.Token));
        Assert.False(provider.MfaService.IsAuthenticated(OperatorAId, sessionB.Token));
        Assert.True(provider.MfaService.IsAuthenticated(OperatorAId, sessionA.Token));
        Assert.True(provider.MfaService.IsAuthenticated(OperatorBId, sessionB.Token));
    }

    [Fact]
    public async Task RevokingOperatorFactorImmediatelyRejectsVerificationAndSessionOtherOperatorUnaffected()
    {
        (SyntheticPlatformOperatorMfaProvider provider, FakeClock clock,
            string passwordA, string secretA, string passwordB, string secretB) = MakeProvider();
        var sink = new InMemoryPlatformAdminAuditSink();

        PlatformOperatorSession sessionA = Login(provider, clock, "operator-a", passwordA, secretA);
        PlatformOperatorSession sessionB = Login(provider, clock, "operator-b", passwordB, secretB);

        clock.Advance(TimeSpan.FromSeconds(31));
        Assert.True(provider.TryVerifyOperatorFactor(
            OperatorBId, TotpCode(secretB, clock.Now), out PlatformOperatorMfaAssertion? assertionB));

        await provider.RevokeOperatorFactorAsync(
            provider.MfaService, sink, OperatorAId, OperatorBId, "synthetic factor revocation");

        // Immediate effect for B alone: assertion dead, session dead,
        // fresh proof and fresh login both rejected.
        Assert.True(provider.IsOperatorFactorRevoked(OperatorBId));
        Assert.False(provider.IsAssertionCurrent(assertionB));
        Assert.False(provider.MfaService.IsAuthenticated(OperatorBId, sessionB.Token));
        Assert.False(provider.MfaService.IsAuthenticatedFresh(
            OperatorBId, sessionB.Token, PlatformDualControlService.DefaultAssertionMaxAge));

        clock.Advance(TimeSpan.FromSeconds(31));
        Assert.False(provider.TryVerifyOperatorFactor(OperatorBId, TotpCode(secretB, clock.Now), out _));
        Assert.Null(provider.MfaService.Authenticate("operator-b", passwordB, TotpCode(secretB, clock.Now)));

        // A is completely unaffected.
        Assert.False(provider.IsOperatorFactorRevoked(OperatorAId));
        Assert.True(provider.MfaService.IsAuthenticated(OperatorAId, sessionA.Token));
        Assert.True(provider.TryVerifyOperatorFactor(OperatorAId, TotpCode(secretA, clock.Now), out _));

        // Revocation audited secret-free, naming revoker and revoked operator.
        Assert.Contains(sink.Snapshot, e =>
            e.Action == PlatformOperatorMfaAuditActions.FactorRevoked
            && e.Actor == PlatformAdminAuditActors.ForOperator(OperatorAId)
            && e.Outcome == PlatformAdminAuditOutcomes.Applied
            && e.Reason.Contains(OperatorBId.ToString("D"), StringComparison.Ordinal));
        AssertNoSecrets(sink, passwordA, passwordB, secretA, secretB, sessionA.Token, sessionB.Token);
    }

    [Fact]
    public void UsedAndExpiredTotpCodesAreRejected()
    {
        (SyntheticPlatformOperatorMfaProvider provider, FakeClock clock,
            string passwordA, string secretA, string passwordB, string secretB) = MakeProvider();

        string codeA = TotpCode(secretA, clock.Now);
        Assert.True(provider.TryVerifyOperatorFactor(OperatorAId, codeA, out _));
        // Same code again: replay rejected (shared monotonic step).
        Assert.False(provider.TryVerifyOperatorFactor(OperatorAId, codeA, out _));
        // Far-future code: outside the ±1 step window.
        Assert.False(provider.TryVerifyOperatorFactor(
            OperatorAId, TotpCode(secretA, clock.Now.AddMinutes(2)), out _));
        // Expired code for B (step-4): rejected; B's current code works.
        Assert.False(provider.TryVerifyOperatorFactor(
            OperatorBId, TotpCode(secretB, clock.Now.AddMinutes(-2)), out _));
        Assert.True(provider.TryVerifyOperatorFactor(OperatorBId, TotpCode(secretB, clock.Now), out _));

        // A code spent on LOGIN cannot be spent again as a factor proof:
        // login consumes the current step for A, the same code then fails
        // factor verification, and the next step's code succeeds.
        clock.Advance(TimeSpan.FromSeconds(31));
        string loginCode = TotpCode(secretA, clock.Now);
        PlatformOperatorSession? session =
            provider.MfaService.Authenticate("operator-a", passwordA, loginCode);
        Assert.NotNull(session);
        Assert.False(provider.TryVerifyOperatorFactor(OperatorAId, loginCode, out _));

        clock.Advance(TimeSpan.FromSeconds(31));
        Assert.True(provider.TryVerifyOperatorFactor(OperatorAId, TotpCode(secretA, clock.Now), out _));
    }

    // ------------------------------------------- dual-control freshness

    [Fact]
    public async Task DualControlApprovalRequiresCurrentFreshAssertionBoundToSecondOperator()
    {
        (SyntheticPlatformOperatorMfaProvider provider, FakeClock clock,
            string passwordA, string secretA, string passwordB, string secretB) = MakeProvider();
        var sink = new InMemoryPlatformAdminAuditSink();
        PlatformDualControlService dual = await MakeOfflineDualAsync(provider, clock, sink);

        PlatformOperatorSession sessionA = Login(provider, clock, "operator-a", passwordA, secretA);
        PlatformOperatorSession sessionB = Login(provider, clock, "operator-b", passwordB, secretB);
        Guid operationId = Guid.NewGuid();

        PlatformDualControlRequestView pending = await dual.RequestRenewAsync(
            OperatorAId, sessionA.Token, TenantA, operationId,
            PeriodStart, PeriodEnd, GraceEnd, RetentionEnd, "synthetic wave10 renewal");
        Assert.Equal(PlatformDualControlStatus.Pending, pending.Status);

        // (1) Provider-composed service, session only, no assertion: denied.
        PlatformDualControlDeniedException noAssertion =
            await Assert.ThrowsAsync<PlatformDualControlDeniedException>(() =>
                dual.ApproveAndExecuteAsync(OperatorBId, sessionB.Token, TenantA, operationId, "no assertion"));
        Assert.Equal(PlatformDualControlDeniedException.AssertionRequiredCode, noAssertion.ReasonCode);

        clock.Advance(TimeSpan.FromSeconds(31));
        Assert.True(provider.TryVerifyOperatorFactor(
            OperatorAId, TotpCode(secretA, clock.Now), out PlatformOperatorMfaAssertion? assertionA));

        // (2) Baton-passed assertion: A's assertion under B's identity: denied.
        PlatformDualControlDeniedException mismatch =
            await Assert.ThrowsAsync<PlatformDualControlDeniedException>(() =>
                dual.ApproveAndExecuteAsync(OperatorBId, sessionB.Token, assertionA, TenantA, operationId, "foreign assertion"));
        Assert.Equal(PlatformDualControlDeniedException.AssertionOperatorMismatchCode, mismatch.ReasonCode);

        // (3) Single operator: A approving A's own request with A's fresh assertion: denied (self-approval).
        PlatformDualControlDeniedException self =
            await Assert.ThrowsAsync<PlatformDualControlDeniedException>(() =>
                dual.ApproveAndExecuteAsync(OperatorAId, sessionA.Token, assertionA, TenantA, operationId, "self approval"));
        Assert.Equal(PlatformDualControlDeniedException.SelfApprovalCode, self.ReasonCode);

        // (4) Stale assertion: B verifies, clock moves past the proposed
        // 5-minute freshness bound (session still live): denied as stale.
        Assert.True(provider.TryVerifyOperatorFactor(
            OperatorBId, TotpCode(secretB, clock.Now), out PlatformOperatorMfaAssertion? assertionB));
        clock.Advance(TimeSpan.FromMinutes(6));
        Assert.True(provider.MfaService.IsAuthenticated(OperatorBId, sessionB.Token));
        PlatformDualControlDeniedException stale =
            await Assert.ThrowsAsync<PlatformDualControlDeniedException>(() =>
                dual.ApproveAndExecuteAsync(OperatorBId, sessionB.Token, assertionB, TenantA, operationId, "stale assertion"));
        Assert.Equal(PlatformDualControlDeniedException.AssertionStaleCode, stale.ReasonCode);

        // Nothing executed or consumed the request through any denial.
        PlatformDualControlRequestView after =
            await dual.GetStatusAsync(OperatorBId, sessionB.Token, operationId);
        Assert.Equal(PlatformDualControlStatus.Pending, after.Status);

        foreach (string code in new[]
        {
            PlatformDualControlDeniedException.AssertionRequiredCode,
            PlatformDualControlDeniedException.AssertionOperatorMismatchCode,
            PlatformDualControlDeniedException.SelfApprovalCode,
            PlatformDualControlDeniedException.AssertionStaleCode,
        })
        {
            Assert.Contains(sink.Snapshot, e =>
                e.Action == PlatformAdminAuditActions.DualControlDenied
                && e.Outcome == PlatformAdminAuditOutcomes.Denied
                && e.ErrorCode == code);
        }

        AssertNoSecrets(sink, passwordA, passwordB, secretA, secretB, sessionA.Token, sessionB.Token);
    }

    [Fact]
    public async Task DisabledOrAbsentProviderFailsClosed()
    {
        (SyntheticPlatformOperatorMfaProvider disabledProvider, FakeClock disabledClock,
            _, string disabledSecretA, _, _) = MakeProvider(enabled: false);
        var sink = new InMemoryPlatformAdminAuditSink();
        NpgsqlDataSource offline = await OfflineSourceAsync();
        var admin = new PlatformAdminService(new RegistrySubscriptionStore(offline));

        // Disabled provider: enrollment seam inert, verification fails, factory refuses.
        Assert.False(disabledProvider.Enabled);
        Assert.False(disabledProvider.TryVerifyOperatorFactor(
            OperatorAId, TotpCode(disabledSecretA, disabledClock.Now), out _));
        Assert.Throws<InvalidOperationException>(() => disabledProvider.CreateDualControl(
            admin, disabledProvider.MfaService, sink, disabledClock, panelEnabled: true));

        // Absent provider: factory refuses on null (no session-only fallback here).
        Assert.Throws<ArgumentNullException>(() => PlatformAdminMfaBindingExtensions.CreateDualControl(
            null!, admin, disabledProvider.MfaService, sink, disabledClock, panelEnabled: true));

        // Audited step-up through a disabled provider mints nothing.
        Assert.Null(await disabledProvider.VerifyFreshAssertionAsync(
            sink, OperatorAId, TotpCode(disabledSecretA, disabledClock.Now)));
        Assert.Contains(sink.Snapshot, e =>
            e.Action == PlatformOperatorMfaAuditActions.StepUpDenied
            && e.Outcome == PlatformAdminAuditOutcomes.Denied);

        // Direct composition with a disabled provider beside a live MFA
        // service: session passes, assertion gate denies as disabled.
        (SyntheticPlatformOperatorMfaProvider liveProvider, FakeClock liveClock,
            string passwordA, string secretA, _, _) = MakeProvider(enabled: true);
        var directDual = new PlatformDualControlService(
            admin, liveProvider.MfaService, store: null, sink, liveClock, panelEnabled: true,
            mfaProvider: disabledProvider);
        PlatformOperatorSession sessionA = Login(liveProvider, liveClock, "operator-a", passwordA, secretA);
        Guid operationId = Guid.NewGuid();
        await directDual.RequestSuspendAsync(OperatorAId, sessionA.Token, TenantA, operationId, "synthetic suspension");
        // Disabled-provider denial takes precedence over any assertion state.
        PlatformDualControlDeniedException denied =
            await Assert.ThrowsAsync<PlatformDualControlDeniedException>(() =>
                directDual.ApproveAndExecuteAsync(OperatorAId, sessionA.Token, assertion: null, TenantA, operationId, "disabled provider"));
        Assert.Equal(PlatformDualControlDeniedException.DisabledCode, denied.ReasonCode);
    }

    // ------------------------------------------------------- HTTP login

    [Fact]
    public async Task AuthEndpointDeniesRevokedOperatorAndMapsNothingWhenProviderDisabled()
    {
        (SyntheticPlatformOperatorMfaProvider provider, FakeClock clock,
            string passwordA, string secretA, _, _) = MakeProvider(enabled: true);
        var sink = new InMemoryPlatformAdminAuditSink();

        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        await using WebApplication app = builder.Build();
        app.MapPlatformOperatorAuthEndpoints(
            provider.MfaService, new PlatformOperatorAuthOptions { Enabled = true }, sink, provider);
        await app.StartAsync();
        using HttpClient http = app.GetTestClient();
        http.BaseAddress = new Uri("http://localhost");

        using HttpResponseMessage login = await http.PostAsJsonAsync("/api/v1/platform/auth/login",
            new PlatformOperatorLoginRequest("operator-a", passwordA, TotpCode(secretA, clock.Now)));
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        PlatformOperatorLoginResponse loginBody =
            (await login.Content.ReadFromJsonAsync<PlatformOperatorLoginResponse>())!;
        Assert.Equal(OperatorAId, loginBody.OperatorId);
        Assert.Contains(sink.Snapshot, e =>
            e.Action == PlatformAdminAuditActions.PlatformAuthLogin
            && e.Outcome == PlatformAdminAuditOutcomes.Authenticated
            && e.Actor == PlatformAdminAuditActors.ForOperator(OperatorAId));

        await provider.RevokeOperatorFactorAsync(
            provider.MfaService, sink, OperatorAId, OperatorAId, "synthetic http revocation");
        Assert.False(provider.MfaService.IsAuthenticated(OperatorAId, loginBody.Token));

        clock.Advance(TimeSpan.FromSeconds(31));
        using HttpResponseMessage revokedLogin = await http.PostAsJsonAsync("/api/v1/platform/auth/login",
            new PlatformOperatorLoginRequest("operator-a", passwordA, TotpCode(secretA, clock.Now)));
        Assert.Equal(HttpStatusCode.Unauthorized, revokedLogin.StatusCode);
        Assert.Contains(sink.Snapshot, e =>
            e.Action == PlatformAdminAuditActions.PlatformAuthLogin
            && e.Outcome == PlatformAdminAuditOutcomes.Denied);
        AssertNoSecrets(sink, passwordA, secretA, loginBody.Token);

        // Disabled provider beside enabled auth options: maps nothing (404).
        (SyntheticPlatformOperatorMfaProvider disabledProvider, _, _, _, _, _) = MakeProvider(enabled: false);
        WebApplicationBuilder builder2 = WebApplication.CreateBuilder();
        builder2.WebHost.UseTestServer();
        await using WebApplication app2 = builder2.Build();
        app2.MapPlatformOperatorAuthEndpoints(
            disabledProvider.MfaService, new PlatformOperatorAuthOptions { Enabled = true }, sink, disabledProvider);
        await app2.StartAsync();
        using HttpClient http2 = app2.GetTestClient();
        http2.BaseAddress = new Uri("http://localhost");
        using HttpResponseMessage notFound = await http2.PostAsJsonAsync("/api/v1/platform/auth/login",
            new PlatformOperatorLoginRequest("operator-a", "whatever", "000000"));
        Assert.Equal(HttpStatusCode.NotFound, notFound.StatusCode);
    }

    // --------------------------------------------------------- live SCRAM

    [MultiSchoolPostgreSqlFact]
    public async Task LiveRevokedApproverCannotApproveFreshSecondOperatorExecutesOnce()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await ApplyMigrationAsync(db);
        Guid tenantId = await InsertTenantAsync(db.RegistryAdmin, "Active", "W10MFA");

        await using NpgsqlDataSource source = new NpgsqlDataSourceBuilder(db.RegistryAdmin).Build();
        var store = new RegistrySubscriptionStore(source);
        var admin = new PlatformAdminService(store);
        var pgSink = new RegistryPlatformAdminAuditSink(source);

        (SyntheticPlatformOperatorMfaProvider provider, FakeClock clock,
            string passwordA, string secretA, string passwordB, string secretB) = MakeProvider();
        PlatformDualControlService dual =
            provider.CreateDualControl(admin, provider.MfaService, pgSink, clock, panelEnabled: true);

        PlatformOperatorSession sessionA = Login(provider, clock, "operator-a", passwordA, secretA);
        PlatformOperatorSession sessionB = Login(provider, clock, "operator-b", passwordB, secretB);

        Guid operationId = Guid.NewGuid();
        await dual.RequestRenewAsync(OperatorAId, sessionA.Token, tenantId, operationId,
            PeriodStart, PeriodEnd, GraceEnd, RetentionEnd, "synthetic wave10 renewal");
        Assert.Null(await store.GetAsync(tenantId));

        // Revoke the approver's factor: session dies instantly, a fresh
        // factor proof is rejected, execution never happens.
        await provider.RevokeOperatorFactorAsync(
            provider.MfaService, pgSink, OperatorAId, OperatorBId, "synthetic live revocation");
        Assert.False(provider.MfaService.IsAuthenticated(OperatorBId, sessionB.Token));

        clock.Advance(TimeSpan.FromSeconds(31));
        string revokedCode = TotpCode(secretB, clock.Now);
        PlatformDualControlDeniedException revoked =
            await Assert.ThrowsAsync<PlatformDualControlDeniedException>(() =>
                dual.ApproveWithFreshFactorAsync(provider, pgSink, OperatorBId, sessionB.Token,
                    revokedCode, tenantId, operationId, "revoked approver attempt"));
        Assert.Equal(PlatformDualControlDeniedException.AssertionVerificationFailedCode, revoked.ReasonCode);
        Assert.Null(await store.GetAsync(tenantId));
        Assert.Equal(PlatformDualControlStatus.Pending,
            (await dual.GetStatusAsync(OperatorAId, sessionA.Token, operationId)).Status);

        // Synthetic-seam re-enrollment (new generation) restores B only.
        await provider.EnrollOperatorAsync(pgSink, OperatorAId, new PlatformOperatorCredentialMaterial(
            OperatorBId, "operator-b", MakePasswordHash(passwordB), secretB, Enabled: true));
        Assert.False(provider.IsOperatorFactorRevoked(OperatorBId));

        clock.Advance(TimeSpan.FromSeconds(31));
        PlatformOperatorSession sessionB2 = Login(provider, clock, "operator-b", passwordB, secretB);

        clock.Advance(TimeSpan.FromSeconds(31));
        string stepUpCode = TotpCode(secretB, clock.Now);
        PlatformSubscriptionMutationResult applied =
            await dual.ApproveWithFreshFactorAsync(provider, pgSink, OperatorBId, sessionB2.Token,
                stepUpCode, tenantId, operationId, "second operator fresh approval");
        Assert.False(applied.AlreadyApplied);
        Assert.Equal(SubscriptionState.Active, applied.Subscription.StoredState);

        // Replay with another fresh proof returns the stored result, no second effect.
        clock.Advance(TimeSpan.FromSeconds(31));
        PlatformSubscriptionMutationResult replay =
            await dual.ApproveWithFreshFactorAsync(provider, pgSink, OperatorBId, sessionB2.Token,
                TotpCode(secretB, clock.Now), tenantId, operationId, "second operator fresh approval");
        Assert.Equal(applied.Subscription, replay.Subscription);
        Assert.Equal(1, await AuditCountByActionAsync(
            db.RegistryAdmin, tenantId, operationId, "subscription.renew", "Applied"));

        // Durable audit trail: request/approve/execute chain + atomic renew row.
        string auditText = await ScalarStringAsync(db.RegistryAdmin,
            "SELECT string_agg(action || '|' || actor || '|' || outcome || '|' || coalesce(error_code, ''), ';') FROM registry.audit_events WHERE tenant_id = @tenant_id AND operation_id = @operation_id",
            new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId },
            new NpgsqlParameter("operation_id", NpgsqlDbType.Uuid) { Value = operationId });
        Assert.Contains("platform.dualcontrol.requested|platform-operator:" + OperatorAId.ToString("D"), auditText);
        Assert.Contains("platform.dualcontrol.approved|platform-operator:" + OperatorBId.ToString("D"), auditText);
        Assert.Contains("platform.dualcontrol.executed|platform-operator:" + OperatorBId.ToString("D"), auditText);
        Assert.Contains("subscription.renew|platform-operator:" + OperatorBId.ToString("D"), auditText);

        // Tenant-less provider events (revocation, enrollment, step-up) audited too.
        Assert.Equal(1, await AuditCountByActionAsync(
            db.RegistryAdmin, Guid.Empty, null, PlatformOperatorMfaAuditActions.FactorRevoked, "Applied"));
        Assert.Equal(1, await AuditCountByActionAsync(
            db.RegistryAdmin, Guid.Empty, null, PlatformOperatorMfaAuditActions.FactorEnrolled, "Applied"));
        Assert.Equal(1, await AuditCountByActionAsync(
            db.RegistryAdmin, Guid.Empty, null, PlatformOperatorMfaAuditActions.StepUpDenied, "Denied"));
        Assert.True(await AuditCountByActionAsync(
            db.RegistryAdmin, Guid.Empty, null, PlatformOperatorMfaAuditActions.StepUpVerified, "Authenticated") >= 2);

        // No secret material anywhere in the provider/tenant audit rows.
        string secretScan = await ScalarStringAsync(db.RegistryAdmin,
            "SELECT string_agg(action || '|' || actor || '|' || reason || '|' || outcome || '|' || coalesce(error_code, ''), ';') FROM registry.audit_events WHERE tenant_id = @tenant_id OR tenant_id = @empty",
            new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId },
            new NpgsqlParameter("empty", NpgsqlDbType.Uuid) { Value = Guid.Empty });
        foreach (string secret in new[] { passwordA, passwordB, secretA, secretB, revokedCode, stepUpCode, sessionA.Token, sessionB.Token, sessionB2.Token })
        {
            Assert.DoesNotContain(secret, secretScan, StringComparison.Ordinal);
        }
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

    private static async Task<string> ReadMigrationSqlAsync()
    {
        string? overridePath = Environment.GetEnvironmentVariable("PENCIL2_SUBSCRIPTION_MIGRATION_PATH");
        if (!string.IsNullOrWhiteSpace(overridePath))
        {
            return await File.ReadAllTextAsync(overridePath.Trim());
        }

        DirectoryInfo? directory = new(AppContext.BaseDirectory);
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

        throw new FileNotFoundException("Could not locate subscription-registry-migration.sql.txt from the test output directory.");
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
            VALUES (@tenant_id, @login_code, 'Trial', 'Synthetic wave10 school', @status,
                    @cluster_id, @database_name, 'vault://synthetic-wave10')
            """,
            new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId },
            new NpgsqlParameter("login_code", NpgsqlDbType.Text) { Value = loginCodePrefix + "-" + suffix },
            new NpgsqlParameter("status", NpgsqlDbType.Text) { Value = status },
            new NpgsqlParameter("cluster_id", NpgsqlDbType.Text) { Value = "w10-" + suffix.ToLowerInvariant() },
            new NpgsqlParameter("database_name", NpgsqlDbType.Text) { Value = "w10_school_" + suffix.ToLowerInvariant() });
        return tenantId;
    }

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
