using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Extensions.Primitives;

namespace Pencil2.Server.Monitoring;

internal sealed class MonitoringAuthState : IDisposable
{
    internal static readonly TimeSpan SessionLifetime = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan AttemptWindow = TimeSpan.FromMinutes(1);
    private const int AttemptLimit = 5;

    private readonly object gate = new();
    private readonly TimeProvider clock;
    private readonly IConfigurationSection section;
    private readonly IDisposable reloadSubscription;
    private readonly Queue<long> attempts = new(AttemptLimit);
    private (string? Enabled, string? Username, string? PasswordHash, string? TotpSecret) settings;
    private MonitoringCredential? credential;
    private string? sessionToken;
    private long sessionIssuedAt;
    private long lastAcceptedTotpStep = -1;

    public MonitoringAuthState(IConfiguration configuration, TimeProvider clock)
    {
        this.clock = clock;
        section = configuration.GetSection("MonitoringAuth");
        reloadSubscription = ChangeToken.OnChange(section.GetReloadToken, () =>
        {
            lock (gate)
            {
                RefreshConfiguration();
            }
        });
    }

    public (string? Token, int? RetryAfterSeconds) Login(string? username, string? password, string? code)
    {
        MonitoringCredential authentication;
        lock (gate)
        {
            RefreshConfiguration();
            if (credential is null)
            {
                return (null, null);
            }

            long now = clock.GetTimestamp();
            while (attempts.TryPeek(out long attempt) && clock.GetElapsedTime(attempt, now) >= AttemptWindow)
            {
                attempts.Dequeue();
            }

            if (attempts.Count == AttemptLimit)
            {
                var remaining = AttemptWindow - clock.GetElapsedTime(attempts.Peek(), now);
                return (null, (int)Math.Ceiling(remaining.TotalSeconds));
            }

            attempts.Enqueue(now);
            authentication = credential;
        }

        if (!authentication.VerifyPassword(username, password))
        {
            return (null, null);
        }

        lock (gate)
        {
            RefreshConfiguration();
            if (!ReferenceEquals(credential, authentication) ||
                authentication.FindTotpStep(code, clock.GetUtcNow()) is not long step ||
                step <= lastAcceptedTotpStep)
            {
                return (null, null);
            }

            lastAcceptedTotpStep = step;
            sessionToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            sessionIssuedAt = clock.GetTimestamp();
            return (sessionToken, null);
        }
    }

    public bool IsAuthorized(string? token)
    {
        lock (gate)
        {
            RefreshConfiguration();
            if (sessionToken is not null && clock.GetElapsedTime(sessionIssuedAt) >= SessionLifetime)
            {
                sessionToken = null;
            }

            return MatchesSession(token);
        }
    }

    public void Revoke(string? token)
    {
        lock (gate)
        {
            RefreshConfiguration();
            if (MatchesSession(token))
            {
                sessionToken = null;
            }
        }
    }

    private bool MatchesSession(string? token) =>
        sessionToken is not null && token?.Length == sessionToken.Length &&
        CryptographicOperations.FixedTimeEquals(
            MemoryMarshal.AsBytes(token.AsSpan()), MemoryMarshal.AsBytes(sessionToken.AsSpan()));

    private void RefreshConfiguration()
    {
        var current = (section["Enabled"], section["Username"], section["PasswordHash"], section["TotpSecret"]);
        if (settings == current)
        {
            return;
        }

        settings = current;
        sessionToken = null;
        credential = bool.TryParse(settings.Enabled, out bool enabled) && enabled
            ? MonitoringCredential.Create(settings.Username, settings.PasswordHash, settings.TotpSecret)
            : null;
    }

    public void Dispose() => reloadSubscription.Dispose();
}
