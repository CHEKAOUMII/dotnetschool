namespace Pencil2.Application.Auth;

/// <summary>
/// Pure login lockout policy ported from <c>main/auth/lockout-policy.js</c>.
/// No I/O; persistence of attempt records belongs to the caller.
/// </summary>
public static class LockoutPolicy
{
    public const int MaxAttemptsBeforeLock = 5;
    public static readonly long[] LockoutScheduleMs = { 5_000, 15_000, 30_000, 60_000, 120_000 };
    public const long AttemptTtlMs = 30 * 60_000;

    public sealed record AttemptRecord(long Attempts, long LockedUntilMs, long UpdatedAtMs);

    public sealed record AttemptEvaluation(bool Allowed, bool Expired = false, long RetryAfterMs = 0);

    public static bool IsAttemptRecordExpired(AttemptRecord? record, long nowMs)
    {
        if (record is null)
        {
            return true;
        }

        if (record.UpdatedAtMs <= 0)
        {
            return false;
        }

        // D-RF10: a clock that moved backwards must not extend a lock. Treat the
        // record as stale so the caller starts a fresh attempt window.
        if (nowMs < record.UpdatedAtMs)
        {
            return true;
        }

        return nowMs - record.UpdatedAtMs > AttemptTtlMs;
    }

    public static long NextLockoutDurationMs(long attemptCount)
    {
        if (attemptCount < MaxAttemptsBeforeLock)
        {
            return 0;
        }

        int tier = (int)Math.Min(attemptCount - MaxAttemptsBeforeLock, LockoutScheduleMs.Length - 1);
        return LockoutScheduleMs[tier];
    }

    public static AttemptEvaluation EvaluateLoginAttempt(AttemptRecord? record, long nowMs)
    {
        if (record is null)
        {
            return new AttemptEvaluation(true);
        }

        if (IsAttemptRecordExpired(record, nowMs))
        {
            return new AttemptEvaluation(true, Expired: true);
        }

        if (record.LockedUntilMs > nowMs)
        {
            return new AttemptEvaluation(false, RetryAfterMs: record.LockedUntilMs - nowMs);
        }

        return new AttemptEvaluation(true);
    }

    public static AttemptRecord BuildFailedAttemptUpdate(AttemptRecord? existing, long nowMs)
    {
        long count = (existing?.Attempts ?? 0) + 1;
        long lockedUntil = existing?.LockedUntilMs ?? 0;
        if (count >= MaxAttemptsBeforeLock)
        {
            lockedUntil = nowMs + NextLockoutDurationMs(count);
        }

        return new AttemptRecord(count, lockedUntil, nowMs);
    }
}
