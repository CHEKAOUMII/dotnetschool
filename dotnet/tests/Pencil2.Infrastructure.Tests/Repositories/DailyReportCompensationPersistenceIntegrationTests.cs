// November 23 review plan §3 (candidates 04/08), acceptance: real EF write/read coverage
// for the daily report's explicit compensation persistence contract. Uses the real
// DailyReportService + CompensationService over migrated, encrypted SQLite with the real
// JsonStaffTimetableReader, EfStaffAttendanceRepository and EfCompensationRepository.
//
// Covered: writable current-school-year report seeds the exact calculated candidates and
// marks them persisted from the actual read-back; a second run creates no duplicates; an
// already completed session retains its state; administrative / viewer / historical /
// closed-year contexts render with zero compensation writes and count as skipped; a
// genuine seed failure is exposed as failed while the report still renders; cancellation
// propagates; same-name teachers collide on the legacy name-based unique key (documented
// edge — the calculation keeps them distinct by id, the index keeps the first row).
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Staff;
using Pencil2.Application.Timetable;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Staff;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Repositories;
using Xunit;
using TimetableTeacherIdentity = Pencil2.Application.Timetable.TeacherIdentity;

namespace Pencil2.Infrastructure.Tests.Repositories;

public sealed class DailyReportCompensationPersistenceIntegrationTests
{
    private const string Year = "2025/2026";
    private static readonly DateOnly Monday = new(2026, 4, 13);

    [Fact]
    public async Task WritableCurrentYearReportSeedsCalculatedCandidatesAndReadsThemBack()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        await fixture.SeedAbsenceAsync(teacherId: 7, period: AbsencePeriod.FullDay);

        DailyReportDto first = await fixture.Report.BuildAsync(Monday);

        Assert.Equal(DailyReportPersistenceStatus.Seeded, first.CompensationPersistence?.Status);
        Assert.Equal(4, first.CompensationPersistence?.Inserted);
        Assert.Equal(0, first.CompensationPersistence?.Ignored);
        Assert.Equal(4, first.SessionsNeedingCompensation.Count);
        Assert.All(first.SessionsNeedingCompensation, row => Assert.True(row.Persisted));
        Assert.Equal(["h1", "h2", "h5", "h6"],
            [.. first.SessionsNeedingCompensation.Select(r => r.PeriodSlot).Order(StringComparer.Ordinal)]);

        await using (Pencil2DbContext db = fixture.Factory.CreateDbContext())
        {
            List<CompensationSession> rows = await db.CompensationSessions.ToListAsync();
            Assert.Equal(4, rows.Count);
            Assert.All(rows, row =>
            {
                Assert.Equal(Year, row.SchoolYear);
                Assert.Equal(CycleCodes.Collegial, row.CycleCode);
                Assert.Equal(Monday, row.AbsenceDate);
                Assert.Equal(7, row.TeacherId);
                Assert.Equal("نفس الاسم", row.TeacherName);
                Assert.Equal("TC-1", row.Section);
                Assert.False(row.Compensated);
                Assert.Null(row.DeletedAt);
            });
        }

        // Second run: idempotent — no duplicate rows, all ignored.
        DailyReportDto second = await fixture.Report.BuildAsync(Monday);
        Assert.Equal(DailyReportPersistenceStatus.Seeded, second.CompensationPersistence?.Status);
        Assert.Equal(0, second.CompensationPersistence?.Inserted);
        Assert.Equal(4, second.CompensationPersistence?.Ignored);
        await using (Pencil2DbContext db = fixture.Factory.CreateDbContext())
        {
            Assert.Equal(4, await db.CompensationSessions.CountAsync());
        }

        // An already completed session retains its state across rebuilds.
        await using (Pencil2DbContext db = fixture.Factory.CreateDbContext())
        {
            CompensationSession completed = await db.CompensationSessions.OrderBy(r => r.PeriodSlot).FirstAsync();
            completed.Compensated = true;
            completed.CompensatedDate = Monday;
            await db.SaveChangesAsync();
        }

        DailyReportDto third = await fixture.Report.BuildAsync(Monday);
        Assert.Equal(0, third.CompensationPersistence?.Inserted);
        Assert.Equal(1, third.CompensatedDone);
        Assert.Equal(4, third.CompensatedTotal);
        await using (Pencil2DbContext db = fixture.Factory.CreateDbContext())
        {
            CompensationSession row = await db.CompensationSessions.OrderBy(r => r.PeriodSlot).FirstAsync();
            Assert.True(row.Compensated);
            Assert.Equal(Monday, row.CompensatedDate);
            Assert.Equal(4, await db.CompensationSessions.CountAsync());
        }
    }

    [Fact]
    public async Task MorningAbsenceSeedsOnlyTheMorningHalfThroughEf()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        await fixture.SeedAbsenceAsync(teacherId: 7, period: AbsencePeriod.Morning);

        DailyReportDto report = await fixture.Report.BuildAsync(Monday);

        Assert.Equal(2, report.CompensationPersistence?.Inserted);
        Assert.Equal(["h1", "h2"], [.. report.SessionsNeedingCompensation.Select(r => r.PeriodSlot).Order(StringComparer.Ordinal)]);
        await using Pencil2DbContext db = fixture.Factory.CreateDbContext();
        Assert.Equal(["h1", "h2"],
            [.. (await db.CompensationSessions.Select(r => r.PeriodSlot).ToListAsync()).Order(StringComparer.Ordinal)]);
    }

    [Theory]
    [InlineData("administrative")]
    [InlineData("viewer")]
    [InlineData("closed")]
    [InlineData("historical")]
    public async Task ReadOnlyContextsRenderWithZeroCompensationWritesAndCountAsSkipped(string mode)
    {
        await using Fixture fixture = await Fixture.CreateAsync(mode);
        await fixture.SeedAbsenceAsync(teacherId: 7, period: AbsencePeriod.FullDay);

        DailyReportDto report = mode == "administrative"
            ? await fixture.Report.BuildAsync(Monday, administrative: true)
            : await fixture.Report.BuildAsync(Monday);

        Assert.Equal(DailyReportPersistenceStatus.Skipped, report.CompensationPersistence?.Status);
        Assert.Equal(mode switch
        {
            "administrative" => DailyReportService.AdministrativeSkipCode,
            "viewer" => AuthorizationErrorCodes.Forbidden,
            "closed" => AcademicWriteGuardErrorCodes.YearClosed,
            _ => AcademicWriteGuardErrorCodes.NonCurrentYear,
        }, report.CompensationPersistence?.Code);
        Assert.NotEmpty(report.SessionsNeedingCompensation); // report still renders
        await using Pencil2DbContext db = fixture.Factory.CreateDbContext();
        Assert.Equal(0, await db.CompensationSessions.CountAsync()); // zero compensation writes
    }

    [Fact]
    public async Task GenuineSeedFailureIsExposedAsFailedAndTheReportStillRenders()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        await fixture.SeedAbsenceAsync(teacherId: 7, period: AbsencePeriod.FullDay);
        Exception? callbackError = null;
        DateOnly callbackDay = default;
        int callbackCount = -1;
        fixture.Report = fixture.BuildReport(
            new ThrowingCompensationRepository(fixture.Compensation, new InvalidOperationException("disk full")),
            (ex, day, count) =>
            {
                callbackError = ex;
                callbackDay = day;
                callbackCount = count;
            });

        DailyReportDto report = await fixture.Report.BuildAsync(Monday);

        Assert.Equal(DailyReportPersistenceStatus.Failed, report.CompensationPersistence?.Status);
        Assert.Equal("disk full", report.CompensationPersistence?.Error);
        Assert.Equal(4, report.SessionsNeedingCompensation.Count);
        Assert.All(report.SessionsNeedingCompensation, row => Assert.False(row.Persisted));
        Assert.NotNull(callbackError);
        Assert.Equal("disk full", callbackError.Message);
        Assert.Equal(Monday, callbackDay);
        Assert.Equal(4, callbackCount);
        await using Pencil2DbContext db = fixture.Factory.CreateDbContext();
        Assert.Equal(0, await db.CompensationSessions.CountAsync());
    }

    [Fact]
    public async Task SeedCancellationPropagatesOutOfTheReportBuild()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        await fixture.SeedAbsenceAsync(teacherId: 7, period: AbsencePeriod.FullDay);
        fixture.Report = fixture.BuildReport(
            new ThrowingCompensationRepository(fixture.Compensation, new OperationCanceledException()));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.Report.BuildAsync(Monday));
    }

    [Fact]
    public async Task RenamedTeacherUsesTheSameCompensationKeyInBothSeedingPaths()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        await fixture.SeedAbsenceAsync(teacherId: 7, period: AbsencePeriod.FullDay);
        await using (Pencil2DbContext db = fixture.Factory.CreateDbContext())
        {
            Teacher teacher = await db.Teachers.SingleAsync(row => row.Id == 7);
            teacher.FullName = "الاسم الحالي";
            await db.SaveChangesAsync();
        }

        DailyReportDto report = await fixture.Report.BuildAsync(Monday);
        CompensationSeedOutcome repeat = await fixture.BuildCompensationService().SeedFromAttendanceAsync(Monday, Monday);

        Assert.Equal(4, report.CompensationPersistence?.Inserted);
        Assert.Equal(0, repeat.Inserted);
        Assert.Equal(4, repeat.Ignored);
        await using Pencil2DbContext verify = fixture.Factory.CreateDbContext();
        List<CompensationSession> sessions = await verify.CompensationSessions.ToListAsync();
        Assert.Equal(4, sessions.Count);
        Assert.All(sessions, session => Assert.Equal("الاسم الحالي", session.TeacherName));
    }

    [Fact]
    public async Task CalculatedCompensationForADifferentCycleIsRefusedBeforeWriting()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        var row = new CompensationSession
        {
            SchoolYear = Year,
            CycleCode = CycleCodes.Qualifiant,
        };

        await Assert.ThrowsAsync<BusinessRuleException>(() =>
            fixture.BuildCompensationService().SeedCalculatedSessionsAsync(Year, [row]));

        await using Pencil2DbContext db = fixture.Factory.CreateDbContext();
        Assert.Empty(await db.CompensationSessions.ToListAsync());
    }

    [Fact]
    public async Task SameNameTeachersCollideOnTheLegacyNameBasedKeyOnlyAtPersistence()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        // Teachers 7 and 8 share the display name "نفس الاسم"; both teach TC-1 Monday H1.
        await fixture.SeedAbsenceAsync(teacherId: 7, period: AbsencePeriod.FullDay);
        await fixture.SeedAbsenceAsync(teacherId: 8, period: AbsencePeriod.Morning);

        DailyReportDto report = await fixture.Report.BuildAsync(Monday);

        // The shared calculation keeps both identities distinct: 4 + 1 = 5 candidates.
        Assert.Equal(5, report.SessionsNeedingCompensation.Count);
        Assert.Equal(DailyReportPersistenceStatus.Seeded, report.CompensationPersistence?.Status);
        Assert.Equal(4, report.CompensationPersistence?.Inserted);
        Assert.Equal(1, report.CompensationPersistence?.Ignored); // name-key collision on TC-1/h1

        await using Pencil2DbContext db = fixture.Factory.CreateDbContext();
        List<CompensationSession> rows = await db.CompensationSessions.ToListAsync();
        Assert.Equal(4, rows.Count);
        // The unique index (absence_date, teacher_name, section, period_slot, school_year)
        // cannot represent the two distinct teacher ids: exactly one TC-1/h1 row survives.
        Assert.Single(rows, r => r.Section == "TC-1" && r.PeriodSlot == "h1");
    }

    // ── Fixture ──

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly string _path = Path.Combine(Path.GetTempPath(), $"pencil2-report-persistence-{Guid.NewGuid():N}.db");

        public Pencil2DbContextFactory Factory { get; }
        public AmbientDbScope Ambient { get; }
        public EfStaffAttendanceRepository Attendance { get; }
        public EfCompensationRepository Compensation { get; }
        public DailyReportService Report { get; set; }

        private Fixture(string mode)
        {
            byte[] key = RandomNumberGenerator.GetBytes(32);
            var clock = new Clock();
            Factory = new Pencil2DbContextFactory(_path, () => (byte[])key.Clone(), true, clock: clock);
            Ambient = new AmbientDbScope(Factory);
            Attendance = new EfStaffAttendanceRepository(Factory, Ambient);
            Compensation = new EfCompensationRepository(Factory, Ambient);
            IActorProvider actor = mode == "viewer"
                ? new Actor(new ActorContext(2, CycleCodes.Collegial, new HashSet<string> { Roles.Specialiste }))
                : new Actor(new ActorContext(1, CycleCodes.Collegial, new HashSet<string> { Roles.Directeur }));
            ISchoolYearCalendarSnapshot snapshot = new ToggleSnapshot(mode == "closed");
            // "historical": the guard's clock says the current school year is 2026/2027.
            TimeProvider guardClock = mode == "historical" ? new FutureClock() : clock;
            var guard = new AcademicWriteGuard(actor, () => snapshot, guardClock);
            Report = BuildReport(Compensation, actor: actor, guard: guard, clock: clock);
        }

        public static async Task<Fixture> CreateAsync(string mode = "writable")
        {
            var fixture = new Fixture(mode);
            await using (Pencil2DbContext db = fixture.Factory.CreateDbContext())
            {
                await db.Database.MigrateAsync();
                db.Cycles.Add(new Pencil2.Domain.Lookups.Cycle { Code = CycleCodes.Collegial, LabelAr = "الإعدادي", IsActive = true });
                db.Teachers.AddRange(
                    new Teacher { Id = 7, SchoolYear = Year, FullName = "نفس الاسم" },
                    new Teacher { Id = 8, SchoolYear = Year, FullName = "نفس الاسم" });
                db.TimetableData.Add(new TimetableDataRow
                {
                    SchoolYear = Year,
                    CycleCode = CycleCodes.Collegial,
                    DataJson = BuildTimetableJson(),
                    UpdatedAt = DateTime.UtcNow,
                });
                await db.SaveChangesAsync();
            }

            return fixture;
        }

        public DailyReportService BuildReport(
            ICompensationRepository compensationRepo,
            Action<Exception, DateOnly, int>? seedFailure = null,
            IActorProvider? actor = null,
            IAcademicWriteGuard? guard = null,
            TimeProvider? clock = null)
        {
            actor ??= new Actor(new ActorContext(1, CycleCodes.Collegial, new HashSet<string> { Roles.Directeur }));
            clock ??= new Clock();
            guard ??= new AcademicWriteGuard(actor, () => new ToggleSnapshot(false), clock);
            var reader = new JsonStaffTimetableReader(Factory);
            var teachers = new EfTeacherRepository(Factory, Ambient);
            var compensationService = new CompensationService(
                compensationRepo, Attendance, reader, teachers, actor, new SchoolYear(), clock: clock, guard: guard);
            return new DailyReportService(
                Attendance, reader, Compensation, compensationService, new StubTagNotes(), actor,
                new SchoolYear(), clock: clock, guard: guard, reportSeedFailure: seedFailure, teachers: teachers);
        }

        public CompensationService BuildCompensationService()
        {
            var actor = new Actor(new ActorContext(1, CycleCodes.Collegial, new HashSet<string> { Roles.Directeur }));
            return new CompensationService(
                Compensation, Attendance, new JsonStaffTimetableReader(Factory),
                new EfTeacherRepository(Factory, Ambient), actor, new SchoolYear(), clock: new Clock());
        }

        public async Task<StaffAttendanceRecord> SeedAbsenceAsync(int teacherId, AbsencePeriod period)
        {
            var absence = new StaffAttendanceRecord
            {
                TeacherId = teacherId,
                TeacherName = "نفس الاسم",
                Subject = "رياضيات",
                SchoolYear = Year,
                AttendanceDate = Monday,
                Type = AttendanceType.Absence,
                AbsencePeriod = period,
                Reason = "رخصة",
            };
            StaffAttendanceBatchOutcome outcome = await Attendance.SaveBatchAsync([absence]);
            Assert.Equal(1, outcome.SavedCount);
            return absence;
        }

        /// <summary>Typed timetable: teacher:7 has TC-1 Monday morning H1-H2 (twice — a
        /// duplicate activity) and afternoon H1-H2; teacher:8 has TC-1 Monday morning H1.</summary>
        private static string BuildTimetableJson()
        {
            var meta7 = new TimetableTeacherMeta { Key = "teacher:7", TeacherId = 7, TeacherName = "نفس الاسم", DisplayName = "نفس الاسم" };
            var meta8 = new TimetableTeacherMeta { Key = "teacher:8", TeacherId = 8, TeacherName = "نفس الاسم", DisplayName = "نفس الاسم" };
            var teacher7 = new TimetableTeacherIdentity("teacher:7", 7, "نفس الاسم", "نفس الاسم", matchStatus: "cin");
            var teacher8 = new TimetableTeacherIdentity("teacher:8", 8, "نفس الاسم", "نفس الاسم", matchStatus: "cin");
            TimetableActivity Activity(string id, string key, TimetableTeacherIdentity who, DayPeriod period, int duration) =>
                new(id, key, new SubjectIdentity("MATH", "رياضيات"), "TC-1",
                    RoomIdentity.Create("S1"), TimetableSpan.Create("الاثنين", period, "H1", duration),
                    who, [new StudentGroupReference("TC-1", null, "TC-1")]);

            var doc = new TimetableDocument
            {
                Teachers = [meta7, meta8],
                TeacherMetaByKey = new Dictionary<string, TimetableTeacherMeta>(StringComparer.Ordinal)
                {
                    [meta7.Key] = meta7,
                    [meta8.Key] = meta8,
                },
                Activities =
                [
                    Activity("act-7-m1", "teacher:7", teacher7, DayPeriod.Morning, 2),
                    Activity("act-7-m1-dup", "teacher:7", teacher7, DayPeriod.Morning, 2), // duplicate rows
                    Activity("act-7-a1", "teacher:7", teacher7, DayPeriod.Afternoon, 2),
                    Activity("act-8-m1", "teacher:8", teacher8, DayPeriod.Morning, 1),
                ],
            };
            return TimetableDocumentCodec.Encode(doc);
        }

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

    private sealed class Actor(ActorContext actor) : IActorProvider
    {
        public ActorContext Current { get; } = actor;
    }

    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 4, 15, 12, 0, 0, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class FutureClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2027, 5, 1, 12, 0, 0, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class ToggleSnapshot(bool closed) : ISchoolYearCalendarSnapshot
    {
        public bool IsClosed(string schoolYear) =>
            closed && string.Equals(schoolYear, Year, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class SchoolYear : ISchoolYearProvider
    {
        public Task<string?> GetActiveAsync(CancellationToken ct = default) =>
            Task.FromResult<string?>(Year);
    }

    private sealed class StubTagNotes : ITagNoteService
    {
        public Task SaveAsync(TagNoteSaveRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task UpdateAsync(string noteGroup, TagNoteSaveRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task DeleteAsync(string noteGroup, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<TagNoteGroup>> ListByDateAsync(
            DateOnly day, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<TagNoteGroup>>([]);
    }

    /// <summary>Delegates everything to the real EF repository except the seed insert,
    /// which throws the configured error (genuine seed failure / cancellation).</summary>
    private sealed class ThrowingCompensationRepository(
        ICompensationRepository inner, Exception error) : ICompensationRepository
    {
        public Task<CompensationSeedOutcome> InsertIgnoreBatchAsync(
            IReadOnlyList<CompensationSession> rows, CancellationToken ct = default) =>
            throw error;

        public Task<IReadOnlyList<CompensationSession>> QueryAsync(
            CompensationFilter filter, CancellationToken ct = default) => inner.QueryAsync(filter, ct);

        public Task<IReadOnlyList<CompensationSession>> ListByYearAsync(
            string schoolYear, CancellationToken ct = default) => inner.ListByYearAsync(schoolYear, ct);

        public Task<IReadOnlyList<CompensationSession>> ListCompletedOnDateAsync(
            string schoolYear, DateOnly day, CancellationToken ct = default) =>
            inner.ListCompletedOnDateAsync(schoolYear, day, ct);

        public Task<int> CountFilteredAsync(
            CompensationFilter filter, CancellationToken ct = default) => inner.CountFilteredAsync(filter, ct);

        public Task SetDoneAsync(
            IReadOnlyList<int> ids, bool done, DateOnly today, CancellationToken ct = default) =>
            inner.SetDoneAsync(ids, done, today, ct);

        public Task<CompensationStats> GetStatsAsync(
            string schoolYear, DateOnly from, DateOnly through, CancellationToken ct = default) =>
            inner.GetStatsAsync(schoolYear, from, through, ct);

        public Task<IReadOnlyList<CompensationTopItem>> TopPendingTeachersAsync(
            string schoolYear, DateOnly from, DateOnly through, int count, CancellationToken ct = default) =>
            inner.TopPendingTeachersAsync(schoolYear, from, through, count, ct);

        public Task<IReadOnlyList<CompensationTopItem>> TopPendingSectionsAsync(
            string schoolYear, DateOnly from, DateOnly through, int count, CancellationToken ct = default) =>
            inner.TopPendingSectionsAsync(schoolYear, from, through, count, ct);

        public Task<IReadOnlyList<string>> GetDistinctValuesAsync(
            string schoolYear, CompensationDistinctField field, CancellationToken ct = default) =>
            inner.GetDistinctValuesAsync(schoolYear, field, ct);

        public Task<IReadOnlyList<CompensationSession>> GetSessionsForTeacherAndDateAsync(
            string schoolYear, int? teacherId, string teacherName, DateOnly targetDate, CancellationToken ct = default) =>
            inner.GetSessionsForTeacherAndDateAsync(schoolYear, teacherId, teacherName, targetDate, ct);

        public Task ReconcileSessionsAsync(
            IReadOnlyList<int> toDeleteIds, IReadOnlyList<CompensationSession> toAdd, CancellationToken ct = default) =>
            inner.ReconcileSessionsAsync(toDeleteIds, toAdd, ct);
    }
}
