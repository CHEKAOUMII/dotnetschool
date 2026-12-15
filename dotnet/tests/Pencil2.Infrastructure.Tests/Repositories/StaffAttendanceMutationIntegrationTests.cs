using System.Security.Cryptography;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.Staff;
using Pencil2.Application.Timetable;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Teachers;
using Pencil2.Domain.Staff;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Repositories;
using Xunit;
using StaffTeacherIdentity = Pencil2.Application.Staff.TeacherIdentity;
using TimetableTeacherIdentity = Pencil2.Application.Timetable.TeacherIdentity;

namespace Pencil2.Infrastructure.Tests.Repositories;

public sealed class StaffAttendanceMutationIntegrationTests
{
    private const string Year = "2025/2026";
    private static readonly DateOnly Monday = new(2026, 4, 13);

    [Theory]
    [InlineData("date")]
    [InlineData("teacher")]
    [InlineData("late")]
    public async Task MovingAbsenceReconcilesTheOriginalIdentityAndDate(string change)
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        StaffAttendanceRecord absence = await fixture.SeedAbsenceAsync();
        CompensationSession pending = Fixture.Session();
        await fixture.Compensation.InsertIgnoreBatchAsync([pending]);

        await fixture.Service.UpdateAsync(Fixture.Request(absence.Id) with
        {
            From = change == "date" ? Monday.AddDays(1) : Monday,
            TeacherId = change == "teacher" ? 8 : 7,
            TeacherName = change == "teacher" ? "أستاذ آخر" : "أستاذ الاختبار",
            Type = change == "late" ? AttendanceType.Late : AttendanceType.Absence,
            ArrivalTime = change == "late" ? "09:00" : null,
            LateDurationMinutes = change == "late" ? 30 : null,
        });

        await using Pencil2DbContext db = fixture.Factory.CreateDbContext();
        Assert.NotNull((await db.CompensationSessions.IgnoreQueryFilters().SingleAsync(s => s.Id == pending.Id)).DeletedAt);
        StaffAttendanceRecord saved = await db.StaffAttendanceRecords.SingleAsync();
        Assert.Equal(change == "date" ? Monday.AddDays(1) : Monday, saved.AttendanceDate);
        Assert.Equal(change == "teacher" ? 8 : 7, saved.TeacherId);
        Assert.Equal(change == "late" ? AttendanceType.Late : AttendanceType.Absence, saved.Type);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InvalidatingCompletedCompensationRollsBackTheActualServiceMutation(bool delete)
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        StaffAttendanceRecord absence = await fixture.SeedAbsenceAsync();
        CompensationSession completed = Fixture.Session();
        completed.Compensated = true;
        completed.CompensatedDate = Monday;
        await fixture.Compensation.InsertIgnoreBatchAsync([completed]);

        BusinessRuleException failure = await Assert.ThrowsAsync<BusinessRuleException>(() => delete
            ? fixture.Service.DeleteAsync(absence.Id)
            : fixture.Service.UpdateAsync(Fixture.Request(absence.Id) with { From = Monday.AddDays(1) }));
        Assert.Contains("مكتملة", failure.Message);

        StaffAttendanceRecord? saved = await fixture.Attendance.FindByIdAsync(absence.Id);
        Assert.NotNull(saved);
        Assert.Equal(Monday, saved.AttendanceDate);
        await using Pencil2DbContext db = fixture.Factory.CreateDbContext();
        Assert.True((await db.CompensationSessions.SingleAsync()).Compensated);
    }

    [Fact]
    public async Task DeletingAbsencePreservesOtherCycleCompensationAndAuditsBothSoftDeletes()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        StaffAttendanceRecord absence = await fixture.SeedAbsenceAsync();
        CompensationSession own = Fixture.Session();
        CompensationSession otherCycle = Fixture.Session();
        otherCycle.CycleCode = CycleCodes.Qualifiant;
        otherCycle.Section = "OTHER-1";
        await fixture.Compensation.InsertIgnoreBatchAsync([own, otherCycle]);

        await fixture.Service.DeleteAsync(absence.Id);

        await using Pencil2DbContext db = fixture.Factory.CreateDbContext();
        Assert.Equal(otherCycle.Id, (await db.CompensationSessions.SingleAsync()).Id);
        Assert.Empty(await db.StaffAttendanceRecords.ToListAsync());
        Assert.True(await db.Set<AuditLogEntry>().AnyAsync(a => a.EntityType == nameof(StaffAttendanceRecord)
            && a.EntityId == absence.Id.ToString(CultureInfo.InvariantCulture) && a.Action == AuditAction.Deleted));
        Assert.True(await db.Set<AuditLogEntry>().AnyAsync(a => a.EntityType == nameof(CompensationSession)
            && a.EntityId == own.Id.ToString(CultureInfo.InvariantCulture) && a.Action == AuditAction.Deleted));
    }

    [Fact]
    public async Task ReplacingMorningWithAfternoonUsesDistinctGlobalSlotsForTheSameSection()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        StaffAttendanceRecord absence = await fixture.SeedAbsenceAsync();
        CompensationSession pending = Fixture.Session();
        await fixture.Compensation.InsertIgnoreBatchAsync([pending]);

        await fixture.Service.UpdateAsync(Fixture.Request(absence.Id) with { Period = AbsencePeriod.Afternoon });

        await using Pencil2DbContext db = fixture.Factory.CreateDbContext();
        CompensationSession remaining = await db.CompensationSessions.SingleAsync();
        Assert.Equal("h5", remaining.PeriodSlot);
        Assert.Equal("14:30-15:30", remaining.PeriodTime);
        Assert.NotEqual(pending.Id, remaining.Id);
    }

    [Fact]
    public async Task FullDaySeedingKeepsMorningAndAfternoonWithTheSameLocalSlotAndSection()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        StaffAttendanceRecord absence = await fixture.SeedAbsenceAsync();
        await fixture.Service.UpdateAsync(Fixture.Request(absence.Id) with { Period = AbsencePeriod.FullDay });
        var seeding = new CompensationService(fixture.Compensation, fixture.Attendance, new Timetable(),
            new EfTeacherRepository(fixture.Factory, fixture.Ambient), new Actor(), new SchoolYear(), clock: new Clock());

        await seeding.SeedFromAttendanceAsync(Monday, Monday);
        await seeding.SeedFromAttendanceAsync(Monday, Monday);

        await using Pencil2DbContext db = fixture.Factory.CreateDbContext();
        Assert.Equal(["h1", "h5"], await db.CompensationSessions.OrderBy(s => s.PeriodSlot)
            .Select(s => s.PeriodSlot).ToArrayAsync());
    }

    [Fact]
    public async Task QueryPageAsyncPagesClampsAndFiltersByTeacherQueryOnSqlite()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        await using (Pencil2DbContext db = fixture.Factory.CreateDbContext())
        {
            db.Teachers.AddRange(
                new Teacher { Id = 11, SchoolYear = Year, FullName = "أحمد العلوي" },
                new Teacher { Id = 12, SchoolYear = Year, FullName = "فاطمة الزهراء" },
                new Teacher { Id = 13, SchoolYear = Year, FullName = "يوسف المنصوري" });
            await db.SaveChangesAsync();
        }

        StaffAttendanceRecord r1 = new()
        {
            SchoolYear = Year, TeacherId = 11, TeacherName = "أحمد العلوي",
            AttendanceDate = new DateOnly(2026, 4, 1), Type = AttendanceType.Absence, AbsencePeriod = AbsencePeriod.Morning,
        };
        StaffAttendanceRecord r2 = new()
        {
            SchoolYear = Year, TeacherId = 12, TeacherName = "فاطمة الزهراء",
            AttendanceDate = new DateOnly(2026, 4, 2), Type = AttendanceType.Late, AbsencePeriod = AbsencePeriod.FullDay,
        };
        StaffAttendanceRecord r3 = new()
        {
            SchoolYear = Year, TeacherId = 13, TeacherName = "يوسف المنصوري",
            AttendanceDate = new DateOnly(2026, 4, 3), Type = AttendanceType.Absence, AbsencePeriod = AbsencePeriod.FullDay,
        };
        StaffAttendanceRecord r4 = new()
        {
            SchoolYear = Year, TeacherId = 11, TeacherName = "أحمد العلوي",
            AttendanceDate = new DateOnly(2026, 4, 4), Type = AttendanceType.Absence, AbsencePeriod = AbsencePeriod.Afternoon,
        };
        StaffAttendanceRecord r5 = new()
        {
            SchoolYear = Year, TeacherId = 12, TeacherName = "فاطمة الزهراء",
            AttendanceDate = new DateOnly(2026, 4, 5), Type = AttendanceType.Absence, AbsencePeriod = AbsencePeriod.Morning,
        };
        StaffAttendanceRecord deleted = new()
        {
            SchoolYear = Year, TeacherId = 11, TeacherName = "أحمد العلوي",
            AttendanceDate = new DateOnly(2026, 4, 6), Type = AttendanceType.Absence, AbsencePeriod = AbsencePeriod.FullDay,
        };
        await fixture.Attendance.SaveBatchAsync([r1, r2, r3, r4, r5, deleted]);
        await fixture.Attendance.DeleteAsync(deleted.Id);

        // Page 1 (newest first): r5, r4
        StaffAttendanceRecordPage page1 = await fixture.Attendance.QueryPageAsync(
            new StaffAttendanceEntryFilter(Year, null, null, null, Page: 1, PageSize: 2));
        Assert.Equal(5, page1.Total);
        Assert.Equal([r5.Id, r4.Id], page1.Records.Select(r => r.Id));

        // Page 2: r3, r2
        StaffAttendanceRecordPage page2 = await fixture.Attendance.QueryPageAsync(
            new StaffAttendanceEntryFilter(Year, null, null, null, Page: 2, PageSize: 2));
        Assert.Equal(5, page2.Total);
        Assert.Equal([r3.Id, r2.Id], page2.Records.Select(r => r.Id));

        // Page 99 clamps to last page (page 3): r1
        StaffAttendanceRecordPage clampedHigh = await fixture.Attendance.QueryPageAsync(
            new StaffAttendanceEntryFilter(Year, null, null, null, Page: 99, PageSize: 2));
        Assert.Equal(5, clampedHigh.Total);
        Assert.Equal([r1.Id], clampedHigh.Records.Select(r => r.Id));

        // Page 0 clamps to page 1: r5, r4
        StaffAttendanceRecordPage clampedLow = await fixture.Attendance.QueryPageAsync(
            new StaffAttendanceEntryFilter(Year, null, null, null, Page: 0, PageSize: 2));
        Assert.Equal(5, clampedLow.Total);
        Assert.Equal([r5.Id, r4.Id], clampedLow.Records.Select(r => r.Id));

        // TeacherQuery: Arabic hamza/alef folding ("احمد" matches "أحمد العلوي")
        StaffAttendanceRecordPage hamzaMatch = await fixture.Attendance.QueryPageAsync(
            new StaffAttendanceEntryFilter(Year, null, null, null, Page: 1, PageSize: 10, TeacherQuery: "  احمد  "));
        Assert.Equal(2, hamzaMatch.Total);
        Assert.Equal([r4.Id, r1.Id], hamzaMatch.Records.Select(r => r.Id));

        // TeacherQuery: taa marbuta folding ("فاطمه" matches "فاطمة الزهراء")
        StaffAttendanceRecordPage taaMatch = await fixture.Attendance.QueryPageAsync(
            new StaffAttendanceEntryFilter(Year, null, null, null, Page: 1, PageSize: 10, TeacherQuery: "فاطمه"));
        Assert.Equal(2, taaMatch.Total);
        Assert.Equal([r5.Id, r2.Id], taaMatch.Records.Select(r => r.Id));

        // TeacherQuery: LIKE metacharacter '%' is escaped (does not match all rows)
        StaffAttendanceRecordPage escapedWildcard = await fixture.Attendance.QueryPageAsync(
            new StaffAttendanceEntryFilter(Year, null, null, null, Page: 1, PageSize: 10, TeacherQuery: "%العلوي"));
        Assert.Equal(0, escapedWildcard.Total);
        Assert.Empty(escapedWildcard.Records);

        // TeacherQuery: whitespace-only is ignored
        StaffAttendanceRecordPage blankQuery = await fixture.Attendance.QueryPageAsync(
            new StaffAttendanceEntryFilter(Year, null, null, null, Page: 1, PageSize: 10, TeacherQuery: "   "));
        Assert.Equal(5, blankQuery.Total);
    }

    [Fact]
    public async Task GetStatsAsyncReturnsAccurateMonthAndYearCountsIncludingBoundariesAndEmptyYear()
    {
        await using Fixture fixture = await Fixture.CreateAsync();

        // Empty year returns all zeroes
        StaffAttendanceMonthStats emptyStats = await fixture.Attendance.GetStatsAsync(Year, new DateOnly(2025, 12, 15));
        Assert.Equal(new StaffAttendanceMonthStats(0, 0, 0), emptyStats);

        await using (Pencil2DbContext db = fixture.Factory.CreateDbContext())
        {
            db.Teachers.Add(new Teacher { Id = 9, SchoolYear = "2024/2025", FullName = "أستاذ الاختبار" });
            await db.SaveChangesAsync();
        }

        StaffAttendanceRecord prevMonthLastDay = new()
        {
            SchoolYear = Year, TeacherId = 7, TeacherName = "أستاذ الاختبار",
            AttendanceDate = new DateOnly(2025, 11, 30), Type = AttendanceType.Absence, AbsencePeriod = AbsencePeriod.FullDay,
        };
        StaffAttendanceRecord targetMonthFirstDay = new()
        {
            SchoolYear = Year, TeacherId = 7, TeacherName = "أستاذ الاختبار",
            AttendanceDate = new DateOnly(2025, 12, 1), Type = AttendanceType.Absence, AbsencePeriod = AbsencePeriod.Morning,
        };
        StaffAttendanceRecord targetMonthLate = new()
        {
            SchoolYear = Year, TeacherId = 8, TeacherName = "أستاذ الاختبار 2",
            AttendanceDate = new DateOnly(2025, 12, 15), Type = AttendanceType.Late, AbsencePeriod = AbsencePeriod.FullDay,
        };
        StaffAttendanceRecord targetMonthLastDay = new()
        {
            SchoolYear = Year, TeacherId = 7, TeacherName = "أستاذ الاختبار",
            AttendanceDate = new DateOnly(2025, 12, 31), Type = AttendanceType.Absence, AbsencePeriod = AbsencePeriod.Afternoon,
        };
        StaffAttendanceRecord nextMonthFirstDay = new()
        {
            SchoolYear = Year, TeacherId = 8, TeacherName = "أستاذ الاختبار 2",
            AttendanceDate = new DateOnly(2026, 1, 1), Type = AttendanceType.Late, AbsencePeriod = AbsencePeriod.FullDay,
        };
        StaffAttendanceRecord softDeletedInMonth = new()
        {
            SchoolYear = Year, TeacherId = 8, TeacherName = "أستاذ الاختبار 2",
            AttendanceDate = new DateOnly(2025, 12, 10), Type = AttendanceType.Absence, AbsencePeriod = AbsencePeriod.FullDay,
        };
        StaffAttendanceRecord otherYearInMonth = new()
        {
            SchoolYear = "2024/2025", TeacherId = 9, TeacherName = "أستاذ الاختبار",
            AttendanceDate = new DateOnly(2025, 12, 12), Type = AttendanceType.Absence, AbsencePeriod = AbsencePeriod.FullDay,
        };

        await fixture.Attendance.SaveBatchAsync(
        [
            prevMonthLastDay,
            targetMonthFirstDay,
            targetMonthLate,
            targetMonthLastDay,
            nextMonthFirstDay,
            softDeletedInMonth,
        ]);
        await fixture.Attendance.SaveBatchAsync([otherYearInMonth]);
        await fixture.Attendance.DeleteAsync(softDeletedInMonth.Id);

        // December 2025 (also exercises December -> January year rollover boundary):
        // Absences in Dec: Dec 1, Dec 31 (2)
        // Lates in Dec: Dec 15 (1)
        // Year total in 2025/2026: 5 live rows (excluding soft-deleted and 2024/2025)
        StaffAttendanceMonthStats decStats = await fixture.Attendance.GetStatsAsync(Year, new DateOnly(2025, 12, 15));
        Assert.Equal(new StaffAttendanceMonthStats(AbsencesThisMonth: 2, LatesThisMonth: 1, YearTotal: 5), decStats);

        // January 2026: 0 absences, 1 late (Jan 1), 5 year total
        StaffAttendanceMonthStats janStats = await fixture.Attendance.GetStatsAsync(Year, new DateOnly(2026, 1, 1));
        Assert.Equal(new StaffAttendanceMonthStats(AbsencesThisMonth: 0, LatesThisMonth: 1, YearTotal: 5), janStats);
    }

    [Fact]
    public async Task JsonStaffTimetableReaderBatchMatchesSingleTeacherResolutionAndLoadsDatabaseOnce()
    {
        await using Fixture fixture = await Fixture.CreateAsync();

        string legacyV3Json = """
        {
          "version": 3,
          "teachers": [
            { "key": "tafwij:ALAMI", "displayName": "محمد العلمي", "teacherId": 12, "teacherName": "محمد العلمي" },
            { "key": "tafwij:BENNANI", "displayName": "فاطمة بناني", "teacherId": null, "teacherName": "فاطمة بناني" }
          ],
          "teacherMetaByKey": {
            "tafwij:ALAMI": { "key": "tafwij:ALAMI", "displayName": "محمد العلمي", "teacherId": 12, "teacherName": "محمد العلمي" },
            "tafwij:BENNANI": { "key": "tafwij:BENNANI", "displayName": "فاطمة بناني", "teacherId": null, "teacherName": "فاطمة بناني" }
          },
          "timetables": {
            "tafwij:ALAMI": {
              "الاثنين": {
                "morning": {
                  "H1": { "subject": "الرياضيات", "students": "TCSF-1:G1", "room": "S1" },
                  "H2": { "subject": "الرياضيات", "students": "TCSF-1:G1", "room": "S1" }
                }
              }
            },
            "tafwij:BENNANI": {
              "الأربعاء": {
                "afternoon": {
                  "H1": { "subject": "اللغة الفرنسية", "students": "2BAC-1", "room": "S4" }
                }
              }
            }
          }
        }
        """;

        // Typed v4 JSON with two distinct teachers
        var typedTeacherA = new TimetableTeacherIdentity("teacher:12", 12, "محمد العلمي", "محمد العلمي", matchStatus: "cin");
        var typedTeacherB = new TimetableTeacherIdentity("teacher:bennani", null, "فاطمة بناني", "فاطمة بناني", matchStatus: "name");
        var metaA = new TimetableTeacherMeta { Key = "teacher:12", TeacherId = 12, DisplayName = "محمد العلمي", TeacherName = "محمد العلمي" };
        var metaB = new TimetableTeacherMeta { Key = "teacher:bennani", TeacherId = null, DisplayName = "فاطمة بناني", TeacherName = "فاطمة بناني" };
        var typedDoc = new TimetableDocument
        {
            Teachers = [metaA, metaB],
            TeacherMetaByKey = new Dictionary<string, TimetableTeacherMeta>(StringComparer.Ordinal)
            {
                [metaA.Key] = metaA,
                [metaB.Key] = metaB,
            },
            Activities =
            [
                new TimetableActivity(
                    "act-1", "teacher:12", new SubjectIdentity("MATH", "الرياضيات"), "TCSF-1:G1",
                    RoomIdentity.Create("S1"), TimetableSpan.Create("الاثنين", DayPeriod.Morning, "H1", 2),
                    typedTeacherA, [new StudentGroupReference("TCSF-1", "G1", "TCSF-1:G1")]),
                new TimetableActivity(
                    "act-2", "teacher:bennani", new SubjectIdentity("FR", "اللغة الفرنسية"), "2BAC-1",
                    RoomIdentity.Create("S4"), TimetableSpan.Create("الأربعاء", DayPeriod.Afternoon, "H1", 1),
                    typedTeacherB, [new StudentGroupReference("2BAC-1", null, "2BAC-1")]),
            ],
        };
        string typedV4Json = TimetableDocumentCodec.Encode(typedDoc);

        await using (Pencil2DbContext db = fixture.Factory.CreateDbContext())
        {
            db.TimetableData.AddRange(
                new TimetableDataRow { SchoolYear = Year, CycleCode = CycleCodes.Collegial, DataJson = legacyV3Json, UpdatedAt = DateTime.UtcNow },
                new TimetableDataRow { SchoolYear = Year, CycleCode = CycleCodes.Qualifiant, DataJson = typedV4Json, UpdatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
        }

        var countingFactory = new CountingDbContextFactory(fixture.Factory);
        var reader = new JsonStaffTimetableReader(countingFactory);

        // Empty batch does not touch SQLite at all
        IReadOnlyDictionary<StaffTeacherIdentity, IReadOnlyList<StaffLesson>> emptyBatch =
            await reader.GetTeachersLessonsBatchAsync([], Year, CycleCodes.Collegial);
        Assert.Empty(emptyBatch);
        Assert.Equal(0, countingFactory.CreateCount);

        StaffTeacherIdentity[] queryTeachers =
        [
            new(12, "محمد العلمي"),
            new(12, "  محمد العلمي  "), // duplicate after trimming
            new(null, "فاطمة بناني"),
            new(999, "أستاذ غير موجود"),
        ];

        // Verify both legacy v3 (Collegial) and typed v4 (Qualifiant) branches
        foreach (string cycle in new[] { CycleCodes.Collegial, CycleCodes.Qualifiant })
        {
            countingFactory.Reset();
            IReadOnlyDictionary<StaffTeacherIdentity, IReadOnlyList<StaffLesson>> batch =
                await reader.GetTeachersLessonsBatchAsync(queryTeachers, Year, cycle);

            Assert.Equal(1, countingFactory.CreateCount);
            Assert.Equal(3, batch.Count);

            foreach (StaffTeacherIdentity key in new StaffTeacherIdentity[]
            {
                new(12, "محمد العلمي"),
                new(null, "فاطمة بناني"),
                new(999, "أستاذ غير موجود"),
            })
            {
                IReadOnlyList<StaffLesson> single = await reader.GetTeacherLessonsAsync(key.Id, key.Name, Year, cycle);
                Assert.True(batch.TryGetValue(key, out IReadOnlyList<StaffLesson>? batched));
                Assert.Equal(single, batched);
            }

            Assert.Equal(2, batch[new StaffTeacherIdentity(12, "محمد العلمي")].Count);
            Assert.Single(batch[new StaffTeacherIdentity(null, "فاطمة بناني")]);
            Assert.Empty(batch[new StaffTeacherIdentity(999, "أستاذ غير موجود")]);
        }
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly string _path = Path.Combine(Path.GetTempPath(), $"pencil2-staff-mutation-{Guid.NewGuid():N}.db");
        public Pencil2DbContextFactory Factory { get; }
        public AmbientDbScope Ambient { get; }
        public EfStaffAttendanceRepository Attendance { get; }
        public EfCompensationRepository Compensation { get; }
        public StaffAttendanceService Service { get; }

        private Fixture()
        {
            byte[] key = RandomNumberGenerator.GetBytes(32);
            Factory = new Pencil2DbContextFactory(_path, () => (byte[])key.Clone(), true, clock: new Clock());
            Ambient = new AmbientDbScope(Factory);
            Attendance = new EfStaffAttendanceRepository(Factory, Ambient);
            Compensation = new EfCompensationRepository(Factory, Ambient);
            Service = new StaffAttendanceService(Attendance, new Timetable(), new EfTeacherRepository(Factory, Ambient),
                new Actor(), new SchoolYear(), Compensation, new EfUnitOfWork(Ambient), clock: new Clock());
        }

        public static async Task<Fixture> CreateAsync()
        {
            var fixture = new Fixture();
            await using Pencil2DbContext db = fixture.Factory.CreateDbContext();
            await db.Database.MigrateAsync();
            db.Cycles.AddRange(
                new Pencil2.Domain.Lookups.Cycle { Code = CycleCodes.Collegial, LabelAr = "الإعدادي", IsActive = true },
                new Pencil2.Domain.Lookups.Cycle { Code = CycleCodes.Qualifiant, LabelAr = "التأهيلي", IsActive = true });
            db.Teachers.AddRange(
                new Teacher { Id = 7, SchoolYear = Year, FullName = "أستاذ الاختبار", Active = true },
                new Teacher { Id = 8, SchoolYear = Year, FullName = "أستاذ الاختبار 2", Active = true });
            db.TeacherCycleAffiliations.AddRange(
                new TeacherCycleAffiliation
                {
                    TeacherId = 7,
                    SchoolYear = Year,
                    CycleCode = CycleCodes.Collegial,
                    Source = AffiliationSource.Manual,
                    IsActive = true,
                },
                new TeacherCycleAffiliation
                {
                    TeacherId = 8,
                    SchoolYear = Year,
                    CycleCode = CycleCodes.Collegial,
                    Source = AffiliationSource.Manual,
                    IsActive = true,
                });
            await db.SaveChangesAsync();
            return fixture;
        }

        public async Task<StaffAttendanceRecord> SeedAbsenceAsync()
        {
            var absence = new StaffAttendanceRecord
            {
                TeacherId = 7, TeacherName = "أستاذ الاختبار", SchoolYear = Year, AttendanceDate = Monday,
                Type = AttendanceType.Absence, AbsencePeriod = AbsencePeriod.Morning,
            };
            await Attendance.SaveBatchAsync([absence]);
            return absence;
        }

        public static CompensationSession Session() => new()
        {
            TeacherId = 7, TeacherName = "أستاذ الاختبار", SchoolYear = Year, AbsenceDate = Monday,
            Section = "TC-1", PeriodSlot = "h1", PeriodTime = "08:30-09:30", CycleCode = CycleCodes.Collegial,
        };

        public static StaffAttendanceSaveRequest Request(int id) => new(id, 7, "أستاذ الاختبار", "رياضيات",
            AttendanceType.Absence, AbsencePeriod.Morning, Monday, null, null, null, null, null);

        public ValueTask DisposeAsync()
        {
            TestDb.ClearPool(_path);
            foreach (string suffix in new[] { "", "-wal", "-shm", "-journal" })
            {
                File.Delete(_path + suffix);
            }
            return ValueTask.CompletedTask;
        }
    }

    private sealed class Actor : IActorProvider
    {
        public ActorContext Current { get; } = new(1, CycleCodes.Collegial, new HashSet<string> { Roles.Directeur });
    }

    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 4, 15, 12, 0, 0, TimeSpan.Zero);
    }

    private sealed class SchoolYear : ISchoolYearProvider
    {
        public Task<string?> GetActiveAsync(CancellationToken ct = default) => Task.FromResult<string?>(Year);
    }

    private sealed class CountingDbContextFactory(IDbContextFactory<Pencil2DbContext> inner) : IDbContextFactory<Pencil2DbContext>
    {
        public int CreateCount { get; private set; }

        public void Reset() => CreateCount = 0;

        public Pencil2DbContext CreateDbContext()
        {
            CreateCount++;
            return inner.CreateDbContext();
        }
    }

    private sealed class Timetable : IStaffTimetableReader
    {
        public Task<bool> HasTimetableDataAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => Task.FromResult(true);

        public Task<IReadOnlyList<StaffLesson>> GetTeacherLessonsAsync(int? teacherId, string teacherName,
            string schoolYear, string cycleCode, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<StaffLesson>>(
                [.. new[] { DayOfWeek.Monday, DayOfWeek.Tuesday }.SelectMany(day => new[]
                {
                    new StaffLesson(day, DayPeriod.Morning, "H1", 1, "TC-1", "رياضيات", "7", cycleCode),
                    new StaffLesson(day, DayPeriod.Afternoon, "H1", 1, "TC-1", "رياضيات", "7", cycleCode),
                })]);
    }
}

