using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Profile;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Profile;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Data;

public sealed class ProfileConcurrencyTests
{
    private static async Task<(Pencil2DbContextFactory Factory, string DbPath)> CreateDatabaseAsync()
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = Path.Combine(Path.GetTempPath(), "pencil2-profile-concurrency-" + Guid.NewGuid().ToString("N") + ".db");
        Pencil2DbContextFactory factory = new(dbPath, () => (byte[])key.Clone(), true);
        using (Pencil2DbContext context = factory.CreateDbContext())
        {
            await context.Database.MigrateAsync();
            context.Cycles.Add(new Cycle { Code = CycleCodes.Qualifiant, LabelAr = "تأهيلي" });
            context.EducationLevels.Add(new EducationLevel { LevelCode = "1", CycleCode = CycleCodes.Qualifiant, LabelAr = "الأولى" });
            context.Sections.Add(new Section
            {
                SectionCode = "TC-1",
                RawName = "TC-1",
                NormalizedName = "tc1",
                CycleCode = CycleCodes.Qualifiant,
                LevelCode = "1",
                SchoolYear = "2025/2026"
            });
            context.Students.Add(new Student
            {
                Code = "ST001",
                FullName = "Ahmed Alami",
                SchoolYear = "2025/2026",
                CycleCode = CycleCodes.Qualifiant,
                Level = "1",
                Section = "TC-1",
                Status = StudentStatus.Active,
                RegistrationType = "new"
            });
            await context.SaveChangesAsync();
        }

        return (factory, dbPath);
    }

    private static void CleanupDatabase(string dbPath)
    {
        TestDb.ClearPool(dbPath);
        string[] suffixes = ["", "-wal", "-shm", "-journal"];
        foreach (string suffix in suffixes)
        {
            string path = dbPath + suffix;
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    [Fact]
    public async Task SaveTabNewRowWithNullExpectedVersionSaves()
    {
        (Pencil2DbContextFactory factory, string dbPath) = await CreateDatabaseAsync();
        try
        {
            EfProfileRepository repo = new(factory);
            SaveTabOutcome outcome = await repo.SaveTabAsync(
                "ST001", "2025/2026", CycleCodes.Qualifiant, "social", "{\"status\":\"ok\"}", "1", expectedUpdatedAt: null);

            Assert.Equal(SaveTabStatus.Saved, outcome.Status);
            Assert.NotNull(outcome.UpdatedAt);

            IReadOnlyList<ProfileTabRow> tabs = await repo.ListTabsAsync("ST001", "2025/2026", CycleCodes.Qualifiant);
            ProfileTabRow row = Assert.Single(tabs);
            Assert.Equal("social", row.TabKey);
            Assert.Equal("{\"status\":\"ok\"}", row.DataJson);
            Assert.Equal(outcome.UpdatedAt, row.UpdatedAt);
        }
        finally
        {
            CleanupDatabase(dbPath);
        }
    }

    [Fact]
    public async Task SaveTabSequentialSavesWithoutReloadSucceed()
    {
        (Pencil2DbContextFactory factory, string dbPath) = await CreateDatabaseAsync();
        try
        {
            EfProfileRepository repo = new(factory);
            SaveTabOutcome first = await repo.SaveTabAsync(
                "ST001", "2025/2026", CycleCodes.Qualifiant, "social", "{\"v\":1}", "1", expectedUpdatedAt: null);
            Assert.Equal(SaveTabStatus.Saved, first.Status);
            Assert.NotNull(first.UpdatedAt);

            // Sequential save with first.UpdatedAt as expectedUpdatedAt without reloading from DB
            SaveTabOutcome second = await repo.SaveTabAsync(
                "ST001", "2025/2026", CycleCodes.Qualifiant, "social", "{\"v\":2}", "1", expectedUpdatedAt: first.UpdatedAt);
            Assert.Equal(SaveTabStatus.Saved, second.Status);
            Assert.NotNull(second.UpdatedAt);
            Assert.True(second.UpdatedAt >= first.UpdatedAt);
        }
        finally
        {
            CleanupDatabase(dbPath);
        }
    }

    [Fact]
    public async Task SaveTabWithStaleVersionReturnsConflict()
    {
        (Pencil2DbContextFactory factory, string dbPath) = await CreateDatabaseAsync();
        try
        {
            EfProfileRepository repo = new(factory);
            SaveTabOutcome first = await repo.SaveTabAsync(
                "ST001", "2025/2026", CycleCodes.Qualifiant, "social", "{\"v\":1}", "1", expectedUpdatedAt: null);
            Assert.Equal(SaveTabStatus.Saved, first.Status);

            SaveTabOutcome second = await repo.SaveTabAsync(
                "ST001", "2025/2026", CycleCodes.Qualifiant, "social", "{\"v\":2}", "1", expectedUpdatedAt: first.UpdatedAt);
            Assert.Equal(SaveTabStatus.Saved, second.Status);

            // Attempting to save with stale version (first.UpdatedAt instead of second.UpdatedAt)
            SaveTabOutcome stale = await repo.SaveTabAsync(
                "ST001", "2025/2026", CycleCodes.Qualifiant, "social", "{\"v\":3}", "1", expectedUpdatedAt: first.UpdatedAt);
            Assert.Equal(SaveTabStatus.Conflict, stale.Status);
        }
        finally
        {
            CleanupDatabase(dbPath);
        }
    }

    [Fact]
    public async Task SaveTabWhenRowWasCreatedSinceLoadReturnsConflict()
    {
        (Pencil2DbContextFactory factory, string dbPath) = await CreateDatabaseAsync();
        try
        {
            EfProfileRepository repo = new(factory);
            // First writer creates the row
            SaveTabOutcome first = await repo.SaveTabAsync(
                "ST001", "2025/2026", CycleCodes.Qualifiant, "social", "{\"v\":1}", "1", expectedUpdatedAt: null);
            Assert.Equal(SaveTabStatus.Saved, first.Status);

            // Second writer thought the row did not exist yet (expectedUpdatedAt: null)
            SaveTabOutcome second = await repo.SaveTabAsync(
                "ST001", "2025/2026", CycleCodes.Qualifiant, "social", "{\"v\":2}", "1", expectedUpdatedAt: null);
            Assert.Equal(SaveTabStatus.Conflict, second.Status);
        }
        finally
        {
            CleanupDatabase(dbPath);
        }
    }

    [Fact]
    public async Task ConflictWritesNoAuditRow()
    {
        (Pencil2DbContextFactory factory, string dbPath) = await CreateDatabaseAsync();
        try
        {
            EfProfileRepository repo = new(factory);
            SaveTabOutcome first = await repo.SaveTabAsync(
                "ST001", "2025/2026", CycleCodes.Qualifiant, "social", "{\"v\":1}", "1", expectedUpdatedAt: null);
            Assert.Equal(SaveTabStatus.Saved, first.Status);

            int auditCountBefore;
            using (Pencil2DbContext context = factory.CreateDbContext())
            {
                auditCountBefore = await context.AuditLog.CountAsync();
            }

            // Stale save triggers Conflict
            SaveTabOutcome stale = await repo.SaveTabAsync(
                "ST001", "2025/2026", CycleCodes.Qualifiant, "social", "{\"v\":2}", "1",
                expectedUpdatedAt: first.UpdatedAt!.Value.AddMinutes(-5));
            Assert.Equal(SaveTabStatus.Conflict, stale.Status);

            using (Pencil2DbContext context = factory.CreateDbContext())
            {
                int auditCountAfter = await context.AuditLog.CountAsync();
                Assert.Equal(auditCountBefore, auditCountAfter);
            }
        }
        finally
        {
            CleanupDatabase(dbPath);
        }
    }

    [Fact]
    public async Task ImportedRowChangeIsDetected()
    {
        (Pencil2DbContextFactory factory, string dbPath) = await CreateDatabaseAsync();
        try
        {
            EfProfileRepository repo = new(factory);
            SaveTabOutcome initial = await repo.SaveTabAsync(
                "ST001", "2025/2026", CycleCodes.Qualifiant, "social", "{\"v\":1}", "1", expectedUpdatedAt: null);
            Assert.Equal(SaveTabStatus.Saved, initial.Status);

            // Direct DB update simulating concurrent import or raw write
            using (Pencil2DbContext context = factory.CreateDbContext())
            {
                StudentProfileData? row = await context.StudentProfileData
                    .SingleAsync(r => r.StudentCode == "ST001" && r.TabKey == "social");
                row.DataJson = "{\"v\":\"imported\"}";
                row.UpdatedAt = DateTime.UtcNow.AddSeconds(10);
                await context.SaveChangesAsync();
            }

            // User tries to save using the version they loaded initially
            SaveTabOutcome userSave = await repo.SaveTabAsync(
                "ST001", "2025/2026", CycleCodes.Qualifiant, "social", "{\"v\":\"user\"}", "1",
                expectedUpdatedAt: initial.UpdatedAt);

            Assert.Equal(SaveTabStatus.Conflict, userSave.Status);
        }
        finally
        {
            CleanupDatabase(dbPath);
        }
    }
}
