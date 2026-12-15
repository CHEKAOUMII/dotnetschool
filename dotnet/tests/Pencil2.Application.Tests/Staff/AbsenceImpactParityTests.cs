// November 23 review plan §3 (candidates 04/08): ONE shared fixture exercised through
// the four absence-impact callers — staff-attendance preview, daily report, compensation
// seeding, and compensation reconciliation — all routed through AbsenceImpactCalculator
// over the scoped batch timetable read.
//
// Fixture (teacher 1 «محمد العلمي», Monday 2025-10-13):
//   morning  H1 -> 1AS «رياضيات»,  morning H2 -> 2AS with BLANK subject,
//   a duplicate morning H1 -> 1AS row,  afternoon H1 -> 1AS «فيزياء», afternoon H2 -> 2AS «فيزياء»
//   => morning absence = 2 sessions, afternoon = 2, full day (or both half-day records) = 4.
// Teacher 2 has the SAME NAME «محمد العلمي» (stable ids 1/2 keep them distinct) and one
// Monday morning lesson H1 -> 9AS. A late arrival seeds zero sessions.
using Pencil2.Application.Auth;
using Pencil2.Application.Staff;
using Pencil2.Application.Teachers;
using Pencil2.Application.Tests.Auth;
using Pencil2.Application.Timetable;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Staff;
using Pencil2.Domain.Teachers;
using Xunit;
using StaffTeacherIdentity = Pencil2.Application.Staff.TeacherIdentity;

namespace Pencil2.Application.Tests.Staff;

public sealed class AbsenceImpactParityTests
{
    private const string Year = "2025/2026";
    private static readonly DateOnly Monday = new(2025, 10, 13);

    private static readonly ActorContext Writer =
        new(1, CycleCodes.Collegial, new HashSet<string> { Roles.Directeur });

    private static readonly ActorContext Viewer =
        new(2, CycleCodes.Collegial, new HashSet<string> { Roles.Specialiste });

    // ── Shared fixture ──

    private sealed class Fixture
    {
        public FakeAttendanceRepository Attendance { get; } = new();
        public FakeTimetable Timetable { get; } = new();
        public FakeCompensationRepository Compensation { get; } = new();
        public FakeTeacherRepository Teachers { get; } = new();
        public FakeTagNoteService Tags { get; } = new();

        public Fixture()
        {
            Timetable.HasData = true;
            Timetable.LessonsByKey["id:1"] =
            [
                Lesson(DayOfWeek.Monday, DayPeriod.Morning, "H1", "1AS", "رياضيات"),
                Lesson(DayOfWeek.Monday, DayPeriod.Morning, "H2", "2AS", ""),      // blank subject
                Lesson(DayOfWeek.Monday, DayPeriod.Morning, "H1", "1AS", "رياضيات"), // duplicate row
                Lesson(DayOfWeek.Monday, DayPeriod.Afternoon, "H1", "1AS", "فيزياء"),
                Lesson(DayOfWeek.Monday, DayPeriod.Afternoon, "H2", "2AS", "فيزياء"),
            ];
            Timetable.LessonsByKey["id:2"] =
            [
                Lesson(DayOfWeek.Monday, DayPeriod.Morning, "H1", "9AS", "عربية"),
            ];
            // Same-name teachers: stable ids 1 and 2 share one display name.
            Teachers.Rows.Add(new Teacher { Id = 1, SchoolYear = Year, FullName = "محمد العلمي" });
            Teachers.Rows.Add(new Teacher { Id = 2, SchoolYear = Year, FullName = "محمد العلمي" });
        }

        public static StaffAttendanceRecord Absence(
            int id, int? teacherId = 1, string name = "محمد العلمي", string? subject = "رياضيات",
            AbsencePeriod period = AbsencePeriod.FullDay, AttendanceType type = AttendanceType.Absence) =>
            new()
            {
                Id = id,
                TeacherId = teacherId,
                TeacherName = name,
                Subject = subject,
                AttendanceDate = Monday,
                Type = type,
                AbsencePeriod = period,
                Reason = "رخصة",
                SchoolYear = Year,
            };

        public StaffAttendanceService AttendanceService(IActorProvider? actor = null) =>
            new(Attendance, Timetable, Teachers, actor ?? new StubActorProvider(Writer),
                new FixedSchoolYear(), Compensation, clock: new FixedClock());

        public CompensationService CompensationService(
            IActorProvider? actor = null, CompensationOptions? options = null) =>
            new(Compensation, Attendance, Timetable, Teachers, actor ?? new StubActorProvider(Writer),
                new FixedSchoolYear(), options, new FixedClock());

        // The report service seeds through the real CompensationService (same guarded write
        // path). Tests that compare the pure calculation pass the Viewer actor so BuildAsync
        // performs zero compensation writes; writer scenarios assert the typed outcome.
        public DailyReportService ReportService(
            IActorProvider? actor = null,
            DailyReportOptions? options = null,
            CompensationOptions? compensationOptions = null) =>
            new(Attendance, Timetable, Compensation, CompensationService(actor),
                Tags, actor ?? new StubActorProvider(Viewer), new FixedSchoolYear(),
                options, compensationOptions, clock: new FixedClock());
    }

    private static StaffLesson Lesson(DayOfWeek day, DayPeriod period, string slot, string section, string subject) =>
        new(day, period, slot, slot[1] - '0', section, subject, "tafwij:محمد");

    private static readonly (string Section, string Slot)[] MorningKeys = [("1AS", "h1"), ("2AS", "h2")];
    private static readonly (string Section, string Slot)[] AfternoonKeys = [("1AS", "h5"), ("2AS", "h6")];
    private static readonly (string Section, string Slot)[] FullDayKeys =
        [("1AS", "h1"), ("2AS", "h2"), ("1AS", "h5"), ("2AS", "h6")];

    private static List<(string Section, string Slot)> KeysOf(IEnumerable<StaffLostSession> sessions) =>
        [.. sessions.Select(s => (s.Section, s.SlotKey))];

    private static List<(string Section, string Slot)> KeysOf(IEnumerable<DailyReportSessionRow> rows) =>
        [.. rows.Select(r => (r.Section, r.PeriodSlot))];

    private static List<(string Section, string Slot)> KeysOfRows(IEnumerable<CompensationSession> rows) =>
        [.. rows.Select(r => (r.Section, r.PeriodSlot))];

    private static string[] KeyStrings(IEnumerable<(string Section, string Slot)> keys) =>
        [.. keys.Select(k => $"{k.Section}|{k.Slot}").Order(StringComparer.Ordinal)];

    // ── Parity: preview / report / seeding / reconciliation see the same candidates ──

    [Theory]
    [InlineData(AbsencePeriod.Morning, new[] { "1AS|h1", "2AS|h2" })]
    [InlineData(AbsencePeriod.Afternoon, new[] { "1AS|h5", "2AS|h6" })]
    [InlineData(AbsencePeriod.FullDay, new[] { "1AS|h1", "2AS|h2", "1AS|h5", "2AS|h6" })]
    public async Task PreviewReportAndSeedingAgreeOnLostSessionsPerPeriod(
        AbsencePeriod period, string[] expected)
    {
        Fixture fixture = new();
        fixture.Attendance.Seed(Fixture.Absence(1, period: period));

        StaffAbsenceImpact preview = await fixture.AttendanceService()
            .PreviewAbsenceImpactAsync(1, "محمد العلمي", Monday, Monday, period);
        DailyReportDto report = await fixture.ReportService().BuildAsync(Monday); // viewer: zero writes
        CompensationSeedOutcome seed = await fixture.CompensationService().SeedFromAttendanceAsync(Monday, Monday);

        string[] expectedSorted = [.. expected.Order(StringComparer.Ordinal)];
        Assert.Equal(expectedSorted, KeyStrings(KeysOf(preview.Sessions)));
        Assert.Equal(expectedSorted, KeyStrings(KeysOf(report.SessionsNeedingCompensation)));
        Assert.Equal(expectedSorted, KeyStrings(KeysOfRows(fixture.Compensation.Rows)));
        Assert.Equal(expected.Length, seed.Inserted);
        Assert.Equal(DailyReportPersistenceStatus.Skipped, report.CompensationPersistence?.Status); // viewer
        Assert.True(preview.HasTimetableData);
        Assert.True(preview.TeacherInTimetable);
    }

    [Fact]
    public async Task BothHalfDayRecordsProduceFourSessionsAcrossAllCallers()
    {
        Fixture fixture = new();
        fixture.Attendance.Seed(Fixture.Absence(1, period: AbsencePeriod.Morning));
        fixture.Attendance.Seed(Fixture.Absence(2, period: AbsencePeriod.Afternoon));

        StaffAbsenceImpact previewFull = await fixture.AttendanceService()
            .PreviewAbsenceImpactAsync(1, "محمد العلمي", Monday, Monday, AbsencePeriod.FullDay);
        DailyReportDto report = await fixture.ReportService().BuildAsync(Monday);
        CompensationSeedOutcome seed = await fixture.CompensationService().SeedFromAttendanceAsync(Monday, Monday);

        string[] expected = KeyStrings(FullDayKeys);
        Assert.Equal(expected, KeyStrings(KeysOf(previewFull.Sessions)));
        Assert.Equal(expected, KeyStrings(KeysOf(report.SessionsNeedingCompensation)));
        Assert.Equal(expected, KeyStrings(KeysOfRows(fixture.Compensation.Rows)));
        Assert.Equal(4, seed.Inserted);
        Assert.Equal(4d, report.LostHours);
        Assert.Equal(1, report.AbsentTeachers); // both records are the same teacher: grouped once
    }

    [Fact]
    public async Task ReconciliationUsesTheSameCalculationAsSeeding()
    {
        Fixture fixture = new();
        StaffAttendanceRecord absence = Fixture.Absence(10, period: AbsencePeriod.Morning);
        fixture.Attendance.Seed(absence);
        await fixture.CompensationService().SeedFromAttendanceAsync(Monday, Monday);
        Assert.Equal(2, fixture.Compensation.Rows.Count(r => !r.DeletedAt.HasValue));

        // Morning -> FullDay: the two morning rows stay, the two afternoon rows are added.
        await fixture.AttendanceService().UpdateAsync(new StaffAttendanceSaveRequest(
            10, 1, "محمد العلمي", "رياضيات", AttendanceType.Absence, AbsencePeriod.FullDay,
            Monday, null, "رخصة", null, null, null));

        string[] live = KeyStrings(KeysOfRows(fixture.Compensation.Rows.Where(r => !r.DeletedAt.HasValue)));
        Assert.Equal(KeyStrings(FullDayKeys), live);

        // Deleting the absence removes all four pending derived rows (none completed).
        await fixture.AttendanceService().DeleteAsync(10);
        Assert.Equal(0, fixture.Compensation.Rows.Count(r => !r.DeletedAt.HasValue));
        Assert.Equal(4, fixture.Compensation.Rows.Count(r => r.DeletedAt.HasValue));
    }

    [Fact]
    public async Task ReconciliationRefusesToInvalidateACompletedSession()
    {
        Fixture fixture = new();
        fixture.Attendance.Seed(Fixture.Absence(10, period: AbsencePeriod.Morning));
        await fixture.CompensationService().SeedFromAttendanceAsync(Monday, Monday);
        fixture.Compensation.Rows[0].Compensated = true;
        fixture.Compensation.Rows[0].CompensatedDate = Monday;

        BusinessRuleException ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            fixture.AttendanceService().UpdateAsync(new StaffAttendanceSaveRequest(
                10, 1, "محمد العلمي", "رياضيات", AttendanceType.Absence, AbsencePeriod.Afternoon,
                Monday, null, "رخصة", null, null, null)));

        Assert.Contains("مكتملة", ex.Message);
        Assert.True(fixture.Compensation.Rows[0].Compensated); // completed state retained
        Assert.Equal(2, fixture.Compensation.Rows.Count(r => !r.DeletedAt.HasValue));
    }

    // ── Fixture edges ──

    [Fact]
    public async Task DuplicateTimetableRowsCollapseByDefaultAndSurviveInLegacyMode()
    {
        Fixture fixture = new();
        fixture.Attendance.Seed(Fixture.Absence(1, period: AbsencePeriod.Morning));

        DailyReportDto deduped = await fixture.ReportService().BuildAsync(Monday);
        DailyReportDto legacy = await fixture.ReportService(
            options: new DailyReportOptions(DedupeSessions: false)).BuildAsync(Monday);

        Assert.Equal(2, deduped.SessionsNeedingCompensation.Count); // duplicate H1/1AS collapsed
        Assert.Equal(3, legacy.SessionsNeedingCompensation.Count);  // explicit legacy option keeps it
    }

    [Fact]
    public async Task LegacyHonorAbsencePeriodFalseTreatsHalfDayAsFullDay()
    {
        Fixture fixture = new();
        fixture.Attendance.Seed(Fixture.Absence(1, period: AbsencePeriod.Morning));

        CompensationSeedOutcome legacy = await fixture.CompensationService(
            options: new CompensationOptions(HonorAbsencePeriod: false)).SeedFromAttendanceAsync(Monday, Monday);

        Assert.Equal(4, legacy.Inserted); // explicit legacy option: all lessons of the day
        Assert.Equal(4, fixture.Compensation.Rows.Count);
    }

    [Fact]
    public async Task BlankLessonSubjectIsRetainedWithTheAbsenceSubjectAsFallback()
    {
        Fixture fixture = new();
        fixture.Attendance.Seed(Fixture.Absence(1, period: AbsencePeriod.Morning, subject: "رياضيات"));

        DailyReportDto report = await fixture.ReportService().BuildAsync(Monday);
        await fixture.CompensationService().SeedFromAttendanceAsync(Monday, Monday);

        // The blank-subject H2/2AS lesson is a scheduled, identified session: retained.
        DailyReportSessionRow blankSubjectRow = report.SessionsNeedingCompensation
            .Single(r => r.Section == "2AS" && r.PeriodSlot == "h2");
        Assert.Equal("رياضيات", blankSubjectRow.Subject); // absence subject fallback
        CompensationSession seeded = fixture.Compensation.Rows.Single(r => r.Section == "2AS" && r.PeriodSlot == "h2");
        Assert.Equal("رياضيات", seeded.Subject);
        DailyReportSessionRow withSubject = report.SessionsNeedingCompensation
            .Single(r => r.Section == "1AS" && r.PeriodSlot == "h1");
        Assert.Equal("رياضيات", withSubject.Subject); // lesson subject wins when present
    }

    [Fact]
    public async Task SameNameTeachersStayDistinctByStableId()
    {
        Fixture fixture = new();
        fixture.Attendance.Seed(Fixture.Absence(1, teacherId: 1, period: AbsencePeriod.FullDay));
        fixture.Attendance.Seed(Fixture.Absence(2, teacherId: 2, period: AbsencePeriod.Morning));

        DailyReportDto report = await fixture.ReportService().BuildAsync(Monday); // viewer: zero writes
        // One scoped batch read covered both teachers in the report.
        Assert.Equal(1, fixture.Timetable.BatchCallCount);
        Assert.Equal(2, fixture.Timetable.LastBatchTeachers.Count);

        CompensationSeedOutcome seed = await fixture.CompensationService().SeedFromAttendanceAsync(Monday, Monday);

        // Teacher 1 full day = 4 sessions, teacher 2 morning = 1 session: 5 distinct candidates.
        Assert.Equal(5, report.SessionsNeedingCompensation.Count);
        Assert.Equal(5, seed.Inserted);
        Assert.Equal([1, 1, 1, 1, 2], fixture.Compensation.Rows.Select(r => r.TeacherId).OrderBy(id => id));
    }

    [Fact]
    public async Task LateArrivalSeedsZeroSessionsEverywhere()
    {
        Fixture fixture = new();
        fixture.Attendance.Seed(Fixture.Absence(1, type: AttendanceType.Late, period: AbsencePeriod.FullDay));

        CompensationSeedOutcome seed = await fixture.CompensationService().SeedFromAttendanceAsync(Monday, Monday);
        DailyReportDto report = await fixture.ReportService(new StubActorProvider(Writer)).BuildAsync(Monday);

        Assert.Equal(new CompensationSeedOutcome(0, 0), seed);
        Assert.Equal(0, fixture.Compensation.Rows.Count(r => !r.DeletedAt.HasValue));
        Assert.Empty(report.SessionsNeedingCompensation);
        Assert.Equal(1, report.Lates);
        Assert.Equal(DailyReportPersistenceStatus.Seeded, report.CompensationPersistence?.Status);
        Assert.Equal(0, report.CompensationPersistence?.Inserted);
    }

    [Fact]
    public async Task AmbiguousLegacyNameOnlyCompensationIsPreservedOnReconcile()
    {
        Fixture fixture = new();
        // The absence has a stable teacher ID. The legacy compensation row only has a shared name.
        fixture.Attendance.Seed(Fixture.Absence(10, period: AbsencePeriod.Morning));
        fixture.Compensation.Rows.Add(new CompensationSession
        {
            Id = 500, SchoolYear = Year, TeacherId = null, TeacherName = "محمد العلمي",
            AbsenceDate = Monday, Section = "1AS", PeriodSlot = "h1", PeriodTime = "08:30-09:30",
        });

        await fixture.AttendanceService().DeleteAsync(10);

        Assert.Null(await fixture.Attendance.FindByIdAsync(10));
        Assert.Null(fixture.Compensation.Rows[0].DeletedAt);
    }

    // ── Fakes ──

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() =>
            new(new DateTime(2025, 10, 14, 12, 0, 0, DateTimeKind.Utc), TimeSpan.Zero);

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class FixedSchoolYear : ISchoolYearProvider
    {
        public Task<string?> GetActiveAsync(CancellationToken ct = default) =>
            Task.FromResult<string?>(Year);
    }

    private sealed class FakeTimetable : IStaffTimetableReader
    {
        public bool HasData { get; set; }
        public int BatchCallCount { get; private set; }
        public List<StaffTeacherIdentity> LastBatchTeachers { get; } = [];
        public Dictionary<string, IReadOnlyList<StaffLesson>> LessonsByKey { get; } = new();

        public Task<bool> HasTimetableDataAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(HasData);

        public Task<IReadOnlyList<StaffLesson>> GetTeacherLessonsAsync(
            int? teacherId, string teacherName, string schoolYear, string cycleCode,
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<StaffLesson>>(Lookup(teacherId, teacherName));

        public Task<IReadOnlyDictionary<StaffTeacherIdentity, IReadOnlyList<StaffLesson>>> GetTeachersLessonsBatchAsync(
            IReadOnlyCollection<StaffTeacherIdentity> teachers, string schoolYear, string cycleCode,
            CancellationToken ct = default)
        {
            BatchCallCount++;
            LastBatchTeachers.Clear();
            Dictionary<StaffTeacherIdentity, IReadOnlyList<StaffLesson>> result = new();
            foreach (StaffTeacherIdentity teacher in teachers)
            {
                StaffTeacherIdentity key = StaffTeacherIdentity.Normalize(teacher.Id, teacher.Name);
                if (!result.ContainsKey(key))
                {
                    LastBatchTeachers.Add(key);
                    result[key] = Lookup(key.Id, key.Name);
                }
            }

            return Task.FromResult<IReadOnlyDictionary<StaffTeacherIdentity, IReadOnlyList<StaffLesson>>>(result);
        }

        private IReadOnlyList<StaffLesson> Lookup(int? teacherId, string teacherName)
        {
            if (!HasData)
            {
                return [];
            }

            string key = teacherId is > 0
                ? $"id:{teacherId}"
                : $"name:{teacherName.Trim()}";
            return LessonsByKey.TryGetValue(key, out IReadOnlyList<StaffLesson>? lessons) ? lessons : [];
        }
    }

    private sealed class FakeAttendanceRepository : IStaffAttendanceRepository
    {
        private int _nextId = 1000;
        public List<StaffAttendanceRecord> Records { get; } = [];

        public void Seed(StaffAttendanceRecord record)
        {
            if (record.Id <= 0)
            {
                record.Id = _nextId++;
            }

            Records.Add(record);
        }

        public Task<StaffAttendanceRecord?> FindByIdAsync(int id, CancellationToken ct = default) =>
            Task.FromResult(Records.FirstOrDefault(r => r.Id == id && !r.DeletedAt.HasValue));

        public Task<StaffAttendanceBatchOutcome> SaveBatchAsync(
            IReadOnlyList<StaffAttendanceRecord> records, CancellationToken ct = default)
        {
            foreach (StaffAttendanceRecord record in records)
            {
                Seed(record);
            }

            return Task.FromResult(new StaffAttendanceBatchOutcome(
                records.Count, [.. records.Select(r => r.AttendanceDate)], []));
        }

        public Task UpdateAsync(StaffAttendanceRecord record, CancellationToken ct = default)
        {
            int idx = Records.FindIndex(r => r.Id == record.Id);
            if (idx >= 0)
            {
                Records[idx] = record;
            }

            return Task.CompletedTask;
        }

        public Task DeleteAsync(int id, CancellationToken ct = default)
        {
            StaffAttendanceRecord? record = Records.FirstOrDefault(r => r.Id == id);
            if (record is not null)
            {
                record.DeletedAt = DateTime.UtcNow;
            }

            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<StaffAttendanceRecord>> QueryAsync(
            StaffAttendanceEntryFilter filter, CancellationToken ct = default)
        {
            IEnumerable<StaffAttendanceRecord> query = Records
                .Where(r => r.SchoolYear == filter.SchoolYear && !r.DeletedAt.HasValue);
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

        public Task<int> CountAsync(string schoolYear, CancellationToken ct = default) =>
            Task.FromResult(Records.Count(r => r.SchoolYear == schoolYear));

        public Task<StaffAttendanceMonthStats> GetStatsAsync(
            string schoolYear, DateOnly today, CancellationToken ct = default) =>
            Task.FromResult(new StaffAttendanceMonthStats(0, 0, 0));
    }

    /// <summary>Enforces the legacy name-based unique key with insert-ignore semantics.</summary>
    private sealed class FakeCompensationRepository : ICompensationRepository
    {
        private int _nextId = 1;
        private readonly HashSet<(DateOnly, string, string, string, string)> _keys = new();
        public List<CompensationSession> Rows { get; } = [];

        public Task<CompensationSeedOutcome> InsertIgnoreBatchAsync(
            IReadOnlyList<CompensationSession> rows, CancellationToken ct = default)
        {
            int inserted = 0;
            int ignored = 0;
            foreach (CompensationSession row in rows)
            {
                // Name-based legacy key: (absence_date, teacher_name, section, period_slot, school_year).
                var key = (row.AbsenceDate, row.TeacherName, row.Section, row.PeriodSlot, row.SchoolYear);
                if (!_keys.Add(key) || Rows.Any(r => !r.DeletedAt.HasValue
                    && r.AbsenceDate == row.AbsenceDate && r.TeacherName == row.TeacherName
                    && r.Section == row.Section && r.PeriodSlot == row.PeriodSlot && r.SchoolYear == row.SchoolYear))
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
            CompensationFilter filter, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<CompensationSession>>(
                Rows.Where(r => r.SchoolYear == filter.SchoolYear && !r.DeletedAt.HasValue).ToList());

        public Task<IReadOnlyList<CompensationSession>> ListByYearAsync(
            string schoolYear, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<CompensationSession>>(
                Rows.Where(r => r.SchoolYear == schoolYear && !r.DeletedAt.HasValue).ToList());

        public Task<int> CountFilteredAsync(CompensationFilter filter, CancellationToken ct = default) =>
            Task.FromResult(Rows.Count(r => r.SchoolYear == filter.SchoolYear));

        public Task SetDoneAsync(IReadOnlyList<int> ids, bool done, DateOnly today, CancellationToken ct = default)
        {
            foreach (CompensationSession row in Rows.Where(r => ids.Contains(r.Id)))
            {
                row.Compensated = done;
                row.CompensatedDate = done ? today : null;
            }

            return Task.CompletedTask;
        }

        public Task<CompensationStats> GetStatsAsync(
            string schoolYear, DateOnly from, DateOnly through, CancellationToken ct = default) =>
            Task.FromResult(new CompensationStats(0, 0, 0));

        public Task<IReadOnlyList<CompensationTopItem>> TopPendingTeachersAsync(
            string schoolYear, DateOnly from, DateOnly through, int count, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<CompensationTopItem>>([]);

        public Task<IReadOnlyList<CompensationTopItem>> TopPendingSectionsAsync(
            string schoolYear, DateOnly from, DateOnly through, int count, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<CompensationTopItem>>([]);

        public Task<IReadOnlyList<string>> GetDistinctValuesAsync(
            string schoolYear, CompensationDistinctField field, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>([]);

        public Task<IReadOnlyList<CompensationSession>> GetSessionsForTeacherAndDateAsync(
            string schoolYear, int? teacherId, string teacherName, DateOnly targetDate, CancellationToken ct = default)
        {
            IEnumerable<CompensationSession> query = Rows.Where(r =>
                r.SchoolYear == schoolYear && r.AbsenceDate == targetDate && !r.DeletedAt.HasValue);
            query = teacherId is > 0
                ? query.Where(r => r.TeacherId == teacherId || (r.TeacherId == null && r.TeacherName == teacherName.Trim()))
                : query.Where(r => r.TeacherId == null && r.TeacherName == teacherName.Trim());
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
                    if (row.Compensated)
                    {
                        throw new BusinessRuleException(
                            "لا يمكن تعديل أو حذف الغياب لوجود حصص تعويضية مكتملة مرتبطة به. يرجى التراجع عن إنجاز التعويض أولاً.");
                    }

                    row.DeletedAt = DateTime.UtcNow;
                }
            }

            foreach (CompensationSession row in toAdd)
            {
                var key = (row.AbsenceDate, row.TeacherName, row.Section, row.PeriodSlot, row.SchoolYear);
                if (_keys.Add(key) && !Rows.Any(r => !r.DeletedAt.HasValue && r.Id != row.Id
                    && r.AbsenceDate == row.AbsenceDate && r.TeacherName == row.TeacherName
                    && r.Section == row.Section && r.PeriodSlot == row.PeriodSlot && r.SchoolYear == row.SchoolYear))
                {
                    row.Id = _nextId++;
                    Rows.Add(row);
                }
            }

            return Task.CompletedTask;
        }
    }

    private sealed class FakeTeacherRepository : ITeacherRepository
    {
        public List<Teacher> Rows { get; } = [];

        public IReadOnlyList<Teacher> List(string schoolYear, CancellationToken ct = default) =>
            Rows.Where(t => t.SchoolYear == schoolYear && t.DeletedAt is null).ToList();

        public Teacher? Find(int id, CancellationToken ct = default) =>
            Rows.FirstOrDefault(t => t.Id == id && t.DeletedAt is null);

        public int Add(Teacher teacher, CancellationToken ct = default) => 1;
        public void Update(Teacher teacher, CancellationToken ct = default) { }
        public void SoftDelete(int id, CancellationToken ct = default) { }
        public int SoftDeleteByYear(string schoolYear, CancellationToken ct = default) => 0;
        public IReadOnlyList<Teacher> ListActiveForCycle(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            cycleCode == CycleCodes.Collegial ? List(schoolYear, ct) : [];
        public void Update(Teacher teacher, DateTime? expectedUpdatedAt, CancellationToken ct = default) => Update(teacher, ct);
    }

    private sealed class FakeTagNoteService : ITagNoteService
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
}
