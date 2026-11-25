using System.Data.Common;
using System.IO;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Data.Lookups;
using Pencil2.Infrastructure.Encryption;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Lookups;

/// <summary>M34: the startup seeder reads each catalog once, not once per row.</summary>
public sealed class LookupSeederQueryCountTests
{
    private sealed class SelectCounter : DbCommandInterceptor
    {
        public int Selects { get; private set; }

        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            Count(command);
            return base.ReaderExecuting(command, eventData, result);
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Count(command);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }

        private void Count(DbCommand command)
        {
            if (command.CommandText.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase))
            {
                Selects++;
            }
        }
    }

    [Fact]
    public async Task SeedingIssuesOneSelectPerLookupCatalog()
    {
        string dbPath = Path.Combine(Path.GetTempPath(), "pencil2-seed-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            var options = new DbContextOptionsBuilder<Pencil2DbContext>()
                .UseSqlite(SqliteConnectionFactory.BuildConnectionString(dbPath))
                .Options;
            await using (var setup = new Pencil2DbContext(options))
            {
                await setup.Database.EnsureCreatedAsync();
            }

            var counter = new SelectCounter();
            options = new DbContextOptionsBuilder<Pencil2DbContext>()
                .UseSqlite(SqliteConnectionFactory.BuildConnectionString(dbPath))
                .AddInterceptors(counter)
                .Options;
            await using var db = new Pencil2DbContext(options);

            LookupSeedResult result = await LookupSeeder.SeedAsync(db);

            Assert.Equal(
                LookupSeedData.Cycles.Count + LookupSeedData.Levels.Count
                    + LookupSeedData.Subjects.Count + LookupSeedData.Streams.Count,
                result.Inserted);
            Assert.Equal(4, counter.Selects);
        }
        finally
        {
            TestDb.ClearPool(dbPath);
            try
            {
                File.Delete(dbPath);
            }
            catch (IOException)
            {
                // best effort: SQLite may still hold a handle briefly
            }
        }
    }
}
