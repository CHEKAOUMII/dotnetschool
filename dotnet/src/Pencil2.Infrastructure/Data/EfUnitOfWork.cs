using System.Data;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using Pencil2.Application.Data;

namespace Pencil2.Infrastructure.Data;

/// <summary>
/// EF unit of work: opens one context and one transaction, publishes both through
/// <see cref="AmbientDbScope"/> so repositories join them, then commits when the
/// work returns. Nested calls simply run inside the outer unit.
/// </summary>
public sealed class EfUnitOfWork : IUnitOfWork, IDataTransactionObservation
{
    private const int MaxSerializableRetryAttempts = 3;
    private readonly AmbientDbScope _scope;

    public EfUnitOfWork(AmbientDbScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        _scope = scope;
    }

    /// <summary>
    /// True after the active transaction confirms rollback (including a confirmed
    /// PostgreSQL commit abort). Ambiguous network/timeout failures during commit or
    /// failed rollbacks leave the outcome unconfirmed (<c>false</c>).
    /// </summary>
    public bool LastDataTransactionRolledBack { get; private set; }

    public async Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        _scope.EnsureTenantAccess(ct);
        if (_scope.HasActiveUnit)
        {
            await work(ct).ConfigureAwait(false);
            return;
        }

        await RunAsync(async token =>
        {
            await work(token).ConfigureAwait(false);
            return 0;
        }, ct).ConfigureAwait(false);
    }

    public Task<T> ExecuteAsync<T>(
        Func<CancellationToken, Task<T>> work, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        _scope.EnsureTenantAccess(ct);
        if (_scope.HasActiveUnit)
        {
            return work(ct);
        }

        return RunAsync(work, ct);
    }

    public Task<T> ExecuteImmediateAsync<T>(
        Func<CancellationToken, Task<T>> work, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        _scope.EnsureTenantAccess(ct);
        if (_scope.HasActiveUnit)
        {
            return work(ct);
        }

        return RunImmediateAsync(work, ct);
    }

    private async Task<T> RunImmediateAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct)
    {
        for (int attempt = 1; ; attempt++)
        {
            LastDataTransactionRolledBack = false;
            bool shouldRetry = false;

            await using (Pencil2DbContext context = _scope.CreateContext())
            {
                if (!context.Database.IsNpgsql())
                {
                    return await RunSqliteImmediateAsync(context, work, ct).ConfigureAwait(false);
                }

                try
                {
                    await using IDbContextTransaction transaction =
                        await context.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct).ConfigureAwait(false);
                    return await ExecuteInTransactionAsync(context, transaction, work, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (attempt < MaxSerializableRetryAttempts
                    && IsRetryablePostgresAbort(ex)
                    && !ct.IsCancellationRequested)
                {
                    shouldRetry = true;
                }
            }

            if (shouldRetry)
            {
                await DelaySerializableRetryAsync(attempt, ct).ConfigureAwait(false);
            }
        }
    }

    private async Task<T> RunSqliteImmediateAsync<T>(
        Pencil2DbContext context, Func<CancellationToken, Task<T>> work, CancellationToken ct)
    {
        await context.Database.OpenConnectionAsync(ct).ConfigureAwait(false);
        SqliteConnection connection = (SqliteConnection)context.Database.GetDbConnection();
        await using SqliteTransaction sqlite = connection.BeginTransaction(deferred: false);
        await using IDbContextTransaction transaction =
            (await context.Database.UseTransactionAsync(sqlite, ct).ConfigureAwait(false))!;
        return await ExecuteInTransactionAsync(context, transaction, work, ct).ConfigureAwait(false);
    }

    private async Task<T> RunAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct)
    {
        LastDataTransactionRolledBack = false;
        await using Pencil2DbContext context = _scope.CreateContext();
        await using IDbContextTransaction transaction =
            await context.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
        return await ExecuteInTransactionAsync(context, transaction, work, ct).ConfigureAwait(false);
    }

    private async Task<T> ExecuteInTransactionAsync<T>(
        Pencil2DbContext context, IDbContextTransaction transaction, Func<CancellationToken, Task<T>> work, CancellationToken ct)
    {
        // Re-check right before publishing the ambient state: the operation may
        // have been cancelled (or its tenant scope revoked) while the
        // transaction was opening. In tenant mode CreateContext already
        // validated the context for the active operation.
        _scope.EnsureTenantAccess(ct);
        await using AmbientDbScope.UnitScope ambient = _scope.Enter(context, transaction);
        T result;
        try
        {
            result = await work(ct).ConfigureAwait(false);
            _scope.EnsureTenantAccess(ct);
            context.RequireValidCorrections();
        }
        catch
        {
            try
            {
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                LastDataTransactionRolledBack = true;
            }
            catch
            {
                // Preserve the original work exception (e.g., 40001/40P01 for retry handling)
                // and leave LastDataTransactionRolledBack = false since rollback is unconfirmed.
            }

            throw;
        }

        try
        {
            await transaction.CommitAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsConfirmedPostgresCommitRollback(ex))
        {
            LastDataTransactionRolledBack = true;
            throw;
        }

        return result;
    }

    private static bool IsRetryablePostgresAbort(Exception exception)
    {
        return FindPostgresException(exception) is { SqlState: "40001" or "40P01" };
    }

    private static bool IsConfirmedPostgresCommitRollback(Exception exception)
    {
        // Only treat known PostgreSQL transaction-abort SQLSTATEs as confirmed rollbacks.
        // Explicitly exclude 40003 (statement_completion_unknown), class 08 (connection),
        // and class 57P (operator intervention / crash shutdown) where commit outcome is ambiguous.
        if (FindPostgresException(exception) is not { SqlState: string sqlState } || sqlState.Length < 2)
        {
            return false;
        }

        if (sqlState is "40001" or "40002" or "40P01")
        {
            return true;
        }

        string sqlClass = sqlState[..2];
        return sqlClass is "22" or "23" or "25" or "27" or "42" or "44" or "P0";
    }

    private static PostgresException? FindPostgresException(Exception? exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is PostgresException postgresException)
            {
                return postgresException;
            }

            if (current is AggregateException aggregateException)
            {
                foreach (Exception inner in aggregateException.InnerExceptions)
                {
                    if (FindPostgresException(inner) is { } nested)
                    {
                        return nested;
                    }
                }
            }
        }

        return null;
    }

    private static Task DelaySerializableRetryAsync(int attempt, CancellationToken ct)
    {
        int baseDelayMs = attempt * 20;
        int jitterMs = RandomNumberGenerator.GetInt32(5, 25);
        return Task.Delay(baseDelayMs + jitterMs, ct);
    }
}
