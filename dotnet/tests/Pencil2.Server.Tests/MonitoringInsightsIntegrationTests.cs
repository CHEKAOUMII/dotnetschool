using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Monitoring;
using Xunit;

namespace Pencil2.Server.Tests;

public sealed class MonitoringInsightsIntegrationTests
{
    [Fact]
    public void NestedPlanExportsOnlyCountsAndRootCost()
    {
        var summary = PlanInsightsReader.Summarize("sample", """
            [{"Plan":{"Node Type":"Append","Total Cost":14.25,"Plans":[
              {"Node Type":"Seq Scan","Filter":"private-value"},
              {"Node Type":"Index Only Scan","Index Name":"private-index"},
              {"Node Type":"Bitmap Heap Scan","Plans":[{"Node Type":"Bitmap Index Scan"}]}
            ]}}]
            """);
        Assert.Equal(new PlanSummary("sample", 1, 2, 14.25), summary);
        Assert.DoesNotContain("private", JsonSerializer.Serialize(summary));
    }

    [PostgreSql19Fact]
    public async Task RealPlansCommandsAndLockEdgesDoNotRequireStatementStatistics()
    {
        string admin = Environment.GetEnvironmentVariable(Phase2PostgreSqlAcceptanceFixture.ConnectionStringVariable)!;
        string name = "pencil2_phase2_" + Guid.NewGuid().ToString("N");
        string cs = await Phase2NpgsqlAdmin.CreateDisposableDatabaseAsync(admin, name);
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var ct = deadline.Token;
            var factory = Pencil2DbContextFactory.CreatePostgreSql(cs);
            await using var db = factory.CreateDbContext();
            await db.Database.MigrateAsync(ct);
            using var planReader = new PlanInsightsReader(TimeProvider.System, factory);
            var plans = await planReader.ReadAsync(ct);
            Assert.NotNull(plans);
            Assert.Equal(3, plans.Count);
            Assert.All(plans, p => Assert.True(p.TotalCost > 0));
            Assert.DoesNotContain("MONITOR_EXAMPLE", JsonSerializer.Serialize(plans));

            await using var services = new ServiceCollection().AddMonitoringMetrics().BuildServiceProvider();
            var observer = services.GetRequiredService<RequestDbMetrics>();
            var http = new DefaultHttpContext();
            http.Request.Path = "/api/v1/grades/store/save";
            await observer.ObserveAsync(http, async _ =>
            {
                await db.Database.ExecuteSqlRawAsync("SELECT 1", ct);
                await db.Database.ExecuteSqlRawAsync("SELECT 2", ct);
            });
            var module = Assert.Single(observer.Read().Modules);
            Assert.Equal("grades-save", module.Name);
            Assert.Equal(2, module.Commands);
            Assert.True(module.DbMs > 0);

            var reader = new QueryInsightsReader(factory);
            var usage = await reader.ReadAsync(ct);
            Assert.Null(usage.Queries);
            Assert.NotEmpty(usage.Tables!);
            await using var owner = new NpgsqlConnection(cs);
            await owner.OpenAsync(ct);
            await using var preload = new NpgsqlCommand("SHOW shared_preload_libraries", owner);
            if ((await preload.ExecuteScalarAsync(ct) as string)?.Contains("pg_stat_statements", StringComparison.Ordinal) == true)
            {
                await using var setup = new NpgsqlCommand("CREATE EXTENSION pg_stat_statements", owner);
                await setup.ExecuteNonQueryAsync(ct);
                var enabled = await new QueryInsightsReader(factory).ReadAsync(ct);
                Assert.NotEmpty(enabled.Queries!);
                Assert.DoesNotContain("SELECT", JsonSerializer.Serialize(enabled.Queries));
            }

            await using var waiter = new NpgsqlConnection(cs);
            await waiter.OpenAsync(ct);
            await using var transaction = await owner.BeginTransactionAsync(ct);
            const string sql = "SELECT pg_advisory_xact_lock(11773)";
            await using var hold = new NpgsqlCommand(sql, owner, transaction);
            await hold.ExecuteNonQueryAsync(ct);
            await using var wait = new NpgsqlCommand(sql, waiter);
            var pending = wait.ExecuteNonQueryAsync(ct);
            try
            {
                var locks = new LockInsightsReader(factory);
                using var poll = new PeriodicTimer(TimeSpan.FromMilliseconds(50));
                for (int i = 0; i < 40; i++)
                {
                    var current = await locks.ReadAsync(ct);
                    Assert.NotNull(current.Locks);
                    if (current.Locks.Any(edge => edge.WaitingPid == waiter.ProcessID
                        && edge.BlockingPid == owner.ProcessID && edge.WaitMs > 0)) { return; }
                    await poll.WaitForNextTickAsync(ct);
                }
                Assert.Fail("Did not observe the synthetic lock wait.");
            }
            finally
            {
                await transaction.RollbackAsync(ct);
                await pending;
            }
        }
        finally
        {
            await Phase2NpgsqlAdmin.DropDisposableDatabaseAsync(admin, name);
        }
    }
}
