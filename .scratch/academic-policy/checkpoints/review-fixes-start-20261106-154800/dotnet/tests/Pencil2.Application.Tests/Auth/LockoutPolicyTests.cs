using Pencil2.Application.Auth;
using Xunit;

namespace Pencil2.Application.Tests.Auth;

/// <summary>D-RF10: clock skew must not extend a lockout.</summary>
public sealed class LockoutPolicyTests
{
    [Fact]
    public void NegativeElapsedTimeCountsAsExpired()
    {
        const long nowMs = 2_000_000_000_000;
        var record = new LockoutPolicy.AttemptRecord(
            Attempts: LockoutPolicy.MaxAttemptsBeforeLock,
            LockedUntilMs: nowMs + 60_000,
            UpdatedAtMs: nowMs);

        LockoutPolicy.AttemptEvaluation evaluation =
            LockoutPolicy.EvaluateLoginAttempt(record, nowMs - 3_600_000);

        Assert.True(evaluation.Allowed);
        Assert.True(evaluation.Expired);
    }
}
