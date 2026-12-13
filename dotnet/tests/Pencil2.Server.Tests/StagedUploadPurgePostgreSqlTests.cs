using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Pencil2.Server.ImportCenter;
using Pencil2.Server.Persistence;
using Xunit;

namespace Pencil2.Server.Tests;

public sealed class StagedUploadPurgePostgreSqlTests(Phase2PostgreSqlAcceptanceFixture fixture)
    : IClassFixture<Phase2PostgreSqlAcceptanceFixture>
{
    private sealed class PurgeClock : TimeProvider
    {
        internal DateTimeOffset Now { get; set; } = new(2040, 1, 10, 10, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [PostgreSql19Fact]
    public async Task TwoWorkersResumeTiedBatchesAndKeepTheUnexpiredFile()
    {
        using var host = fixture.CreateSecondHost();
        var factory = host.Services.GetRequiredService<IDbContextFactory<ServerOperationalDbContext>>();
        var clock = new PurgeClock();
        var root = Directory.CreateTempSubdirectory("nibras-purge-");
        try
        {
            var options = Options.Create(new StagedUploadOptions
            {
                RootDirectory = root.FullName, DefaultTtlMinutes = 10, PurgeBatchSize = 2,
            });
            var first = new FileSystemStagedUploadStore(factory, clock, options);
            var second = new FileSystemStagedUploadStore(factory, clock, options);
            async Task<string> StageAsync()
            {
                using var data = new MemoryStream("synthetic"u8.ToArray());
                var staged = await first.StageAsync(data, "test.xlsx", 1, "session", "collegial",
                    fixture.Session!.CurrentSchoolYear, "massar-roster");
                return staged.UploadId;
            }

            for (int i = 0; i < 7; i++) { await StageAsync(); }
            // Model an interruption after removing a payload but before committing its row.
            root.GetFiles("*.stage").First().Delete();
            clock.Now = clock.Now.AddMinutes(10);
            string active = await StageAsync();
            var results = await Task.WhenAll(first.PurgeWithSummaryAsync(), second.PurgeWithSummaryAsync());
            Assert.Equal(7, results.Sum(r => r.PurgedCount));
            Assert.Equal(7, results.Sum(r => r.DeletedFileCount + r.MissingFileCount));
            Assert.True(results.Sum(r => r.MissingFileCount) >= 1);
            Assert.True(results.Sum(r => r.BatchCount) >= 4);
            Assert.All(results, r => Assert.Equal(0, r.RowDeleteFailureCount + r.FileDeleteFailureCount));
            Assert.Equal(0, await first.PurgeExpiredAsync());
            await using var db = await factory.CreateDbContextAsync();
            var row = Assert.Single(await db.StagedUploads.AsNoTracking().ToListAsync());
            Assert.Equal(active, row.UploadId);
            var file = Assert.Single(root.GetFiles("*.stage"));
            Assert.Equal(row.StorageRelativePath, file.Name);
            Assert.Equal("synthetic", await File.ReadAllTextAsync(file.FullName));
        }
        finally { root.Delete(recursive: true); }
    }
}
