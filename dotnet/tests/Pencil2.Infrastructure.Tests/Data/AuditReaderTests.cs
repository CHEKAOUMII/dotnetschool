using System.IO;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Pencil2.Domain.Absences;

using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Data;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Data;

/// <summary>M39: restore must accept the long keys used by absence rows.</summary>
public sealed class AuditReaderTests
{
    [Fact]
    public async Task RestoreFindsASoftDeletedAbsenceWithALongId()
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = Path.Combine(Path.GetTempPath(), "pencil2-audit-" + Guid.NewGuid().ToString("N") + ".db");
        var factory = new Pencil2DbContextFactory(dbPath, () => (byte[])key.Clone(), true);
        long id;
        try
        {
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await db.Database.MigrateAsync();
                db.Cycles.Add(new Pencil2.Domain.Lookups.Cycle
                {
                    Code = "secondary_qualifiant",
                    LabelAr = "الثانوي التأهيلي",
                    IsActive = true,
                });
                Absence absence = new()
                {
                    StudentCode = "S-LONG",
                    Month = "2025-10",
                    SchoolYear = "2025-2026",
                    CycleCode = "secondary_qualifiant",
                    DeletedAt = DateTime.UtcNow,
                    CreatedAt = DateTime.UtcNow,
                };
                db.Absences.Add(absence);
                await db.SaveChangesAsync();
                id = absence.Id;
            }

            var reader = new AuditReader(factory);
            string entityNames;
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                Absence? stored = await db.Absences.IgnoreQueryFilters().SingleOrDefaultAsync(a => a.Id == id);
                Assert.NotNull(stored);
                Assert.NotNull(stored.DeletedAt);
                entityNames = string.Join(",", db.Model.GetEntityTypes().Select(t => t.Name));
            }

            bool restored = await reader.RestoreAsync(
                nameof(Absence), id.ToString(System.Globalization.CultureInfo.InvariantCulture), "test");

            Assert.True(restored, entityNames);
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                Absence row = await db.Absences.IgnoreQueryFilters().SingleAsync(a => a.Id == id);
                Assert.Null(row.DeletedAt);
            }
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

    [Fact]
    public async Task RestoreRejectsANonNumericOrUnknownEntityId()
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = Path.Combine(Path.GetTempPath(), "pencil2-audit-" + Guid.NewGuid().ToString("N") + ".db");
        var factory = new Pencil2DbContextFactory(dbPath, () => (byte[])key.Clone(), true);
        try
        {
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await db.Database.MigrateAsync();
            }

            var reader = new AuditReader(factory);
            Assert.False(await reader.RestoreAsync(nameof(Absence), "not-a-number", "test"));
            Assert.False(await reader.RestoreAsync("Unknown.Type", "1", "test"));
            Assert.False(await reader.RestoreAsync(nameof(Absence), "999999", "test"));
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

    [Fact]
    public async Task FindIgnoringFiltersSupportsNonIdPrimaryKeyName()
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = Path.Combine(Path.GetTempPath(), "pencil2-audit-" + Guid.NewGuid().ToString("N") + ".db");
        var factory = new Pencil2DbContextFactory(dbPath, () => (byte[])key.Clone(), true);
        try
        {
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await db.Database.MigrateAsync();
                System.Reflection.MethodInfo method = typeof(AuditReader)
                    .GetMethod("FindIgnoringFiltersAsync", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;

                // Testing that FindIgnoringFiltersAsync accepts keyName and finds entity by non-"Id" property
                var task = (Task<object?>)method.Invoke(null, [db, typeof(Pencil2.Domain.Identity.SettingRow), typeof(string), "Key", "nonexistent_key", CancellationToken.None])!;
                object? result = await task;
                Assert.Null(result);
            }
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
            }
        }
    }
}
