// Shared staff/students reconstruction (§5.4 / rebuild plan §6.3) service tests.
// Parity targets from js/pages/staff-attendance.js: weekday/period selection,
// weekend skip via the timetable, duplicate + partial save outcome, the
// no-timetable fallback (keep every date), the medical reason mapping (PQ-A3),
// late validation bounds, month-scoped stats (PQ-A1) and the viewer write gate.
using Pencil2.Application.Auth;
using Pencil2.Application.Staff;
using Pencil2.Application.Teachers;
using Pencil2.Application.Tests.Auth;
using Pencil2.Application.Timetable;
using Pencil2.Domain.Common;
using Pencil2.Domain.Staff;
using Pencil2.Domain.Teachers;
using Xunit;
using StaffTeacherIdentity = Pencil2.Application.Staff.TeacherIdentity;

namespace Pencil2.Application.Tests.Staff;

public sealed class StaffAttendanceServiceTests
{
    private static readonly DateOnly Monday = new(2025, 10, 6);
    private static readonly DateOnly Wednesday = new(2025, 10, 8);
    private static readonly DateOnly Sunday = new(2025, 10, 12);
    private static readonly DateOnly Today = new(2025, 10, 14);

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
            Task.FromResult<string?>("2025/2026");
    }

    private sealed class FakeTimetableReader : IStaffTimetableReader
    {
        public bool HasData { get; set; } = true;

        public int SingleCallCount { get; private set; }
        public int BatchCallCount { get; private set; }
        public List<StaffTeacherIdentity> LastBatchTeachers { get; } = [];

        public Dictionary<string, IReadOnlyList<StaffLesson>> LessonsByKey { get; } = new();

        public Task<bool> HasTimetableDataAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(HasData);

        public Task<IReadOnlyList<StaffLesson>> GetTeacherLessonsAsync(
            int? teacherId, string teacherName, string schoolYear, string cycleCode,
            CancellationToken ct = default)
        {
            SingleCallCount++;
            return Task.FromResult(LookupLessons(teacherId, teacherName));
        }

        public Task<IReadOnlyDictionary<StaffTeacherIdentity, IReadOnlyList<StaffLesson>>> GetTeachersLessonsBatchAsync(
            IReadOnlyCollection<StaffTeacherIdentity> teachers,
            string schoolYear,
            string cycleCode,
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
                    result[key] = LookupLessons(key.Id, key.Name);
                }
            }

            return Task.FromResult<IReadOnlyDictionary<StaffTeacherIdentity, IReadOnlyList<StaffLesson>>>(result);
        }

        private IReadOnlyList<StaffLesson> LookupLessons(int? teacherId, string teacherName)
        {
            if (!HasData)
            {
                return [];
            }

            string key = teacherId is > 0 ? $"id:{teacherId}" : $"name:{teacherName.Trim()}";
            return LessonsByKey.TryGetValue(key, out IReadOnlyList<StaffLesson>? lessons)
                ? lessons
                : [];
        }
    }

    /// <summary>Applies the legacy conflict check (repos/staff-attendance.js findConflict):
    /// same teacher identity + date + type, plus absence_period for absences.</summary>
    private sealed class FakeAttendanceRepository : IStaffAttendanceRepository
    {
        private int _nextId = 1;

        public List<StaffAttendanceRecord> Records { get; } = new();
        public List<StaffAttendanceRecord> Updated { get; } = new();
        public List<int> DeletedIds { get; } = new();
        public (string Year, DateOnly Today)? StatsCall { get; private set; }
        public StaffAttendanceMonthStats NextStats { get; set; } = new(0, 0, 0);
        public int QueryPageCallCount { get; private set; }
        public StaffAttendanceEntryFilter? LastQueryPageFilter { get; private set; }

        public void Seed(StaffAttendanceRecord record)
        {
            if (record.Id <= 0)
            {
                record.Id = _nextId++;
            }
            else if (record.Id >= _nextId)
            {
                _nextId = record.Id + 1;
            }
            Records.Add(record);
        }

        public Task<StaffAttendanceBatchOutcome> SaveBatchAsync(
            IReadOnlyList<StaffAttendanceRecord> records, CancellationToken ct = default)
        {
            int saved = 0;
            List<DateOnly> savedDates = new();
            List<StaffAttendanceDuplicate> duplicates = new();
            foreach (StaffAttendanceRecord record in records)
            {
                StaffAttendanceRecord? conflict = Records.FirstOrDefault(existing =>
                    existing.SchoolYear == record.SchoolYear
                    && existing.AttendanceDate == record.AttendanceDate
                    && existing.Type == record.Type
                    && (existing.TeacherId ?? -1) == (record.TeacherId ?? -1)
                    && string.Equals(existing.TeacherName ?? string.Empty, record.TeacherName ?? string.Empty, StringComparison.Ordinal)
                    && (record.Type == AttendanceType.Late
                        || existing.AbsencePeriod == record.AbsencePeriod));
                if (conflict is not null)
                {
                    duplicates.Add(new StaffAttendanceDuplicate(
                        record.AttendanceDate, record.Type, record.AbsencePeriod, conflict.Id));
                    continue;
                }

                record.Id = _nextId++;
                Records.Add(record);
                saved++;
                savedDates.Add(record.AttendanceDate);
            }

            return Task.FromResult(new StaffAttendanceBatchOutcome(saved, savedDates, duplicates));
        }

        public Task<StaffAttendanceRecord?> FindByIdAsync(int id, CancellationToken ct = default)
        {
            StaffAttendanceRecord? record = Records.FirstOrDefault(r => r.Id == id && !r.DeletedAt.HasValue);
            return Task.FromResult(record);
        }

        public Task UpdateAsync(StaffAttendanceRecord record, CancellationToken ct = default)
        {
            Updated.Add(record);
            int idx = Records.FindIndex(r => r.Id == record.Id);
            if (idx >= 0)
            {
                Records[idx] = record;
            }
            return Task.CompletedTask;
        }

        public Task DeleteAsync(int id, CancellationToken ct = default)
        {
            DeletedIds.Add(id);
            StaffAttendanceRecord? r = Records.FirstOrDefault(x => x.Id == id);
            if (r is not null)
            {
                r.DeletedAt = DateTime.UtcNow;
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

            if (!string.IsNullOrWhiteSpace(filter.TeacherQuery))
            {
                string term = filter.TeacherQuery.Trim();
                query = query.Where(r => r.TeacherName is not null
                    && r.TeacherName.Contains(term, StringComparison.OrdinalIgnoreCase));
            }

            List<StaffAttendanceRecord> list = query
                .OrderByDescending(r => r.AttendanceDate)
                .ThenByDescending(r => r.Id)
                .ToList();
            return Task.FromResult<IReadOnlyList<StaffAttendanceRecord>>(list);
        }

        public async Task<StaffAttendanceRecordPage> QueryPageAsync(
            StaffAttendanceEntryFilter filter, CancellationToken ct = default)
        {
            QueryPageCallCount++;
            LastQueryPageFilter = filter;
            IReadOnlyList<StaffAttendanceRecord> all = await QueryAsync(filter, ct);
            int total = all.Count;
            int pageSize = filter.PageSize > 0 ? filter.PageSize : 20;
            int page = Pagination.ClampPage(filter.Page, Pagination.TotalPages(total, pageSize));
            int start = (page - 1) * pageSize;
            return new StaffAttendanceRecordPage(total, all.Skip(start).Take(pageSize).ToList());
        }

        public Task<int> CountAsync(string schoolYear, CancellationToken ct = default) =>
            Task.FromResult(Records.Count(r => r.SchoolYear == schoolYear && !r.DeletedAt.HasValue));

        public Task<StaffAttendanceMonthStats> GetStatsAsync(
            string schoolYear, DateOnly today, CancellationToken ct = default)
        {
            StatsCall = (schoolYear, today);
            return Task.FromResult(NextStats);
        }
    }

    private sealed class FakeCompensationRepository : ICompensationRepository
    {
        private int _nextId = 1;
        public List<CompensationSession> Rows { get; } = [];

        public Task<IReadOnlyList<CompensationSession>> ListByYearAsync(string schoolYear, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<CompensationSession>>(Rows);

        public Task<CompensationSeedOutcome> InsertIgnoreBatchAsync(
            IReadOnlyList<CompensationSession> rows, CancellationToken ct = default)
        {
            foreach (CompensationSession r in rows)
            {
                r.Id = _nextId++;
                Rows.Add(r);
            }
            return Task.FromResult(new CompensationSeedOutcome(rows.Count, 0));
        }

        public Task<IReadOnlyList<CompensationSession>> QueryAsync(
            CompensationFilter filter, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<CompensationSession>>(Rows);

        public Task<int> CountFilteredAsync(CompensationFilter filter, CancellationToken ct = default) =>
            Task.FromResult(Rows.Count);

        public Task SetDoneAsync(IReadOnlyList<int> ids, bool done, DateOnly today, CancellationToken ct = default)
        {
            HashSet<int> idSet = [.. ids];
            foreach (CompensationSession r in Rows.Where(r => idSet.Contains(r.Id)))
            {
                r.Compensated = done;
                r.CompensatedDate = done ? today : null;
            }
            return Task.CompletedTask;
        }

        public Task<CompensationStats> GetStatsAsync(string schoolYear, DateOnly from, DateOnly through, CancellationToken ct = default) =>
            Task.FromResult(new CompensationStats(0, 0, 0));

        public Task<IReadOnlyList<CompensationTopItem>> TopPendingTeachersAsync(string schoolYear, DateOnly from, DateOnly through, int count, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<CompensationTopItem>>([]);

        public Task<IReadOnlyList<CompensationTopItem>> TopPendingSectionsAsync(string schoolYear, DateOnly from, DateOnly through, int count, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<CompensationTopItem>>([]);

        public Task<IReadOnlyList<string>> GetDistinctValuesAsync(string schoolYear, CompensationDistinctField field, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>([]);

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

        /// <summary>When set, a teacher is in scope only for that education cycle.</summary>
        public Dictionary<int, string>? TeacherCycles { get; set; }

        public IReadOnlyList<Teacher> ListActiveForCycle(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Rows.Where(teacher =>
                    teacher.SchoolYear == schoolYear
                    && teacher.Active
                    && teacher.ArchivedAt is null
                    && (TeacherCycles is null
                        || (TeacherCycles.TryGetValue(teacher.Id, out string? cycle)
                            && string.Equals(cycle, cycleCode, StringComparison.Ordinal))))
                .ToList();

        public void Update(Teacher teacher, DateTime? expectedUpdatedAt, CancellationToken ct = default) => Update(teacher, ct);
    }

    private static StaffAttendanceService Service(
        FakeAttendanceRepository repo,
        FakeTimetableReader reader,
        IActorProvider actor,
        FakeTeacherRepository? teachers = null,
        ICompensationRepository? compensation = null) =>
        new(repo, reader, teachers ?? CreateDefaultTeachers(), actor, new FixedSchoolYearProvider(), compensation, unitOfWork: null, new FixedClock());

    private static FakeTeacherRepository CreateDefaultTeachers()
    {
        var roster = new FakeTeacherRepository();
        roster.Rows.Add(new Teacher
        {
            Id = 7,
            SchoolYear = "2025/2026",
            FullName = "الحسني",
            Active = true,
        });
        return roster;
    }

    private static StaffAttendanceSaveRequest Absence(
        DateOnly from,
        DateOnly? to = null,
        int? teacherId = 7,
        string teacherName = "الحسني",
        AbsencePeriod period = AbsencePeriod.Morning,
        string? reason = "رخصة",
        bool acknowledgeNoTimetable = false) =>
        new(null, teacherId, teacherName, "رياضيات", AttendanceType.Absence, period, from, to, reason, null, null, null, acknowledgeNoTimetable);

    private static StaffAttendanceSaveRequest Late(DateOnly from, string? arrival = "08:45", int? minutes = 15) =>
        new(null, 7, "الحسني", "رياضيات", AttendanceType.Late, AbsencePeriod.FullDay, from, null, "بدون", arrival, minutes, null);

    private static StaffLesson Lesson(DayOfWeek day, DayPeriod period, string slot, string section, string subject = "رياضيات") =>
        new(day, period, slot, 0, section, subject, "tafwij:الحسني");

    private static FakeTimetableReader ReaderWith(params StaffLesson[] lessons)
    {
        var reader = new FakeTimetableReader();
        reader.LessonsByKey["id:7"] = lessons;
        return reader;
    }

    // ── Save ──

    [Fact]
    public async Task SaveAbsenceRangeKeepsOnlyDatesWithLessonsInPeriod()
    {
        var reader = ReaderWith(
            Lesson(DayOfWeek.Monday, DayPeriod.Morning, "H1", "TC-1:G1"),
            Lesson(DayOfWeek.Wednesday, DayPeriod.Afternoon, "H1", "TC-2"));
        var repo = new FakeAttendanceRepository();

        StaffAttendanceSaveOutcome outcome = await Service(repo, reader, new StubActorProvider(Writer))
            .SaveAsync(Absence(Monday, Sunday, period: AbsencePeriod.Morning));

        // Monday has a morning lesson; Wednesday only teaches in the afternoon; the
        // weekend has no lessons at all (staff-attendance.js getSchedulableDatesInRange).
        Assert.Equal([Monday], outcome.KeptDates);
        Assert.Equal(1, outcome.Saved);
        Assert.Equal([Monday], outcome.SavedDates);
        Assert.Empty(outcome.Duplicates);
        Assert.True(outcome.TimetableFiltered);
        Assert.Equal(Monday, repo.Records.Single().AttendanceDate);
        Assert.Equal(AbsencePeriod.Morning, repo.Records.Single().AbsencePeriod);
    }

    [Fact]
    public async Task SaveNoTimetableKeepsEveryDateWithoutFilteringWhenAcknowledged()
    {
        var reader = new FakeTimetableReader { HasData = false };
        var repo = new FakeAttendanceRepository();

        StaffAttendanceSaveOutcome outcome = await Service(repo, reader, new StubActorProvider(Writer))
            .SaveAsync(Absence(Monday, Wednesday, acknowledgeNoTimetable: true));

        // Legacy fallback: no timetable data with acknowledgement → every date kept, nothing filtered out.
        Assert.Equal([Monday, new DateOnly(2025, 10, 7), Wednesday], outcome.KeptDates);
        Assert.Equal(3, outcome.Saved);
        Assert.False(outcome.TimetableFiltered);
        Assert.Equal(3, repo.Records.Count);
    }

    [Fact]
    public async Task SaveNoTimetableWithoutAcknowledgeThrowsBusinessRuleException()
    {
        var reader = new FakeTimetableReader { HasData = false };
        var repo = new FakeAttendanceRepository();

        var ex = await Assert.ThrowsAsync<BusinessRuleException>(
            () => Service(repo, reader, new StubActorProvider(Writer)).SaveAsync(Absence(Monday, Wednesday, acknowledgeNoTimetable: false)));

        Assert.Equal("لا توجد بيانات جدول حصص للمؤسسة. يرجى تأكيد التسجيل اليدوي بدون جدول.", ex.Message);
        Assert.Empty(repo.Records);
    }

    [Fact]
    public async Task SaveTeacherMismatchInTimetableThrowsBusinessRuleException()
    {
        var reader = new FakeTimetableReader { HasData = true };
        var repo = new FakeAttendanceRepository();

        var ex = await Assert.ThrowsAsync<BusinessRuleException>(
            () => Service(repo, reader, new StubActorProvider(Writer)).SaveAsync(Absence(Monday, Wednesday)));

        Assert.Equal("لا توجد حصص مجدولة للأستاذ(ة) في جدول الحصص. يرجى التحقق من مطابقة الأستاذ أو تصحيح الربط في جدول الحصص.", ex.Message);
        Assert.Empty(repo.Records);
    }

    [Fact]
    public async Task SaveReportsDuplicatesAndStillSavesTheRest()
    {
        var reader = ReaderWith(
            Lesson(DayOfWeek.Monday, DayPeriod.Morning, "H1", "TC-1"),
            Lesson(DayOfWeek.Wednesday, DayPeriod.Morning, "H1", "TC-1"));
        var repo = new FakeAttendanceRepository();
        repo.Seed(new StaffAttendanceRecord
        {
            Id = 99, TeacherId = 7, TeacherName = "الحسني", AttendanceDate = Monday,
            Type = AttendanceType.Absence, AbsencePeriod = AbsencePeriod.Morning, SchoolYear = "2025/2026",
        });

        StaffAttendanceSaveOutcome outcome = await Service(repo, reader, new StubActorProvider(Writer))
            .SaveAsync(Absence(Monday, Wednesday));

        // Legacy: duplicates are skipped and reported («مسجلة مسبقًا»), the rest saves.
        Assert.Equal(1, outcome.Saved);
        Assert.Equal([Wednesday], outcome.SavedDates);
        StaffAttendanceDuplicate duplicate = Assert.Single(outcome.Duplicates);
        Assert.Equal(Monday, duplicate.Date);
        Assert.Equal(AbsencePeriod.Morning, duplicate.Period);
        Assert.Equal(99, duplicate.ExistingId);
        Assert.Equal([Monday, Wednesday], outcome.KeptDates);
    }

    [Fact]
    public async Task SaveMedicalReasonIsStoredAsMedicalCertificatePQA3()
    {
        var reader = new FakeTimetableReader { HasData = false };
        var repo = new FakeAttendanceRepository();

        await Service(repo, reader, new StubActorProvider(Writer)).SaveAsync(Absence(Monday, reason: "medical", acknowledgeNoTimetable: true));

        Assert.Equal("شهادة طبية", repo.Records.Single().Reason);
    }

    [Fact]
    public async Task SaveLateSavesSingleRecordWithFullDayAndLateFields()
    {
        var reader = ReaderWith(
            Lesson(DayOfWeek.Monday, DayPeriod.Morning, "H1", "TC-1"));
        var repo = new FakeAttendanceRepository();

        StaffAttendanceSaveOutcome outcome = await Service(repo, reader, new StubActorProvider(Writer))
            .SaveAsync(Late(Monday, "08:45", 20));

        Assert.Equal(1, outcome.Saved);
        StaffAttendanceRecord record = repo.Records.Single();
        Assert.Equal(Monday, record.AttendanceDate);
        Assert.Equal(AbsencePeriod.FullDay, record.AbsencePeriod);
        Assert.Equal("08:45", record.ArrivalTime);
        Assert.Equal(20, record.LateDuration);
        Assert.Equal("بدون", record.Reason);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(481)]
    public async Task SaveLateDurationOutsideBoundsIsRejected(int minutes)
    {
        var repo = new FakeAttendanceRepository();

        var exception = await Assert.ThrowsAsync<BusinessRuleException>(
            () => Service(repo, new FakeTimetableReader(), new StubActorProvider(Writer)).SaveAsync(Late(Monday, "08:45", minutes)));

        Assert.Equal("مدة التأخر يجب أن تكون بين 1 و 480 دقيقة", exception.Message);
        Assert.Empty(repo.Records);
    }

    [Fact]
    public async Task SaveLateWithoutArrivalTimeIsRejected()
    {
        var repo = new FakeAttendanceRepository();

        var exception = await Assert.ThrowsAsync<BusinessRuleException>(
            () => Service(repo, new FakeTimetableReader(), new StubActorProvider(Writer)).SaveAsync(Late(Monday, arrival: null)));

        Assert.Equal("وقت الوصول مطلوب عند تسجيل التأخر", exception.Message);
    }

    [Fact]
    public async Task SaveAbsenceEndBeforeStartIsRejected()
    {
        var repo = new FakeAttendanceRepository();

        var exception = await Assert.ThrowsAsync<BusinessRuleException>(
            () => Service(repo, new FakeTimetableReader(), new StubActorProvider(Writer))
                .SaveAsync(Absence(Wednesday, Monday)));

        Assert.Equal("لا يمكن أن يكون تاريخ النهاية قبل تاريخ البداية", exception.Message);
    }

    [Fact]
    public async Task SaveWithoutTeacherIsRejected()
    {
        var repo = new FakeAttendanceRepository();

        var exception = await Assert.ThrowsAsync<BusinessRuleException>(
            () => Service(repo, new FakeTimetableReader(), new StubActorProvider(Writer))
                .SaveAsync(Absence(Monday, teacherId: null, teacherName: "  ")));

        Assert.Equal("الرجاء اختيار أستاذ(ة)", exception.Message);
    }

    [Theory]
    [InlineData("8:45")]
    [InlineData("08-45")]
    [InlineData("25:00")]
    [InlineData("invalid")]
    public async Task SaveLateInvalidArrivalTimeFormatIsRejected(string arrivalTime)
    {
        var repo = new FakeAttendanceRepository();

        var ex = await Assert.ThrowsAsync<BusinessRuleException>(
            () => Service(repo, new FakeTimetableReader(), new StubActorProvider(Writer)).SaveAsync(Late(Monday, arrival: arrivalTime)));

        Assert.Equal("صيغة وقت الوصول غير صحيحة. يجب أن تكون بتنسيق HH:mm (مثال: 08:30)", ex.Message);
    }

    [Fact]
    public async Task SaveDateOutsideSchoolYearIsRejected()
    {
        var reader = ReaderWith(Lesson(DayOfWeek.Friday, DayPeriod.Morning, "H1", "TC-1"));
        var repo = new FakeAttendanceRepository();
        var service = Service(repo, reader, new StubActorProvider(Writer));

        // Year is 2025/2026 -> valid dates are 2025-08-01 to 2026-07-31
        DateOnly beforeStart = new(2025, 7, 31);
        DateOnly afterEnd = new(2026, 8, 1);

        var exBefore = await Assert.ThrowsAsync<BusinessRuleException>(
            () => service.SaveAsync(Absence(beforeStart)));
        Assert.Contains("تاريخ التسجيل يجب أن يكون ضمن السنة الدراسية", exBefore.Message);

        var exAfter = await Assert.ThrowsAsync<BusinessRuleException>(
            () => service.SaveAsync(Absence(afterEnd)));
        Assert.Contains("تاريخ التسجيل يجب أن يكون ضمن السنة الدراسية", exAfter.Message);
    }

    [Fact]
    public async Task SaveDateAtSchoolYearBoundariesIsAccepted()
    {
        var reader = ReaderWith(
            Lesson(DayOfWeek.Friday, DayPeriod.Morning, "H1", "TC-1"));
        var repo = new FakeAttendanceRepository();
        var service = Service(repo, reader, new StubActorProvider(Writer));

        DateOnly startDate = new(2025, 8, 1);
        StaffAttendanceSaveOutcome outcome = await service.SaveAsync(Absence(startDate));
        Assert.Equal(1, outcome.Saved);
    }

    // ── Edit / delete / gate ──

    [Fact]
    public async Task UpdateUpdatesExactlyOneRecord()
    {
        var repo = new FakeAttendanceRepository();
        repo.Seed(new StaffAttendanceRecord
        {
            Id = 42,
            TeacherId = 7,
            TeacherName = "الحسني",
            AttendanceDate = Wednesday,
            Type = AttendanceType.Late,
            AbsencePeriod = AbsencePeriod.FullDay,
            SchoolYear = "2025/2026",
        });

        await Service(repo, ReaderWith(Lesson(DayOfWeek.Wednesday, DayPeriod.Morning, "H1", "TC-1")), new StubActorProvider(Writer)).UpdateAsync(
            new StaffAttendanceSaveRequest(42, 7, "الحسني", "رياضيات", AttendanceType.Late,
                AbsencePeriod.FullDay, Wednesday, null, "بدون", "09:10", 30, "تأخر عن الحصة"));

        StaffAttendanceRecord updated = Assert.Single(repo.Updated);
        Assert.Equal(42, updated.Id);
        Assert.Equal(Wednesday, updated.AttendanceDate);
        Assert.Equal(30, updated.LateDuration);
        Assert.Equal(AbsencePeriod.FullDay, updated.AbsencePeriod);
    }

    [Fact]
    public async Task UpdateCannotBypassTeacherTimetableMatching()
    {
        var repo = new FakeAttendanceRepository();
        repo.Seed(new StaffAttendanceRecord
        {
            Id = 42, TeacherId = 7, TeacherName = "الحسني", SchoolYear = "2025/2026",
            AttendanceDate = Wednesday, Type = AttendanceType.Absence,
        });
        StaffAttendanceService service = Service(repo, new FakeTimetableReader(), new StubActorProvider(Writer));

        BusinessRuleException failure = await Assert.ThrowsAsync<BusinessRuleException>(() => service.UpdateAsync(
            new StaffAttendanceSaveRequest(42, 7, "الحسني", "رياضيات", AttendanceType.Absence,
                AbsencePeriod.FullDay, Wednesday, null, null, null, null, null, AcknowledgeNoTimetable: true)));

        Assert.Contains("مطابقة الأستاذ", failure.Message);
        Assert.Empty(repo.Updated);
    }

    [Fact]
    public async Task UpdateNonExistentRecordThrowsBusinessRuleException()
    {
        var repo = new FakeAttendanceRepository();
        var service = Service(repo, new FakeTimetableReader(), new StubActorProvider(Writer));

        var ex = await Assert.ThrowsAsync<BusinessRuleException>(
            () => service.UpdateAsync(new StaffAttendanceSaveRequest(999, 7, "الحسني", "رياضيات", AttendanceType.Late, AbsencePeriod.FullDay, Wednesday, null, "بدون", "09:10", 30, null)));

        Assert.Equal("لم يتم العثور على السجل", ex.Message);
    }

    [Fact]
    public async Task UpdateRecordDifferentYearThrowsBusinessRuleException()
    {
        var repo = new FakeAttendanceRepository();
        repo.Seed(new StaffAttendanceRecord
        {
            Id = 42,
            TeacherId = 7,
            TeacherName = "الحسني",
            AttendanceDate = Wednesday,
            Type = AttendanceType.Late,
            AbsencePeriod = AbsencePeriod.FullDay,
            SchoolYear = "2024/2025", // different school year
        });

        var service = Service(repo, new FakeTimetableReader(), new StubActorProvider(Writer));

        var ex = await Assert.ThrowsAsync<BusinessRuleException>(
            () => service.UpdateAsync(new StaffAttendanceSaveRequest(42, 7, "الحسني", "رياضيات", AttendanceType.Late, AbsencePeriod.FullDay, Wednesday, null, "بدون", "09:10", 30, null)));

        Assert.Equal("لا يمكن تعديل سجل لا ينتمي إلى سنة الجلسة", ex.Message);
    }

    [Fact]
    public async Task UpdatePeriodFromMorningToAfternoonReconcilesPendingCompensationSessions()
    {
        var reader = ReaderWith(
            Lesson(DayOfWeek.Monday, DayPeriod.Morning, "H1", "TC-1"),
            Lesson(DayOfWeek.Monday, DayPeriod.Afternoon, "H2", "TC-2"));
        var repo = new FakeAttendanceRepository();
        repo.Seed(new StaffAttendanceRecord
        {
            Id = 10,
            TeacherId = 7,
            TeacherName = "الحسني",
            AttendanceDate = Monday,
            Type = AttendanceType.Absence,
            AbsencePeriod = AbsencePeriod.Morning,
            SchoolYear = "2025/2026",
        });

        var compRepo = new FakeCompensationRepository();
        compRepo.Rows.Add(new CompensationSession
        {
            Id = 101,
            SchoolYear = "2025/2026",
            TeacherId = 7,
            TeacherName = "الحسني",
            AbsenceDate = Monday,
            Section = "TC-1",
            PeriodSlot = "H1",
            Compensated = false,
        });

        var service = Service(repo, reader, new StubActorProvider(Writer), compensation: compRepo);

        await service.UpdateAsync(new StaffAttendanceSaveRequest(
            10, 7, "الحسني", "رياضيات", AttendanceType.Absence, AbsencePeriod.Afternoon, Monday, null, "رخصة", null, null, null));

        Assert.NotNull(compRepo.Rows.First(r => r.Id == 101).DeletedAt);

        CompensationSession newSession = Assert.Single(compRepo.Rows, r => !r.DeletedAt.HasValue);
        Assert.Equal("TC-2", newSession.Section);
        Assert.Equal("h6", newSession.PeriodSlot);
    }

    [Fact]
    public async Task DeleteSoftDeletesThroughTheRepository()
    {
        var repo = new FakeAttendanceRepository();
        repo.Seed(new StaffAttendanceRecord
        {
            Id = 42,
            TeacherId = 7,
            TeacherName = "الحسني",
            AttendanceDate = Wednesday,
            Type = AttendanceType.Late,
            AbsencePeriod = AbsencePeriod.FullDay,
            SchoolYear = "2025/2026",
        });

        await Service(repo, new FakeTimetableReader(), new StubActorProvider(Writer)).DeleteAsync(42);

        Assert.Equal([42], repo.DeletedIds);
    }

    [Fact]
    public async Task DeleteAbsenceSoftDeletesDerivedPendingCompensationSessions()
    {
        var reader = ReaderWith(Lesson(DayOfWeek.Monday, DayPeriod.Morning, "H1", "TC-1"));
        var repo = new FakeAttendanceRepository();
        repo.Seed(new StaffAttendanceRecord
        {
            Id = 10,
            TeacherId = 7,
            TeacherName = "الحسني",
            AttendanceDate = Monday,
            Type = AttendanceType.Absence,
            AbsencePeriod = AbsencePeriod.Morning,
            SchoolYear = "2025/2026",
        });

        var compRepo = new FakeCompensationRepository();
        compRepo.Rows.Add(new CompensationSession
        {
            Id = 101,
            SchoolYear = "2025/2026",
            TeacherId = 7,
            TeacherName = "الحسني",
            AbsenceDate = Monday,
            Section = "TC-1",
            PeriodSlot = "H1",
            Compensated = false,
        });

        var service = Service(repo, reader, new StubActorProvider(Writer), compensation: compRepo);

        await service.DeleteAsync(10);

        Assert.NotNull(repo.Records.First(r => r.Id == 10).DeletedAt);
        Assert.NotNull(compRepo.Rows.First(r => r.Id == 101).DeletedAt);
    }

    [Fact]
    public async Task MutatingAbsenceWithCompletedCompensationThrowsAndAborts()
    {
        var reader = ReaderWith(Lesson(DayOfWeek.Monday, DayPeriod.Morning, "H1", "TC-1"));
        var repo = new FakeAttendanceRepository();
        repo.Seed(new StaffAttendanceRecord
        {
            Id = 10,
            TeacherId = 7,
            TeacherName = "الحسني",
            AttendanceDate = Monday,
            Type = AttendanceType.Absence,
            AbsencePeriod = AbsencePeriod.Morning,
            SchoolYear = "2025/2026",
        });

        var compRepo = new FakeCompensationRepository();
        compRepo.Rows.Add(new CompensationSession
        {
            Id = 101,
            SchoolYear = "2025/2026",
            TeacherId = 7,
            TeacherName = "الحسني",
            AbsenceDate = Monday,
            Section = "TC-1",
            PeriodSlot = "H1",
            Compensated = true, // COMPLETED
        });

        var service = Service(repo, reader, new StubActorProvider(Writer), compensation: compRepo);

        var ex = await Assert.ThrowsAsync<BusinessRuleException>(() => service.DeleteAsync(10));
        Assert.Equal("لا يمكن تعديل أو حذف الغياب لوجود حصص تعويضية مكتملة مرتبطة به. يرجى التراجع عن إنجاز التعويض أولاً.", ex.Message);

        Assert.Null(compRepo.Rows.First(r => r.Id == 101).DeletedAt);
        Assert.True(compRepo.Rows.First(r => r.Id == 101).Compensated);
    }

    [Fact]
    public async Task ViewerIsDeniedEveryWrite()
    {
        var repo = new FakeAttendanceRepository();
        StaffAttendanceService service = Service(repo, new FakeTimetableReader(), new StubActorProvider(Viewer));

        await Assert.ThrowsAsync<AuthorizationException>(() => service.SaveAsync(Absence(Monday)));
        await Assert.ThrowsAsync<AuthorizationException>(() => service.UpdateAsync(Absence(Monday)));
        await Assert.ThrowsAsync<AuthorizationException>(() => service.DeleteAsync(1));
        Assert.Empty(repo.Records);
    }

    [Fact]
    public async Task UpdateAndDeleteRejectPersistedTeacherOutsideActiveEducationCycle()
    {
        var repo = new FakeAttendanceRepository();
        repo.Seed(new StaffAttendanceRecord
        {
            Id = 42,
            TeacherId = 9,
            TeacherName = "أستاذ سلك آخر",
            AttendanceDate = Wednesday,
            Type = AttendanceType.Absence,
            AbsencePeriod = AbsencePeriod.Morning,
            SchoolYear = "2025/2026",
        });
        FakeTeacherRepository teachers = CreateDefaultTeachers();
        teachers.Rows.Add(new Teacher
        {
            Id = 9,
            SchoolYear = "2025/2026",
            FullName = "أستاذ سلك آخر",
            Active = true,
        });
        teachers.TeacherCycles = new Dictionary<int, string>
        {
            [7] = "collegial",
            [9] = "primary",
        };
        StaffAttendanceService service = Service(
            repo,
            ReaderWith(Lesson(DayOfWeek.Wednesday, DayPeriod.Morning, "H1", "TC-1")),
            new StubActorProvider(Writer),
            teachers);

        BusinessRuleException updateFailure = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            service.UpdateAsync(new StaffAttendanceSaveRequest(
                42, 7, "الحسني", "رياضيات", AttendanceType.Absence,
                AbsencePeriod.Morning, Wednesday, null, "رخصة", null, null, null)));
        BusinessRuleException deleteFailure = await Assert.ThrowsAsync<BusinessRuleException>(() => service.DeleteAsync(42));

        Assert.Equal("لم يتم العثور على السجل", updateFailure.Message);
        Assert.Equal("لم يتم العثور على السجل", deleteFailure.Message);
        Assert.Empty(repo.Updated);
        Assert.Empty(repo.DeletedIds);
        Assert.Null(repo.Records.Single().DeletedAt);
    }

    [Fact]
    public async Task UpdateRejectsRequestedTeacherOutsideActiveEducationCycle()
    {
        var repo = new FakeAttendanceRepository();
        repo.Seed(new StaffAttendanceRecord
        {
            Id = 42,
            TeacherId = 7,
            TeacherName = "الحسني",
            AttendanceDate = Wednesday,
            Type = AttendanceType.Late,
            AbsencePeriod = AbsencePeriod.FullDay,
            SchoolYear = "2025/2026",
        });
        FakeTeacherRepository teachers = CreateDefaultTeachers();
        teachers.Rows.Add(new Teacher
        {
            Id = 9,
            SchoolYear = "2025/2026",
            FullName = "أستاذ سلك آخر",
            Active = true,
        });
        teachers.TeacherCycles = new Dictionary<int, string>
        {
            [7] = "collegial",
            [9] = "primary",
        };
        StaffAttendanceService service = Service(
            repo,
            ReaderWith(Lesson(DayOfWeek.Wednesday, DayPeriod.Morning, "H1", "TC-1")),
            new StubActorProvider(Writer),
            teachers);

        BusinessRuleException failure = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            service.UpdateAsync(new StaffAttendanceSaveRequest(
                42, 9, "أستاذ سلك آخر", "رياضيات", AttendanceType.Late,
                AbsencePeriod.FullDay, Wednesday, null, "بدون", "09:10", 30, null)));

        Assert.Equal("الأستاذ(ة) غير مرتبط بالسلك التعليمي والسنة الدراسية الحاليين", failure.Message);
        Assert.Empty(repo.Updated);
    }

    [Fact]
    public async Task SaveRejectsTeacherOutsideActiveEducationCycle()
    {
        var repo = new FakeAttendanceRepository();
        FakeTeacherRepository teachers = CreateDefaultTeachers();
        teachers.Rows.Add(new Teacher
        {
            Id = 9,
            SchoolYear = "2025/2026",
            FullName = "أستاذ سلك آخر",
            Active = true,
        });
        teachers.TeacherCycles = new Dictionary<int, string>
        {
            [7] = "collegial",
            [9] = "primary",
        };

        BusinessRuleException failure = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            Service(repo, new FakeTimetableReader { HasData = false }, new StubActorProvider(Writer), teachers)
                .SaveAsync(Absence(Monday, teacherId: 9, teacherName: "أستاذ سلك آخر", acknowledgeNoTimetable: true)));

        Assert.Equal("الأستاذ(ة) غير مرتبط بالسلك التعليمي والسنة الدراسية الحاليين", failure.Message);
        Assert.Empty(repo.Records);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeleteRequiresAnUnambiguousNameForALegacyRecord(bool hasNamesake)
    {
        var repo = new FakeAttendanceRepository();
        repo.Seed(new StaffAttendanceRecord
        {
            Id = 11,
            TeacherId = null,
            TeacherName = "الحسني",
            AttendanceDate = Wednesday,
            Type = AttendanceType.Late,
            AbsencePeriod = AbsencePeriod.FullDay,
            SchoolYear = "2025/2026",
        });

        FakeTeacherRepository teachers = CreateDefaultTeachers();
        if (hasNamesake)
        {
            teachers.Rows.Add(new Teacher
            {
                Id = 9,
                SchoolYear = "2025/2026",
                FullName = "الحسني",
                Active = true,
            });
            teachers.TeacherCycles = new Dictionary<int, string> { [7] = "collegial", [9] = "primary" };
        }

        StaffAttendanceService service = Service(repo, new FakeTimetableReader(), new StubActorProvider(Writer), teachers);
        if (hasNamesake)
        {
            await Assert.ThrowsAsync<BusinessRuleException>(() => service.DeleteAsync(11));
            Assert.Empty(repo.DeletedIds);
            return;
        }

        await service.DeleteAsync(11);
        Assert.Equal([11], repo.DeletedIds);
    }

    [Fact]
    public async Task UpdateRecordFromAnotherDataSchoolYearIsRefusedBeforeCycleScope()
    {
        var repo = new FakeAttendanceRepository();
        repo.Seed(new StaffAttendanceRecord
        {
            Id = 42,
            TeacherId = 9,
            TeacherName = "أستاذ سلك آخر",
            AttendanceDate = Wednesday,
            Type = AttendanceType.Absence,
            AbsencePeriod = AbsencePeriod.Morning,
            SchoolYear = "2024/2025",
        });
        FakeTeacherRepository teachers = CreateDefaultTeachers();
        teachers.TeacherCycles = new Dictionary<int, string> { [7] = "collegial" };
        StaffAttendanceService service = Service(repo, new FakeTimetableReader(), new StubActorProvider(Writer), teachers);

        BusinessRuleException failure = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            service.UpdateAsync(new StaffAttendanceSaveRequest(
                42, 7, "الحسني", "رياضيات", AttendanceType.Late,
                AbsencePeriod.FullDay, Wednesday, null, "بدون", "09:10", 30, null)));

        Assert.Equal("لا يمكن تعديل سجل لا ينتمي إلى سنة الجلسة", failure.Message);
        Assert.Empty(repo.Updated);
    }

    // ── Query ──

    [Fact]
    public async Task QueryCarriesAffectedSectionsAndPages()
    {
        var reader = ReaderWith(
            Lesson(DayOfWeek.Monday, DayPeriod.Morning, "H1", "TC-1:G1"),
            Lesson(DayOfWeek.Monday, DayPeriod.Afternoon, "H1", "TC-2"),
            Lesson(DayOfWeek.Tuesday, DayPeriod.Morning, "H1", "TC-3"));
        var repo = new FakeAttendanceRepository();
        repo.Seed(new StaffAttendanceRecord
        {
            Id = 1, TeacherId = 7, TeacherName = "الحسني", AttendanceDate = Monday,
            Type = AttendanceType.Absence, AbsencePeriod = AbsencePeriod.Morning, SchoolYear = "2025/2026",
        });
        repo.Seed(new StaffAttendanceRecord
        {
            Id = 2, TeacherId = 7, TeacherName = "الحسني", AttendanceDate = Tuesday(),
            Type = AttendanceType.Late, SchoolYear = "2025/2026",
        });

        StaffAttendancePage page = await Service(repo, reader, new StubActorProvider(Writer)).QueryAsync(
            new StaffAttendanceEntryFilter("2025/2026", From: null, To: null, Type: null, Page: 1, PageSize: 1));

        Assert.Equal(2, page.Total);
        StaffAttendanceRow row = Assert.Single(page.Rows);
        Assert.Equal(AttendanceType.Late, row.Record.Type);

        StaffAttendancePage secondPage = await Service(repo, reader, new StubActorProvider(Writer)).QueryAsync(
            new StaffAttendanceEntryFilter("2025/2026", From: null, To: null, Type: null, Page: 2, PageSize: 1));
        Assert.Single(secondPage.Rows);
        // The Monday absence reads its stored period; sections are normalized.
        Assert.Equal(["TC-1"], secondPage.Rows[0].AffectedSections);

        // Late records resolve against the full day (no stored period).
        Assert.Equal(["TC-3"], row.AffectedSections);
    }

    private static DateOnly Tuesday() => new(2025, 10, 7);

    // ── Stats (PQ-A1) ──

    [Fact]
    public async Task StatsBindYearFromSessionAndTodayFromClock()
    {
        var repo = new FakeAttendanceRepository { NextStats = new StaffAttendanceMonthStats(2, 1, 4) };

        StaffAttendanceMonthStats stats = await Service(repo, new FakeTimetableReader(), new StubActorProvider(Writer)).GetStatsAsync();

        Assert.Equal(new StaffAttendanceMonthStats(2, 1, 4), stats);
        Assert.Equal(("2025/2026", Today), repo.StatsCall);
    }

    // ── Form options ──

    [Fact]
    public async Task TeacherOptionsDedupeFilterAndSortArabicAware()
    {
        var teachers = new FakeTeacherRepository();
        teachers.Rows.Add(new Teacher { Id = 2, SchoolYear = "2025/2026", FullName = "بقالي", Subject = "عربية" });
        teachers.Rows.Add(new Teacher { Id = 1, SchoolYear = "2025/2026", FullName = "أحمد", Subject = "رياضيات, فيزياء" });
        teachers.Rows.Add(new Teacher { Id = 1, SchoolYear = "2025/2026", FullName = "أحمد ", Subject = "رياضيات" });
        teachers.Rows.Add(new Teacher { Id = 3, SchoolYear = "2025/2026", FullName = "محذوف", DeletedAt = new DateTime(2026, 10, 13, 0, 0, 0, DateTimeKind.Utc) });
        var repo = new FakeAttendanceRepository();

        IReadOnlyList<StaffTeacherOption> all = await Service(repo, new FakeTimetableReader(), new StubActorProvider(Writer), teachers)
            .GetTeacherOptionsAsync(null);
        IReadOnlyList<StaffTeacherOption> math = await Service(repo, new FakeTimetableReader(), new StubActorProvider(Writer), teachers)
            .GetTeacherOptionsAsync("رياضيات");

        // Dedup by id keeps one row per teacher; Arabic name order; soft-deleted hidden.
        Assert.Equal(["أحمد", "بقالي"], all.Select(o => o.Name));
        Assert.Equal([1, 2], all.Select(o => o.Id));
        Assert.Equal(["أحمد"], math.Select(o => o.Name));
    }

    [Fact]
    public async Task SubjectOptionsAreDistinctTeacherSubjects()
    {
        var teachers = new FakeTeacherRepository();
        teachers.Rows.Add(new Teacher { Id = 1, SchoolYear = "2025/2026", FullName = "أحمد", Subject = "رياضيات, فيزياء, رياضيات" });
        var repo = new FakeAttendanceRepository();

        IReadOnlyList<string> subjects = await Service(repo, new FakeTimetableReader(), new StubActorProvider(Writer), teachers)
            .GetSubjectOptionsAsync();

        Assert.Equal(2, subjects.Count);
        Assert.Contains("رياضيات", subjects);
        Assert.Contains("فيزياء", subjects);
    }

    [Fact]
    public async Task ScheduleAndSchedulableDatesDelegateToReaderAndResolver()
    {
        var reader = ReaderWith(
            Lesson(DayOfWeek.Monday, DayPeriod.Morning, "H1", "TC-1:G1"),
            Lesson(DayOfWeek.Monday, DayPeriod.Morning, "H2", "TC-1:G2"),
            Lesson(DayOfWeek.Monday, DayPeriod.Afternoon, "H1", "TC-2"));

        StaffAttendanceService service = Service(new FakeAttendanceRepository(), reader, new StubActorProvider(Writer));

        Assert.Equal(
            ["08:30-10:30", "14:30-15:30"],
            await service.GetScheduleAsync(7, "الحسني", Monday, AbsencePeriod.FullDay));
        Assert.Equal(
            ["TC-1"],
            await service.GetAffectedSectionsAsync(7, "الحسني", Monday, AbsencePeriod.Morning));
        Assert.Equal(
            new[] { Monday },
            await service.GetSchedulableDatesAsync(7, "الحسني", Monday, Sunday, AbsencePeriod.Morning));
        Assert.True(await service.HasTimetableDataAsync());
    }

    [Fact]
    public async Task QueryCallsBatchTimetableReaderOncePerPageWithDistinctPageTeachers()
    {
        var reader = new FakeTimetableReader();
        reader.LessonsByKey["id:7"] =
        [
            Lesson(DayOfWeek.Monday, DayPeriod.Morning, "H1", "TC-1:G1"),
            Lesson(DayOfWeek.Monday, DayPeriod.Morning, "H2", "TC-1:G2"),
            Lesson(DayOfWeek.Monday, DayPeriod.Afternoon, "H1", "TC-2"),
            Lesson(DayOfWeek.Tuesday, DayPeriod.Morning, "H1", "TC-3"),
        ];
        reader.LessonsByKey["id:8"] =
        [
            Lesson(DayOfWeek.Wednesday, DayPeriod.Afternoon, "H1", "1BAC-1"),
            Lesson(DayOfWeek.Wednesday, DayPeriod.Afternoon, "H2", "1BAC-2"),
        ];
        reader.LessonsByKey["id:9"] =
        [
            Lesson(DayOfWeek.Thursday, DayPeriod.Morning, "H1", "2BAC-1"),
        ];

        var repo = new FakeAttendanceRepository();
        // Page 1 (PageSize = 3) will contain newest 3 records: id=4 (Wed, T8), id=3 (Tue, T7), id=2 (Mon, T7 with spaces)
        // Page 2 will contain id=1 (prev Thu, T9) — should NOT be requested in batch for page 1.
        repo.Seed(new StaffAttendanceRecord
        {
            Id = 1, TeacherId = 9, TeacherName = "السالمي", AttendanceDate = new DateOnly(2025, 10, 2),
            Type = AttendanceType.Absence, AbsencePeriod = AbsencePeriod.Morning, SchoolYear = "2025/2026",
        });
        repo.Seed(new StaffAttendanceRecord
        {
            Id = 2, TeacherId = 7, TeacherName = "  الحسني  ", AttendanceDate = Monday,
            Type = AttendanceType.Absence, AbsencePeriod = AbsencePeriod.Morning, SchoolYear = "2025/2026",
        });
        repo.Seed(new StaffAttendanceRecord
        {
            Id = 3, TeacherId = 7, TeacherName = "الحسني", AttendanceDate = Tuesday(),
            Type = AttendanceType.Late, SchoolYear = "2025/2026",
        });
        repo.Seed(new StaffAttendanceRecord
        {
            Id = 4, TeacherId = 8, TeacherName = "بناني", AttendanceDate = Wednesday,
            Type = AttendanceType.Absence, AbsencePeriod = AbsencePeriod.Afternoon, SchoolYear = "2025/2026",
        });

        StaffAttendancePage page = await Service(repo, reader, new StubActorProvider(Writer)).QueryAsync(
            new StaffAttendanceEntryFilter("2025/2026", From: null, To: null, Type: null, Page: 1, PageSize: 3));

        Assert.Equal(4, page.Total);
        Assert.Equal(3, page.Rows.Count);
        Assert.Equal(1, reader.BatchCallCount);
        Assert.Equal(0, reader.SingleCallCount);
        Assert.Equal(
            [new StaffTeacherIdentity(8, "بناني"), new StaffTeacherIdentity(7, "الحسني")],
            reader.LastBatchTeachers);

        // Row 0: Teacher 8 Wednesday afternoon absence (distinct sections stay separate blocks)
        Assert.Equal(4, page.Rows[0].Record.Id);
        Assert.Equal(["1BAC-1", "1BAC-2"], page.Rows[0].AffectedSections);
        Assert.Equal(["14:30-15:30", "15:30-16:30"], page.Rows[0].ScheduleBlocks);

        // Row 1: Teacher 7 Tuesday late (full day)
        Assert.Equal(3, page.Rows[1].Record.Id);
        Assert.Equal(["TC-3"], page.Rows[1].AffectedSections);
        Assert.Equal(["08:30-09:30"], page.Rows[1].ScheduleBlocks);

        // Row 2: Teacher 7 Monday morning absence (name had extra whitespace, still matched normalized key)
        Assert.Equal(2, page.Rows[2].Record.Id);
        Assert.Equal(["TC-1"], page.Rows[2].AffectedSections);
        Assert.Equal(["08:30-10:30"], page.Rows[2].ScheduleBlocks);
    }

    [Fact]
    public async Task QueryPassesTeacherQueryThroughToRepositoryQueryPageAndSkipsBatchWhenEmpty()
    {
        var reader = ReaderWith(Lesson(DayOfWeek.Monday, DayPeriod.Morning, "H1", "TC-1"));
        var repo = new FakeAttendanceRepository();
        repo.Seed(new StaffAttendanceRecord
        {
            Id = 1, TeacherId = 7, TeacherName = "الحسني", AttendanceDate = Monday,
            Type = AttendanceType.Absence, AbsencePeriod = AbsencePeriod.Morning, SchoolYear = "2025/2026",
        });
        repo.Seed(new StaffAttendanceRecord
        {
            Id = 2, TeacherId = 8, TeacherName = "بناني", AttendanceDate = Tuesday(),
            Type = AttendanceType.Absence, AbsencePeriod = AbsencePeriod.Morning, SchoolYear = "2025/2026",
        });

        StaffAttendanceService service = Service(repo, reader, new StubActorProvider(Writer));

        StaffAttendancePage filtered = await service.QueryAsync(
            new StaffAttendanceEntryFilter("2025/2026", null, null, null, Page: 1, PageSize: 20, TeacherQuery: "الحسني"));

        Assert.Equal(1, repo.QueryPageCallCount);
        Assert.Equal("الحسني", repo.LastQueryPageFilter?.TeacherQuery);
        Assert.Equal(1, filtered.Total);
        StaffAttendanceRow match = Assert.Single(filtered.Rows);
        Assert.Equal(1, match.Record.Id);
        Assert.Equal(["TC-1"], match.AffectedSections);
        Assert.Equal(1, reader.BatchCallCount);

        StaffAttendancePage empty = await service.QueryAsync(
            new StaffAttendanceEntryFilter("2025/2026", null, null, null, Page: 1, PageSize: 20, TeacherQuery: "غير موجود"));

        Assert.Equal(0, empty.Total);
        Assert.Empty(empty.Rows);
        Assert.Equal(1, reader.BatchCallCount); // Not called again for empty page
    }

    [Fact]
    public void StaffAttendanceReasonsMatchesServiceForwardingAliases()
    {
        Assert.Same(StaffAttendanceReasons.Options, StaffAttendanceService.ReasonOptions);
        Assert.Equal(StaffAttendanceReasons.MedicalValue, StaffAttendanceService.MedicalReasonValue);
        Assert.Equal(StaffAttendanceReasons.MedicalCertificateLabel, StaffAttendanceService.MedicalCertificateReason);
        Assert.Equal(["رخصة", "تكوين", "لقاء تربوي", "إضراب", "بدون", "أخرى"], StaffAttendanceReasons.Options);
    }

    [Fact]
    public async Task DefaultTimetableBatchMethodAndNullReaderReturnNormalizedKeys()
    {
        IStaffTimetableReader minimalReader = new SingleOnlyTimetableReader(
            [Lesson(DayOfWeek.Monday, DayPeriod.Morning, "H1", "TC-1")]);

        IReadOnlyDictionary<StaffTeacherIdentity, IReadOnlyList<StaffLesson>> batch =
            await minimalReader.GetTeachersLessonsBatchAsync(
                [new StaffTeacherIdentity(7, "  الحسني  "), new StaffTeacherIdentity(7, "الحسني")],
                "2025/2026",
                "collegial");

        Assert.Single(batch);
        Assert.True(batch.TryGetValue(new StaffTeacherIdentity(7, "الحسني"), out IReadOnlyList<StaffLesson>? lessons));
        Assert.Single(lessons!);
        Assert.Equal(1, ((SingleOnlyTimetableReader)minimalReader).Calls);

        IReadOnlyDictionary<StaffTeacherIdentity, IReadOnlyList<StaffLesson>> nullBatch =
            await NullStaffTimetableReader.Instance.GetTeachersLessonsBatchAsync(
                [new StaffTeacherIdentity(7, "  الحسني  ")],
                "2025/2026",
                "collegial");
        Assert.Single(nullBatch);
        Assert.Empty(nullBatch[new StaffTeacherIdentity(7, "الحسني")]);
    }

    private sealed class SingleOnlyTimetableReader(IReadOnlyList<StaffLesson> lessons) : IStaffTimetableReader
    {
        public int Calls { get; private set; }

        public Task<bool> HasTimetableDataAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(true);

        public Task<IReadOnlyList<StaffLesson>> GetTeacherLessonsAsync(
            int? teacherId, string teacherName, string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(lessons);
        }
    }
}
