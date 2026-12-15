using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Monitoring;
using Xunit;

namespace Pencil2.Server.Tests;

public sealed class MonitoringMetricsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 12, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task MissingMeasurementsSerializeAsNullOrUnknownWithTheExactContract()
    {
        MonitoringSnapshot snapshot = await CreateMetrics().ReadAsync();
        using JsonDocument json = JsonDocument.Parse(JsonSerializer.Serialize(snapshot));
        JsonElement root = json.RootElement;

        Assert.Equal(
            ["databaseReady", "errorCount", "externalBackup", "localBackup", "measuredAtUtc",
                "responseMs", "restoreDrill", "serviceAvailable", "startedAtUtc", "storageUsedPercent"],
            root.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
        Assert.True(root.GetProperty("serviceAvailable").GetBoolean());
        Assert.Equal(Now, root.GetProperty("measuredAtUtc").GetDateTimeOffset());
        Assert.Equal(TimeSpan.Zero, root.GetProperty("startedAtUtc").GetDateTimeOffset().Offset);
        Assert.Equal(0, root.GetProperty("errorCount").GetInt64());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("databaseReady").ValueKind);
        Assert.Equal(JsonValueKind.Null, root.GetProperty("responseMs").ValueKind);
        Assert.Equal(JsonValueKind.Null, root.GetProperty("storageUsedPercent").ValueKind);
        foreach (string name in new[] { "localBackup", "externalBackup", "restoreDrill" })
        {
            JsonElement evidence = root.GetProperty(name);
            Assert.Equal(["measuredAtUtc", "status"],
                evidence.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
            Assert.Equal("unknown", evidence.GetProperty("status").GetString());
            Assert.Equal(JsonValueKind.Null, evidence.GetProperty("measuredAtUtc").ValueKind);
        }
    }

    [Fact]
    public async Task MeasuresConfiguredVolumeAndKeepsEachEvidenceResultIndependent()
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "local.json"),
                """{"status":"ok","measuredAtUtc":"2026-12-11T11:00:00Z"}""");
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "external.json"),
                """{"status":"failed","measuredAtUtc":"2026-12-11T12:00:00+00:00"}""");
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "restore.json"),
                """{"status":"ok","measuredAtUtc":"2026-09-12T11:59:59Z"}""");
            MonitoringMetrics metrics = CreateMetrics(directory.FullName, directory.FullName);

            MonitoringSnapshot snapshot = await metrics.ReadAsync();
            Assert.InRange(Assert.IsType<double>(snapshot.StorageUsedPercent), 0, 100);
            Assert.Equal(new MonitoringEvidence("ok", Now.AddHours(-25)), snapshot.LocalBackup);
            Assert.Equal(new MonitoringEvidence("failed", Now.AddHours(-24)), snapshot.ExternalBackup);
            Assert.Equal(new MonitoringEvidence("stale", Now.AddMonths(-3).AddSeconds(-1)), snapshot.RestoreDrill);

            File.Delete(Path.Combine(directory.FullName, "external.json"));
            Assert.Equal(new MonitoringEvidence("unknown", null), (await metrics.ReadAsync()).ExternalBackup);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("""{"status":"ok","measuredAtUtc":"2026-12-12T12:00:01Z"}""")]
    [InlineData("""{"status":"ok","measuredAtUtc":"2026-12-12T11:00:00"}""")]
    [InlineData("""{"status":"ok","measuredAtUtc":"2026-12-12T11:00:00+01:00"}""")]
    [InlineData("""{"status":"operator text","measuredAtUtc":"2026-12-12T11:00:00Z"}""")]
    [InlineData("""{"status":"ok","status":"failed","measuredAtUtc":"2026-12-12T11:00:00Z"}""")]
    [InlineData("""{"status":"ok","measuredAtUtc":"2026-12-12T11:00:00Z","details":"operator text"}""")]
    [InlineData("malformed")]
    public async Task RejectsInvalidEvidence(string contents)
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory();
        try
        {
            string file = Path.Combine(directory.FullName, "external.json");
            await File.WriteAllTextAsync(file, contents);
            MonitoringMetrics metrics = CreateMetrics(directory.FullName, Path.Combine(directory.FullName, "missing"));

            MonitoringSnapshot snapshot = await metrics.ReadAsync();
            Assert.Equal(new MonitoringEvidence("unknown", null), snapshot.ExternalBackup);
            Assert.Null(snapshot.StorageUsedPercent);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task OversizedEvidenceBecomesUnknownAndCallerCancellationPropagates()
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory();
        try
        {
            const string valid = """{"status":"ok","measuredAtUtc":"2026-12-12T11:00:00Z"}""";
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "local.json"), valid.PadRight(1025));
            MonitoringMetrics metrics = CreateMetrics(directory.FullName);

            Assert.Equal(new MonitoringEvidence("unknown", null), (await metrics.ReadAsync()).LocalBackup);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => metrics.ReadAsync(new CancellationToken(canceled: true)));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ProbesCoreSchemaWithoutRequiringRecordsOrChangingDatabase()
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory();
        try
        {
            var connectionString = new SqliteConnectionStringBuilder
            {
                DataSource = Path.Combine(directory.FullName, "test.db"),
                Pooling = false
            };
            await using var connection = new SqliteConnection(connectionString.ToString());
            await connection.OpenAsync();
            connectionString.Mode = SqliteOpenMode.ReadOnly;
            var options = new DbContextOptionsBuilder<Pencil2DbContext>()
                .UseSqlite(connectionString.ToString()).Options;
            MonitoringMetrics metrics = CreateMetrics(dbFactory: new TestDbFactory(options));

            MonitoringSnapshot missingSchema = await metrics.ReadAsync();
            Assert.True(missingSchema.ServiceAvailable);
            Assert.False(missingSchema.DatabaseReady);
            Assert.True(missingSchema.ResponseMs >= 0);

            await using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE school_years (school_year TEXT NOT NULL)";
            await command.ExecuteNonQueryAsync();

            MonitoringSnapshot ready = await metrics.ReadAsync();
            Assert.True(ready.DatabaseReady);
            Assert.True(ready.ResponseMs >= 0);
            command.CommandText = "SELECT COUNT(*) FROM school_years";
            Assert.Equal(0L, await command.ExecuteScalarAsync());
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task MiddlewareCountsOnlyFinalServerErrorsIncludingHandledExceptions()
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddMonitoringMetrics();
        await using WebApplication app = builder.Build();
        app.UseMonitoringMetrics();
        app.UseExceptionHandler(handler => handler.Run(context =>
        {
            context.Response.StatusCode = StatusCodes.Status500InternalServerError;
            return Task.CompletedTask;
        }));
        app.MapGet("/temporary-error", async context =>
        {
            context.Response.StatusCode = StatusCodes.Status500InternalServerError;
            await Task.Yield();
            context.Response.StatusCode = StatusCodes.Status204NoContent;
        });
        app.MapGet("/handled", static Task (HttpContext _) => throw new InvalidOperationException("synthetic"));
        app.MapGet("/unavailable", () => Results.StatusCode(StatusCodes.Status503ServiceUnavailable));
        await app.StartAsync();
        using HttpClient client = app.GetTestClient();

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/missing")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.GetAsync("/temporary-error")).StatusCode);
        Assert.Equal(HttpStatusCode.InternalServerError, (await client.GetAsync("/handled")).StatusCode);
        HttpResponseMessage[] responses = await Task.WhenAll(Enumerable.Range(0, 12)
            .Select(_ => client.GetAsync("/unavailable")));
        Assert.All(responses, response => Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode));

        MonitoringSnapshot snapshot = await app.Services.GetRequiredService<MonitoringMetrics>().ReadAsync();
        Assert.Equal(13, snapshot.ErrorCount);
    }

    private static MonitoringMetrics CreateMetrics(
        string? evidenceDirectory = null,
        string? storagePath = null,
        IDbContextFactory<Pencil2DbContext>? dbFactory = null)
    {
        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["Monitoring:EvidenceDirectory"] = evidenceDirectory,
                ["Monitoring:StoragePath"] = storagePath
            }).Build();
        return new MonitoringMetrics(configuration, new FixedClock(), dbFactory);
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class TestDbFactory(DbContextOptions<Pencil2DbContext> options) : IDbContextFactory<Pencil2DbContext>
    {
        public Pencil2DbContext CreateDbContext() => new(options);
    }
}
