// Wave-11 track 3 DRAFT regression tests. NOT RUN by the wave-11 reviewer:
// wave 10 was still editing the shared tree, so no build and no lab were run
// (concurrency constraint). Coordinator: place this file, build, then run.
//
// Test intent map (see security-review-ar.md in this folder):
//   * S6MissingVersionOnExemptLoginRoute...        RED today by design (F-5):
//     single-school ServerContextMiddleware lets a request with NO version
//     header reach next() on exempt routes. Merge together with the S6 fix
//     (move the missing-version floor before the exempt return), or keep
//     this test out of the required CI list until that patch lands.
//   * S6OutdatedVersionOnExemptLoginRouteIs426...  GREEN today (control pin):
//     a present-but-old version is already rejected with 426 before exempt.
//   * MfaRevocation...Characterization...          GREEN today as a
//     characterization of F-3 (revocation lives only in process memory).
//     When durable operator state lands this test MUST be updated: the
//     "new instance authenticates again" assertion is the gap, not a goal.
//   * MfaRevocation...DesiredDurable...            Skip until a durable
//     IPlatformOperatorCredentialStore/state seam exists; un-skip together
//     with that change (it fails against today's in-memory service).

using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Pencil2.Contracts;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Reliability;
using Pencil2.Server.Security;
using Pencil2.Server.Tenancy.Subscriptions;
using Xunit;

namespace Pencil2.Server.Tests.MultiSchool;

/// <summary>
/// Wave-11 track 3 drafts (S6 + MFA revocation durability). Pure unit tests:
/// no PostgreSQL lab needed. See the file header for RED/GREEN intent.
/// </summary>
public sealed class Wave11SecurityRegressionDraftTests
{
    // ------------------------------------------------------------------ S6

    [Fact]
    public async Task S6MissingVersionOnExemptLoginRouteMustNotReachNext()
    {
        // Desired after the S6 fix: 426 APP_VERSION_REQUIRED, next not called.
        // RED today: the exempt branch returns before the missing-version
        // floor, so next() runs and the status stays 200.
        (ServerContextMiddleware middleware, Func<bool> nextCalled) = MakeMiddleware();
        var context = new DefaultHttpContext();
        context.Request.Path = "/api/v1/auth/login";
        context.Request.Method = HttpMethod.Post.Method;
        // Deliberately no Pencil2HttpHeaders.AppVersion header.

        await middleware.InvokeAsync(
            context,
            new StubSessionStore(),
            new ThrowingDbContextFactory(),
            new ServerRequestContextAccessor(),
            new AmbientCurrentUser(),
            new StubConfigVersionService(),
            Options.Create(new ServerOptions { MinClientVersion = "0.2.0" }));

        Assert.Equal(StatusCodes.Status426UpgradeRequired, context.Response.StatusCode);
        Assert.False(nextCalled());
    }

    [Fact]
    public async Task S6OutdatedVersionOnExemptLoginRouteIs426BeforeExempt()
    {
        // Control pin (green today): a present-but-outdated version is
        // rejected before the exempt branch is reached.
        (ServerContextMiddleware middleware, Func<bool> nextCalled) = MakeMiddleware();
        var context = new DefaultHttpContext();
        context.Request.Path = "/api/v1/auth/login";
        context.Request.Method = HttpMethod.Post.Method;
        context.Request.Headers[Pencil2HttpHeaders.AppVersion] = "0.1.0";

        await middleware.InvokeAsync(
            context,
            new StubSessionStore(),
            new ThrowingDbContextFactory(),
            new ServerRequestContextAccessor(),
            new AmbientCurrentUser(),
            new StubConfigVersionService(),
            Options.Create(new ServerOptions { MinClientVersion = "0.2.0" }));

        Assert.Equal(StatusCodes.Status426UpgradeRequired, context.Response.StatusCode);
        Assert.False(nextCalled());
    }

    private static (ServerContextMiddleware Middleware, Func<bool> NextCalled) MakeMiddleware()
    {
        bool called = false;
        var middleware = new ServerContextMiddleware(_ =>
        {
            called = true;
            return Task.CompletedTask;
        });
        return (middleware, () => called);
    }

    private sealed class StubSessionStore : IOpaqueSessionStore
    {
        public Task<(string RawToken, OpaqueSessionRecord Session)> CreateAsync(
            long userId, string userName, string? email, string role,
            IReadOnlyList<string> allowedCycles, CancellationToken ct = default) =>
            throw new NotSupportedException("exempt-route tests never create sessions");

        public Task<OpaqueSessionRecord?> ValidateAndTouchAsync(string rawToken, CancellationToken ct = default) =>
            Task.FromResult<OpaqueSessionRecord?>(null);

        public Task<OpaqueSessionRecord?> ValidateWithoutTouchAsync(string rawToken, CancellationToken ct = default) =>
            Task.FromResult<OpaqueSessionRecord?>(null);

        public Task RevokeAsync(string rawToken, CancellationToken ct = default) => Task.CompletedTask;

        public Task RevokeAllForUserAsync(long userId, CancellationToken ct = default) => Task.CompletedTask;

        public Task<(string RawToken, OpaqueSessionRecord Session)> ReplaceAllAsync(
            long userId, string userName, string? email, string role,
            IReadOnlyList<string> allowedCycles, CancellationToken ct = default) =>
            throw new NotSupportedException("exempt-route tests never replace sessions");
    }

    private sealed class ThrowingDbContextFactory : IDbContextFactory<Pencil2DbContext>
    {
        public Pencil2DbContext CreateDbContext() =>
            throw new NotSupportedException("exempt-route tests never open the school context");

        public Task<Pencil2DbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("exempt-route tests never open the school context");
    }

    private sealed class StubConfigVersionService : IConfigVersionService
    {
        public long CurrentVersion => 1;

        public long Bump() => 2;
    }

    // ------------------------------------------------------------- MFA (F-3)

    private static readonly Guid OperatorId =
        Guid.Parse("33333333-3333-3333-3333-333333333333");

    private static readonly DateTimeOffset ClockStart = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void MfaRevocationCharacterizationResurrectionAfterNewServiceInstance()
    {
        // Characterization of the CURRENT in-memory behavior (F-3). Green
        // today; must be rewritten when durable revocation lands, because
        // the final assertion documents the gap, not desired behavior.
        var clock = new FakeClock(ClockStart);
        string password = RandomPassword();
        string secret = RandomBase32Secret();
        var store = new InMemoryPlatformOperatorCredentialStore();
        store.Add(new PlatformOperatorCredentialMaterial(
            OperatorId, "operator-wave11", MakePasswordHash(password), secret, Enabled: true));

        var first = new PlatformOperatorMfaService(
            store, clock, new PlatformOperatorMfaOptions { Enabled = true });
        Assert.NotNull(first.Authenticate("operator-wave11", password, TotpCode(secret, clock.Now)));

        first.RevokeOperatorFactor(OperatorId);
        clock.Advance(TimeSpan.FromSeconds(31));
        Assert.Null(first.Authenticate("operator-wave11", password, TotpCode(secret, clock.Now)));

        // A fresh service instance over the same store has forgotten the
        // revocation: the operator authenticates again. This is the gap.
        var restarted = new PlatformOperatorMfaService(
            store, clock, new PlatformOperatorMfaOptions { Enabled = true });
        clock.Advance(TimeSpan.FromSeconds(31));
        Assert.NotNull(restarted.Authenticate("operator-wave11", password, TotpCode(secret, clock.Now)));
    }

    [Fact(Skip = "Requires durable operator factor state (D08/coordinator store); un-skip with that change. Fails against today's in-memory service.")]
    public void MfaRevocationDesiredDurableAcrossServiceInstances()
    {
        // Desired contract after the durable-store change: revocation
        // survives a new service instance over the same durable store.
        var clock = new FakeClock(ClockStart);
        string password = RandomPassword();
        string secret = RandomBase32Secret();
        var store = new InMemoryPlatformOperatorCredentialStore();
        store.Add(new PlatformOperatorCredentialMaterial(
            OperatorId, "operator-wave11", MakePasswordHash(password), secret, Enabled: true));

        var first = new PlatformOperatorMfaService(
            store, clock, new PlatformOperatorMfaOptions { Enabled = true });
        Assert.NotNull(first.Authenticate("operator-wave11", password, TotpCode(secret, clock.Now)));

        first.RevokeOperatorFactor(OperatorId);

        var restarted = new PlatformOperatorMfaService(
            store, clock, new PlatformOperatorMfaOptions { Enabled = true });
        clock.Advance(TimeSpan.FromSeconds(31));
        Assert.Null(restarted.Authenticate("operator-wave11", password, TotpCode(secret, clock.Now)));
        Assert.False(restarted.TryVerifyTotpFactor(OperatorId, TotpCode(secret, clock.Now), out _));
    }

    // --------------------------------------------------------------- helpers
    // Mirrors Wave10PlatformOperatorMfaTests helpers (synthetic secrets only,
    // generated per test; nothing hardcoded).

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
            if (value < 0)
            {
                throw new ArgumentException("test secret must be uppercase base32", nameof(base32Secret));
            }

            buffer = (buffer << 5) | value;
            bufferedBits += 5;
            if (bufferedBits >= 8)
            {
                key[output++] = (byte)(buffer >> bufferedBits);
                bufferedBits -= 8;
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
}
