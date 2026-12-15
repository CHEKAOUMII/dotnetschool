using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Monitoring;
using Xunit;

namespace Pencil2.Server.Tests;

public sealed class MonitoringQueryInsightsTests
{
    [Fact]
    public async Task NullFactoryReturnsNullQueriesAndTables()
    {
        QueryInsights result = await new QueryInsightsReader().ReadAsync();

        Assert.Null(result.Queries);
        Assert.Null(result.Tables);
    }

    [Fact]
    public async Task NonPostgreSqlFactoryReturnsNullQueriesAndTables()
    {
        string path = Path.Combine(Path.GetTempPath(), $"pencil2-query-insights-{Guid.NewGuid():N}.db");
        var options = new DbContextOptionsBuilder<Pencil2DbContext>()
            .UseSqlite($"Data Source={path}").Options;

        QueryInsights result = await new QueryInsightsReader(new TestDbFactory(options)).ReadAsync();

        Assert.Null(result.Queries);
        Assert.Null(result.Tables);
    }

    [Fact]
    public async Task ThrowingFactoryReturnsNullWithoutLeakingExceptionText()
    {
        QueryInsights result = await new QueryInsightsReader(new ThrowingFactory()).ReadAsync();

        Assert.Null(result.Queries);
        Assert.Null(result.Tables);
        string json = JsonSerializer.Serialize(result);
        Assert.False(json.Contains("secret", StringComparison.Ordinal));
        Assert.False(json.Contains("Password", StringComparison.Ordinal));
    }

    [Fact]
    public async Task CallerCancellationPropagates()
    {
        var reader = new QueryInsightsReader();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => reader.ReadAsync(new CancellationToken(canceled: true)));
    }

    [Fact]
    public void NullAndEmptyListsSerializeDistinctly()
    {
        using JsonDocument unavailable = JsonDocument.Parse(
            JsonSerializer.Serialize(new QueryInsights(null, null)));
        using JsonDocument empty = JsonDocument.Parse(
            JsonSerializer.Serialize(new QueryInsights(Array.Empty<QueryInsight>(), Array.Empty<TableInsight>())));

        Assert.Equal(JsonValueKind.Null, unavailable.RootElement.GetProperty("queries").ValueKind);
        Assert.Equal(JsonValueKind.Null, unavailable.RootElement.GetProperty("tables").ValueKind);
        Assert.Equal(JsonValueKind.Array, empty.RootElement.GetProperty("queries").ValueKind);
        Assert.Equal(0, empty.RootElement.GetProperty("queries").GetArrayLength());
        Assert.Equal(JsonValueKind.Array, empty.RootElement.GetProperty("tables").ValueKind);
        Assert.Equal(0, empty.RootElement.GetProperty("tables").GetArrayLength());
    }

    [Fact]
    public void RowsSerializeWithExactlyTheContractFields()
    {
        var query = new QueryInsight("42", 3, 10.5, 3.5, 4.0);
        var table = new TableInsight("students", 7, 11, 123);

        using JsonDocument queryJson = JsonDocument.Parse(JsonSerializer.Serialize(query));
        using JsonDocument tableJson = JsonDocument.Parse(JsonSerializer.Serialize(table));

        Assert.Equal(
            ["calls", "maxMs", "meanMs", "queryId", "totalMs"],
            queryJson.RootElement.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray());
        Assert.Equal(JsonValueKind.String, queryJson.RootElement.GetProperty("queryId").ValueKind);
        Assert.Equal("42", queryJson.RootElement.GetProperty("queryId").GetString());

        Assert.Equal(
            ["indexScans", "seqRows", "seqScans", "table"],
            tableJson.RootElement.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray());
        Assert.Equal("students", tableJson.RootElement.GetProperty("table").GetString());
        Assert.Equal(7, tableJson.RootElement.GetProperty("seqScans").GetInt64());
    }

    [Fact]
    public void MapQueryRowsSortsByTotalDescBoundsToTenAndBreaksTiesByNumericId()
    {
        object?[][] rows = Enumerable.Range(0, 12)
            .Select(i => QueryRow((long)i, 1L, i * 1.0, 1.0, 1.0))
            .ToArray();
        rows = [.. rows, QueryRow(99L, 2L, 1000.0, 500.0, 600.0), QueryRow(98L, 2L, 1000.0, 500.0, 600.0)];

        IReadOnlyList<QueryInsight> mapped = QueryInsightsReader.MapQueryRows(rows.Reverse());

        Assert.Equal(10, mapped.Count);
        Assert.Equal("98", mapped[0].QueryId);
        Assert.Equal("99", mapped[1].QueryId);
        Assert.Equal(1000.0, mapped[0].TotalMs);
        Assert.Equal("11", mapped[2].QueryId);
        Assert.Equal("4", mapped[9].QueryId);
        Assert.DoesNotContain(mapped, row => row.QueryId is "0" or "1" or "2" or "3");
    }

    [Fact]
    public void MapQueryRowsDropsInvalidRowsAndCanonicalizesQueryId()
    {
        IReadOnlyList<QueryInsight> mapped = QueryInsightsReader.MapQueryRows(
        [
            QueryRow("00123", 4L, 40.0, 10.0, 12.0),
            QueryRow(7L, 1L, 5.0, 5.0, 5.0),
            QueryRow("not-a-number", 1L, 9999.0, 9999.0, 9999.0),
            QueryRow(null, 1L, 9999.0, 9999.0, 9999.0),
            QueryRow(8L, null, 9999.0, 9999.0, 9999.0),
            QueryRow(9L, 1L, null, 1.0, 1.0),
            QueryRow(10L, 1L, -1.0, 1.0, 1.0),
            QueryRow(11L, 1L, 10.0, double.NaN, 1.0),
            QueryRow(12L, 1L, 10.0, 1.0, double.PositiveInfinity),
            QueryRow(13L, 0L, 10.0, 1.0, 1.0),
            QueryRow(14L, -3L, 10.0, 1.0, 1.0),
            new object?[] { 15L, 1L, 9999.0 }
        ]);

        Assert.Equal(2, mapped.Count);
        Assert.Equal("123", mapped[0].QueryId);
        Assert.Equal(4, mapped[0].Calls);
        Assert.Equal("7", mapped[1].QueryId);
    }

    [Fact]
    public void MapQueryRowsEmptyInputReturnsEmptyNotNull()
    {
        IReadOnlyList<QueryInsight> mapped = QueryInsightsReader.MapQueryRows([]);

        Assert.NotNull(mapped);
        Assert.Empty(mapped);
    }

    [Fact]
    public void MapTableRowsSortsBySeqScansDescBoundsToTenAndBreaksTiesBySeqRowsThenName()
    {
        object?[][] rows = Enumerable.Range(0, 12)
            .Select(i => TableRow($"table_{i}", (long)i, 0L, 100L - i))
            .ToArray();
        rows =
        [
            .. rows,
            TableRow("zebra", 500L, 1L, 10L),
            TableRow("apple", 500L, 1L, 10L),
            TableRow("middle", 500L, 1L, 20L)
        ];

        IReadOnlyList<TableInsight> mapped = QueryInsightsReader.MapTableRows(rows.Reverse());

        Assert.Equal(10, mapped.Count);
        Assert.Equal("middle", mapped[0].Table);
        Assert.Equal("apple", mapped[1].Table);
        Assert.Equal("zebra", mapped[2].Table);
        Assert.Equal("table_11", mapped[3].Table);
        Assert.DoesNotContain(mapped, row => row.Table is "table_0" or "table_1" or "table_2");
    }

    [Fact]
    public void MapTableRowsDropsUntrustedNamesAndInvalidCounts()
    {
        string longestTrusted = new('a', 63);
        string tooLong = new('a', 64);

        IReadOnlyList<TableInsight> mapped = QueryInsightsReader.MapTableRows(
        [
            TableRow("students", 10L, 3L, 100L),
            TableRow("__EFMigrationsHistory", 5L, 0L, 5L),
            TableRow("StudentsTable", 4L, 0L, 4L),
            TableRow(longestTrusted, 3L, 0L, 3L),
            // Each row below would top the list if it were not dropped.
            TableRow("bad name", 9999L, 0L, 9999L),
            TableRow("bad;DROP", 9999L, 0L, 9999L),
            TableRow("bad.name", 9999L, 0L, 9999L),
            TableRow("9abc", 9999L, 0L, 9999L),
            TableRow("", 9999L, 0L, 9999L),
            TableRow(null, 9999L, 0L, 9999L),
            TableRow("مرحبا", 9999L, 0L, 9999L),
            TableRow(tooLong, 9999L, 0L, 9999L),
            TableRow("negative_scans", -1L, 0L, 0L),
            TableRow("null_counts", null, 0L, 0L),
            new object?[] { "short_row", 9999L }
        ]);

        Assert.Equal(4, mapped.Count);
        Assert.Equal("students", mapped[0].Table);
        Assert.Equal(longestTrusted, mapped[3].Table);
    }

    [Fact]
    public void MapTableRowsEmptyInputReturnsEmptyNotNull()
    {
        IReadOnlyList<TableInsight> mapped = QueryInsightsReader.MapTableRows([]);

        Assert.NotNull(mapped);
        Assert.Empty(mapped);
    }

    [Theory]
    [InlineData("students", true)]
    [InlineData("_private1", true)]
    [InlineData("StudentsTable", true)]
    [InlineData("__EFMigrationsHistory", true)]
    [InlineData("a", true)]
    [InlineData("bad name", false)]
    [InlineData("bad;DROP", false)]
    [InlineData("bad.name", false)]
    [InlineData("9abc", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void TrustedTableNameAcceptsOnlyPlainAsciiIdentifiers(string? name, bool expected = true)
    {
        Assert.Equal(expected, QueryInsightsReader.IsTrustedTableName(name));
    }

    private static object?[] QueryRow(object? queryId, object? calls, object? totalMs, object? meanMs, object? maxMs) =>
        [queryId, calls, totalMs, meanMs, maxMs];

    private static object?[] TableRow(object? table, object? seqScans, object? indexScans, object? seqRows) =>
        [table, seqScans, indexScans, seqRows];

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
