using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Common;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Data;

public sealed class AbsencePersistenceTests
{
    private const string Year = "2025/2026";
    private const string CycleCode = "C";

    private sealed class TestClock : TimeProvider
    {
        public static readonly TestClock Instance = new();
        public override DateTimeOffset GetUtcNow() => new(2025, 12, 1, 12, 0, 0, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    [Fact]
    public async Task ApplyMonthlyBatchUpsertsClearsAndSkipsWithoutThrowingOnUnknownStudent()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        var students = new EfStudentRepository(db.Factory, ambient: db.Scope);
        var repo = new EfAbsenceRepository(db.Factory, db.Scope);

        await students.InsertAsync(NewStudent("ST-1", CycleCode));
        await students.InsertAsync(NewStudent("ST-2", CycleCode));
        await students.InsertAsync(NewStudent("ST-FOREIGN", "Q"));

        // Pre-existing absence rows
        Assert.Equal(1, await repo.UpsertAsync(NewAbsence("ST-1", hours: 2, days: 0)));
        Assert.Equal(1, await repo.UpsertAsync(NewAbsence("ST-2", hours: 5, days: 1)));

        IReadOnlyList<MonthlyAbsenceWrite> writes =
        [
            new MonthlyAbsenceWrite("ST-1", "10", AbsenceType.Unjustified, Days: 0, Hours: 0),
            new MonthlyAbsenceWrite("ST-2", "10", AbsenceType.Unjustified, Days: 2, Hours: 8),
            new MonthlyAbsenceWrite("ST-UNKNOWN", "10", AbsenceType.Unjustified, Days: 1, Hours: 4),
            new MonthlyAbsenceWrite("ST-FOREIGN", "10", AbsenceType.Unjustified, Days: 1, Hours: 4),
        ];

        MonthlyAbsenceImportResult result = await repo.ApplyMonthlyBatchAsync(Year, CycleCode, writes);

        Assert.Equal(1, result.Applied);
        Assert.Equal(1, result.Cleared);
        Assert.Equal(2, result.Skipped);

        IReadOnlyList<AbsenceDto> stored = await repo.ListByYearAsync(Year, CycleCode);
        Assert.Single(stored);
        AbsenceDto remaining = stored[0];
        Assert.Equal("ST-2", remaining.StudentCode);
        Assert.Equal(8.0, remaining.Hours);
        Assert.Equal(2.0, remaining.Days);
    }

    [Fact]
    public async Task MonthCanonicalizationUpdatesInPlaceClearsAndPreventsDuplicates()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        var students = new EfStudentRepository(db.Factory, ambient: db.Scope);
        var repo = new EfAbsenceRepository(db.Factory, db.Scope);

        await students.InsertAsync(NewStudent("ST-1", CycleCode));

        // Insert stored "2025-10" and "09" rows directly
        await using (DbContextLease lease = db.Scope.Lease())
        {
            lease.Context.Absences.AddRange(
                new Absence
                {
                    StudentCode = "ST-1",
                    Month = "2025-10",
                    AbsenceType = AbsenceType.Unjustified,
                    Hours = 5.0,
                    Days = 1.0,
                    SchoolYear = Year,
                    CycleCode = CycleCode,
                },
                new Absence
                {
                    StudentCode = "ST-1",
                    Month = "09",
                    AbsenceType = AbsenceType.Justified,
                    Hours = 4.0,
                    Days = 0.0,
                    SchoolYear = Year,
                    CycleCode = CycleCode,
                });
            await lease.Context.SaveChangesAsync();
        }

        // Import month 10 with new totals -> updates in place, canonicalizes to "10", does not duplicate
        MonthlyAbsenceImportResult res10 = await repo.ApplyMonthlyBatchAsync(
            Year, CycleCode, [new MonthlyAbsenceWrite("ST-1", "10", AbsenceType.Unjustified, Days: 2, Hours: 8)]);
        Assert.Equal(1, res10.Applied);

        List<AbsenceDto> stored10 = (await repo.ListByYearAsync(Year, CycleCode))
            .Where(a => a.AbsenceType == AbsenceType.Unjustified).ToList();
        Assert.Single(stored10);
        Assert.Equal("10", stored10[0].Month);
        Assert.Equal(8.0, stored10[0].Hours);
        Assert.Equal(2.0, stored10[0].Days);

        // Import month 9 with 0/0 -> clears the stored "09" row
        MonthlyAbsenceImportResult res9 = await repo.ApplyMonthlyBatchAsync(
            Year, CycleCode, [new MonthlyAbsenceWrite("ST-1", "9", AbsenceType.Justified, Days: 0, Hours: 0)]);
        Assert.Equal(1, res9.Cleared);

        List<AbsenceDto> stored9 = (await repo.ListByYearAsync(Year, CycleCode))
            .Where(a => a.AbsenceType == AbsenceType.Justified).ToList();
        Assert.Empty(stored9);

        // Test with multiple duplicate rows that canonicalize to same month:
        await using (DbContextLease lease = db.Scope.Lease())
        {
            // Add a "2025-11" row and an "11" row
            lease.Context.Absences.AddRange(
                new Absence
                {
                    StudentCode = "ST-1",
                    Month = "2025-11",
                    AbsenceType = AbsenceType.Unjustified,
                    Hours = 3.0,
                    Days = 0.0,
                    SchoolYear = Year,
                    CycleCode = CycleCode,
                },
                new Absence
                {
                    StudentCode = "ST-1",
                    Month = "11",
                    AbsenceType = AbsenceType.Unjustified,
                    Hours = 2.0,
                    Days = 0.0,
                    SchoolYear = Year,
                    CycleCode = CycleCode,
                });
            await lease.Context.SaveChangesAsync();
        }

        // Apply batch for month 11: should update one, set Month to "11", soft-delete the other
        MonthlyAbsenceImportResult res11 = await repo.ApplyMonthlyBatchAsync(
            Year, CycleCode, [new MonthlyAbsenceWrite("ST-1", "11", AbsenceType.Unjustified, Days: 1, Hours: 6)]);
        Assert.Equal(1, res11.Applied);

        List<AbsenceDto> stored11 = (await repo.ListByYearAsync(Year, CycleCode))
            .Where(a => AbsenceMonth.Canonicalize(a.Month) == "11").ToList();
        Assert.Single(stored11);
        Assert.Equal("11", stored11[0].Month);
        Assert.Equal(6.0, stored11[0].Hours);
        Assert.Equal(1.0, stored11[0].Days);
    }

    [Fact]
    public async Task SoftDeleteStudentCascadesAbsenceDays()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        var students = new EfStudentRepository(db.Factory, ambient: db.Scope);
        var repo = new EfAbsenceRepository(db.Factory, db.Scope);

        long studentId = await students.InsertAsync(NewStudent("ST-CASC", CycleCode));

        // Insert Absence row and AbsenceDay row
        await using (DbContextLease lease = db.Scope.Lease())
        {
            lease.Context.Absences.Add(NewAbsence("ST-CASC", hours: 4, days: 0));
            lease.Context.AbsenceDays.Add(new AbsenceDay
            {
                StudentId = studentId,
                StudentCode = "ST-CASC",
                AbsenceDate = new DateOnly(2025, 10, 10),
                SchoolYear = Year,
                CycleCode = CycleCode,
                Hours = 4,
                AbsenceType = AbsenceType.Unjustified,
                Source = "manual",
            });
            await lease.Context.SaveChangesAsync();
        }

        // Soft delete student
        Assert.Equal(1, await students.SoftDeleteByIdAsync(studentId, CycleCode));

        // Verify active queries are empty
        await using (DbContextLease lease = db.Scope.Lease())
        {
            Assert.Empty(await lease.Context.Students.Where(s => s.Code == "ST-CASC").ToListAsync());
            Assert.Empty(await lease.Context.Absences.Where(a => a.StudentCode == "ST-CASC").ToListAsync());
            Assert.Empty(await lease.Context.AbsenceDays.Where(d => d.StudentCode == "ST-CASC").ToListAsync());

            // Verify they exist with DeletedAt != null in IgnoreQueryFilters
            var deletedDay = await lease.Context.AbsenceDays.IgnoreQueryFilters()
                .FirstOrDefaultAsync(d => d.StudentCode == "ST-CASC");
            Assert.NotNull(deletedDay);
            Assert.NotNull(deletedDay.DeletedAt);
        }
    }

    [Fact]
    public async Task DeleteByYearCascadesAbsenceDaysAndClassSessionStatus()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        var repo = new EfAbsenceRepository(db.Factory, db.Scope);

        // Insert Absence, AbsenceDay, and ClassSessionStatus
        await using (DbContextLease lease = db.Scope.Lease())
        {
            lease.Context.Absences.Add(NewAbsence("ST-1", hours: 2, days: 0));
            lease.Context.AbsenceDays.Add(new AbsenceDay
            {
                StudentCode = "ST-1",
                AbsenceDate = new DateOnly(2025, 10, 10),
                SchoolYear = Year,
                CycleCode = CycleCode,
                Hours = 2,
                AbsenceType = AbsenceType.Unjustified,
                Source = "manual",
            });
            lease.Context.ClassSessionStatuses.Add(new ClassSessionStatus
            {
                Section = "S1",
                SessionDate = new DateOnly(2025, 10, 10),
                Slot = "8-9",
                Status = "not_held",
                SchoolYear = Year,
                CycleCode = CycleCode,
            });
            await lease.Context.SaveChangesAsync();
        }

        // Delete by year
        int deleted = await repo.DeleteByYearAsync(Year, CycleCode);
        Assert.True(deleted > 0);

        // Verify active queries return empty
        await using (DbContextLease lease = db.Scope.Lease())
        {
            Assert.Empty(await lease.Context.Absences.Where(a => a.SchoolYear == Year && a.CycleCode == CycleCode).ToListAsync());
            Assert.Empty(await lease.Context.AbsenceDays.Where(d => d.SchoolYear == Year && d.CycleCode == CycleCode).ToListAsync());
            Assert.Empty(await lease.Context.ClassSessionStatuses.Where(s => s.SchoolYear == Year && s.CycleCode == CycleCode).ToListAsync());

            // Verify both have DeletedAt set
            var day = await lease.Context.AbsenceDays.IgnoreQueryFilters()
                .FirstOrDefaultAsync(d => d.SchoolYear == Year && d.CycleCode == CycleCode);
            Assert.NotNull(day);
            Assert.NotNull(day.DeletedAt);

            var status = await lease.Context.ClassSessionStatuses.IgnoreQueryFilters()
                .FirstOrDefaultAsync(s => s.SchoolYear == Year && s.CycleCode == CycleCode);
            Assert.NotNull(status);
            Assert.NotNull(status.DeletedAt);
        }
    }

    [Fact]
    public async Task CountAsyncCountsOnlyActiveRowsInMatchingCycleAndYear()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        var students = new EfStudentRepository(db.Factory, ambient: db.Scope);
        var repo = new EfAbsenceRepository(db.Factory, db.Scope);

        await students.InsertAsync(NewStudent("ST-1", CycleCode));
        await students.InsertAsync(NewStudent("ST-2", CycleCode));

        Assert.Equal(1, await repo.UpsertAsync(NewAbsence("ST-1", hours: 2, days: 0, month: "10")));
        Assert.Equal(1, await repo.UpsertAsync(NewAbsence("ST-2", hours: 4, days: 1, month: "10")));

        int count = await repo.CountAsync(Year, CycleCode);
        Assert.Equal(2, count);

        // Soft delete ST-1
        await using (DbContextLease lease = db.Scope.Lease())
        {
            var row = await lease.Context.Absences.FirstAsync(a => a.StudentCode == "ST-1");
            row.DeletedAt = DateTime.UtcNow;
            await lease.Context.SaveChangesAsync();
        }

        count = await repo.CountAsync(Year, CycleCode);
        Assert.Equal(1, count);

        AbsenceService service = CreateService(db, repo);
        int serviceCount = await service.CountAsync(Year);
        Assert.Equal(1, serviceCount);
    }

    [Fact]
    public async Task SaveDailyAbsencesPersistsDaysAndRecomputesMonthlyTotals()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        var students = new EfStudentRepository(db.Factory, ambient: db.Scope);
        var repo = new EfAbsenceRepository(db.Factory, db.Scope);
        AbsenceService service = CreateService(db, repo);

        await students.InsertAsync(NewStudent("ST-1", CycleCode, section: "S1"));

        DateOnly date1 = new(2025, 10, 10);
        DateOnly date2 = new(2025, 10, 15);

        // Day 1: 2 hours checked (not full day)
        var day1Rows = new List<AbsenceDay>
        {
            new()
            {
                StudentCode = "ST-1",
                AbsenceDate = date1,
                IsFullDay = false,
                Slots = "8-9,9-10",
                Hours = 2.0,
                AbsenceType = AbsenceType.Unjustified,
                SchoolYear = Year,
                CycleCode = CycleCode,
            }
        };

        int saved1 = await service.SaveDailyAbsencesAsync(Year, "S1", date1, day1Rows, []);
        Assert.True(saved1 > 0);

        // Verify monthly totals recomputed after day 1
        IReadOnlyList<AbsenceDto> totalsAfterDay1 = await repo.ListByYearAsync(Year, CycleCode);
        Assert.Single(totalsAfterDay1);
        Assert.Equal("10", totalsAfterDay1[0].Month);
        Assert.Equal(2.0, totalsAfterDay1[0].Hours);
        Assert.Equal(0.0, totalsAfterDay1[0].Days);

        // Day 2: 1 full day
        var day2Rows = new List<AbsenceDay>
        {
            new()
            {
                StudentCode = "ST-1",
                AbsenceDate = date2,
                IsFullDay = true,
                Slots = string.Empty,
                Hours = 0.0,
                AbsenceType = AbsenceType.Unjustified,
                SchoolYear = Year,
                CycleCode = CycleCode,
            }
        };

        int saved2 = await service.SaveDailyAbsencesAsync(Year, "S1", date2, day2Rows, []);
        Assert.True(saved2 > 0);

        // Verify daily rows
        IReadOnlyList<AbsenceDay> allDays = await service.ListDaysAsync(Year, "S1", null);
        Assert.Equal(2, allDays.Count);

        // Verify monthly totals recomputed: 2 hours + 1 day
        IReadOnlyList<AbsenceDto> totalsAfterDay2 = await repo.ListByYearAsync(Year, CycleCode);
        Assert.Single(totalsAfterDay2);
        Assert.Equal(2.0, totalsAfterDay2[0].Hours);
        Assert.Equal(1.0, totalsAfterDay2[0].Days);

        // Delete day 2
        await service.SaveDailyAbsencesAsync(Year, "S1", date2, [], ["ST-1"]);

        // Verify daily rows count drops to 1
        allDays = await service.ListDaysAsync(Year, "S1", null);
        Assert.Single(allDays);
        Assert.Equal(date1, allDays[0].AbsenceDate);

        // Verify monthly totals recomputed: back to 2 hours, 0 days
        IReadOnlyList<AbsenceDto> totalsAfterDelete = await repo.ListByYearAsync(Year, CycleCode);
        Assert.Single(totalsAfterDelete);
        Assert.Equal(2.0, totalsAfterDelete[0].Hours);
        Assert.Equal(0.0, totalsAfterDelete[0].Days);
    }

    [Fact]
    public async Task SaveDailyAbsencesAppliesDeltaRuleD1PreservingMassarTotals()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        var students = new EfStudentRepository(db.Factory, ambient: db.Scope);
        var repo = new EfAbsenceRepository(db.Factory, db.Scope);
        AbsenceService service = CreateService(db, repo);

        await students.InsertAsync(NewStudent("ST-MASSAR", CycleCode, section: "S1"));

        // Massar import: 12 h unjustified + 6 h justified for month 10
        await repo.ApplyMonthlyBatchAsync(Year, CycleCode,
        [
            new MonthlyAbsenceWrite("ST-MASSAR", "10", AbsenceType.Unjustified, Days: 0, Hours: 12.0),
            new MonthlyAbsenceWrite("ST-MASSAR", "10", AbsenceType.Justified, Days: 0, Hours: 6.0),
        ]);

        DateOnly date = new(2025, 10, 8);

        // One unjustified slot saved (1 hour)
        var dayRows = new List<AbsenceDay>
        {
            new()
            {
                StudentCode = "ST-MASSAR",
                AbsenceDate = date,
                IsFullDay = false,
                Slots = "8-9",
                Hours = 1.0,
                AbsenceType = AbsenceType.Unjustified,
                SchoolYear = Year,
                CycleCode = CycleCode,
            }
        };

        await service.SaveDailyAbsencesAsync(Year, "S1", date, dayRows, []);

        // Assert: 13 h unjustified / 6 h justified (justified untouched)
        List<AbsenceDto> totals = (await repo.GetByStudentCodeAsync("ST-MASSAR", Year, CycleCode))
            .Where(a => AbsenceMonth.Canonicalize(a.Month) == "10").ToList();

        Assert.Equal(2, totals.Count);
        AbsenceDto unj = totals.Single(a => a.AbsenceType == AbsenceType.Unjustified);
        AbsenceDto jus = totals.Single(a => a.AbsenceType == AbsenceType.Justified);
        Assert.Equal(13.0, unj.Hours);
        Assert.Equal(6.0, jus.Hours);

        // Removing that slot -> back to 12 h / 6 h
        await service.SaveDailyAbsencesAsync(Year, "S1", date, [], ["ST-MASSAR"]);

        totals = (await repo.GetByStudentCodeAsync("ST-MASSAR", Year, CycleCode))
            .Where(a => AbsenceMonth.Canonicalize(a.Month) == "10").ToList();

        Assert.Equal(2, totals.Count);
        unj = totals.Single(a => a.AbsenceType == AbsenceType.Unjustified);
        jus = totals.Single(a => a.AbsenceType == AbsenceType.Justified);
        Assert.Equal(12.0, unj.Hours);
        Assert.Equal(6.0, jus.Hours);

        // Pure manual month test: Student without Massar rows
        await students.InsertAsync(NewStudent("ST-MANUAL", CycleCode, section: "S1"));
        DateOnly manualDate = new(2025, 11, 12);
        var manualDay = new List<AbsenceDay>
        {
            new()
            {
                StudentCode = "ST-MANUAL",
                AbsenceDate = manualDate,
                IsFullDay = false,
                Slots = "8-9",
                Hours = 1.0,
                AbsenceType = AbsenceType.Unjustified,
                SchoolYear = Year,
                CycleCode = CycleCode,
            }
        };

        await service.SaveDailyAbsencesAsync(Year, "S1", manualDate, manualDay, []);

        // Month 11 row exists
        totals = (await repo.GetByStudentCodeAsync("ST-MANUAL", Year, CycleCode))
            .Where(a => AbsenceMonth.Canonicalize(a.Month) == "11").ToList();
        Assert.Single(totals);
        Assert.Equal(1.0, totals[0].Hours);

        // Remove that last day row -> monthly row is soft-deleted (no 0/0 row remains)
        await service.SaveDailyAbsencesAsync(Year, "S1", manualDate, [], ["ST-MANUAL"]);

        totals = (await repo.GetByStudentCodeAsync("ST-MANUAL", Year, CycleCode))
            .Where(a => AbsenceMonth.Canonicalize(a.Month) == "11").ToList();
        Assert.Empty(totals);

        // And in DB without query filters, it is marked DeletedAt != null
        await using (DbContextLease lease = db.Scope.Lease())
        {
            var rawRow = await lease.Context.Absences.IgnoreQueryFilters()
                .FirstOrDefaultAsync(a => a.StudentCode == "ST-MANUAL" && a.Month == "11");
            Assert.NotNull(rawRow);
            Assert.NotNull(rawRow.DeletedAt);
        }
    }

    [Fact]
    public async Task SessionStatusesSaveAndRetrieveRoundtripsCorrectly()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        var repo = new EfAbsenceRepository(db.Factory, db.Scope);
        AbsenceService service = CreateService(db, repo);

        DateOnly date = new(2025, 10, 10);
        var statuses = new List<ClassSessionStatus>
        {
            new()
            {
                Section = "S1",
                SessionDate = date,
                Slot = "8-9",
                Status = "not_held",
                SchoolYear = Year,
                CycleCode = CycleCode,
            },
            new()
            {
                Section = "S1",
                SessionDate = date,
                Slot = "9-10",
                Status = "no_absence",
                SchoolYear = Year,
                CycleCode = CycleCode,
            }
        };

        await service.SaveSessionStatusesAsync(Year, "S1", date, statuses);

        IReadOnlyList<ClassSessionStatus> retrieved = await service.GetSessionStatusesAsync(Year, "S1", date);
        Assert.Equal(2, retrieved.Count);
        Assert.Contains(retrieved, s => s.Slot == "8-9" && s.Status == "not_held");
        Assert.Contains(retrieved, s => s.Slot == "9-10" && s.Status == "no_absence");

        // Update slot 8-9
        var updated = new List<ClassSessionStatus>
        {
            new()
            {
                Section = "S1",
                SessionDate = date,
                Slot = "8-9",
                Status = "no_absence",
                SchoolYear = Year,
                CycleCode = CycleCode,
            }
        };

        await service.SaveSessionStatusesAsync(Year, "S1", date, updated);

        // A save is the full set of marked slots for that section and day (the daily screen
        // sends every marked slot), so a slot left out is cleared rather than kept.
        retrieved = await service.GetSessionStatusesAsync(Year, "S1", date);
        ClassSessionStatus slot89 = Assert.Single(retrieved);
        Assert.Equal("8-9", slot89.Slot);
        Assert.Equal("no_absence", slot89.Status);
    }

    [Fact]
    public async Task DeleteByIdAsyncSharesUnitOfWorkAndEnforcesScopeAndYear()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        var students = new EfStudentRepository(db.Factory, ambient: db.Scope);
        var repo = new EfAbsenceRepository(db.Factory, db.Scope);
        AbsenceService service = CreateService(db, repo);

        await students.InsertAsync(NewStudent("ST-OPEN", CycleCode));
        await students.InsertAsync(NewStudent("ST-FOREIGN", "Q"));

        Assert.Equal(1, await repo.UpsertAsync(NewAbsence("ST-OPEN", hours: 2, days: 0, month: "10")));

        long openId;
        long foreignId;
        long historicalId;
        await using (DbContextLease lease = db.Scope.Lease())
        {
            openId = (await lease.Context.Absences.FirstAsync(a => a.StudentCode == "ST-OPEN")).Id;

            Absence foreignRow = new()
            {
                StudentCode = "ST-FOREIGN",
                Month = "10",
                AbsenceType = AbsenceType.Unjustified,
                Hours = 3,
                Days = 0,
                SchoolYear = Year,
                CycleCode = "Q",
            };
            Absence historicalRow = new()
            {
                StudentCode = "ST-OPEN",
                Month = "10",
                AbsenceType = AbsenceType.Unjustified,
                Hours = 4,
                Days = 0,
                SchoolYear = "2024/2025",
                CycleCode = CycleCode,
            };
            lease.Context.Absences.AddRange(foreignRow, historicalRow);
            await lease.Context.SaveChangesAsync();
            foreignId = foreignRow.Id;
            historicalId = historicalRow.Id;
        }

        // Missing id -> 0
        Assert.Equal(0, await service.DeleteByIdAsync(999_999));

        // Foreign cycle -> 0 and untouched
        Assert.Equal(0, await service.DeleteByIdAsync(foreignId));
        Assert.NotNull(await repo.FindByIdAsync(foreignId));

        // Historical non-open year -> refused, rolled back, untouched
        BusinessRuleException ex = await Assert.ThrowsAsync<BusinessRuleException>(
            () => service.DeleteByIdAsync(historicalId));
        Assert.Equal(AcademicWriteGuardErrorCodes.NonCurrentYear, ex.Code);
        Assert.True(db.Unit.LastDataTransactionRolledBack);
        Assert.NotNull(await repo.FindByIdAsync(historicalId));

        // Scoped open-year row -> deleted
        Assert.Equal(1, await service.DeleteByIdAsync(openId));
        Assert.Null(await repo.FindByIdAsync(openId));
    }

    private static AbsenceService CreateService(TestDatabase db, IAbsenceRepository repo)
    {
        var students = new EfAbsenceStudentResolver(db.Factory, db.Scope);
        var actor = new StubActorProvider(new ActorContext(
            1, CycleCode, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Roles.Directeur }));
        return new AbsenceService(repo, students, db.Unit, actor, TestClock.Instance);
    }

    private static Student NewStudent(string code, string cycleCode, string section = "S1") =>
        new()
        {
            Code = code,
            FullName = "Student " + code,
            Section = section,
            Level = "1",
            SchoolName = "Atomic School",
            SchoolYear = Year,
            CycleCode = cycleCode,
        };

    private static Absence NewAbsence(
        string code, double hours, double days, string month = "10") =>
        new()
        {
            StudentCode = code,
            Month = month,
            AbsenceType = AbsenceType.Unjustified,
            Hours = hours,
            Days = days,
            SchoolYear = Year,
            CycleCode = CycleCode,
        };

    private sealed class StubActorProvider(ActorContext actor) : IActorProvider
    {
        public ActorContext Current { get; } = actor;
    }

    private sealed class TestDatabase : IAsyncDisposable
    {
        private TestDatabase(
            Pencil2DbContextFactory factory, AmbientDbScope scope, EfUnitOfWork unit, string dbPath)
        {
            Factory = factory;
            Scope = scope;
            Unit = unit;
            DbPath = dbPath;
        }

        public Pencil2DbContextFactory Factory { get; }
        public AmbientDbScope Scope { get; }
        public EfUnitOfWork Unit { get; }
        public string DbPath { get; }

        public static async Task<TestDatabase> CreateAsync()
        {
            byte[] key = RandomNumberGenerator.GetBytes(32);
            string dbPath = Path.Combine(
                Path.GetTempPath(), "pencil2-absence-" + Guid.NewGuid().ToString("N") + ".db");
            var factory = new Pencil2DbContextFactory(dbPath, () => (byte[])key.Clone(), true);
            await using (Pencil2DbContext context = factory.CreateDbContext())
            {
                await context.Database.MigrateAsync();
                context.Cycles.AddRange(
                    new Cycle { Code = CycleCode, LabelAr = CycleCode },
                    new Cycle { Code = "Q", LabelAr = "Q" });
                context.EducationLevels.AddRange(
                    new EducationLevel { LevelCode = "L1", CycleCode = CycleCode, LabelAr = "L1" },
                    new EducationLevel { LevelCode = "L1", CycleCode = "Q", LabelAr = "L1" });
                context.Sections.AddRange(
                    new Section
                    {
                        SectionCode = "S1",
                        RawName = "S1",
                        NormalizedName = "s1",
                        CycleCode = CycleCode,
                        LevelCode = "L1",
                        SchoolYear = Year,
                    },
                    new Section
                    {
                        SectionCode = "S1",
                        RawName = "S1",
                        NormalizedName = "s1",
                        CycleCode = "Q",
                        LevelCode = "L1",
                        SchoolYear = Year,
                    });
                await context.SaveChangesAsync();
            }

            var scope = new AmbientDbScope(factory);
            return new TestDatabase(factory, scope, new EfUnitOfWork(scope), dbPath);
        }

        public ValueTask DisposeAsync()
        {
            TestDb.ClearPool(DbPath);
            foreach (string suffix in new[] { string.Empty, "-wal", "-shm", "-journal" })
            {
                string path = DbPath + suffix;
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }

            return ValueTask.CompletedTask;
        }
    }
}
