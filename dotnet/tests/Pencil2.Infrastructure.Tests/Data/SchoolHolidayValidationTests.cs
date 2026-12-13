using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Data;

public sealed class SchoolHolidayValidationTests
{
    private const string Year = "2025/2026";
    private const string CycleCode = "qualifiant";

    private sealed class TestClock : TimeProvider
    {
        public static readonly TestClock Instance = new();
        public override DateTimeOffset GetUtcNow() => new(2025, 11, 20, 12, 0, 0, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private static async Task<(Pencil2DbContextFactory Factory, string DbPath)> CreateDatabaseAsync()
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = Path.Combine(
            Path.GetTempPath(), $"pencil2-holidays-val-{Guid.NewGuid():N}.db");
        var factory = new Pencil2DbContextFactory(dbPath, () => (byte[])key.Clone(), true);

        await using (Pencil2DbContext db = factory.CreateDbContext())
        {
            await db.Database.MigrateAsync();

            db.Cycles.Add(new Cycle
            {
                Code = CycleCode,
                LabelAr = "تأهيلي",
                IsActive = true,
            });

            db.SchoolYears.Add(new SchoolYearRow
            {
                SchoolYear = Year,
                State = SchoolYearState.Active,
                StartDate = new DateOnly(2025, 9, 1),
                EndDate = new DateOnly(2026, 6, 30),
            });

            db.Students.Add(new Student
            {
                Code = "S1",
                FullName = "Student 1",
                SchoolYear = Year,
                CycleCode = CycleCode,
                Level = "1",
                SchoolName = "School",
                RegistrationType = "new",
            });

            await db.SaveChangesAsync();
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
    public async Task HolidayInDatabaseIsIdentifiedByProviderAndAbsenceService()
    {
        (Pencil2DbContextFactory factory, string dbPath) = await CreateDatabaseAsync();
        try
        {
            DateOnly holidayDate = new(2025, 11, 18); // Independence Day (Tuesday)
            DateOnly normalDate = new(2025, 11, 19);  // Wednesday

            // Add holiday in database
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                db.SchoolHolidays.Add(new SchoolHolidayRow
                {
                    SchoolYear = Year,
                    HolidayDate = holidayDate,
                    Label = "Independence Day",
                });
                await db.SaveChangesAsync();
            }

            var provider = new DatabaseHolidayProvider(factory);
            Assert.True(provider.IsHoliday(holidayDate));
            Assert.False(provider.IsHoliday(normalDate));
            Assert.Contains(holidayDate, provider.GetHolidays());

            // Validate AbsenceService throws HOLIDAY code
            var repo = new EfAbsenceRepository(factory);
            var studentResolver = new EfAbsenceStudentResolver(factory);
            var unit = new EfUnitOfWork(new AmbientDbScope(factory));
            var actor = new StubActor(new ActorContext(1, CycleCode, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Roles.Directeur }, "admin"));
            var service = new AbsenceService(
                repo,
                studentResolver,
                unit,
                actor,
                TestClock.Instance,
                provider);

            var day = new AbsenceDay
            {
                StudentCode = "S1",
                SchoolYear = Year,
                CycleCode = CycleCode,
                AbsenceDate = holidayDate,
                IsFullDay = true,
                AbsenceType = AbsenceType.Unjustified,
            };

            var ex = await Assert.ThrowsAsync<AbsenceValidationException>(() =>
                service.RecordDailySaveAsync(Year, "S1", holidayDate, [day], []));
            Assert.Equal("HOLIDAY", ex.Code);
        }
        finally
        {
            CleanupDatabase(dbPath);
        }
    }

    [Fact]
    public async Task AbsenceRangesExpandSkipsSchoolHolidays()
    {
        (Pencil2DbContextFactory factory, string dbPath) = await CreateDatabaseAsync();
        try
        {
            DateOnly monday = new(2025, 11, 17);
            DateOnly tuesdayHoliday = new(2025, 11, 18);
            DateOnly wednesday = new(2025, 11, 19);

            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                db.SchoolHolidays.Add(new SchoolHolidayRow
                {
                    SchoolYear = Year,
                    HolidayDate = tuesdayHoliday,
                    Label = "Independence Day",
                });
                await db.SaveChangesAsync();
            }

            var provider = new DatabaseHolidayProvider(factory);
            ISet<DateOnly> holidays = provider.GetHolidays();

            IReadOnlyList<ExpandedAbsenceDay> expanded = AbsenceRanges.Expand(monday, wednesday, holidays);
            Assert.Equal(2, expanded.Count);
            Assert.Contains(expanded, d => d.Date == monday);
            Assert.DoesNotContain(expanded, d => d.Date == tuesdayHoliday);
            Assert.Contains(expanded, d => d.Date == wednesday);
        }
        finally
        {
            CleanupDatabase(dbPath);
        }
    }

    [Fact]
    public async Task SoftDeletedHolidayIsIgnoredByProvider()
    {
        (Pencil2DbContextFactory factory, string dbPath) = await CreateDatabaseAsync();
        try
        {
            DateOnly holidayDate = new(2025, 11, 18);

            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                var holiday = new SchoolHolidayRow
                {
                    SchoolYear = Year,
                    HolidayDate = holidayDate,
                    Label = "Independence Day",
                };
                db.SchoolHolidays.Add(holiday);
                await db.SaveChangesAsync();

                // Soft-delete it
                db.SchoolHolidays.Remove(holiday);
                await db.SaveChangesAsync();
            }

            var provider = new DatabaseHolidayProvider(factory);
            Assert.False(provider.IsHoliday(holidayDate));
            Assert.DoesNotContain(holidayDate, provider.GetHolidays());
        }
        finally
        {
            CleanupDatabase(dbPath);
        }
    }

    [Fact]
    public async Task EmptyHealthySchoolHolidaysTableYieldsNoHolidaysAndAllowsDailySave()
    {
        (Pencil2DbContextFactory factory, string dbPath) = await CreateDatabaseAsync();
        try
        {
            DateOnly normalDate = new(2025, 11, 19); // Wednesday
            var provider = new DatabaseHolidayProvider(factory);

            Assert.False(provider.IsHoliday(normalDate));
            Assert.Empty(provider.GetHolidays());

            var ambient = new AmbientDbScope(factory);
            var repo = new EfAbsenceRepository(factory, ambient);
            var studentResolver = new EfAbsenceStudentResolver(factory, ambient);
            var unit = new CountingUnitOfWork(new EfUnitOfWork(ambient));
            var actor = new StubActor(new ActorContext(1, CycleCode, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Roles.Directeur }, "admin"));
            var service = new AbsenceService(repo, studentResolver, unit, actor, TestClock.Instance, provider);

            var day = new AbsenceDay
            {
                StudentCode = "S1",
                SchoolYear = Year,
                CycleCode = CycleCode,
                AbsenceDate = normalDate,
                IsFullDay = true,
                Hours = 4,
                AbsenceType = AbsenceType.Unjustified,
            };

            int saved = await service.RecordDailySaveAsync(Year, "1A", normalDate, [day], []);
            Assert.Equal(1, saved);
            Assert.Equal(1, unit.ExecutionCount);

            await using Pencil2DbContext verifyDb = factory.CreateDbContext();
            Assert.Equal(1, await verifyDb.AbsenceDays.CountAsync());
        }
        finally
        {
            CleanupDatabase(dbPath);
        }
    }

    [Fact]
    public async Task MissingSchoolHolidaysTablePropagatesSqliteExceptionBeforeRepositoryOrTransaction()
    {
        (Pencil2DbContextFactory factory, string dbPath) = await CreateDatabaseAsync();
        try
        {
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await db.Database.ExecuteSqlRawAsync("DROP TABLE school_holidays;");
            }

            await AssertProviderAndServicePropagateSchemaFailureAsync(factory);
        }
        finally
        {
            CleanupDatabase(dbPath);
        }
    }

    [Fact]
    public async Task MalformedSchoolHolidaysTablePropagatesSqliteExceptionBeforeRepositoryOrTransaction()
    {
        (Pencil2DbContextFactory factory, string dbPath) = await CreateDatabaseAsync();
        try
        {
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await db.Database.ExecuteSqlRawAsync(
                    "DROP TABLE school_holidays; CREATE TABLE school_holidays (id INTEGER PRIMARY KEY);");
            }

            await AssertProviderAndServicePropagateSchemaFailureAsync(factory);
        }
        finally
        {
            CleanupDatabase(dbPath);
        }
    }

    private static async Task AssertProviderAndServicePropagateSchemaFailureAsync(Pencil2DbContextFactory factory)
    {
        DateOnly normalDate = new(2025, 11, 19); // Wednesday
        var provider = new DatabaseHolidayProvider(factory);

        SqliteException isHolidayEx = Assert.Throws<SqliteException>(() => provider.IsHoliday(normalDate));
        Assert.Equal(1, isHolidayEx.SqliteErrorCode);

        SqliteException getHolidaysEx = Assert.Throws<SqliteException>(() => provider.GetHolidays());
        Assert.Equal(1, getHolidaysEx.SqliteErrorCode);

        var repo = new EfAbsenceRepository(factory);
        var studentResolver = new EfAbsenceStudentResolver(factory);
        var unit = new CountingUnitOfWork(new EfUnitOfWork(new AmbientDbScope(factory)));
        var actor = new StubActor(new ActorContext(1, CycleCode, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Roles.Directeur }, "admin"));
        var service = new AbsenceService(repo, studentResolver, unit, actor, TestClock.Instance, provider);

        var day = new AbsenceDay
        {
            StudentCode = "S1",
            SchoolYear = Year,
            CycleCode = CycleCode,
            AbsenceDate = normalDate,
            IsFullDay = true,
            Hours = 4,
            AbsenceType = AbsenceType.Unjustified,
        };

        SqliteException serviceEx = await Assert.ThrowsAsync<SqliteException>(() =>
            service.RecordDailySaveAsync(Year, "1A", normalDate, [day], []));
        Assert.Equal(1, serviceEx.SqliteErrorCode);
        Assert.Equal(0, unit.ExecutionCount);

        await using Pencil2DbContext verifyDb = factory.CreateDbContext();
        Assert.Equal(0, await verifyDb.AbsenceDays.CountAsync());
        Assert.Equal(0, await verifyDb.Absences.CountAsync());
    }

    private sealed class CountingUnitOfWork(IUnitOfWork inner) : IUnitOfWork
    {
        public int ExecutionCount { get; private set; }

        public Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default)
        {
            ExecutionCount++;
            return inner.ExecuteAsync(work, ct);
        }

        public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct = default)
        {
            ExecutionCount++;
            return inner.ExecuteAsync(work, ct);
        }
    }

    private sealed class StubActor(ActorContext current) : IActorProvider
    {
        public ActorContext Current => current;
    }
}
