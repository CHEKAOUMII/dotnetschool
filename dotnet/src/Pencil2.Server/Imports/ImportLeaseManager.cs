using System.Data;
using System.Data.Common;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Pencil2.Contracts;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Persistence;

namespace Pencil2.Server.ImportCenter;

/// <summary>
/// Exception thrown when an import attempt lease cannot be acquired because another active
/// lease exists or the attempt has already been permanently marked interrupted.
/// </summary>
public sealed class ImportLeaseConflictException : Exception
{
    public const string DefaultErrorCode = "IMPORT_LEASE_CONFLICT";
    public const string AttemptInterruptedErrorCode = "IMPORT_ATTEMPT_INTERRUPTED";

    public ImportLeaseConflictException()
        : base("The import attempt already holds an active lease or cannot be re-acquired.")
    {
    }

    public ImportLeaseConflictException(string message)
        : base(message)
    {
    }

    public ImportLeaseConflictException(string message, Exception? innerException)
        : base(message, innerException)
    {
    }

    public ImportLeaseConflictException(string errorCode, string message)
        : base(message)
    {
        if (!string.IsNullOrWhiteSpace(errorCode))
        {
            ErrorCode = errorCode;
        }
    }

    public string ErrorCode { get; } = DefaultErrorCode;
}

/// <summary>
/// Exception thrown when an import lease holder has been fenced out by a higher monotonic
/// fencing token, lease expiration, release, or ownership mismatch.
/// </summary>
public sealed class ImportLeaseFencedException : Exception
{
    public const string DefaultErrorCode = "IMPORT_LEASE_FENCED";

    public ImportLeaseFencedException()
        : base("The import lease has been fenced or is no longer active.")
    {
    }

    public ImportLeaseFencedException(string message)
        : base(message)
    {
    }

    public ImportLeaseFencedException(string message, Exception? innerException)
        : base(message, innerException)
    {
    }

    public string ErrorCode { get; } = DefaultErrorCode;
}

/// <summary>
/// Server-side durable import execution lease and monotonic fencing manager (ADR-0002 Addendum).
/// </summary>
public interface IImportLeaseManager
{
    Task<ImportLeaseResponse> AcquireLeaseAsync(
        long attemptId,
        long actorUserId,
        string cycleCode,
        string schoolYear,
        string targetKind,
        TimeSpan leaseDuration,
        CancellationToken ct = default);

    Task<ImportLeaseResponse> HeartbeatAsync(
        string leaseId,
        long fencingToken,
        long actorUserId,
        TimeSpan extension,
        CancellationToken ct = default);

    Task<bool> VerifyFencingTokenAsync(
        long attemptId,
        long fencingToken,
        CancellationToken ct = default);

    /// <summary>
    /// Acquires a row lock on <c>server_import_attempt_fences</c> inside the caller's active commit transaction
    /// and verifies ownership, monotonic fencing token, cycle/year scope, and unexpired lease atomically,
    /// serializing commit against <see cref="FenceAndMarkExpiredAttemptInterruptedAsync"/> (ADR-0002 Addendum).
    /// </summary>
    Task<bool> VerifyAndLockFencingTokenInTransactionAsync(
        DbConnection connection,
        DbTransaction transaction,
        long attemptId,
        long fencingToken,
        long actorUserId,
        string cycleCode,
        string schoolYear,
        CancellationToken ct = default);

    Task ReleaseLeaseAsync(
        string leaseId,
        long fencingToken,
        long actorUserId,
        CancellationToken ct = default);

    Task<bool> FenceAndMarkExpiredAttemptInterruptedAsync(
        long attemptId,
        CancellationToken ct = default);
}

/// <summary>
/// Durable EF Core implementation of <see cref="IImportLeaseManager"/> backed by
/// <see cref="ServerOperationalDbContext"/> (PostgreSQL and SQLite).
/// </summary>
public sealed class DbImportLeaseManager(
    IDbContextFactory<ServerOperationalDbContext> dbFactory,
    TimeProvider clock) : IImportLeaseManager
{
    public const int MinLeaseDurationSeconds = 15;
    public const int MaxLeaseDurationSeconds = 600;

    private const string StatusActive = "Active";
    private const string StatusReleased = "Released";
    private const string StatusExpired = "Expired";
    private const int MaxTransactionRetries = 5;

    private readonly IDbContextFactory<ServerOperationalDbContext> _dbFactory =
        dbFactory ?? throw new ArgumentNullException(nameof(dbFactory));

    private readonly TimeProvider _clock = clock ?? throw new ArgumentNullException(nameof(clock));

    public Task<ImportLeaseResponse> AcquireLeaseAsync(
        long attemptId,
        long actorUserId,
        string cycleCode,
        string schoolYear,
        string targetKind,
        TimeSpan leaseDuration,
        CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(attemptId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(actorUserId);
        ArgumentException.ThrowIfNullOrWhiteSpace(cycleCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetKind);
        if (leaseDuration <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(leaseDuration), "Lease duration must be positive.");
        }

        string normalizedCycle = cycleCode.Trim();
        string normalizedSchoolYear = schoolYear.Trim();
        string normalizedTargetKind = targetKind.Trim();

        return ExecuteWithRetryAsync(
            allowDuplicateInsertRetry: true,
            async (db, token) =>
            {
                DateTimeOffset now = _clock.GetUtcNow();
                string nowText = FormatUtc(now);

                ServerImportAttemptFenceRow? fence = await db.ImportAttemptFences
                    .FirstOrDefaultAsync(f => f.AttemptId == attemptId, token)
                    .ConfigureAwait(false);

                if (fence is not null && fence.MarkedInterrupted)
                {
                    throw new ImportLeaseConflictException(
                        ImportLeaseConflictException.AttemptInterruptedErrorCode,
                        $"Import attempt {attemptId} has already been marked interrupted and cannot be re-acquired.");
                }

                List<ServerImportLeaseRow> activeLeases = await db.ImportLeases
                    .Where(l => l.AttemptId == attemptId && l.Status == StatusActive)
                    .ToListAsync(token)
                    .ConfigureAwait(false);

                foreach (ServerImportLeaseRow existing in activeLeases)
                {
                    if (ParseUtc(existing.ExpiresAtUtc) > now)
                    {
                        throw new ImportLeaseConflictException(
                            $"Import attempt {attemptId} already has an active lease '{existing.LeaseId}'.");
                    }

                    existing.Status = StatusExpired;
                }

                if (fence is null)
                {
                    fence = new ServerImportAttemptFenceRow
                    {
                        AttemptId = attemptId,
                        HighestFencingToken = 1L,
                        MarkedInterrupted = false,
                        UpdatedAtUtc = nowText,
                    };
                    db.ImportAttemptFences.Add(fence);
                }
                else
                {
                    fence.HighestFencingToken += 1L;
                    fence.UpdatedAtUtc = nowText;
                }

                long fencingToken = fence.HighestFencingToken;
                string leaseId = Guid.NewGuid().ToString("N");
                DateTimeOffset expiresAtUtc = now.Add(leaseDuration);

                ServerImportLeaseRow newLease = new()
                {
                    LeaseId = leaseId,
                    AttemptId = attemptId,
                    FencingToken = fencingToken,
                    ActorUserId = actorUserId,
                    CycleCode = normalizedCycle,
                    SchoolYear = normalizedSchoolYear,
                    TargetKind = normalizedTargetKind,
                    Status = StatusActive,
                    AcquiredAtUtc = nowText,
                    LastHeartbeatAtUtc = nowText,
                    ExpiresAtUtc = FormatUtc(expiresAtUtc),
                    ReleasedAtUtc = null,
                };

                db.ImportLeases.Add(newLease);
                await db.SaveChangesAsync(token).ConfigureAwait(false);

                return new ImportLeaseResponse(
                    leaseId,
                    attemptId,
                    fencingToken,
                    normalizedCycle,
                    normalizedSchoolYear,
                    normalizedTargetKind,
                    expiresAtUtc);
            },
            ct);
    }

    public Task<ImportLeaseResponse> HeartbeatAsync(
        string leaseId,
        long fencingToken,
        long actorUserId,
        TimeSpan extension,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(leaseId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(fencingToken);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(actorUserId);
        if (extension <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(extension), "Lease extension must be positive.");
        }

        string normalizedLeaseId = leaseId.Trim();

        return ExecuteWithRetryAsync(
            allowDuplicateInsertRetry: false,
            async (db, token) =>
            {
                DateTimeOffset now = _clock.GetUtcNow();

                ServerImportLeaseRow? lease = await db.ImportLeases
                    .FirstOrDefaultAsync(l => l.LeaseId == normalizedLeaseId, token)
                    .ConfigureAwait(false);

                if (lease is null)
                {
                    throw new ImportLeaseFencedException(
                        $"Import lease '{normalizedLeaseId}' was not found or has been fenced.");
                }

                if (lease.ActorUserId != actorUserId)
                {
                    throw new ImportLeaseFencedException(
                        $"Import lease '{normalizedLeaseId}' does not belong to actor {actorUserId}.");
                }

                if (!string.Equals(lease.Status, StatusActive, StringComparison.Ordinal))
                {
                    throw new ImportLeaseFencedException(
                        $"Import lease '{normalizedLeaseId}' is not active (status '{lease.Status}').");
                }

                if (lease.FencingToken != fencingToken)
                {
                    throw new ImportLeaseFencedException(
                        $"Fencing token {fencingToken} does not match lease '{normalizedLeaseId}'.");
                }

                if (ParseUtc(lease.ExpiresAtUtc) <= now)
                {
                    throw new ImportLeaseFencedException(
                        $"Import lease '{normalizedLeaseId}' has expired.");
                }

                ServerImportAttemptFenceRow? fence = await db.ImportAttemptFences
                    .FirstOrDefaultAsync(f => f.AttemptId == lease.AttemptId, token)
                    .ConfigureAwait(false);

                if (fence is null || fence.MarkedInterrupted || fence.HighestFencingToken != fencingToken)
                {
                    throw new ImportLeaseFencedException(
                        $"Import lease '{normalizedLeaseId}' for attempt {lease.AttemptId} has been fenced by token {fence?.HighestFencingToken}.");
                }

                DateTimeOffset nextExpiresAtUtc = now.Add(extension);
                lease.LastHeartbeatAtUtc = FormatUtc(now);
                lease.ExpiresAtUtc = FormatUtc(nextExpiresAtUtc);

                await db.SaveChangesAsync(token).ConfigureAwait(false);

                return new ImportLeaseResponse(
                    lease.LeaseId,
                    lease.AttemptId,
                    lease.FencingToken,
                    lease.CycleCode,
                    lease.SchoolYear,
                    lease.TargetKind,
                    nextExpiresAtUtc);
            },
            ct);
    }

    public async Task<bool> VerifyFencingTokenAsync(
        long attemptId,
        long fencingToken,
        CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(attemptId);
        if (fencingToken <= 0)
        {
            return false;
        }

        await using ServerOperationalDbContext db = await _dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        DateTimeOffset now = _clock.GetUtcNow();

        ServerImportAttemptFenceRow? fence = await db.ImportAttemptFences
            .AsNoTracking()
            .FirstOrDefaultAsync(f => f.AttemptId == attemptId, ct)
            .ConfigureAwait(false);

        if (fence is null || fence.MarkedInterrupted || fence.HighestFencingToken != fencingToken)
        {
            return false;
        }

        List<ServerImportLeaseRow> matchingLeases = await db.ImportLeases
            .AsNoTracking()
            .Where(l => l.AttemptId == attemptId
                && l.FencingToken == fencingToken
                && l.Status == StatusActive)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        foreach (ServerImportLeaseRow lease in matchingLeases)
        {
            if (ParseUtc(lease.ExpiresAtUtc) > now)
            {
                return true;
            }
        }

        return false;
    }

    public async Task<bool> VerifyAndLockFencingTokenInTransactionAsync(
        DbConnection connection,
        DbTransaction transaction,
        long attemptId,
        long fencingToken,
        long actorUserId,
        string cycleCode,
        string schoolYear,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(attemptId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(actorUserId);
        ArgumentException.ThrowIfNullOrWhiteSpace(cycleCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);

        if (fencingToken <= 0)
        {
            return false;
        }

        bool isPostgres = connection.GetType().FullName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true;
        string fenceTable = isPostgres ? "public.server_import_attempt_fences" : "server_import_attempt_fences";
        string leaseTable = isPostgres ? "public.server_import_leases" : "server_import_leases";
        string lockClause = isPostgres ? " FOR UPDATE" : string.Empty;

        await using (DbCommand fenceCmd = connection.CreateCommand())
        {
            fenceCmd.Transaction = transaction;
            fenceCmd.CommandText =
                $"SELECT highest_fencing_token, marked_interrupted FROM {fenceTable} WHERE attempt_id = @attemptId{lockClause};";
            AddParam(fenceCmd, "@attemptId", DbType.Int64, attemptId);

            await using DbDataReader reader = await fenceCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (!await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                return false;
            }

            long highestToken = reader.GetInt64(0);
            bool markedInterrupted = Convert.ToInt64(reader.GetValue(1), CultureInfo.InvariantCulture) != 0;
            if (markedInterrupted || highestToken != fencingToken)
            {
                return false;
            }
        }

        string nowText = FormatUtc(_clock.GetUtcNow());
        await using (DbCommand leaseCmd = connection.CreateCommand())
        {
            leaseCmd.Transaction = transaction;
            leaseCmd.CommandText = $"""
                SELECT COUNT(*)
                FROM {leaseTable}
                WHERE attempt_id = @attemptId
                  AND fencing_token = @fencingToken
                  AND actor_user_id = @actorUserId
                  AND cycle_code = @cycleCode
                  AND school_year = @schoolYear
                  AND status = @status
                  AND expires_at_utc > @nowText;
                """;
            AddParam(leaseCmd, "@attemptId", DbType.Int64, attemptId);
            AddParam(leaseCmd, "@fencingToken", DbType.Int64, fencingToken);
            AddParam(leaseCmd, "@actorUserId", DbType.Int64, actorUserId);
            AddParam(leaseCmd, "@cycleCode", DbType.String, cycleCode.Trim());
            AddParam(leaseCmd, "@schoolYear", DbType.String, schoolYear.Trim());
            AddParam(leaseCmd, "@status", DbType.String, StatusActive);
            AddParam(leaseCmd, "@nowText", DbType.String, nowText);

            object? scalar = await leaseCmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
            return scalar is not null && Convert.ToInt64(scalar, CultureInfo.InvariantCulture) > 0;
        }
    }

    private static void AddParam(DbCommand cmd, string name, DbType dbType, object value)
    {
        DbParameter p = cmd.CreateParameter();
        p.ParameterName = name;
        p.DbType = dbType;
        p.Value = value;
        cmd.Parameters.Add(p);
    }

    public Task ReleaseLeaseAsync(
        string leaseId,
        long fencingToken,
        long actorUserId,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(leaseId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(fencingToken);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(actorUserId);

        string normalizedLeaseId = leaseId.Trim();

        return ExecuteWithRetryAsync(
            allowDuplicateInsertRetry: false,
            async (db, token) =>
            {
                ServerImportLeaseRow? lease = await db.ImportLeases
                    .FirstOrDefaultAsync(l => l.LeaseId == normalizedLeaseId, token)
                    .ConfigureAwait(false);

                if (lease is null)
                {
                    throw new ImportLeaseFencedException(
                        $"Import lease '{normalizedLeaseId}' was not found.");
                }

                if (lease.ActorUserId != actorUserId)
                {
                    throw new ImportLeaseFencedException(
                        $"Import lease '{normalizedLeaseId}' does not belong to actor {actorUserId}.");
                }

                if (lease.FencingToken != fencingToken)
                {
                    throw new ImportLeaseFencedException(
                        $"Fencing token {fencingToken} does not match lease '{normalizedLeaseId}'.");
                }

                if (string.Equals(lease.Status, StatusReleased, StringComparison.Ordinal))
                {
                    return true;
                }

                if (!string.Equals(lease.Status, StatusActive, StringComparison.Ordinal))
                {
                    throw new ImportLeaseFencedException(
                        $"Import lease '{normalizedLeaseId}' cannot be released from status '{lease.Status}'.");
                }

                ServerImportAttemptFenceRow? fence = await db.ImportAttemptFences
                    .FirstOrDefaultAsync(f => f.AttemptId == lease.AttemptId, token)
                    .ConfigureAwait(false);

                if (fence is null || fence.MarkedInterrupted || fence.HighestFencingToken != fencingToken)
                {
                    throw new ImportLeaseFencedException(
                        $"Import lease '{normalizedLeaseId}' for attempt {lease.AttemptId} has already been fenced.");
                }

                lease.Status = StatusReleased;
                lease.ReleasedAtUtc = FormatUtc(_clock.GetUtcNow());

                await db.SaveChangesAsync(token).ConfigureAwait(false);
                return true;
            },
            ct);
    }

    public Task<bool> FenceAndMarkExpiredAttemptInterruptedAsync(
        long attemptId,
        CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(attemptId);

        return ExecuteWithRetryAsync(
            allowDuplicateInsertRetry: true,
            async (db, token) =>
            {
                DateTimeOffset now = _clock.GetUtcNow();
                string nowText = FormatUtc(now);

                ServerImportAttemptFenceRow? fence = await db.ImportAttemptFences
                    .FirstOrDefaultAsync(f => f.AttemptId == attemptId, token)
                    .ConfigureAwait(false);

                if (fence is null || fence.MarkedInterrupted)
                {
                    // Never mark an unknown/unleased attempt ID interrupted, or re-mark an already interrupted one.
                    return false;
                }

                List<ServerImportLeaseRow> activeLeases = await db.ImportLeases
                    .Where(l => l.AttemptId == attemptId && l.Status == StatusActive)
                    .ToListAsync(token)
                    .ConfigureAwait(false);

                foreach (ServerImportLeaseRow lease in activeLeases)
                {
                    if (ParseUtc(lease.ExpiresAtUtc) > now)
                    {
                        return false;
                    }
                }

                foreach (ServerImportLeaseRow staleLease in activeLeases)
                {
                    staleLease.Status = StatusExpired;
                }

                if (fence is null)
                {
                    fence = new ServerImportAttemptFenceRow
                    {
                        AttemptId = attemptId,
                        HighestFencingToken = 1L,
                        MarkedInterrupted = true,
                        UpdatedAtUtc = nowText,
                    };
                    db.ImportAttemptFences.Add(fence);
                }
                else
                {
                    fence.HighestFencingToken += 1L;
                    fence.MarkedInterrupted = true;
                    fence.UpdatedAtUtc = nowText;
                }

                await db.SaveChangesAsync(token).ConfigureAwait(false);
                return true;
            },
            ct);
    }

    private async Task<TResult> ExecuteWithRetryAsync<TResult>(
        bool allowDuplicateInsertRetry,
        Func<ServerOperationalDbContext, CancellationToken, Task<TResult>> operation,
        CancellationToken ct)
    {
        for (int attempt = 1; ; attempt++)
        {
            await using ServerOperationalDbContext db = await _dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
            IsolationLevel isolation = db.Database.IsNpgsql() ? IsolationLevel.Serializable : IsolationLevel.Unspecified;

            await using IDbContextTransaction tx = isolation == IsolationLevel.Unspecified
                ? await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false)
                : await db.Database.BeginTransactionAsync(isolation, ct).ConfigureAwait(false);

            try
            {
                TResult result = await operation(db, ct).ConfigureAwait(false);
                await tx.CommitAsync(ct).ConfigureAwait(false);
                return result;
            }
            catch (Exception ex) when (attempt < MaxTransactionRetries && IsRetryableConcurrencyFailure(ex, allowDuplicateInsertRetry))
            {
                await tx.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                await Task.Delay(TimeSpan.FromMilliseconds(attempt * 10), ct).ConfigureAwait(false);
            }
        }
    }

    private static bool IsRetryableConcurrencyFailure(Exception ex, bool allowDuplicateInsertRetry)
    {
        if (ex is ImportLeaseConflictException or ImportLeaseFencedException or OperationCanceledException)
        {
            return false;
        }

        if (DbFailureClassifier.IsRetryableSerializationOrDeadlock(ex))
        {
            return true;
        }

        DbFailure failure = DbFailureClassifier.ClassifyChain(ex);
        return failure is DbFailure.Busy or DbFailure.ConcurrentChange
            || (allowDuplicateInsertRetry && failure is DbFailure.Duplicate);
    }

    private static string FormatUtc(DateTimeOffset timestamp) =>
        timestamp.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static DateTimeOffset ParseUtc(string value) =>
        DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
}
