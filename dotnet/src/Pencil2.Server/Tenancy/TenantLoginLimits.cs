using System.Threading.RateLimiting;
using Microsoft.Extensions.Options;
using Pencil2.Contracts;
using Pencil2.Server.Security;

namespace Pencil2.Server.Tenancy;

/// <summary>Secondary limits after source throttling and verified school routing.</summary>
internal sealed class TenantLoginLimits(IOptions<ServerOptions> options) : IDisposable
{
    private readonly PartitionedRateLimiter<(Guid School, string Account)> _limits =
        PartitionedRateLimiter.Create<(Guid School, string Account), (Guid School, string Account)>(key =>
            RateLimitPartition.GetFixedWindowLimiter(key, partition => new FixedWindowRateLimiterOptions
            {
                Window = TimeSpan.FromMinutes(1),
                PermitLimit = partition.Account.Length == 0
                    ? options.Value.TenantLoginLimit
                    : options.Value.TenantAccountLoginLimit,
                QueueLimit = 0
            }));

    public bool Admit(Guid school, string userName)
    {
        using var schoolLease = _limits.AttemptAcquire((school, string.Empty));
        if (!schoolLease.IsAcquired)
        {
            return false;
        }
        using var accountLease = _limits.AttemptAcquire((school, userName.Trim().ToUpperInvariant()));
        return accountLease.IsAcquired;
    }

    public void Dispose() => _limits.Dispose();
}
