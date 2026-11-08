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
        public ActorContext Current { get; } = new(1, CycleCodes.Collegial, new HashSet<string> { Roles.Principal });
    }

    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 4, 15, 12, 0, 0, TimeSpan.Zero);
    }

    private sealed class SchoolYear : ISchoolYearProvider
    {
        public Task<string?> GetActiveAsync(CancellationToken ct = default) => Task.FromResult<string?>(Year);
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

