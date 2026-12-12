// Task 21 / D-RF9: Modified audit rows carry only the changed columns (plus
// the key), and the retention purge deletes aged rows chunked while recording
// itself as exactly one Purged row.
using System.IO;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.SettingsMin;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Identity;
using Pencil2.Domain.Lookups;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Data;

public sealed class AuditRetentionTests
{
    private sealed class FixedUser(long id) : ICurrentUser
    {
        public long? UserId => id;

        public string? UserName => "tester";
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static string NewDbPath() =>
        Path.Combine(Path.GetTempPath(), "pencil2-audit-retention-" + Guid.NewGuid().ToString("N") + ".db");

    private static Pencil2DbContextFactory Factory(string dbPath) =>
        new(dbPath, () => null, encryptionEnabled: false, TimeProvider.System, new FixedUser(7));

    private static async Task MigrateAsync(Pencil2DbContextFactory factory)
    {
        await using Pencil2DbContext db = factory.CreateDbContext();
        await db.Database.MigrateAsync();
        db.Cycles.AddRange(
            new Cycle { Code = CycleCodes.Collegial, LabelAr = "إعدادي", IsActive = true },
            new Cycle { Code = CycleCodes.Qualifiant, LabelAr = "تأهيلي", IsActive = true });
        await db.SaveChangesAsync();
    }

    private static void Cleanup(string dbPath)
    {
        TestDb.ClearPool(dbPath);
        foreach (string suffix in new[] { string.Empty, "-wal", "-shm", "-journal" })
        {
            try
            {
                File.Delete(dbPath + suffix);
            }
            catch (IOException)
            {
                // best effort: SQLite may still hold a handle briefly
            }
        }
    }

    private static async Task<int> LastAuditIdAsync(Pencil2DbContext db) =>
        await db.AuditLog.AsNoTracking().OrderByDescending(a => a.Id)
            .Select(a => a.Id).FirstOrDefaultAsync();

    [Fact]
    public async Task UpdatingOneFieldWritesOnlyThatColumnAndTheKey()
    {
        string dbPath = NewDbPath();
        Pencil2DbContextFactory factory = Factory(dbPath);
        try
        {
            await MigrateAsync(factory);
            long userId;
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                var user = new UserAccount { Name = "Sara", FullName = "Sara", Role = "specialiste", Email = "sara@example.test" };
                db.Users.Add(user);
                await db.SaveChangesAsync();
                userId = user.Id;
            }

            int watermark;
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                watermark = await LastAuditIdAsync(db);
            }

            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                UserAccount loaded = await db.Users.SingleAsync(u => u.Id == userId);
                loaded.Name = "Sara B.";
                await db.SaveChangesAsync();
            }

            await using Pencil2DbContext verify = factory.CreateDbContext();
            AuditLogEntry row = await verify.AuditLog.AsNoTracking().SingleAsync(a => a.Id > watermark);

            Assert.Equal(AuditAction.Updated, row.Action);
            using JsonDocument before = JsonDocument.Parse(row.BeforeJson!);
            using JsonDocument after = JsonDocument.Parse(row.AfterJson!);

            Assert.Equal("Sara", before.RootElement.GetProperty("Name").GetString());
            Assert.Equal("Sara B.", after.RootElement.GetProperty("Name").GetString());
            Assert.Equal(userId, before.RootElement.GetProperty("Id").GetInt64());
            Assert.Equal(userId, after.RootElement.GetProperty("Id").GetInt64());

            // Unchanged business columns are no longer duplicated into the row.
            Assert.False(before.RootElement.TryGetProperty("Role", out _));
            Assert.False(after.RootElement.TryGetProperty("Role", out _));
            Assert.False(before.RootElement.TryGetProperty("Email", out _));
            Assert.False(after.RootElement.TryGetProperty("Email", out _));
        }
        finally
        {
            Cleanup(dbPath);
        }
    }

    [Fact]
    public async Task PurgeWithTheDefaultWindowDeletesAgedRowsAndWritesOnePurgedRow()
    {
        string dbPath = NewDbPath();
        Pencil2DbContextFactory factory = Factory(dbPath);
        try
        {
            await MigrateAsync(factory);
            // One hour ahead of the real clock, so rows the migrations wrote at
            // system-now always sit inside the retention window.
            var clock = new FixedTime(DateTimeOffset.UtcNow.AddHours(1));
            var scope = new AmbientDbScope(factory);
            var service = new AuditRetentionService(scope, new EfSettingsStore(factory, scope), clock);

            var aged = new AuditLogEntry
            {
                UtcAt = clock.GetUtcNow().UtcDateTime.AddDays(-731),
                Action = AuditAction.Updated,
                EntityType = "Student",
                EntityId = "1",
            };
            var fresh = new AuditLogEntry
            {
                UtcAt = clock.GetUtcNow().UtcDateTime.AddDays(-729),
                Action = AuditAction.Updated,
                EntityType = "Student",
                EntityId = "2",
            };
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                db.AuditLog.AddRange(aged, fresh);
                await db.SaveChangesAsync();
            }

            int purged = await service.PurgeAsync();

            Assert.Equal(1, purged);
            await using Pencil2DbContext verify = factory.CreateDbContext();
            Assert.False(await verify.AuditLog.AsNoTracking().AnyAsync(a => a.EntityId == "1" && a.EntityType == "Student"));
            Assert.True(await verify.AuditLog.AsNoTracking().AnyAsync(a => a.EntityId == "2" && a.EntityType == "Student"));

            AuditLogEntry purgedRow = await verify.AuditLog.AsNoTracking()
                .SingleAsync(a => a.Action == AuditAction.Purged);
            using JsonDocument json = JsonDocument.Parse(purgedRow.AfterJson!);
            Assert.Equal(1, json.RootElement.GetProperty("purgedRows").GetInt32());
        }
        finally
        {
            Cleanup(dbPath);
        }
    }

    [Fact]
    public async Task TheConfiguredRetentionSettingShortensTheWindow()
    {
        string dbPath = NewDbPath();
        Pencil2DbContextFactory factory = Factory(dbPath);
        try
        {
            await MigrateAsync(factory);
            var clock = new FixedTime(DateTimeOffset.UtcNow.AddHours(1));
            var scope = new AmbientDbScope(factory);
            var settings = new EfSettingsStore(factory, scope);
            await settings.SetAsync(AllowedSettingsKeys.SystemLogsRetentionDays, "400");
            var service = new AuditRetentionService(scope, settings, clock);

            var fourHundredOneDays = new AuditLogEntry
            {
                UtcAt = clock.GetUtcNow().UtcDateTime.AddDays(-401),
                Action = AuditAction.Updated,
                EntityType = "Student",
                EntityId = "old",
            };
            var threeHundredNinetyNineDays = new AuditLogEntry
            {
                UtcAt = clock.GetUtcNow().UtcDateTime.AddDays(-399),
                Action = AuditAction.Updated,
                EntityType = "Student",
                EntityId = "new",
            };
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                db.AuditLog.AddRange(fourHundredOneDays, threeHundredNinetyNineDays);
                await db.SaveChangesAsync();
            }

            int purged = await service.PurgeAsync();

            Assert.Equal(1, purged);
            await using Pencil2DbContext verify = factory.CreateDbContext();
            Assert.False(await verify.AuditLog.AsNoTracking().AnyAsync(a => a.EntityId == "old"));
            Assert.True(await verify.AuditLog.AsNoTracking().AnyAsync(a => a.EntityId == "new"));
        }
        finally
        {
            Cleanup(dbPath);
        }
    }

    [Fact]
    public async Task PurgeWithStoredValueOneKeepsRowsYoungerThanAYear()
    {
        string dbPath = NewDbPath();
        Pencil2DbContextFactory factory = Factory(dbPath);
        try
        {
            await MigrateAsync(factory);
            var clock = new FixedTime(DateTimeOffset.UtcNow.AddHours(1));
            var scope = new AmbientDbScope(factory);
            var settings = new EfSettingsStore(factory, scope);
            await settings.SetAsync(AllowedSettingsKeys.SystemLogsRetentionDays, "1");
            var service = new AuditRetentionService(scope, settings, clock);

            var olderThanAYear = new AuditLogEntry
            {
                UtcAt = clock.GetUtcNow().UtcDateTime.AddDays(-366),
                Action = AuditAction.Updated,
                EntityType = "Student",
                EntityId = "old",
            };
            var youngerThanAYear = new AuditLogEntry
            {
                UtcAt = clock.GetUtcNow().UtcDateTime.AddDays(-300),
                Action = AuditAction.Updated,
                EntityType = "Student",
                EntityId = "young",
            };
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                db.AuditLog.AddRange(olderThanAYear, youngerThanAYear);
                await db.SaveChangesAsync();
            }

            int purged = await service.PurgeAsync();

            Assert.Equal(1, purged);
            await using Pencil2DbContext verify = factory.CreateDbContext();
            Assert.False(await verify.AuditLog.AsNoTracking().AnyAsync(a => a.EntityId == "old"));
            Assert.True(await verify.AuditLog.AsNoTracking().AnyAsync(a => a.EntityId == "young"));
        }
        finally
        {
            Cleanup(dbPath);
        }
    }

    [Theory]
    [InlineData("0", 730)]
    [InlineData("1", 365)]
    [InlineData("364", 365)]
    [InlineData("365", 365)]
    [InlineData("730", 730)]
    [InlineData("", 730)]
    [InlineData("abc", 730)]
    [InlineData(null, 730)]
    [InlineData("-5", 730)]
    [InlineData("3650", 3650)]
    public void UnsetOrInvalidRetentionFallsBackToTheDefault(string? configured, int expected) =>
        Assert.Equal(expected, AuditRetentionService.ResolveRetentionDays(configured));
}
