using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Pencil2.Server.DirectorLicensing;
using Pencil2.Server.Tests.MultiSchool;
using Xunit;

namespace Pencil2.Server.Tests.DirectorLicensing;

/// <summary>
/// Stage-04 owner-auth unit tests that need no database (acceptance
/// V05/V06/V26/V27 parts owned by this unit): endpoint routing exists and
/// fails closed with no session, password/TOTP verification matches an
/// independent oracle, decision-binding validation rejects tampered or
/// malformed inputs, and the CSRF/origin guard accepts only same-origin
/// unsafe requests. Live PostgreSQL behaviour (durable sessions, durable
/// anti-replay, atomic consumption, recovery) is covered by
/// DirectorLicenseOwnerAuthLivePostgreSqlTests. Synthetic data only.
/// </summary>
public sealed class DirectorLicenseOwnerAuthTests
{
    private static readonly DateTimeOffset FixedNow = new(2027, 1, 1, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task V05V06OwnerEndpointsMapAndFailClosedWithoutSession()
    {
        var clock = new FakeTimeProvider(FixedNow);
        await using NpgsqlDataSource unused = NpgsqlDataSource.Create(
            "Host=127.0.0.1;Port=5432;Database=synthetic_unused_owner_auth;Username=synthetic_app;Password=synthetic-test-password");
        var builder = CompositionTestHost.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton<TimeProvider>(clock);
        builder.Services.AddSingleton(new DirectorDatabase(unused, unused, unused, unused));
        var module = new OwnerAuthDirectorModule();
        module.Register(builder.Services, builder.Configuration);
        await using var app = builder.Build();
        module.Map(app);
        await app.StartAsync();
        using HttpClient client = app.GetTestServer().CreateClient();
        client.BaseAddress = new Uri("https://localhost");

        // Malformed/empty bodies are rejected before any database access.
        Assert.Equal(System.Net.HttpStatusCode.Unauthorized,
            await PostJsonAsync(client, "/api/v1/platform/owner/login", "{}"));
        Assert.Equal(System.Net.HttpStatusCode.Unauthorized,
            await PostJsonAsync(client, "/api/v1/platform/owner/recovery/start", "{}"));
        Assert.Equal(System.Net.HttpStatusCode.UnprocessableEntity,
            await PostJsonAsync(client, "/api/v1/platform/owner/recovery/complete", "{}"));

        // Every session-bound endpoint refuses a request with no owner cookie.
        using HttpResponseMessage meResponse = await client.GetAsync("/api/v1/platform/owner/me");
        Assert.Equal(System.Net.HttpStatusCode.Unauthorized, meResponse.StatusCode);
        Assert.Equal(System.Net.HttpStatusCode.Unauthorized,
            await PostJsonAsync(client, "/api/v1/platform/owner/logout", null));
        Assert.Equal(System.Net.HttpStatusCode.Unauthorized,
            await PostJsonAsync(
                client, "/api/v1/platform/decision-challenges",
                "{\"resource\":\"subscription-requests\"}"));
    }

    [Fact]
    public void V06PasswordHashRoundTripsAndRejectsWrongOrMalformedMaterial()
    {
        string material = OwnerAuthCrypto.HashPassword("synthetic-owner-password-1");

        Assert.True(OwnerAuthCrypto.VerifyPassword(material, "synthetic-owner-password-1"));
        Assert.False(OwnerAuthCrypto.VerifyPassword(material, "synthetic-owner-password-2"));
        Assert.False(OwnerAuthCrypto.VerifyPassword("not-a-stored-hash", "synthetic-owner-password-1"));
        Assert.False(OwnerAuthCrypto.VerifyPassword(null, "synthetic-owner-password-1"));
        Assert.False(OwnerAuthCrypto.VerifyPassword(material, null));
        Assert.False(OwnerAuthCrypto.VerifyPassword(material, string.Empty));
    }

    [Fact]
    public void V05V06TotpStepMatchesIndependentOracleInsideWindowOnly()
    {
        byte[] key = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20];
        long step = FixedNow.ToUnixTimeSeconds() / 30;
        string current = ComputeTotpCode(key, step);
        string previous = ComputeTotpCode(key, step - 1);
        string next = ComputeTotpCode(key, step + 1);

        Assert.Equal(step, OwnerAuthCrypto.FindTotpStep(key, current, FixedNow));
        Assert.Equal(step - 1, OwnerAuthCrypto.FindTotpStep(key, previous, FixedNow));
        Assert.Equal(step + 1, OwnerAuthCrypto.FindTotpStep(key, next, FixedNow));

        string outsideWindow = ComputeTotpCode(key, step + 2);
        Assert.Null(OwnerAuthCrypto.FindTotpStep(key, outsideWindow, FixedNow));
        Assert.Null(OwnerAuthCrypto.FindTotpStep(key, "12345", FixedNow));
        Assert.Null(OwnerAuthCrypto.FindTotpStep(key, "12345x", FixedNow));
        Assert.Null(OwnerAuthCrypto.FindTotpStep(key, null, FixedNow));
        Assert.Equal(key, OwnerAuthCrypto.TryDecodeTotpSecret(EncodeBase32(key)));
        Assert.Null(OwnerAuthCrypto.TryDecodeTotpSecret("not-base32-material-0000000000"));
    }

    [Fact]
    public void V06V27DecisionBindingBindsExactPayloadResourceAndAction()
    {
        const string payload = "{\"action\":\"approve\",\"months\":12}";
        const string tamperedPayload = "{\"action\":\"reject\",\"months\":12}";

        Assert.Equal(
            OwnerAuthDecisionBinding.PayloadHash(payload),
            OwnerAuthDecisionBinding.PayloadHash(payload));
        Assert.NotEqual(
            OwnerAuthDecisionBinding.PayloadHash(payload),
            OwnerAuthDecisionBinding.PayloadHash(tamperedPayload));

        Assert.True(OwnerAuthDecisionBinding.IsValidResource("subscription-requests"));
        Assert.True(OwnerAuthDecisionBinding.IsValidResource("school-requests"));
        Assert.False(OwnerAuthDecisionBinding.IsValidResource("Subscription-Requests"));
        Assert.False(OwnerAuthDecisionBinding.IsValidResource("../subscription-requests"));
        Assert.False(OwnerAuthDecisionBinding.IsValidResource(string.Empty));
        Assert.False(OwnerAuthDecisionBinding.IsValidResource(null));

        Assert.True(OwnerAuthDecisionBinding.IsValidAction("approve"));
        Assert.True(OwnerAuthDecisionBinding.IsValidAction("needs-info"));
        Assert.False(OwnerAuthDecisionBinding.IsValidAction("approve now"));
        Assert.False(OwnerAuthDecisionBinding.IsValidAction(""));
        Assert.False(OwnerAuthDecisionBinding.IsValidAction(null));

        Assert.True(OwnerAuthDecisionBinding.IsValidPayload(payload));
        Assert.True(OwnerAuthDecisionBinding.IsValidPayload("{}"));
        Assert.False(OwnerAuthDecisionBinding.IsValidPayload("not-json"));
        Assert.False(OwnerAuthDecisionBinding.IsValidPayload(string.Empty));
        Assert.False(OwnerAuthDecisionBinding.IsValidPayload(null));
    }

    [Fact]
    public void V27WebGuardRequiresSameOriginAndMatchingCsrfOnUnsafeMethodsOnly()
    {
        Assert.False(OwnerAuthWebGuard.IsUnsafeMethod("GET"));
        Assert.False(OwnerAuthWebGuard.IsUnsafeMethod("HEAD"));
        Assert.False(OwnerAuthWebGuard.IsUnsafeMethod("OPTIONS"));
        Assert.True(OwnerAuthWebGuard.IsUnsafeMethod("POST"));
        Assert.True(OwnerAuthWebGuard.IsUnsafeMethod("PUT"));
        Assert.True(OwnerAuthWebGuard.IsUnsafeMethod("DELETE"));

        string storedCsrfHash = OwnerAuthCrypto.Sha256Hex("synthetic-csrf-token");
        Assert.True(OwnerAuthWebGuard.CsrfMatches("synthetic-csrf-token", storedCsrfHash));
        Assert.False(OwnerAuthWebGuard.CsrfMatches("synthetic-other-token", storedCsrfHash));
        Assert.False(OwnerAuthWebGuard.CsrfMatches(null, storedCsrfHash));
        Assert.False(OwnerAuthWebGuard.CsrfMatches(string.Empty, storedCsrfHash));

        Assert.True(HasTrustedOrigin("https://localhost", null));
        Assert.True(HasTrustedOrigin(null, null));
        Assert.False(HasTrustedOrigin("https://evil.example", null));
        Assert.False(HasTrustedOrigin("https://localhost", "cross-site"));
        Assert.True(HasTrustedOrigin("https://localhost", "same-origin"));
    }

    [Fact]
    public void V26BackupCodeHashingIgnoresSeparatorsAndCaseOnly()
    {
        Assert.Equal(
            OwnerAuthCrypto.HashBackupCode("BACKUP-CODE-ALPHA-1"),
            OwnerAuthCrypto.HashBackupCode("backup code alpha1"));
        Assert.NotEqual(
            OwnerAuthCrypto.HashBackupCode("BACKUP-CODE-ALPHA-1"),
            OwnerAuthCrypto.HashBackupCode("BACKUP-CODE-ALPHA-2"));
    }

    private static bool HasTrustedOrigin(string? origin, string? fetchSite)
    {
        var context = new DefaultHttpContext();
        context.Request.Method = "POST";
        context.Request.Scheme = "https";
        context.Request.Host = new HostString("localhost");
        if (origin is not null)
        {
            context.Request.Headers.Origin = origin;
        }

        if (fetchSite is not null)
        {
            context.Request.Headers["Sec-Fetch-Site"] = fetchSite;
        }

        return OwnerAuthWebGuard.HasTrustedOrigin(context.Request);
    }

    private static async Task<System.Net.HttpStatusCode> PostJsonAsync(
        HttpClient client, string path, string? json)
    {
        using var content = json is null
            ? null
            : new StringContent(json, Encoding.UTF8, "application/json");
        using HttpResponseMessage response = await client.PostAsync(path, content);
        return response.StatusCode;
    }

    internal static string ComputeTotpCode(byte[] key, long step)
    {
        Span<byte> counter = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(counter, step);
        Span<byte> digest = stackalloc byte[20];
#pragma warning disable CA5350
        HMACSHA1.HashData(key, counter, digest);
#pragma warning restore CA5350
        int offset = digest[^1] & 0x0f;
        int value = (BinaryPrimitives.ReadInt32BigEndian(digest[offset..]) & int.MaxValue) % 1_000_000;
        return value.ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
    }

    internal static string EncodeBase32(byte[] key)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var builder = new StringBuilder();
        int buffer = 0;
        int bufferedBits = 0;
        foreach (byte b in key)
        {
            buffer = (buffer << 8) | b;
            bufferedBits += 8;
            while (bufferedBits >= 5)
            {
                bufferedBits -= 5;
                builder.Append(alphabet[(buffer >> bufferedBits) & 31]);
            }
        }

        if (bufferedBits > 0)
        {
            builder.Append(alphabet[(buffer << (5 - bufferedBits)) & 31]);
        }

        return builder.ToString();
    }

    internal sealed class FakeTimeProvider : TimeProvider
    {
        internal FakeTimeProvider(DateTimeOffset now) => Now = now;

        internal DateTimeOffset Now { get; set; }

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
