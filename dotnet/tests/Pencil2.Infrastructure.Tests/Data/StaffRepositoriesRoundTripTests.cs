// Staff-section rebuild plan §4.2/§8: repository round-trips on a real SQLCipher file
// for the staff adapters (inspectors, staff attendance conflict check, compensation
// insert-ignore + 60-day cap + top lists, tag groups, timetable reader).
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using Pencil2.Application.Staff;
using Pencil2.Application.Timetable;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Pencil2.Domain.Staff;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Data;

public sealed class StaffRepositoriesRoundTripTests
{
    private const string Year = "2025/2026";

    private static (Pencil2DbContextFactory Factory, string DbPath) CreateFactory()
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = Path.Combine(
            Path.GetTempPath(), $"pencil2-staff-repos-{Guid.NewGuid():N}.db");
        return (new Pencil2DbContextFactory(dbPath, () => (byte[])key.Clone(), true), dbPath);
    }

    private static async Task<Pencil2DbContext> MigratedContextAsync(Pencil2DbContextFactory factory)
    {
        Pencil2DbContext db = factory.CreateDbContext();
        IMigrator migrator = db.Database.GetService<IMigrator>();
        await migrator.MigrateAsync();
        return db;
    }

    [Fact]
    public async Task InspectorRepositoryRoundTripWithStatsAndSoftDelete()
    {
        (Pencil2DbContextFactory factory, string path) = CreateFactory();
        try
        {
            await using (Pencil2DbContext db = await MigratedContextAsync(factory))
            {
                var repository = new EfInspectorRepository(factory);
                DateOnly today = new(2026, 3, 15);
                await repository.AddAsync(new Inspector
                {
                    SchoolYear = Year, LastName = "العلمي", FirstName = "سعيد", Specialty = "رياضيات",
                    Status = "نشط", LastVisitDate = "2026-03-02",
                });
                await repository.AddAsync(new Inspector
                {
                    SchoolYear = Year, LastName = "بناني", FirstName = "ليلى", Specialty = "فيزياء",
                    Status = "غير نشط", LastVisitDate = "2026-02-02",
                });

                InspectorStats stats = await repository.GetStatsAsync(Year, today);
                Assert.Equal(2, stats.Total);
                Assert.Equal(1, stats.Active);
                Assert.Equal(2, stats.Specialties);
                Assert.Equal(1, stats.VisitsThisMonth);

                Inspector? found = (await repository.ListAsync(Year)).Single(i => i.LastName == "بناني");
                await repository.DeleteAsync(found.Id);
                Assert.Single(await repository.ListAsync(Year));
            }
        }
        finally
        {
            TryDelete(path);
        }
    }

    [Fact]
    public async Task AttendanceRepositoryReportsDuplicatesAndAllowsMorningPlusAfternoon()
    {
        (Pencil2DbContextFactory factory, string path) = CreateFactory();
        try
        {
            await using (Pencil2DbContext _ = await MigratedContextAsync(factory))
            {
                var repository = new EfStaffAttendanceRepository(factory);
                DateOnly monday = new(2026, 3, 9);
                StaffAttendanceRecord morning = Absence(monday, AbsencePeriod.Morning);
                StaffAttendanceRecord afternoon = Absence(monday, AbsencePeriod.Afternoon);
                StaffAttendanceRecord duplicate = Absence(monday, AbsencePeriod.Morning);
                StaffAttendanceRecord tuesday = Absence(new(2026, 3, 10), AbsencePeriod.Morning);

                StaffAttendanceBatchOutcome first = await repository
                    .SaveBatchAsync([morning, afternoon, duplicate, tuesday]);
                Assert.Equal(3, first.SavedCount);
                Assert.Equal(2, first.SavedDates.Count(d => d == monday));
                Assert.Equal<DateOnly>([new(2026, 3, 10)], first.SavedDates.Where(d => d != monday).ToList());

                // The batch-internal copy of the same key conflicts with the stored row
                // (legacy saveBatch loops over inserts and re-checks each date).
                StaffAttendanceDuplicate batchInternal = Assert.Single(first.Duplicates);
                Assert.Equal(morning.Id, batchInternal.ExistingId);

                StaffAttendanceBatchOutcome second = await repository.SaveBatchAsync([duplicate]);
                Assert.Equal(0, second.SavedCount);
                StaffAttendanceDuplicate reported = Assert.Single(second.Duplicates);
                Assert.Equal(monday, reported.Date);
                Assert.Equal(AbsencePeriod.Morning, reported.Period);
                Assert.Equal(morning.Id, reported.ExistingId);

                // Soft delete (PF-6): the row leaves queries but stays in the table.
                await repository.DeleteAsync(tuesday.Id);
                Assert.Equal(2, (await repository.QueryAsync(
                    new StaffAttendanceEntryFilter(Year, null, null, null))).Count);
            }
        }
        finally
        {
            TryDelete(path);
        }
    }

    [Fact]
    public async Task CompensationRepositorySeedsIdempotentlyAndAppliesSixtyDayCap()
    {
        (Pencil2DbContextFactory factory, string path) = CreateFactory();
        try
        {
            await using (Pencil2DbContext _ = await MigratedContextAsync(factory))
            {
                var repository = new EfCompensationRepository(factory);
                DateOnly day = new(2026, 3, 9);
                CompensationSession row = new()
                {
                    AbsenceDate = day, TeacherName = "الحسني", Section = "TC-1",
                    PeriodSlot = "h1", PeriodTime = "08:30-10:30", Subject = "رياضيات",
                    SchoolYear = Year,
                };

                CompensationSeedOutcome first = await repository.InsertIgnoreBatchAsync([row, row]);
                Assert.Equal(1, first.Inserted);
                Assert.Equal(1, first.Ignored);
                CompensationSeedOutcome second = await repository.InsertIgnoreBatchAsync([row]);
                Assert.Equal(0, second.Inserted);
                Assert.Equal(1, second.Ignored);

                // Mark done 61 days before the range end → capped out of queries; at 30 → present.
                await repository.SetDoneAsync([row.Id], true, day);
                CompensationFilter capped = new(Year, new(2026, 3, 1), new(2026, 5, 12), null, null, null, null);
                Assert.Empty(await repository.QueryAsync(capped));
                CompensationFilter included = new(Year, new(2026, 3, 1), new(2026, 4, 8), null, null, null, null);
                CompensationSession stored = Assert.Single(await repository.QueryAsync(included));
                Assert.True(stored.Compensated);
                Assert.Equal(day, stored.CompensatedDate);

                // Stats ignore the status filter and count over the range.
                CompensationStats stats = await repository.GetStatsAsync(Year, day, day);
                Assert.Equal(new CompensationStats(1, 0, 1), stats);

                CompensationSeedOutcome pending = await repository.InsertIgnoreBatchAsync([Pending(day)]);
                Assert.Equal(1, pending.Inserted);
                IReadOnlyList<CompensationTopItem> top = await repository
                    .TopPendingTeachersAsync(Year, day, day, 3);
                Assert.Equal(new CompensationTopItem("بقالي", 1), Assert.Single(top));
            }
        }
        finally
        {
            TryDelete(path);
        }
    }

    [Fact]
    public async Task TagNoteRepositoryAddsReplacesAndHardDeletesGroups()
    {
        (Pencil2DbContextFactory factory, string path) = CreateFactory();
        try
        {
            await using (Pencil2DbContext _ = await MigratedContextAsync(factory))
            {
                var repository = new EfTagNoteRepository(factory);
                DateOnly day = new(2026, 3, 9);
                SystemTag general = Note("g-1", "general", null, "زيارة", "ملاحظة عامة");
                SystemTag mention = Note("g-1", "teacher", 7, "الحسني", "ملاحظة عامة");
                await repository.AddGroupAsync([general, mention]);
                Assert.Equal(2, (await repository.ListByDateAsync(day, Year)).Count);

                SystemTag edited = Note("g-1", "general", null, "زيارة", "نص محدّث");
                await repository.ReplaceGroupAsync("g-1", [edited]);
                Assert.Single(await repository.ListByDateAsync(day, Year));

                await repository.DeleteGroupAsync("g-1");
                Assert.Empty(await repository.ListByDateAsync(day, Year));
            }
        }
        finally
        {
            TryDelete(path);
        }
    }

    [Fact]
    public async Task TimetableReaderResolvesTeacherLessonsFromJsonDocument()
    {
        (Pencil2DbContextFactory factory, string path) = CreateFactory();
        try
        {
            await using (Pencil2DbContext db = await MigratedContextAsync(factory))
            {
                const string json = """
                    {
                      "timetables": {
                        "tafwij:الحسني": {
                          "الاثنين": { "morning": { "h1": { "subject": "رياضيات", "students": "TC-1:G1" },
                                                     "h2": { "subject": "رياضيات", "students": "TC-2" } } }
                        }
                      },
                      "teacherMetaByKey": { "tafwij:الحسني": { "teacherId": 7, "teacherName": "الحسني" } }
                    }
                    """;
                db.TimetableData.Add(new TimetableDataRow { SchoolYear = Year, DataJson = json });
                await db.SaveChangesAsync();
            }

            var reader = new JsonStaffTimetableReader(factory);
            Assert.True(await reader.HasTimetableDataAsync(Year));
            IReadOnlyList<StaffLesson> lessons = await reader.GetTeacherLessonsAsync(7, "الحسني", Year);
            Assert.Equal(2, lessons.Count);
            Assert.Contains(lessons, l => l.Day == DayOfWeek.Monday && l.Period == DayPeriod.Morning
                && l.SlotKey == "h1" && l.Section == "TC-1:G1");
            Assert.Empty(await reader.GetTeacherLessonsAsync(null, "غير موجود", Year));
            Assert.False(await reader.HasTimetableDataAsync("2024/2025"));
        }
        finally
        {
            TryDelete(path);
        }
    }

    private static StaffAttendanceRecord Absence(DateOnly date, AbsencePeriod period) => new()
    {
        TeacherId = 7, TeacherName = "الحسني", Subject = "رياضيات", AttendanceDate = date,
        Type = AttendanceType.Absence, AbsencePeriod = period, SchoolYear = Year,
    };

    private static CompensationSession Pending(DateOnly day) => new()
    {
        AbsenceDate = day, TeacherName = "بقالي", Section = "TC-2", PeriodSlot = "h3",
        Subject = "فيزياء", SchoolYear = Year,
    };

    private static SystemTag Note(string group, string entityType, int? entityId, string name, string text) => new()
    {
        TagDate = new(2026, 3, 9), EntityType = entityType, EntityId = entityId, EntityName = name,
        TagKey = "visit", TagLabel = "زيارة", Details = text, SchoolYear = Year, NoteGroup = group,
        NoteText = text,
    };

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
        }
    }
}
