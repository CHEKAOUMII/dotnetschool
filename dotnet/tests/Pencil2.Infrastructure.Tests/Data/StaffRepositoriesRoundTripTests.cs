// Staff-section rebuild plan §4.2/§8: repository round-trips on a real SQLCipher file
// for the staff adapters (inspectors, staff attendance conflict check, compensation
// insert-ignore + 60-day cap + top lists, tag groups, timetable reader).
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.Staff;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Grades;
using Pencil2.Application.Teachers;
using Pencil2.Application.Timetable;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Staff;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Data;

public sealed class StaffRepositoriesRoundTripTests
{
    private const string Year = "2025/2026";

    private static (Pencil2DbContextFactory Factory, string DbPath) CreateFactory(
        TimeProvider? clock = null)
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = Path.Combine(
            Path.GetTempPath(), $"pencil2-staff-repos-{Guid.NewGuid():N}.db");
        return (new Pencil2DbContextFactory(dbPath, () => (byte[])key.Clone(), true, clock), dbPath);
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
            await using (Pencil2DbContext db = await MigratedContextAsync(factory))
            {
                db.Teachers.Add(new Teacher { Id = 7, SchoolYear = Year, FullName = "الحسني" });
                await db.SaveChangesAsync();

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
                db.Cycles.Add(new Cycle
                {
                    Code = CycleCodes.Collegial,
                    LabelAr = "إعدادي",
                });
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
                AddTimetableRow(db, Year, CycleCodes.Collegial, json);
                await db.SaveChangesAsync();
            }

            var reader = new JsonStaffTimetableReader(factory);
            Assert.True(await reader.HasTimetableDataAsync(Year, CycleCodes.Collegial));
            IReadOnlyList<StaffLesson> lessons = await reader.GetTeacherLessonsAsync(
                7, "الحسني", Year, CycleCodes.Collegial);
            Assert.Equal(2, lessons.Count);
            Assert.Contains(lessons, l => l.Day == DayOfWeek.Monday && l.Period == DayPeriod.Morning
                && l.SlotKey == "h1" && l.Section == "TC-1:G1");
            Assert.Empty(await reader.GetTeacherLessonsAsync(
                null, "غير موجود", Year, CycleCodes.Collegial));
            Assert.False(await reader.HasTimetableDataAsync("2024/2025", CycleCodes.Collegial));
        }
        finally
        {
            TryDelete(path);
        }
    }

    [Fact]
    public async Task TimetableReaderScopesLegacyCaseInsensitiveSlotsByCycleAndLabelsPeriods()
    {
        (Pencil2DbContextFactory factory, string path) = CreateFactory();
        try
        {
            await using (Pencil2DbContext db = await MigratedContextAsync(factory))
            {
                db.Cycles.AddRange(
                    new Cycle { Code = CycleCodes.Collegial, LabelAr = "إعدادي" },
                    new Cycle { Code = CycleCodes.Qualifiant, LabelAr = "ثانوي" });
                const string collegialJson = """
                    {
                      "timetables": {
                        "tafwij:الحسني": {
                          "الاثنين": {
                            "morning": {
                              "H1": { "subject": "رياضيات", "students": "1AS" },
                              "h8": { "subject": "علوم", "students": "4AS" },
                              "H0": { "subject": "مرفوض", "students": "0AS" },
                              "H9": { "subject": "مرفوض", "students": "9AS" },
                              "H10": { "subject": "مرفوض", "students": "10AS" }
                            },
                            "afternoon": {
                              "H1": { "subject": "فيزياء", "students": "2AS" }
                            }
                          }
                        }
                      },
                      "teacherMetaByKey": {
                        "tafwij:الحسني": { "teacherId": 7, "teacherName": "الحسني" }
                      }
                    }
                    """;
                const string qualifiantJson = """
                    {
                      "timetables": {
                        "tafwij:الحسني": {
                          "الاثنين": { "morning": { "H1": { "subject": "عربية", "students": "3AS" } } }
                        }
                      },
                      "teacherMetaByKey": {
                        "tafwij:الحسني": { "teacherId": 7, "teacherName": "الحسني" }
                      }
                    }
                    """;
                AddTimetableRow(db, Year, CycleCodes.Collegial, collegialJson);
                AddTimetableRow(db, Year, CycleCodes.Qualifiant, qualifiantJson);
                await db.SaveChangesAsync();
            }

            var reader = new JsonStaffTimetableReader(factory);
            IReadOnlyList<StaffLesson> collegial = await reader.GetTeacherLessonsAsync(
                7, "الحسني", Year, CycleCodes.Collegial);
            Assert.Equal(3, collegial.Count);
            StaffLesson morning = Assert.Single(
                collegial, lesson => lesson.Period == DayPeriod.Morning && lesson.SlotKey == "H1");
            StaffLesson lastMorningSlot = Assert.Single(
                collegial, lesson => lesson.Period == DayPeriod.Morning && lesson.SlotKey == "h8");
            StaffLesson afternoon = Assert.Single(
                collegial, lesson => lesson.Period == DayPeriod.Afternoon);
            Assert.Equal("H1", morning.SlotKey);
            Assert.Equal(8, lastMorningSlot.SlotOrder);
            Assert.Equal("H1", afternoon.SlotKey);
            Assert.Equal(CycleCodes.Collegial, morning.CycleCode);
            Assert.Equal("08:30-09:30", TimetableSlots.SlotLabel(morning.SlotKey, morning.Period));
            Assert.Equal("14:30-15:30", TimetableSlots.SlotLabel(afternoon.SlotKey, afternoon.Period));

            IReadOnlyList<StaffLesson> qualifiant = await reader.GetTeacherLessonsAsync(
                7, "الحسني", Year, CycleCodes.Qualifiant);
            StaffLesson otherCycleLesson = Assert.Single(qualifiant);
            Assert.Equal("عربية", otherCycleLesson.Subject);
            Assert.True(await reader.HasTimetableDataAsync(Year, CycleCodes.Collegial));
            Assert.True(await reader.HasTimetableDataAsync(Year, CycleCodes.Qualifiant));
            Assert.False(await reader.HasTimetableDataAsync(Year, CycleCodes.Primary));
        }
        finally
        {
            TestDb.ClearPool(path);
            TryDelete(path);
        }
    }

    [Fact]
    public async Task TimetableDataStoreUpsertsAndDeletesByYearAndCycleWithClockTimestamp()
    {
        var clock = new MutableClock(new DateTimeOffset(2026, 10, 26, 12, 0, 0, TimeSpan.Zero));
        (Pencil2DbContextFactory factory, string path) = CreateFactory(clock);
        try
        {
            await using (Pencil2DbContext _ = await MigratedContextAsync(factory))
            {
                var store = new EfTimetableDataStore(factory, clock: clock);
                await store.UpsertAsync(Year, CycleCodes.Collegial, """{"version":1}""");

                TimetableDataRow inserted = Assert.IsType<TimetableDataRow>(
                    await store.GetAsync(Year, CycleCodes.Collegial));
                Assert.Equal("""{"version":1}""", inserted.DataJson);
                Assert.Equal(clock.GetUtcNow().UtcDateTime, inserted.UpdatedAt);

                clock.SetUtcNow(clock.GetUtcNow().AddMinutes(5));
                await store.UpsertAsync(Year, CycleCodes.Collegial, """{"version":2}""");
                await store.UpsertAsync(Year, CycleCodes.Qualifiant, """{"version":3}""");

                TimetableDataRow updated = Assert.IsType<TimetableDataRow>(
                    await store.GetAsync(Year, CycleCodes.Collegial));
                Assert.Equal("""{"version":2}""", updated.DataJson);
                Assert.Equal(clock.GetUtcNow().UtcDateTime, updated.UpdatedAt);
                Assert.Equal("""{"version":3}""",
                    (await store.GetAsync(Year, CycleCodes.Qualifiant))?.DataJson);

                await store.DeleteAsync(Year, CycleCodes.Collegial);
                Assert.Null(await store.GetAsync(Year, CycleCodes.Collegial));
                Assert.NotNull(await store.GetAsync(Year, CycleCodes.Qualifiant));
            }
        }
        finally
        {
            TestDb.ClearPool(path);
            TryDelete(path);
        }
    }

    private static TimetableDataRow AddTimetableRow(
        Pencil2DbContext context, string schoolYear, string cycleCode, string json)
    {
        var row = new TimetableDataRow
        {
            SchoolYear = schoolYear,
            CycleCode = cycleCode,
            DataJson = json,
        };
        context.TimetableData.Add(row);
        return row;
    }

    private sealed class MutableClock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;

        public override DateTimeOffset GetUtcNow() => _now;

        public void SetUtcNow(DateTimeOffset value) => _now = value;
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

    [Fact]
    public async Task AssignmentReviewRoundTripsDecisionFields()
    {
        (Pencil2DbContextFactory factory, string path) = CreateFactory();
        try
        {
            int teacherId;
            int assignmentId;
            await using (Pencil2DbContext db = await MigratedContextAsync(factory))
            {
                db.Cycles.Add(new Cycle { Code = "C", LabelAr = "C" });
                db.Cycles.Add(new Cycle { Code = "C2", LabelAr = "C2" });
                var teacher = new Teacher { SchoolYear = Year, FullName = "أحمد العلمي", Active = true };
                db.Teachers.Add(teacher);
                await db.SaveChangesAsync();

                var assignment = new TeacherTeachingAssignment
                {
                    TeacherId = teacher.Id,
                    SchoolYear = Year,
                    CycleCode = "C",
                    LevelCode = null,
                    Section = null,
                    SubjectCode = null,
                    SubjectLabel = "الرياضيات",
                    Source = "agent_xml",
                    DecisionSource = AssignmentDecisionSource.ImportSuggestion,
                    Confidence = AssignmentConfidence.ReviewRequired,
                    IsActive = true,
                };
                db.Set<TeacherTeachingAssignment>().Add(assignment);
                await db.SaveChangesAsync();
                teacherId = teacher.Id;
                assignmentId = assignment.Id;
            }

            var repository = new EfAssignmentReviewRepository(factory);
            IReadOnlyList<AssignmentReviewRow> rows =
                await repository.ListForTeacherAsync(teacherId, Year);
            AssignmentReviewRow row = Assert.Single(rows);
            Assert.Equal(assignmentId, row.Assignment.Id);
            Assert.Equal(AssignmentConfidence.ReviewRequired, row.Assignment.Confidence);
            Assert.Equal("أحمد العلمي", row.TeacherName);

            await repository.UpdateDecisionAsync(
                assignmentId, "C2", AssignmentConfidence.Confirmed,
                AssignmentDecisionSource.AdminDecision, 7,
                "2026-03-09T10:00:00.000Z", isActive: true);

            AssignmentReviewRow? updated = await repository.FindAsync(assignmentId);
            Assert.NotNull(updated);
            Assert.Equal("C2", updated!.Assignment.CycleCode);
            Assert.Equal(AssignmentConfidence.Confirmed, updated.Assignment.Confidence);
            Assert.Equal(AssignmentDecisionSource.AdminDecision, updated.Assignment.DecisionSource);
            Assert.Equal(7, updated.Assignment.DecidedByUserId);
            Assert.Equal("2026-03-09T10:00:00.000Z", updated.Assignment.DecidedAt);
            Assert.True(updated.Assignment.IsActive);

            IReadOnlyList<AssignmentReviewRow> queue =
                await repository.ListReviewQueueAsync(Year, "C2");
            Assert.Empty(queue); // confirmed rows leave the queue
        }
        finally
        {
            TestDb.ClearPool(path);
            TryDelete(path);
        }
    }

    [Fact]
    public async Task ResolveGradesUpdatesIdentityAndCreatesManagerReviewSuggestions()
    {
        (Pencil2DbContextFactory factory, string path) = CreateFactory();
        try
        {
            int teacherId;
            await using (Pencil2DbContext db = await MigratedContextAsync(factory))
            {
                db.Cycles.Add(new Cycle { Code = "C", LabelAr = "C" });
                db.Set<EducationSubject>().Add(
                    new EducationSubject { SubjectCode = "رياضيات", LabelAr = "رياضيات" });
                db.EducationLevels.Add(new EducationLevel
                {
                    LevelCode = "L1", CycleCode = "C", LabelAr = "L1",
                });
                db.Sections.Add(new Section
                {
                    SectionCode = "1AS",
                    RawName = "1AS",
                    NormalizedName = "1as",
                    CycleCode = "C",
                    LevelCode = "L1",
                    SchoolYear = Year,
                });
                var teacher = new Teacher { SchoolYear = Year, FullName = "أحمد العلمي", Active = true };
                db.Teachers.Add(teacher);
                await db.SaveChangesAsync();
                teacherId = teacher.Id;

                for (int i = 1; i <= 2; i++)
                {
                    db.Set<GradeRecord>().Add(new GradeRecord
                    {
                        SchoolYear = Year,
                        CycleCode = "C",
                        StudentCode = $"S{i}",
                        Section = "1AS",
                        Subject = "رياضيات",
                        Grade = 12 + i,
                        Semester = "1",
                        TeacherId = null,
                        TeacherName = "أ. العلمي",
                    });
                }

                await db.SaveChangesAsync();
            }

            var adminActor = new AdminActor();
            var fixedClock = new MutableClock(new DateTimeOffset(2025, 10, 15, 12, 0, 0, TimeSpan.Zero));
            var service = new AssignmentReviewService(
                new EfAssignmentReviewRepository(factory),
                adminActor,
                new FixedYearProvider(),
                new EfGradeStore(factory),
                new EfTeacherRepository(factory),
                clock: fixedClock,
                guard: new AcademicWriteGuard(
                    adminActor, PermissiveSchoolYearCalendarSnapshot.Instance, fixedClock));

            IReadOnlyList<UnresolvedGradeGroup> groups = await service.GetUnresolvedGradesAsync();
            UnresolvedGradeGroup group = Assert.Single(groups);
            Assert.Equal(2, group.Count);
            Assert.Equal("أ. العلمي", group.TeacherName);

            ResolveGradeResult result = await service.ResolveGradesAsync(
                new ResolveGradeRequest(teacherId, "أ. العلمي", "رياضيات", "1AS"));

            Assert.Null(result.Error);
            Assert.Equal(2, result.Updated);
            Assert.Equal(1, result.SuggestionsCreated);
            Assert.Empty(await service.GetUnresolvedGradesAsync());

            var assignments = new EfAssignmentReviewRepository(factory);
            IReadOnlyList<AssignmentReviewRow> rows =
                await assignments.ListForTeacherAsync(teacherId, Year);
            AssignmentReviewRow suggestion = Assert.Single(rows);
            Assert.Equal("manager_review", suggestion.Assignment.Source);
            Assert.Equal(AssignmentConfidence.ReviewRequired, suggestion.Assignment.Confidence);
            Assert.Equal("1AS", suggestion.Assignment.Section);

            await using Pencil2DbContext check = factory.CreateDbContext();
            List<GradeRecord> resolved = await check.Set<GradeRecord>().AsNoTracking()
                .Where(row => row.SchoolYear == Year).ToListAsync();
            Assert.All(resolved, row =>
            {
                Assert.Equal(teacherId, row.TeacherId);
                Assert.Equal("أحمد العلمي", row.TeacherName);
                Assert.Equal("resolved", row.TeacherResolution);
            });
        }
        finally
        {
            TestDb.ClearPool(path);
            TryDelete(path);
        }
    }

    private sealed class AdminActor : IActorProvider
    {
        public ActorContext Current { get; } = new(
            1, "C", new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Roles.Directeur });
    }

    private sealed class FixedYearProvider : ISchoolYearProvider
    {
        public Task<string?> GetActiveAsync(CancellationToken ct = default) =>
            Task.FromResult<string?>(Year);
    }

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
