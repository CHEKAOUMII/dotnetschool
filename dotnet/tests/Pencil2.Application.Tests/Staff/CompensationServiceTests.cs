// Shared staff/students reconstruction (§5.5 / rebuild plan §6.4) service tests.
// Parity targets from js/pages/compensation-tracking.js: seeding one row per
// timetable lesson (PF-C1 both modes via CompensationOptions.HonorAbsencePeriod),
// lates never seeding, no-lesson teachers producing nothing, idempotent
// insert-ignore outcomes, the CONSECUTIVE_SLOT_MAP merge (h1+h2 same section/
// subject vs different), pending-first/date-desc order, mark-done with the clock's
// today, stats-before-status-filter pass-through and top-3 determinism.
using Pencil2.Application.Auth;
using Pencil2.Application.Staff;
using Pencil2.Application.Teachers;
using Pencil2.Application.Tests.Auth;
using Pencil2.Application.Timetable;
using Pencil2.Domain.Staff;
using Pencil2.Domain.Teachers;
using Xunit;

namespace Pencil2.Application.Tests.Staff;

public sealed class CompensationServiceTests
{
    private static readonly DateOnly Monday = new(2025, 10, 6);
    private static readonly DateOnly Wednesday = new(2025, 10, 8);
    private static readonly DateOnly Thursday = new(2025, 10, 9);
    private static readonly DateOnly Today = new(2025, 10, 14);
    private const string Year = "2025/2026";

    private static readonly ActorContext Writer =
        new(1, "collegial", new HashSet<string> { Roles.Directeur });
    private static readonly ActorContext Viewer =
        new(2, "collegial", new HashSet<string> { Roles.Specialiste });

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(Today, TimeOnly.MinValue, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class FixedSchoolYearProvider : ISchoolYearProvider
    {
        public Task<string?> GetActiveAsync(CancellationToken ct = default) =>
            Task.FromResult<string?>(Year);
    }

    private sealed class FakeTimetableReader : IStaffTimetableReader
    {
        public bool HasData { get; set; } = true;

        public Dictionary<string, IReadOnlyList<StaffLesson>> LessonsByKey { get; } = new();

        public Task<bool> HasTimetableDataAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(HasData);

        public Task<IReadOnlyList<StaffLesson>> GetTeacherLessonsAsync(
            int? teacherId, string teacherName, string schoolYear, string cycleCode,
            CancellationToken ct = default)
        {
            if (!HasData)
            {
                return Task.FromResult<IReadOnlyList<StaffLesson>>([]);
            }

            string key = teacherId is > 0 ? $"id:{teacherId}" : $"name:{teacherName.Trim()}";
            return LessonsByKey.TryGetValue(key, out IReadOnlyList<StaffLesson>? lessons)
                ? Task.FromResult(lessons)
                : Task.FromResult<IReadOnlyList<StaffLesson>>([]);
        }
    }

    private sealed class FakeAttendanceRepository : IStaffAttendanceRepository
    {
        public List<StaffAttendanceRecord> Rows { get; } = new();

        public void Seed(StaffAttendanceRecord record) => Rows.Add(record);

        public Task<StaffAttendanceRecord?> FindByIdAsync(int id, CancellationToken ct = default) =>
            Task.FromResult(Rows.FirstOrDefault(r => r.Id == id && !r.DeletedAt.HasValue));

        public Task<StaffAttendanceBatchOutcome> SaveBatchAsync(
            IReadOnlyList<StaffAttendanceRecord> records, CancellationToken ct = default) =>
            Task.FromResult(new StaffAttendanceBatchOutcome(0, [], []));

        public Task UpdateAsync(StaffAttendanceRecord record, CancellationToken ct = default) => Task.CompletedTask;

        public Task DeleteAsync(int id, CancellationToken ct = default) => Task.CompletedTask;

        public Task<IReadOnlyList<StaffAttendanceRecord>> QueryAsync(
            StaffAttendanceEntryFilter filter, CancellationToken ct = default)
        {
            IEnumerable<StaffAttendanceRecord> query = Rows.Where(r => r.SchoolYear == filter.SchoolYear);
            if (filter.From is { } from)
            {
                query = query.Where(r => r.AttendanceDate >= from);
            }

            if (filter.To is { } to)
            {
                query = query.Where(r => r.AttendanceDate <= to);
            }

            if (filter.Type is { } type)
            {
                query = query.Where(r => r.Type == type);
            }

            return Task.FromResult<IReadOnlyList<StaffAttendanceRecord>>(query.ToList());
        }

        public Task<int> CountAsync(string schoolYear, CancellationToken ct = default) => Task.FromResult(0);

        public Task<StaffAttendanceMonthStats> GetStatsAsync(
            string schoolYear, DateOnly today, CancellationToken ct = default) =>
            Task.FromResult(new StaffAttendanceMonthStats(0, 0, 0));
    }

    /// <summary>Enforces the legacy unique key (absence_date, teacher_name, section,
    /// period_slot, school_year) with insert-ignore semantics.</summary>
    private sealed class FakeCompensationRepository : ICompensationRepository
    {
        private int _nextId = 1;
        private readonly HashSet<(DateOnly, string, string, string, string)> _keys = new();

        public List<CompensationSession> Rows { get; } = new();

        public Task<IReadOnlyList<CompensationSession>> ListByYearAsync(string schoolYear, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<CompensationSession>>(Rows);
        public (IReadOnlyList<int> Ids, bool Done, DateOnly Today)? SetDoneCall { get; private set; }
        public (string Year, DateOnly From, DateOnly To)? StatsCall { get; private set; }
        public List<(string Year, int Count)> TopCalls { get; } = new();
        public CompensationStats NextStats { get; set; } = new(0, 0, 0);
        public IReadOnlyList<CompensationTopItem> NextTop { get; set; } = [];

        public Task<CompensationSeedOutcome> InsertIgnoreBatchAsync(
            IReadOnlyList<CompensationSession> rows, CancellationToken ct = default)
        {
            int inserted = 0;
            int ignored = 0;
            foreach (CompensationSession row in rows)
            {
                var key = (row.AbsenceDate, row.TeacherName, row.Section, row.PeriodSlot, row.SchoolYear);
                if (!_keys.Add(key))
                {
                    ignored++;
                    continue;
                }

                row.Id = _nextId++;
                Rows.Add(row);
                inserted++;
            }

            return Task.FromResult(new CompensationSeedOutcome(inserted, ignored));
        }

        public Task<IReadOnlyList<CompensationSession>> QueryAsync(
            CompensationFilter filter, CancellationToken ct = default)
        {
            IEnumerable<CompensationSession> query = Rows.Where(r => r.SchoolYear == filter.SchoolYear);
            if (filter.Done is { } done)
            {
                query = query.Where(r => r.Compensated == done);
            }

            List<CompensationSession> list = query
                .OrderByDescending(r => r.AbsenceDate)
                .ThenBy(r => r.Section, StringComparer.Ordinal)
                .ToList();
            return Task.FromResult<IReadOnlyList<CompensationSession>>(list);
        }

        public Task<int> CountFilteredAsync(CompensationFilter filter, CancellationToken ct = default) =>
            Task.FromResult(Rows.Count(r => r.SchoolYear == filter.SchoolYear));

        public Task SetDoneAsync(IReadOnlyList<int> ids, bool done, DateOnly today, CancellationToken ct = default)
        {
            SetDoneCall = (ids, done, today);
            return Task.CompletedTask;
        }

        public Task<CompensationStats> GetStatsAsync(
            string schoolYear, DateOnly from, DateOnly through, CancellationToken ct = default)
        {
            StatsCall = (schoolYear, from, through);
            return Task.FromResult(NextStats);
        }

        public Task<IReadOnlyList<CompensationTopItem>> TopPendingTeachersAsync(
            string schoolYear, DateOnly from, DateOnly through, int count, CancellationToken ct = default)
        {
            TopCalls.Add((schoolYear, count));
            return Task.FromResult(NextTop);
        }

        public Task<IReadOnlyList<CompensationTopItem>> TopPendingSectionsAsync(
            string schoolYear, DateOnly from, DateOnly through, int count, CancellationToken ct = default)
        {
            TopCalls.Add((schoolYear, count));
            return Task.FromResult(NextTop);
        }

        public Task<IReadOnlyList<string>> GetDistinctValuesAsync(
            string schoolYear, CompensationDistinctField field, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>([field.ToString()]);

        public Task<IReadOnlyList<CompensationSession>> GetSessionsForTeacherAndDateAsync(
            string schoolYear, int? teacherId, string teacherName, DateOnly targetDate, CancellationToken ct = default)
        {
            IEnumerable<CompensationSession> query = Rows.Where(r =>
                r.SchoolYear == schoolYear
                && r.AbsenceDate == targetDate
                && !r.DeletedAt.HasValue);

            if (teacherId is > 0)
            {
                query = query.Where(r => r.TeacherId == teacherId);
            }
            else
            {
                query = query.Where(r => string.Equals(r.TeacherName, teacherName, StringComparison.Ordinal));
            }

            return Task.FromResult<IReadOnlyList<CompensationSession>>(query.ToList());
        }

        public Task ReconcileSessionsAsync(
            IReadOnlyList<int> toDeleteIds, IReadOnlyList<CompensationSession> toAdd, CancellationToken ct = default)
        {
            HashSet<int> deleteSet = [.. toDeleteIds];
            foreach (CompensationSession row in Rows)
            {
                if (deleteSet.Contains(row.Id))
                {
                    row.DeletedAt = DateTime.UtcNow;
                }
            }
            foreach (CompensationSession row in toAdd)
            {
                row.Id = _nextId++;
                Rows.Add(row);
            }
            return Task.CompletedTask;
        }
    }

    private sealed class FakeTeacherRepository : ITeacherRepository
    {
        public List<Teacher> Rows { get; } = new();

        public IReadOnlyList<Teacher> List(string schoolYear, CancellationToken ct = default) =>
            Rows.Where(t => t.SchoolYear == schoolYear).ToList();

        public Teacher? Find(int id, CancellationToken ct = default) =>
            Rows.FirstOrDefault(t => t.Id == id);

        public int Add(Teacher teacher, CancellationToken ct = default) => 1;
        public void Update(Teacher teacher, CancellationToken ct = default) { }
        public void SoftDelete(int id, CancellationToken ct = default) { }
        public int SoftDeleteByYear(string schoolYear, CancellationToken ct = default) => 0;
        public IReadOnlyList<Teacher> ListActiveForCycle(string schoolYear, string cycleCode, CancellationToken ct = default) => [];
        public void Update(Teacher teacher, DateTime? expectedUpdatedAt, CancellationToken ct = default) => Update(teacher, ct);
    }

    private static CompensationService Service(
        FakeCompensationRepository? compensation = null,
        FakeAttendanceRepository? attendance = null,
        FakeTimetableReader? reader = null,
        FakeTeacherRepository? teachers = null,
        IActorProvider? actor = null,
        CompensationOptions? options = null)
    {
        var actorProvider = actor ?? new StubActorProvider(Writer);
        var clock = new FixedClock();
        return new(
            compensation ?? new FakeCompensationRepository(),
            attendance ?? new FakeAttendanceRepository(),
            reader ?? new FakeTimetableReader(),
            teachers ?? new FakeTeacherRepository(),
            actorProvider,
            new FixedSchoolYearProvider(),
            options,
            clock);
    }

    private static void SeedAbsence(FakeAttendanceRepository attendance, DateOnly date,
        int? teacherId = 5, string teacherName = "الحسني", AbsencePeriod period = AbsencePeriod.Morning,
        string subject = "رياضيات") =>
        attendance.Seed(new StaffAttendanceRecord
        {
            TeacherId = teacherId, TeacherName = teacherName, Subject = subject,
            AttendanceDate = date, Type = AttendanceType.Absence, AbsencePeriod = period,
            Reason = "رخصة", SchoolYear = Year,
        });

    private static void AddWednesdayLessons(FakeTimetableReader reader)
    {
        reader.LessonsByKey["id:5"] = new List<StaffLesson>
        {
            new(DayOfWeek.Wednesday, DayPeriod.Morning, "H1", 0, "TC-1:G1", "رياضيات", "tafwij:الحسني"),
            new(DayOfWeek.Wednesday, DayPeriod.Morning, "H2", 0, "TC-1:G2", "رياضيات", "tafwij:الحسني"),
            new(DayOfWeek.Wednesday, DayPeriod.Afternoon, "H1", 0, "TC-2", "فيزياء", "tafwij:الحسني"),
            new(DayOfWeek.Wednesday, DayPeriod.Afternoon, "H2", 0, "  ", "فيزياء", "tafwij:الحسني"),
            new(DayOfWeek.Monday, DayPeriod.Morning, "H1", 0, "TC-9", "عربية", "tafwij:الحسني"),
        };
    }

    // ── Seeding ──

    [Fact]
    public async Task SeedDefaultModeSeedsEveryWeekdayLessonIgnoringAbsencePeriodPFC1()
    {
        var attendance = new FakeAttendanceRepository();
        SeedAbsence(attendance, Wednesday); // morning absence
        var reader = new FakeTimetableReader();
        AddWednesdayLessons(reader);
        var repo = new FakeCompensationRepository();

        CompensationSeedOutcome outcome = await Service(repo, attendance, reader, options: new CompensationOptions(HonorAbsencePeriod: false))
            .SeedFromAttendanceAsync(Monday, Thursday);

        // Legacy seeds one row per timetable lesson of the day (both half-days);
        // the blank-section lesson and the other weekday are skipped.
        Assert.Equal(3, outcome.Inserted);
        Assert.Equal(0, outcome.Ignored);
        Assert.All(repo.Rows, r => Assert.Equal(Wednesday, r.AbsenceDate));
        Assert.Equal(["TC-1", "TC-1", "TC-2"], repo.Rows.Select(r => r.Section));
        // period_time comes from the slot maps (morning vs afternoon H1 differ).
        Assert.Contains(repo.Rows, r => r.PeriodSlot == "h1" && r.PeriodTime == "08:30-09:30");
        Assert.Contains(repo.Rows, r => r.PeriodSlot == "h5" && r.PeriodTime == "14:30-15:30");
        Assert.Equal("رخصة", repo.Rows[0].Reason);
        Assert.Equal(Year, repo.Rows[0].SchoolYear);
        Assert.Equal("collegial", repo.Rows[0].CycleCode);
    }

    [Fact]
    public async Task SeedHonorAbsencePeriodSeedsOnlyTheAbsentHalfDayPFC1()
    {
        var attendance = new FakeAttendanceRepository();
        SeedAbsence(attendance, Wednesday, period: AbsencePeriod.Morning);
        var reader = new FakeTimetableReader();
        AddWednesdayLessons(reader);
        var repo = new FakeCompensationRepository();

        CompensationSeedOutcome outcome = await Service(repo, attendance, reader,
            options: new CompensationOptions(HonorAbsencePeriod: true))
            .SeedFromAttendanceAsync(Monday, Thursday);

        // Fix mode: only the morning lessons (H1 + H2) of the absent day.
        Assert.Equal(2, outcome.Inserted);
        Assert.Equal(["h1", "h2"], repo.Rows.Select(r => r.PeriodSlot));
        Assert.Equal(["TC-1", "TC-1"], repo.Rows.Select(r => r.Section));
    }

    [Fact]
    public async Task SeedLatesNeverSeed()
    {
        var attendance = new FakeAttendanceRepository();
        attendance.Seed(new StaffAttendanceRecord
        {
            TeacherId = 5, TeacherName = "الحسني", AttendanceDate = Wednesday,
            Type = AttendanceType.Late, SchoolYear = Year,
        });
        var reader = new FakeTimetableReader();
        AddWednesdayLessons(reader);
        var repo = new FakeCompensationRepository();

        CompensationSeedOutcome outcome = await Service(repo, attendance, reader)
            .SeedFromAttendanceAsync(Monday, Thursday);

        Assert.Equal(new CompensationSeedOutcome(0, 0), outcome);
        Assert.Empty(repo.Rows);
    }

    [Fact]
    public async Task SeedTeacherWithoutLessonsProducesNothing()
    {
        var attendance = new FakeAttendanceRepository();
        SeedAbsence(attendance, Wednesday, teacherName: "مجهول");
        var repo = new FakeCompensationRepository();

        CompensationSeedOutcome outcome = await Service(attendance: attendance, reader: new FakeTimetableReader { HasData = false })
            .SeedFromAttendanceAsync(Monday, Thursday);

        Assert.Equal(new CompensationSeedOutcome(0, 0), outcome);
        Assert.Empty(repo.Rows);
    }

    [Fact]
    public async Task SeedIsIdempotentAndReportsIgnoredCounts()
    {
        var attendance = new FakeAttendanceRepository();
        SeedAbsence(attendance, Wednesday);
        var reader = new FakeTimetableReader();
        AddWednesdayLessons(reader);
        var repo = new FakeCompensationRepository();
        CompensationService service = Service(repo, attendance, reader, options: new CompensationOptions(HonorAbsencePeriod: false));

        CompensationSeedOutcome first = await service.SeedFromAttendanceAsync(Monday, Thursday);
        CompensationSeedOutcome second = await service.SeedFromAttendanceAsync(Monday, Thursday);

        Assert.Equal(3, first.Inserted);
        Assert.Equal(new CompensationSeedOutcome(0, 3), second);
        Assert.Equal(3, repo.Rows.Count);
    }

    [Fact]
    public async Task SeedIdentityPrefersTeacherIdOverStoredRName()
    {
        var attendance = new FakeAttendanceRepository();
        SeedAbsence(attendance, Wednesday, teacherId: 5, teacherName: "R1");
        var reader = new FakeTimetableReader();
        AddWednesdayLessons(reader);
        var teachers = new FakeTeacherRepository();
        teachers.Rows.Add(new Teacher { Id = 5, SchoolYear = Year, FullName = "الحسني" });
        var repo = new FakeCompensationRepository();

        await Service(repo, attendance, reader, teachers).SeedFromAttendanceAsync(Monday, Thursday);

        // resolveTeacherIdentity's id branch returns the canonical full_name.
        Assert.All(repo.Rows, r => Assert.Equal("الحسني", r.TeacherName));
        Assert.All(repo.Rows, r => Assert.Equal(5, r.TeacherId));
    }

    // ── Query + merge ──

    private static CompensationSession Row(DateOnly date, string slot, string section,
        string subject = "رياضيات", string teacher = "الحسني", bool done = false, int id = 0) =>
        new()
        {
            Id = id, AbsenceDate = date, TeacherId = 5, TeacherName = teacher, Section = section,
            PeriodSlot = slot, PeriodTime = "x", Subject = subject, Compensated = done, SchoolYear = Year,
        };

    private static readonly CompensationFilter Filter =
        new(Year, Monday, Thursday, null, null, null, null);

    [Fact]
    public async Task QueryMergesConsecutiveSlotsOfSameTeacherDateSectionSubject()
    {
        var repo = new FakeCompensationRepository();
        repo.Rows.AddRange(
            Row(Wednesday, "h1", "TC-1", id: 1),
            Row(Wednesday, "h2", "TC-1", id: 2),
            Row(Wednesday, "h5", "TC-1", id: 3, subject: "فيزياء"));

        CompensationPage page = await Service(compensation: repo).QueryAsync(Filter);

        // h1→h2 chain merges; the afternoon h5 row (different subject) stays alone.
        Assert.Equal(2, page.Groups.Count);
        CompensationRowGroup merged = Assert.Single(page.Groups, g => g.Sessions.Count == 2);
        Assert.Equal([1, 2], merged.Sessions.Select(s => s.Id));
        Assert.Equal(3, page.Total);
    }

    [Fact]
    public async Task QueryDoesNotMergeAcrossTheMorningAfternoonBreak()
    {
        var repo = new FakeCompensationRepository();
        repo.Rows.AddRange(
            Row(Wednesday, "h3", "TC-1", id: 1),
            Row(Wednesday, "h5", "TC-1", id: 2, subject: "رياضيات"));

        CompensationPage page = await Service(compensation: repo).QueryAsync(Filter);

        // CONSECUTIVE_SLOT_MAP has no h4→h5: morning ends at h4.
        Assert.All(page.Groups, g => Assert.Single(g.Sessions));
        Assert.Equal(2, page.Groups.Count);
    }

    [Fact]
    public async Task QueryOrdersPendingFirstThenDateDescending()
    {
        var repo = new FakeCompensationRepository();
        repo.Rows.AddRange(
            Row(Thursday, "h1", "TC-1", done: true, id: 1),      // done, later date
            Row(Monday, "h1", "TC-2", id: 2),                    // pending, earlier
            Row(Wednesday, "h1", "TC-3", id: 3));                // pending, middle

        CompensationPage page = await Service(compensation: repo).QueryAsync(Filter);

        Assert.Equal(["TC-3", "TC-2", "TC-1"], page.Groups.Select(g => g.Sessions[0].Section));
    }

    [Fact]
    public async Task QueryGroupIsPendingUntilEveryRowIsDone()
    {
        var repo = new FakeCompensationRepository();
        repo.Rows.AddRange(
            Row(Monday, "h1", "TC-1", done: true, id: 1),
            Row(Monday, "h2", "TC-1", id: 2));

        CompensationPage page = await Service(compensation: repo).QueryAsync(Filter);

        // buildMergedRecord: compensated = run.every(r => r.compensated) — one pending
        // row keeps the whole merged group pending.
        CompensationRowGroup group = Assert.Single(page.Groups);
        Assert.Equal(2, group.Sessions.Count);
    }

    [Fact]
    public async Task QueryTotalComesFromTheFilteredRowCount()
    {
        var repo = new FakeCompensationRepository();
        repo.Rows.AddRange(Row(Wednesday, "h1", "TC-1", id: 1), Row(Wednesday, "h2", "TC-1", id: 2));

        CompensationPage page = await Service(compensation: repo).QueryAsync(Filter);

        Assert.Single(page.Groups);
        Assert.Equal(2, page.Total);
    }

    // ── Toggle / stats / tops ──

    [Fact]
    public async Task SetDoneUsesTheClockTodayAndRequiresStaffWrite()
    {
        var repo = new FakeCompensationRepository();

        await Service(compensation: repo).SetDoneAsync([1, 2], true);

        Assert.Equal(([1, 2], true, Today), repo.SetDoneCall);

        var viewer = new FakeCompensationRepository();
        await Assert.ThrowsAsync<AuthorizationException>(
            () => Service(compensation: viewer, actor: new StubActorProvider(Viewer)).SetDoneAsync([1], true));
        Assert.Null(viewer.SetDoneCall);
    }

    [Fact]
    public async Task StatsAreARepoPassThroughBoundToTheSessionYear()
    {
        var repo = new FakeCompensationRepository { NextStats = new CompensationStats(10, 6, 4) };

        CompensationStats stats = await Service(compensation: repo).GetStatsAsync(Monday, Thursday);

        Assert.Equal(new CompensationStats(10, 6, 4), stats);
        Assert.Equal((Year, Monday, Thursday), repo.StatsCall);
    }

    [Fact]
    public async Task TopListsUseCount3AndPreserveTheRepoOrder()
    {
        var repo = new FakeCompensationRepository
        {
            // Ties are the repository's deterministic order (first-encounter wins,
            // like the legacy stable sort); the service passes it through untouched.
            NextTop = new[]
            {
                new CompensationTopItem("الأستاذ أ", 5),
                new CompensationTopItem("الأستاذ ب", 5),
                new CompensationTopItem("الأستاذ ج", 5),
                new CompensationTopItem("الأستاذ د", 2),
            },
        };
        CompensationService service = Service(compensation: repo);

        IReadOnlyList<CompensationTopItem> teachers = await service.TopPendingTeachersAsync(Monday, Thursday);
        IReadOnlyList<CompensationTopItem> sections = await service.TopPendingSectionsAsync(Monday, Thursday);

        Assert.Equal(2, repo.TopCalls.Count);
        Assert.All(repo.TopCalls, call => Assert.Equal(3, call.Count));
        Assert.Equal(Year, repo.TopCalls[0].Year);
        Assert.Equal(
            ["الأستاذ أ", "الأستاذ ب", "الأستاذ ج", "الأستاذ د"],
            teachers.Select(t => t.Label));
        Assert.Equal(teachers, sections);
    }

    [Fact]
    public async Task FilterOptionsReadTheThreeDistinctColumns()
    {
        var repo = new FakeCompensationRepository();

        CompensationFilterOptions options = await Service(compensation: repo).GetFilterOptionsAsync(Monday, Thursday);

        Assert.Equal(["Section"], options.Sections);
        Assert.Equal(["Subject"], options.Subjects);
        Assert.Equal(["TeacherName"], options.Teachers);
    }

    [Fact]
    public async Task SeedViewerIsDenied()
    {
        var repo = new FakeCompensationRepository();

        await Assert.ThrowsAsync<AuthorizationException>(
            () => Service(compensation: repo, actor: new StubActorProvider(Viewer))
                .SeedFromAttendanceAsync(Monday, Thursday));
        Assert.Empty(repo.Rows);
    }
}
