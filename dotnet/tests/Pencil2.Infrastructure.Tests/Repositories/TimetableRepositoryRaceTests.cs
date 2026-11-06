using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Pencil2.Application.Timetable;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Repositories;

public sealed class TimetableRepositoryRaceTests
{
    private const string Year = "2025/2026";
    private const string Cycle = CycleCodes.Qualifiant;

    [Fact]
    public async Task StaleTrackedWriteTranslatesConflictAndPreservesWinner()
    {
        await using var db = await Database.CreateAsync();
        await db.Store.UpsertAsync(Year, Cycle, "initial");
        await using var first = db.Context();
        await using var stale = db.Context();
        var original = await first.TimetableData.SingleAsync();
        await stale.TimetableData.SingleAsync();
        await Store(first).UpsertAsync(Year, Cycle, "winner", 1, original.GenerationId);
        var error = await Assert.ThrowsAsync<TimetableConcurrencyException>(() =>
            Store(stale).UpsertAsync(Year, Cycle, "loser", 1, original.GenerationId));
        Assert.IsType<DbUpdateConcurrencyException>(error.InnerException);
        var saved = await db.Store.GetAsync(Year, Cycle);
        Assert.Equal("winner", saved!.DataJson);
        Assert.Equal(2, saved.Revision);
    }

    [Fact]
    public async Task StaleTrackedDeleteTranslatesConflictAndPreservesUpdatedRow()
    {
        await using var db = await Database.CreateAsync();
        await db.Store.UpsertAsync(Year, Cycle, "initial");
        await using var stale = db.Context();
        await stale.TimetableData.SingleAsync();
        await db.Store.UpsertAsync(Year, Cycle, "updated");
        var error = await Assert.ThrowsAsync<TimetableConcurrencyException>(() => Store(stale).DeleteAsync(Year, Cycle));
        Assert.IsType<DbUpdateConcurrencyException>(error.InnerException);
        var saved = await db.Store.GetAsync(Year, Cycle);
        Assert.Equal("updated", saved!.DataJson);
        Assert.Equal(2, saved.Revision);
    }

    [Fact]
    public async Task ConcurrentCreateTranslatesUniqueViolationAndPreservesWinner()
    {
        await using var db = await Database.CreateAsync();
        await using var losing = db.Context(new InsertWinner(db.Store));
        var error = await Assert.ThrowsAsync<TimetableConcurrencyException>(() =>
            Store(losing).UpsertAsync(Year, Cycle, "loser", 0));
        Assert.IsType<DbUpdateException>(error.InnerException);
        var saved = await db.Store.GetAsync(Year, Cycle);
        Assert.Equal("winner", saved!.DataJson);
        Assert.Equal(1, saved.Revision);
        await Assert.ThrowsAsync<TimetableConcurrencyException>(() => db.Store.UpsertAsync(Year, Cycle, "overwrite", 0));
        Assert.Equal("winner", (await db.Store.GetAsync(Year, Cycle))!.DataJson);
    }

    [Fact]
    public async Task RecreatedRowRejectsOldGenerationEvenAtSameRevision()
    {
        await using var db = await Database.CreateAsync();
        await db.Store.UpsertAsync(Year, Cycle, "old");
        var old = await db.Store.GetAsync(Year, Cycle);
        await db.Store.DeleteAsync(Year, Cycle);
        await db.Store.UpsertAsync(Year, Cycle, "new", 0);
        await Assert.ThrowsAsync<TimetableConcurrencyException>(() =>
            db.Store.UpsertAsync(Year, Cycle, "stale", 1, old!.GenerationId));
        var saved = await db.Store.GetAsync(Year, Cycle);
        Assert.Equal("new", saved!.DataJson);
        Assert.Equal(1, saved.Revision);
        Assert.NotEqual(old!.GenerationId, saved.GenerationId);
    }

    private static EfTimetableDataStore Store(Pencil2DbContext context) => new(new PinnedFactory(context));
    private sealed class PinnedFactory(Pencil2DbContext context) : IDbContextFactory<Pencil2DbContext>
    {
        public Pencil2DbContext CreateDbContext() => context;
    }

    private sealed class InsertWinner(EfTimetableDataStore store) : SaveChangesInterceptor
    {
        private bool _done;
        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (!_done)
            {
                _done = true;
                await store.UpsertAsync(Year, Cycle, "winner", cancellationToken);
            }
            return result;
        }
    }

    private sealed class Database(string path) : IAsyncDisposable
    {
        private readonly Pencil2DbContextFactory _factory = new(path, () => null, false);
        public EfTimetableDataStore Store => new(_factory);
        public Pencil2DbContext Context(params IInterceptor[] interceptors) => new(
            new DbContextOptionsBuilder<Pencil2DbContext>().UseSqlite($"Data Source={path}")
                .AddInterceptors(interceptors).Options);
        public static async Task<Database> CreateAsync()
        {
            var db = new Database(Path.Combine(Path.GetTempPath(), $"timetable-race-{Guid.NewGuid():N}.db"));
            await using var context = db._factory.CreateDbContext();
            await context.Database.MigrateAsync();
            context.Cycles.Add(new Cycle { Code = Cycle, LabelAr = "التأهيلي" });
            await context.SaveChangesAsync();
            return db;
        }
        public ValueTask DisposeAsync()
        {
            TestDb.ClearPool(path);
            using var pinnedConnection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path}");
            Microsoft.Data.Sqlite.SqliteConnection.ClearPool(pinnedConnection);
            foreach (string suffix in new[] { "", "-wal", "-shm", "-journal" }) { File.Delete(path + suffix); }
            return ValueTask.CompletedTask;
        }
    }
}


