using System.IO;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Data.Lookups;
using Pencil2.Infrastructure.Data.StageRules;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Data;

public sealed class ClosedYearBackstopTests
{
    private const string ActiveYear = "2026/2027";
    private const string ClosedYear = "2025/2026";

    private sealed class ClosedCalendarSnapshot : ISchoolYearCalendarSnapshot
    {
        public bool IsClosed(string schoolYear) =>
            string.Equals(schoolYear, ClosedYear, StringComparison.OrdinalIgnoreCase);
    }

    private static Pencil2DbContextFactory CreateFactory(
        string dbPath,
        byte[] key,
        Func<ISchoolYearCalendarSnapshot?>? snapshotAccessor) =>
        new(dbPath, () => (byte[])key.Clone(), true, snapshotAccessor: snapshotAccessor);

    private static async Task MigrateAsync(Pencil2DbContextFactory factory)
    {
        await using Pencil2DbContext db = factory.CreateDbContext();
        await db.Database.MigrateAsync();
    }

    private static void DeleteDatabase(string dbPath)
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

    private static Student NewStudent(string code, string year) =>
        new()
        {
            Code = code,
            FullName = "تلميذ اختبار",
            SchoolYear = year,
            CycleCode = "C",
        };

    private static async Task SeedCycleAsync(Pencil2DbContext db)
    {
        db.Set<Cycle>().Add(new Cycle { Code = "C", LabelAr = "حلقة" });
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task LetterWriteLooksUpTheYearOfItsTransfer()
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string path = Path.Combine(Path.GetTempPath(), $"pencil2-letter-backstop-{Guid.NewGuid():N}.db");
        try
        {
            var setup = CreateFactory(path, key, null);
            await MigrateAsync(setup);
            int ownerId;
            await using (Pencil2DbContext db = setup.CreateDbContext())
            {
                await SeedCycleAsync(db);
                var owner = new StudentTransfer { CycleCode = "C", SchoolYear = ClosedYear, Direction = MovementType.Arrival };
                db.StudentTransfers.Add(owner);
                await db.SaveChangesAsync();
                ownerId = owner.Id;
            }

            await using var guarded = CreateFactory(path, key, () => new ClosedCalendarSnapshot()).CreateDbContext();
            guarded.Set<SchoolFileLetter>().Add(new SchoolFileLetter { TransferId = ownerId, BatchId = Guid.NewGuid() });
            BusinessRuleException error = await Assert.ThrowsAsync<BusinessRuleException>(() => guarded.SaveChangesAsync());
            Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, error.Code);
        }
        finally
        {
            DeleteDatabase(path);
        }
    }

    [Fact]
    public void DirectInsertIntoClosedYearIsRefused()
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = Path.Combine(Path.GetTempPath(), $"pencil2-backstop-{Guid.NewGuid():N}.db");
        var factory = CreateFactory(dbPath, key, () => new ClosedCalendarSnapshot());

        try
        {
            using (Pencil2DbContext db = factory.CreateDbContext())
            {
                db.Database.Migrate();
                db.Set<Student>().Add(NewStudent("S1", ClosedYear));

                BusinessRuleException ex = Assert.Throws<BusinessRuleException>(() => db.SaveChanges());
                Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, ex.Code);
            }

            using (Pencil2DbContext db = factory.CreateDbContext())
            {
                Assert.Empty(db.Set<Student>().AsNoTracking().ToList());
            }
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task ModifiedRowMovedIntoClosedYearIsRefused()
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = Path.Combine(Path.GetTempPath(), $"pencil2-backstop-{Guid.NewGuid():N}.db");
        var factory = CreateFactory(dbPath, key, () => new ClosedCalendarSnapshot());

        try
        {
            await MigrateAsync(factory);
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await SeedCycleAsync(db);
                db.Absences.Add(new Pencil2.Domain.Absences.Absence
                {
                    StudentCode = "S1",
                    Month = "2026-10",
                    SchoolYear = ActiveYear,
                    CycleCode = "C",
                });
                await db.SaveChangesAsync();
            }

            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                Pencil2.Domain.Absences.Absence row = await db.Absences.SingleAsync(a => a.StudentCode == "S1");
                row.SchoolYear = ClosedYear;

                BusinessRuleException ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
                    db.SaveChangesAsync());
                Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, ex.Code);
            }
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task ModifiedRowMovedOutOfClosedYearIsRefused()
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = Path.Combine(Path.GetTempPath(), $"pencil2-backstop-{Guid.NewGuid():N}.db");
        var unwatched = new Pencil2DbContextFactory(dbPath, () => (byte[])key.Clone(), true);
        var watched = CreateFactory(dbPath, key, () => new ClosedCalendarSnapshot());

        try
        {
            await MigrateAsync(unwatched);
            await using (Pencil2DbContext db = unwatched.CreateDbContext())
            {
                await SeedCycleAsync(db);
                db.Absences.Add(new Pencil2.Domain.Absences.Absence
                {
                    StudentCode = "S1",
                    Month = "2025-10",
                    SchoolYear = ClosedYear,
                    CycleCode = "C",
                });
                await db.SaveChangesAsync();
            }

            await using (Pencil2DbContext db = watched.CreateDbContext())
            {
                Pencil2.Domain.Absences.Absence row = await db.Absences.SingleAsync(a => a.StudentCode == "S1");
                row.SchoolYear = ActiveYear;

                BusinessRuleException ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
                    db.SaveChangesAsync());
                Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, ex.Code);
            }
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task WriteWithNoSnapshotIsRefused()
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = Path.Combine(Path.GetTempPath(), $"pencil2-backstop-{Guid.NewGuid():N}.db");
        var factory = CreateFactory(dbPath, key, () => null);

        try
        {
            await MigrateAsync(factory);
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                db.Set<Student>().Add(NewStudent("S1", ActiveYear));

                BusinessRuleException ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
                    db.SaveChangesAsync());
                Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, ex.Code);
            }
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task OpenYearWriteSucceeds()
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = Path.Combine(Path.GetTempPath(), $"pencil2-backstop-{Guid.NewGuid():N}.db");
        var factory = CreateFactory(dbPath, key, () => new ClosedCalendarSnapshot());

        try
        {
            await MigrateAsync(factory);
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await SeedCycleAsync(db);
                db.Set<Student>().Add(NewStudent("S1", ActiveYear));
                await db.SaveChangesAsync();
            }

            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                Student row = await db.Set<Student>().AsNoTracking().SingleAsync(s => s.Code == "S1");
                Assert.Equal(ActiveYear, row.SchoolYear);
            }
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task AllowlistedSchoolYearsWriteSucceeds()
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = Path.Combine(Path.GetTempPath(), $"pencil2-backstop-{Guid.NewGuid():N}.db");
        var factory = CreateFactory(dbPath, key, () => new ClosedCalendarSnapshot());

        try
        {
            await MigrateAsync(factory);
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                db.Set<SchoolYearRow>().Add(new SchoolYearRow
                {
                    SchoolYear = ClosedYear,
                    State = SchoolYearState.Closed,
                    StartDate = new DateOnly(2025, 9, 1),
                    EndDate = new DateOnly(2026, 7, 31),
                    ClosedAt = new DateTime(2026, 8, 1, 0, 0, 0, DateTimeKind.Utc),
                });
                await db.SaveChangesAsync();
            }

            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                SchoolYearRow row = await db.Set<SchoolYearRow>().AsNoTracking()
                    .SingleAsync(r => r.SchoolYear == ClosedYear);
                Assert.Equal(SchoolYearState.Closed, row.State);
            }
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public void EveryYearScopedEntityIsCoveredOrAllowlisted()
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = Path.Combine(Path.GetTempPath(), $"pencil2-backstop-{Guid.NewGuid():N}.db");
        var factory = CreateFactory(dbPath, key, () => new ClosedCalendarSnapshot());

        using (Pencil2DbContext db = factory.CreateDbContext())
        {
            List<string> offenders = new();
            foreach (Microsoft.EntityFrameworkCore.Metadata.IEntityType entity in db.Model.GetEntityTypes())
            {
                if (entity.FindProperty("SchoolYear") is null)
                {
                    continue;
                }

                if (ClosedYearBackstop.AllowlistedEntityTypes.Contains(entity.ClrType))
                {
                    continue;
                }

                if (entity.FindProperty("SchoolYear")!.ClrType != typeof(string))
                {
                    offenders.Add(entity.ClrType.FullName ?? entity.ClrType.Name);
                }
            }

            Assert.True(
                offenders.Count == 0,
                "Year-scoped entities the backstop cannot read: " + string.Join("; ", offenders));

            List<string> stale = new();
            foreach (Type allowlisted in ClosedYearBackstop.AllowlistedEntityTypes)
            {
                Microsoft.EntityFrameworkCore.Metadata.IEntityType? entity = db.Model.FindEntityType(allowlisted);
                if (entity?.FindProperty("SchoolYear") is null)
                {
                    stale.Add(allowlisted.FullName ?? allowlisted.Name);
                }
            }

            Assert.True(
                stale.Count == 0,
                "Stale backstop allowlist entries (no SchoolYear property): " + string.Join("; ", stale));
        }
    }

    [Fact]
    public async Task CreateOnlySeedProvisioningSucceedsForClosedYearWhileDirectWritesStayBlocked()
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = Path.Combine(Path.GetTempPath(), $"pencil2-backstop-{Guid.NewGuid():N}.db");
        var factory = CreateFactory(dbPath, key, () => new ClosedCalendarSnapshot());

        try
        {
            await MigrateAsync(factory);
            int ruleSetId;
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await LookupSeeder.SeedAsync(db);
                RuleProvisionResult seeded = await RuleProvisioner.EnsureYearAsync(
                    db, ClosedYear, RuleProvisionMode.CreateOnly);
                Assert.True(seeded.CreatedSet);
                ruleSetId = seeded.RuleSetId;
            }

            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                db.CoefficientRules.Add(new CoefficientRule
                {
                    RuleSetId = ruleSetId,
                    CycleCode = CycleCodes.Qualifiant,
                    LevelCode = "TC",
                    StreamCode = "TCS",
                    SubjectCode = "MATH",
                    Coefficient = 9,
                    Source = RuleSource.Custom,
                });
                BusinessRuleException ex = await Assert.ThrowsAsync<BusinessRuleException>(
                    () => db.SaveChangesAsync());
                Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, ex.Code);
            }
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }
}
