using Microsoft.EntityFrameworkCore;
using Pencil2.Infrastructure.Data;
using Xunit;

namespace Pencil2.TestSupport;

internal static class ConcurrentOfficeWrites
{
    // Hold the relevant lock until PostgreSQL itself reports every competing
    // session waiting for this connection. Starting tasks alone does not prove overlap.
    public static async Task<T[]> ReleaseTogetherAsync<T>(
        Pencil2DbContext blocker, Task<T>[] writers, Func<Task>? whileBlocked = null)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var transaction = blocker.Database.CurrentTransaction
            ?? throw new InvalidOperationException("The test lock must belong to a transaction.");
        using var poll = new PeriodicTimer(TimeSpan.FromMilliseconds(25));
        T[] results;
        try
        {
            while (true)
            {
                foreach (Task<T> early in writers.Where(task => task.IsCompleted))
                {
                    await early;
                    Assert.Fail("A writer completed before the test released the database lock.");
                }

                int waiting = await blocker.Database.SqlQueryRaw<int>("""
                    SELECT count(DISTINCT pid)::int AS "Value"
                    FROM pg_locks
                    WHERE NOT granted AND database = (SELECT oid FROM pg_database WHERE datname = current_database())
                      AND pg_backend_pid() = ANY(pg_blocking_pids(pid))
                    """).SingleAsync(timeout.Token);
                if (waiting == writers.Length)
                {
                    break;
                }

                await poll.WaitForNextTickAsync(timeout.Token);
            }

            if (whileBlocked is not null)
            {
                await whileBlocked().WaitAsync(timeout.Token);
            }
        }
        finally
        {
            await transaction.RollbackAsync();
            // Drain outstanding calls before their disposable database is torn down,
            // including when the contention check itself fails.
            results = await Task.WhenAll(writers).WaitAsync(TimeSpan.FromSeconds(30));
        }

        return results;
    }
}
