using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Monitoring;
using Xunit;

namespace Pencil2.Server.Tests;

public sealed class MonitoringLockInsightsTests
{
    [Fact]
    public async Task NullFactoryReturnsNullLocksAndTransactions()
    {
        LockInsights result = await new LockInsightsReader().ReadAsync();

        Assert.Null(result.Locks);
        Assert.Null(result.Transactions);

        using JsonDocument json = JsonDocument.Parse(JsonSerializer.Serialize(result));
        JsonElement root = json.RootElement;
        Assert.Equal(
            ["locks", "transactions"],
            root.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
        Assert.Equal(JsonValueKind.Null, root.GetProperty("locks").ValueKind);
        Assert.Equal(JsonValueKind.Null, root.GetProperty("transactions").ValueKind);
    }

    [Fact]
    public async Task NonPostgreSqlFactoryReturnsNullLocksAndTransactions()
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory();
        try
        {
            var connectionString = new SqliteConnectionStringBuilder
            {
                DataSource = Path.Combine(directory.FullName, "test.db"),
                Pooling = false
            };
            var options = new DbContextOptionsBuilder<Pencil2DbContext>()
                .UseSqlite(connectionString.ToString()).Options;

            LockInsights result = await new LockInsightsReader(new TestDbFactory(options)).ReadAsync();

            Assert.Null(result.Locks);
            Assert.Null(result.Transactions);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ThrowingFactoryReturnsNullWithoutLeakingExceptionText()
    {
        LockInsights result = await new LockInsightsReader(new ThrowingFactory()).ReadAsync();

        Assert.Null(result.Locks);
        Assert.Null(result.Transactions);
        string json = JsonSerializer.Serialize(result);
        Assert.False(json.Contains("secret", StringComparison.Ordinal));
        Assert.False(json.Contains("Password", StringComparison.Ordinal));
    }

    [Fact]
    public async Task CallerCancellationPropagates()
    {
        var reader = new LockInsightsReader();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => reader.ReadAsync(new CancellationToken(canceled: true)));
    }

    [Fact]
    public void NullAndEmptyListsSerializeDistinctly()
    {
        using JsonDocument unavailable = JsonDocument.Parse(
            JsonSerializer.Serialize(new LockInsights(null, null)));
        using JsonDocument empty = JsonDocument.Parse(
            JsonSerializer.Serialize(new LockInsights(Array.Empty<LockEdge>(), Array.Empty<LongTransaction>())));

        Assert.Equal(JsonValueKind.Null, unavailable.RootElement.GetProperty("locks").ValueKind);
        Assert.Equal(JsonValueKind.Null, unavailable.RootElement.GetProperty("transactions").ValueKind);
        Assert.Equal(JsonValueKind.Array, empty.RootElement.GetProperty("locks").ValueKind);
        Assert.Equal(0, empty.RootElement.GetProperty("locks").GetArrayLength());
        Assert.Equal(JsonValueKind.Array, empty.RootElement.GetProperty("transactions").ValueKind);
        Assert.Equal(0, empty.RootElement.GetProperty("transactions").GetArrayLength());
    }

    [Fact]
    public void RowsSerializeWithExactlyTheContractFields()
    {
        var insights = new LockInsights(
            [new LockEdge(101, 202, null), new LockEdge(303, 404, 1234.5)],
            [new LongTransaction(505, 45000.5, true), new LongTransaction(606, 31000, false)]);

        string json = JsonSerializer.Serialize(insights);
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;

        JsonElement locks = root.GetProperty("locks");
        Assert.Equal(2, locks.GetArrayLength());
        Assert.Equal(
            ["blockingPid", "waitMs", "waitingPid"],
            locks[0].EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray());
        Assert.Equal(101, locks[0].GetProperty("waitingPid").GetInt32());
        Assert.Equal(202, locks[0].GetProperty("blockingPid").GetInt32());
        Assert.Equal(JsonValueKind.Null, locks[0].GetProperty("waitMs").ValueKind);
        Assert.Equal(1234.5, locks[1].GetProperty("waitMs").GetDouble());

        JsonElement transactions = root.GetProperty("transactions");
        Assert.Equal(2, transactions.GetArrayLength());
        Assert.Equal(
            ["ageMs", "idle", "pid"],
            transactions[0].EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray());
        Assert.Equal(505, transactions[0].GetProperty("pid").GetInt32());
        Assert.Equal(45000.5, transactions[0].GetProperty("ageMs").GetDouble());
        Assert.True(transactions[0].GetProperty("idle").GetBoolean());
        Assert.False(transactions[1].GetProperty("idle").GetBoolean());

        // Only ids and durations may leave the database: no query text or
        // session identity fields exist anywhere in the payload.
        Assert.DoesNotContain("usename", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("applicationName", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("client", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void MapLockRowsSortsByWaitDescBoundsToTenAndBreaksTiesByPids()
    {
        object?[][] rows = Enumerable.Range(0, 12)
            .Select(i => LockRow(i + 1, 100 + i, (double)i))
            .ToArray();
        rows = [.. rows, LockRow(50, 60, 1000.0), LockRow(51, 61, 1000.0)];

        IReadOnlyList<LockEdge> mapped = LockInsightsReader.MapLockRows(rows.Reverse());

        Assert.Equal(10, mapped.Count);
        Assert.Equal(new LockEdge(50, 60, 1000.0), mapped[0]);
        Assert.Equal(new LockEdge(51, 61, 1000.0), mapped[1]);
        Assert.Equal(new LockEdge(12, 111, 11.0), mapped[2]);
        Assert.Equal(new LockEdge(5, 104, 4.0), mapped[9]);
        Assert.DoesNotContain(mapped, edge => edge.WaitingPid is >= 1 and <= 4);
    }

    [Fact]
    public void MapLockRowsSortsNullWaitsLast()
    {
        IReadOnlyList<LockEdge> mapped = LockInsightsReader.MapLockRows(
        [
            LockRow(1, 2, null),
            LockRow(3, 4, 5.0),
            LockRow(5, 6, 10.0),
            LockRow(7, 8, null)
        ]);

        Assert.Equal(
            [
                new LockEdge(5, 6, 10.0),
                new LockEdge(3, 4, 5.0),
                new LockEdge(1, 2, null),
                new LockEdge(7, 8, null)
            ],
            mapped);
    }

    [Fact]
    public void MapLockRowsDropsImpossiblePidsAndNullsImpossibleWaits()
    {
        IReadOnlyList<LockEdge> mapped = LockInsightsReader.MapLockRows(
        [
            LockRow(11, 22, 1500.5),
            LockRow(1, 2, DBNull.Value),
            LockRow(3, 4, -5.0),
            LockRow(5, 6, double.NaN),
            LockRow(7, 8, double.PositiveInfinity),
            // Each row below would top the list if it were not dropped.
            LockRow(0, 2, 9999.0),
            LockRow(1, 0, 9999.0),
            LockRow(-1, 2, 9999.0),
            LockRow(1, -2, 9999.0),
            LockRow(null, 2, 9999.0),
            LockRow(1, DBNull.Value, 9999.0),
            LockRow("not-a-pid", 2, 9999.0),
            new object?[] { 15, 9999.0 }
        ]);

        Assert.Equal(
            [
                new LockEdge(11, 22, 1500.5),
                new LockEdge(1, 2, null),
                new LockEdge(3, 4, null),
                new LockEdge(5, 6, null),
                new LockEdge(7, 8, null)
            ],
            mapped);
    }

    [Fact]
    public void MapLockRowsEmptyInputReturnsEmptyNotNull()
    {
        IReadOnlyList<LockEdge> mapped = LockInsightsReader.MapLockRows([]);

        Assert.NotNull(mapped);
        Assert.Empty(mapped);
    }

    [Fact]
    public void MapLongTransactionRowsSortsByAgeDescAndBoundsToTen()
    {
        object?[][] rows = Enumerable.Range(0, 12)
            .Select(i => TransactionRow(i + 1, 30000.0 + i * 1000.0, i % 2 == 0))
            .ToArray();
        rows = [.. rows, TransactionRow(50, 999999.0, true), TransactionRow(51, 999999.0, false)];

        IReadOnlyList<LongTransaction> mapped = LockInsightsReader.MapLongTransactionRows(rows.Reverse());

        Assert.Equal(10, mapped.Count);
        Assert.Equal(new LongTransaction(50, 999999.0, true), mapped[0]);
        Assert.Equal(new LongTransaction(51, 999999.0, false), mapped[1]);
        Assert.Equal(12, mapped[2].Pid);
        Assert.Equal(41000.0, mapped[2].AgeMs);
        Assert.Equal(5, mapped[9].Pid);
    }

    [Fact]
    public void MapLongTransactionRowsDropsUnusableAgeOrIdleInsteadOfInventingValues()
    {
        IReadOnlyList<LongTransaction> mapped = LockInsightsReader.MapLongTransactionRows(
        [
            TransactionRow(33, 31000.5, true),
            TransactionRow(34, 32000.0, false),
            // Each row below would top the list if it were not dropped.
            TransactionRow(0, 999999.0, true),
            TransactionRow(41, null, true),
            TransactionRow(42, DBNull.Value, true),
            TransactionRow(43, -1.0, true),
            TransactionRow(44, double.NaN, true),
            TransactionRow(45, double.PositiveInfinity, true),
            TransactionRow(46, 999999.0, null),
            TransactionRow(47, 999999.0, 1),
            TransactionRow(48, 999999.0, "true"),
            new object?[] { 49, 999999.0 }
        ]);

        Assert.Equal(
            [
                new LongTransaction(34, 32000.0, false),
                new LongTransaction(33, 31000.5, true)
            ],
            mapped);
    }

    [Fact]
    public void MapLongTransactionRowsEmptyInputReturnsEmptyNotNull()
    {
        IReadOnlyList<LongTransaction> mapped = LockInsightsReader.MapLongTransactionRows([]);

        Assert.NotNull(mapped);
        Assert.Empty(mapped);
    }

    private static object?[] LockRow(object? waitingPid, object? blockingPid, object? waitMs) =>
        [waitingPid, blockingPid, waitMs];

    private static object?[] TransactionRow(object? pid, object? ageMs, object? idle) =>
        [pid, ageMs, idle];

    private sealed class TestDbFactory(DbContextOptions<Pencil2DbContext> options)
        : IDbContextFactory<Pencil2DbContext>
    {
        public Pencil2DbContext CreateDbContext() => new(options);
    }

    private sealed class ThrowingFactory : IDbContextFactory<Pencil2DbContext>
    {
        public Pencil2DbContext CreateDbContext() =>
            throw new InvalidOperationException("Host=secret;Password=hunter2; SELECT secret");
    }
}
