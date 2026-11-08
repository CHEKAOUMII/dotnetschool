using System.Data.Common;
using System.IO;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Pencil2.Domain.Calendar;
using Pencil2.Infrastructure.Data;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Data;

public sealed class SchoolYearsMigrationTests
{
    private const string PreviousMigration = "20261027120000_0012_AbsenceDaysAndClassSessionStatus";
    private const string SchoolYearsMigration = "20261028000000_0013_SchoolYears";

    [Fact]
    public async Task Migration0013CreatesSchoolYearsTableAndIsReversible()
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = Path.Combine(
            Path.GetTempPath(), $"pencil2-school-years-migration-{Guid.NewGuid():N}.db");
        var factory = new Pencil2DbContextFactory(dbPath, () => (byte[])key.Clone(), true);

        try
        {
            // 1. Migrate up to 0012
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                IMigrator migrator = db.Database.GetService<IMigrator>();
                await migrator.MigrateAsync(PreviousMigration);

                IReadOnlyList<string> applied = (await db.Database.GetAppliedMigrationsAsync()).ToList();
                Assert.Contains(PreviousMigration, applied);
                Assert.DoesNotContain(SchoolYearsMigration, applied);

                // school_years table should not exist yet
                Assert.Null(await ScalarAsync(
                    db, "SELECT name FROM sqlite_master WHERE type = 'table' AND name = 'school_years';"));
            }

            // 2. Migrate up to 0013
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await db.Database.MigrateAsync();

                IReadOnlyList<string> applied = (await db.Database.GetAppliedMigrationsAsync()).ToList();
                Assert.Contains(SchoolYearsMigration, applied);

                // Table exists
                Assert.Equal(
                    "school_years",
                    (string?)await ScalarAsync(db, "SELECT name FROM sqlite_master WHERE type = 'table' AND name = 'school_years';"));

                // Store round-trip via EfSchoolYearCalendarRepository
                var repo = new EfSchoolYearCalendarRepository(factory);
                var created = await repo.SaveAsync(new SchoolYearCalendar(
                    SchoolYear: "2026/2027",
                    StartDate: new DateOnly(2026, 9, 1),
                    EndDate: new DateOnly(2027, 7, 31)));

                Assert.True(created.Id > 0);

                SchoolYearCalendar? loaded = await repo.GetByYearAsync("2026/2027");
                Assert.NotNull(loaded);
                Assert.Equal("2026/2027", loaded.SchoolYear);
                Assert.Equal(new DateOnly(2026, 9, 1), loaded.StartDate);
                Assert.Equal(new DateOnly(2027, 7, 31), loaded.EndDate);
                Assert.Null(loaded.ClosedAt);

                // Test closing
                var closeDate = new DateTime(2027, 8, 1, 0, 0, 0, DateTimeKind.Utc);
                await repo.CloseAsync("2026/2027", closeDate);

                SchoolYearCalendar? closed = await repo.GetByYearAsync("2026/2027");
                Assert.NotNull(closed);
                Assert.Equal(closeDate, closed.ClosedAt);
            }

            // 3. Roll back to 0012
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                IMigrator migrator = db.Database.GetService<IMigrator>();
                await migrator.MigrateAsync(PreviousMigration);

                IReadOnlyList<string> applied = (await db.Database.GetAppliedMigrationsAsync()).ToList();
                Assert.Contains(PreviousMigration, applied);
                Assert.DoesNotContain(SchoolYearsMigration, applied);

                // Table should be gone
                Assert.Null(await ScalarAsync(
                    db, "SELECT name FROM sqlite_master WHERE type = 'table' AND name = 'school_years';"));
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

    [Fact]
    public async Task SnapshotReflectsStoreEditsAfterRefresh()
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = Path.Combine(
            Path.GetTempPath(), $"pencil2-calendar-snapshot-{Guid.NewGuid():N}.db");
        var factory = new Pencil2DbContextFactory(dbPath, () => (byte[])key.Clone(), true);

        try
        {
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await db.Database.MigrateAsync();
            }

            var repo = new EfSchoolYearCalendarRepository(factory);
            var calendar = new SchoolCalendar(repo);

            Assert.Empty(calendar.Snapshot.Years);
            Assert.Null(calendar.Snapshot.FindYear("2026/2027"));

            await repo.SaveAsync(new SchoolYearCalendar(
                SchoolYear: "2026/2027",
                StartDate: new DateOnly(2026, 9, 1),
                EndDate: new DateOnly(2027, 7, 31)));

            Assert.Empty(calendar.Snapshot.Years);

            await calendar.RefreshAsync();

            Assert.Single(calendar.Snapshot.Years);
            SchoolYearCalendar? year = calendar.Snapshot.FindYear("2026/2027");
            Assert.NotNull(year);
            Assert.Equal(new DateOnly(2026, 9, 1), year.StartDate);
            Assert.False(calendar.Snapshot.IsClosed("2026/2027"));

            await repo.CloseAsync("2026/2027", DateTime.UtcNow);
            await calendar.RefreshAsync();

            Assert.True(calendar.Snapshot.IsClosed("2026/2027"));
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

    private static async Task<object?> ScalarAsync(Pencil2DbContext db, string sql, params object[] parameters)
    {
        await db.Database.OpenConnectionAsync();
        await using DbCommand command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = sql;
        for (int i = 0; i < parameters.Length; i++)
        {
            DbParameter p = command.CreateParameter();
            p.ParameterName = $"@p{i}";
            p.Value = parameters[i];
            command.Parameters.Add(p);
        }

        return await command.ExecuteScalarAsync();
    }
}
