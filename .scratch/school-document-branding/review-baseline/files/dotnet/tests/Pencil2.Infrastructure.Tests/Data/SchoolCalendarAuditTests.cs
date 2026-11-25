using System.IO;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Data;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Data;

public sealed class SchoolCalendarAuditTests
{
    [Fact]
    public async Task ReopenKeepsOldValuesInAudit()
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = Path.Combine(Path.GetTempPath(), $"pencil2-calendar-audit-{Guid.NewGuid():N}.db");
        var factory = new Pencil2DbContextFactory(dbPath, () => (byte[])key.Clone(), true);

        try
        {
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await db.Database.MigrateAsync();
            }

            var repo = new EfSchoolYearCalendarRepository(factory);
            await repo.SaveAsync(new(
                SchoolYear: "2025/2026",
                StartDate: new DateOnly(2025, 9, 1),
                EndDate: new DateOnly(2026, 7, 31),
                ClosedAt: new DateTime(2026, 8, 1, 0, 0, 0, DateTimeKind.Utc),
                PersistedState: SchoolYearState.Closed));
            await repo.ReopenAsync(
                "2025/2026", 7, new DateTime(2026, 10, 20, 0, 0, 0, DateTimeKind.Utc),
                new DateTime(2026, 10, 23, 0, 0, 0, DateTimeKind.Utc), "first-reopen");
            await repo.ReopenAsync(
                "2025/2026", 7, new DateTime(2026, 10, 24, 0, 0, 0, DateTimeKind.Utc),
                new DateTime(2026, 10, 27, 0, 0, 0, DateTimeKind.Utc), "second-reopen");

            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                List<AuditLogEntry> entries = await db.Set<AuditLogEntry>().AsNoTracking()
                    .Where(e => e.EntityType.Contains("SchoolYearRow"))
                    .OrderBy(e => e.Id)
                    .ToListAsync();
                AuditLogEntry secondReopen = entries.Last(e => e.Action == AuditAction.Updated);

                Assert.Contains("first-reopen", secondReopen.BeforeJson);
                Assert.Contains("second-reopen", secondReopen.AfterJson);
            }
        }
        finally
        {
            TestDb.ClearPool(dbPath);
            foreach (string suffix in new[] { string.Empty, "-wal", "-shm", "-journal" })
            {
                string path = dbPath + suffix;
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
        }
    }
}
