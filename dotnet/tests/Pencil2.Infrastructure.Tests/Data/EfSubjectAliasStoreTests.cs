using System.IO;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Data;

public sealed class EfSubjectAliasStoreTests
{
    [Fact]
    public async Task UpsertAndListByCycleInsertUpdateAndIsolateCycles()
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = Path.Combine(Path.GetTempPath(), "pencil2-subject-alias-" + Guid.NewGuid().ToString("N") + ".db");
        Pencil2DbContextFactory factory = new(dbPath, () => (byte[])key.Clone(), true);
        try
        {
            await using (Pencil2DbContext context = factory.CreateDbContext())
            {
                await context.Database.MigrateAsync();
                context.Cycles.AddRange(
                    new Cycle { Code = CycleCodes.Collegial, LabelAr = "الثانوي الإعدادي" },
                    new Cycle { Code = CycleCodes.Qualifiant, LabelAr = "الثانوي التأهيلي" });
                await context.SaveChangesAsync();
            }

            EfSubjectAliasStore store = new(factory);

            // 1. Insert new alias in Collegial (auto-creates missing EducationSubject FK row)
            await store.UpsertAsync(CycleCodes.Collegial, "علوم 4", "EARTH_SCIENCES", "manual:fet");

            IReadOnlyList<SubjectAlias> collegialAliases = await store.ListByCycleAsync(CycleCodes.Collegial);
            SubjectAlias saved = Assert.Single(collegialAliases, a => a.RawAlias == "علوم 4");
            Assert.Equal("EARTH_SCIENCES", saved.SubjectCode);
            Assert.Equal("manual:fet", saved.Source);
            Assert.Equal(LookupNormalizer.Normalize("علوم 4"), saved.NormalizedAlias);

            // 2. Cycle isolation: Qualifiant does not receive the Collegial alias
            IReadOnlyList<SubjectAlias> qualifiantAliases = await store.ListByCycleAsync(CycleCodes.Qualifiant);
            Assert.DoesNotContain(qualifiantAliases, a => a.NormalizedAlias == saved.NormalizedAlias);

            // 3. Upsert existing alias updates SubjectCode without duplicating rows
            await store.UpsertAsync(CycleCodes.Collegial, "علوم 4", "PHYSICS_CHEMISTRY", "manual:fet");

            IReadOnlyList<SubjectAlias> updatedList = await store.ListByCycleAsync(CycleCodes.Collegial);
            SubjectAlias updated = Assert.Single(updatedList, a => a.NormalizedAlias == saved.NormalizedAlias);
            Assert.Equal("PHYSICS_CHEMISTRY", updated.SubjectCode);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (File.Exists(dbPath))
            {
                File.Delete(dbPath);
            }
        }
    }
}
