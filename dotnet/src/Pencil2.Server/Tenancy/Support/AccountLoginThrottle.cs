// Wave-8 track 1 (security S8, mitigation model): the current per-account
// login bucket (TenantLoginLimits, coordinator-owned) is consumed on EVERY
// attempt before credential verification, so a distributed attacker who
// knows a school code and a common user name can keep the bucket exhausted
// and lock out the legitimate Directeur indefinitely. This component models
// the alternative the wave-7 report recorded for the D08 owner without
// changing any live policy:
//   * failures are counted per (tenant, account, SOURCE) — an attacker's
//     failures throttle only the attacker's own source, never the
//     legitimate user's source;
//   * repeated failures from one source earn a growing DELAY (the caller
//     waits, then proceeds), never a hard deny derived from unauthenticated
//     input alone; brute-force resistance stays with the per-source guard,
//     the school bucket and the stored lockout policy upstream;
//   * a per-(tenant, account) failure counter raises an operator ALERT flag
//     but does not deny the legitimate source either;
//   * a success clears that source's counter.
// Nothing here is registered or called by this track. If the coordinator
// adopts it, the AuthEndpoints login filter records the outcome after
// verification and applies the returned delay before answering; exact patch
// text is in the wave-8 agent-1 report. All thresholds are proposed
// parameters pending D08 — no value below is an approved policy.
namespace Pencil2.Server.Tenancy.Support;

/// <summary>Proposed throttle parameters (pending D08).</summary>
public sealed class AccountLoginThrottleOptions
{
    /// <summary>Free failures per source+account before delays start (proposed).</summary>
    public int FailuresBeforeDelay { get; set; } = 3;

    /// <summary>Fixed counting window (proposed).</summary>
    public TimeSpan Window { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>Delay cap (proposed).</summary>
    public TimeSpan MaxDelay { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Account-global failures in one window that raise the alert flag (proposed).</summary>
    public int AccountGlobalAlertThreshold { get; set; } = 20;
}

/// <summary>One throttle evaluation. <see cref="Allowed"/> is false only for a malformed attempt context.</summary>
public sealed record AccountLoginThrottleDecision(bool Allowed, TimeSpan Delay, bool AccountAlert);

/// <summary>
/// Thread-safe in-memory failure throttle. State is per-process and
/// per-instance (like the existing login limiter); it holds no school data,
/// only counters keyed by tenant/account/source, and it never echoes them.
/// </summary>
public sealed class AccountLoginThrottle(AccountLoginThrottleOptions? options = null)
{
    private sealed class Counter
    {
        internal required DateTimeOffset WindowStartUtc { get; set; }
        internal required int Failures { get; set; }
    }

    private readonly AccountLoginThrottleOptions _options = options ?? new AccountLoginThrottleOptions();
    private readonly object _gate = new();
    private readonly Dictionary<(Guid Tenant, string Account, string Source), Counter> _bySource = [];
    private readonly Dictionary<(Guid Tenant, string Account), Counter> _byAccount = [];

    /// <summary>
    /// Evaluates one login attempt context WITHOUT consuming anything: the
    /// decision reflects failures recorded so far from this source (delay)
    /// and for this account overall (alert). Recording happens only in
    /// <see cref="RecordFailure"/>/<see cref="RecordSuccess"/> after the
    /// credential outcome is known, so a correct password never consumes
    /// budget and an attack never spends the legitimate source's share.
    /// </summary>
    public AccountLoginThrottleDecision Evaluate(Guid tenantId, string? account, string? sourceKey, DateTimeOffset nowUtc)
    {
        string normalizedAccount = NormalizeAccount(account);
        string source = sourceKey?.Trim() ?? string.Empty;
        if (tenantId == Guid.Empty || normalizedAccount.Length == 0 || source.Length == 0)
        {
            return new AccountLoginThrottleDecision(Allowed: false, TimeSpan.Zero, AccountAlert: false);
        }

        DateTimeOffset now = nowUtc.ToUniversalTime();
        lock (_gate)
        {
            int sourceFailures = CountInWindow(_bySource, (tenantId, normalizedAccount, source), now);
            int accountFailures = CountInWindow(_byAccount, (tenantId, normalizedAccount), now);
            return new AccountLoginThrottleDecision(
                Allowed: true,
                DelayFor(sourceFailures),
                AccountAlert: accountFailures >= Math.Max(1, _options.AccountGlobalAlertThreshold));
        }
    }

    /// <summary>Records one failed verification for this (tenant, account, source).</summary>
    public void RecordFailure(Guid tenantId, string? account, string? sourceKey, DateTimeOffset nowUtc)
    {
        string normalizedAccount = NormalizeAccount(account);
        string source = sourceKey?.Trim() ?? string.Empty;
        if (tenantId == Guid.Empty || normalizedAccount.Length == 0 || source.Length == 0)
        {
            return;
        }

        DateTimeOffset now = nowUtc.ToUniversalTime();
        lock (_gate)
        {
            Increment(_bySource, (tenantId, normalizedAccount, source), now);
            Increment(_byAccount, (tenantId, normalizedAccount), now);
        }
    }

    /// <summary>Clears this source's failure counter after a successful verification. Other sources are untouched.</summary>
    public void RecordSuccess(Guid tenantId, string? account, string? sourceKey)
    {
        string normalizedAccount = NormalizeAccount(account);
        string source = sourceKey?.Trim() ?? string.Empty;
        if (tenantId == Guid.Empty || normalizedAccount.Length == 0 || source.Length == 0)
        {
            return;
        }

        lock (_gate)
        {
            _bySource.Remove((tenantId, normalizedAccount, source));
        }
    }

    private TimeSpan DelayFor(int sourceFailures)
    {
        int free = Math.Max(0, _options.FailuresBeforeDelay);
        if (sourceFailures <= free)
        {
            return TimeSpan.Zero;
        }

        int steps = sourceFailures - free;
        double seconds = Math.Pow(2, steps - 1);
        TimeSpan delay = TimeSpan.FromSeconds(seconds);
        return delay > _options.MaxDelay ? _options.MaxDelay : delay;
    }

    private int CountInWindow<TKey>(Dictionary<TKey, Counter> counters, TKey key, DateTimeOffset now)
        where TKey : notnull
    {
        if (!counters.TryGetValue(key, out Counter? counter))
        {
            return 0;
        }

        if (now >= counter.WindowStartUtc + Window)
        {
            counters.Remove(key);
            return 0;
        }

        return counter.Failures;
    }

    private void Increment<TKey>(Dictionary<TKey, Counter> counters, TKey key, DateTimeOffset now)
        where TKey : notnull
    {
        if (!counters.TryGetValue(key, out Counter? counter)
            || now >= counter.WindowStartUtc + Window)
        {
            counters[key] = new Counter { WindowStartUtc = now, Failures = 1 };
            return;
        }

        counter.Failures++;
    }

    private TimeSpan Window => _options.Window <= TimeSpan.Zero
        ? TimeSpan.FromMinutes(1)
        : _options.Window;

    private static string NormalizeAccount(string? account) =>
        (account ?? string.Empty).Trim().ToUpperInvariant();
}
