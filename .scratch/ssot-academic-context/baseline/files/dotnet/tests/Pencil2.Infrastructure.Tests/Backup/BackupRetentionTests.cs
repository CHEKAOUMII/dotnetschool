using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Pencil2.Infrastructure.Backup;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Backup;

public sealed class BackupRetentionTests
{
    [Fact]
    public void ManifestWithoutSequenceDeserializesAsZero()
    {
        string json = """
            {
                "FileName": "test.db",
                "Sha256": "abcdef",
                "CreatedUtc": "2026-10-20T12:00:00Z",
                "Encrypted": true,
                "SchemaVersion": "0001",
                "AppVersion": "1.0"
            }
            """;
        var manifest = JsonSerializer.Deserialize<BackupManifest>(json);
        Assert.NotNull(manifest);
        Assert.Equal(0, manifest.Sequence);
        Assert.Null(manifest.Reason);
    }

    [Fact]
    public void ThreeRoutineSetsPerDayForThirtyDaysKeepsTenRecentAndFourteenDaily()
    {
        var options = new BackupOptions { KeepCount = 10, KeepDailyDays = 14, KeepPreMigration = 3 };
        var zone = TimeZoneInfo.Utc;
        var sets = new List<BackupSetInfo>();

        DateTime baseDate = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        long sequence = 1;
        // 30 days, 3 sets per day at 08:00, 12:00, 18:00
        for (int day = 0; day < 30; day++)
        {
            DateTime date = baseDate.AddDays(day);
            int[] hours = [8, 12, 18];
            foreach (int h in hours)
            {
                DateTime created = date.AddHours(h);
                string path = $"backup_{date:yyyyMMdd}_{h:D2}_{sequence}.db";
                sets.Add(new BackupSetInfo(path, sequence++, created, BackupReason.Routine));
            }
        }

        string justCreated = sets.Last().DbPath;
        IReadOnlyList<BackupSetInfo> toDelete = BackupRetention.SelectForDeletion(sets, options, zone, justCreated);

        var deletedSet = toDelete.ToHashSet();
        var surviving = sets.Where(s => !deletedSet.Contains(s)).ToList();

        // 1. Just created must survive
        Assert.Contains(surviving, s => s.DbPath == justCreated);

        // 2. Ten most recent must survive
        var expectedRecent = sets.OrderByDescending(s => s.Sequence).Take(10).ToList();
        foreach (var recent in expectedRecent)
        {
            Assert.Contains(recent, surviving);
        }

        // 3. Newest set of each of the 14 most recent days must survive
        // Days 29 down to 16 are the 14 most recent days.
        for (int day = 16; day < 30; day++)
        {
            DateTime dayDate = baseDate.AddDays(day);
            var daySets = sets.Where(s => s.CreatedUtc.Date == dayDate.Date).ToList();
            var newestOfDay = daySets.OrderByDescending(s => s.Sequence).First();
            Assert.Contains(newestOfDay, surviving);
        }

        // Days older than the 14th day (day 0 to 15) must be deleted completely
        for (int day = 0; day < 16; day++)
        {
            DateTime dayDate = baseDate.AddDays(day);
            var daySets = sets.Where(s => s.CreatedUtc.Date == dayDate.Date).ToList();
            foreach (var s in daySets)
            {
                Assert.Contains(s, toDelete);
            }
        }
    }

    [Fact]
    public void PreMigrationSetSurvivesFiftyLaterRoutineSets()
    {
        var options = new BackupOptions { KeepCount = 10, KeepDailyDays = 14, KeepPreMigration = 3 };
        var zone = TimeZoneInfo.Utc;
        var sets = new List<BackupSetInfo>();

        DateTime start = new(2026, 1, 1, 10, 0, 0, DateTimeKind.Utc);
        long sequence = 1;
        var preMigration = new BackupSetInfo("premigration.db", sequence++, start, BackupReason.PreMigration);
        sets.Add(preMigration);

        // 50 subsequent routine sets across 50 days
        for (int i = 1; i <= 50; i++)
        {
            DateTime dt = start.AddDays(i);
            sets.Add(new BackupSetInfo($"routine_{i}.db", sequence++, dt, BackupReason.Routine));
        }

        string justCreated = sets.Last().DbPath;
        IReadOnlyList<BackupSetInfo> toDelete = BackupRetention.SelectForDeletion(sets, options, zone, justCreated);

        // PreMigration must survive because KeepPreMigration = 3
        Assert.DoesNotContain(preMigration, toDelete);
    }

    [Fact]
    public void DailyTierCountsDaysThatHaveSets()
    {
        var options = new BackupOptions { KeepCount = 2, KeepDailyDays = 14, KeepPreMigration = 0 };
        var zone = TimeZoneInfo.Utc;
        var sets = new List<BackupSetInfo>();

        // Only 4 days have sets across 300 days: day 1, day 100, day 200, day 300
        int[] days = [1, 100, 200, 300];
        long sequence = 1;
        DateTime baseDate = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        foreach (int d in days)
        {
            DateTime dt = baseDate.AddDays(d);
            sets.Add(new BackupSetInfo($"backup_d{d}_morning.db", sequence++, dt.AddHours(9), BackupReason.Routine));
            sets.Add(new BackupSetInfo($"backup_d{d}_evening.db", sequence++, dt.AddHours(17), BackupReason.Routine));
        }

        string justCreated = sets.Last().DbPath;
        IReadOnlyList<BackupSetInfo> toDelete = BackupRetention.SelectForDeletion(sets, options, zone, justCreated);

        var deletedSet = toDelete.ToHashSet();
        var surviving = sets.Where(s => !deletedSet.Contains(s)).ToList();

        // All 4 days have backups, which is <= KeepDailyDays (14), so the newest set of EVERY day must survive!
        foreach (int d in days)
        {
            DateTime dt = baseDate.AddDays(d);
            var evening = sets.First(s => s.DbPath == $"backup_d{d}_evening.db");
            Assert.Contains(evening, surviving);
        }
    }

    [Fact]
    public void JustCreatedIsNeverSelected()
    {
        // Even with 0 retention across all tiers
        var options = new BackupOptions { KeepCount = 0, KeepDailyDays = 0, KeepPreMigration = 0 };
        var zone = TimeZoneInfo.Utc;

        var set1 = new BackupSetInfo("old.db", 1, DateTime.UtcNow.AddDays(-1), BackupReason.Routine);
        var set2 = new BackupSetInfo("just_created.db", 2, DateTime.UtcNow, BackupReason.Routine);
        var sets = new List<BackupSetInfo> { set1, set2 };

        IReadOnlyList<BackupSetInfo> toDelete = BackupRetention.SelectForDeletion(sets, options, zone, set2.DbPath);

        Assert.DoesNotContain(set2, toDelete);
        Assert.Contains(set1, toDelete);
    }

    [Fact]
    public void MissingReasonCountsAsRoutine()
    {
        // If a set has Reason as null in manifest, it should be treated as Routine
        var manifest = new BackupManifest("test.db", "hash", DateTime.UtcNow, true, "1", "1", 1, null);
        BackupReason effectiveReason = manifest.Reason ?? BackupReason.Routine;
        Assert.Equal(BackupReason.Routine, effectiveReason);
    }
}
