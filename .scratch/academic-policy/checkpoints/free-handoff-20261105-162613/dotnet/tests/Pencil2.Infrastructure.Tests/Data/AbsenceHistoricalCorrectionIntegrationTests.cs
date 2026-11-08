using Microsoft.EntityFrameworkCore;
using System.Text.Json;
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

public sealed class AbsenceHistoricalCorrectionIntegrationTests
{
    private const string Year = "2025/2026";
    private const string Cycle = "qualifiant";
    private static readonly DateOnly Date = new(2026, 6, 15);

    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 11, 5, 12, 0, 0, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class Session : ICorrectionSession
    {
        public ActorContext Current { get; set; } = new(7, Cycle, new HashSet<string> { Roles.Principal });
        public CorrectionSessionStamp CorrectionStamp { get; set; } = new(1, 1, Year);
    }

    [Fact]
    public async Task JustificationAndSlotsMovePreservesImportedRemainderAndSessionStatus()
    {
        await using Database db = await Database.CreateAsync(withDay: true, monthlyHours: 10);
        AbsenceService service = db.CreateService();
        AbsenceCorrectionSnapshot source = Assert.IsType<AbsenceCorrectionSnapshot>(
            await service.GetHistoricalCorrectionSnapshotAsync(db.StudentId, Year, Date));
        int initialAuditCount;
        await using (Pencil2DbContext baseline = db.Factory.CreateDbContext())
        {
            initialAuditCount = await baseline.AuditLog.CountAsync();
        }
        var proposal = new AbsenceDayCorrectionProposal(false, "9-10", 1, AbsenceType.Justified, "وثيقة مرفقة");
        await db.CorrectAsync(service, AbsenceCorrection.CreateRequest(source, proposal));

        await using Pencil2DbContext check = db.Factory.CreateDbContext();
        AbsenceDay storedDay = await check.AbsenceDays.SingleAsync(row => row.StudentCode == "S1");
        Assert.Equal(source.Day!.Id, storedDay.Id);
        Assert.Equal("certificate", storedDay.Source);
        Assert.Equal(source.Day.CreatedAt, storedDay.CreatedAt);
        Assert.Equal("9-10", storedDay.Slots);
        Assert.Equal(1, storedDay.Hours);
        Assert.Equal(AbsenceType.Justified, storedDay.AbsenceType);

        List<Absence> monthRows = await check.Absences.Where(row => row.StudentCode == "S1").ToListAsync();
        Assert.Equal(8, Assert.Single(monthRows, row => row.AbsenceType == AbsenceType.Unjustified).Hours);
        Assert.Equal(1, Assert.Single(monthRows, row => row.AbsenceType == AbsenceType.Justified).Hours);
        Assert.Single(await check.ClassSessionStatuses.ToListAsync());
        Assert.Equal(initialAuditCount + 1, await check.AuditLog.CountAsync());
        AuditLogEntry audit = await check.AuditLog.OrderByDescending(row => row.Id).FirstAsync();
        Assert.Equal("absence-day.correct", JsonDocument.Parse(audit.BeforeJson!).RootElement.GetProperty("operation").GetString());
        Assert.DoesNotContain("وثيقة مرفقة", audit.BeforeJson + audit.AfterJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MissedDayCanBeAddedThenClearedWithoutLosingMonthlyImportRemainder()
    {
        await using Database db = await Database.CreateAsync(withDay: false, monthlyHours: 7);
        AbsenceService service = db.CreateService();
        int initialAuditCount;
        await using (Pencil2DbContext baseline = db.Factory.CreateDbContext())
        {
            initialAuditCount = await baseline.AuditLog.CountAsync();
        }
        AbsenceCorrectionSnapshot empty = Assert.IsType<AbsenceCorrectionSnapshot>(
            await service.GetHistoricalCorrectionSnapshotAsync(db.StudentId, Year, Date));
        await db.CorrectAsync(service, AbsenceCorrection.CreateRequest(empty,
            new AbsenceDayCorrectionProposal(false, "8-9", 1, AbsenceType.Unjustified, null)));

        AbsenceCorrectionSnapshot added = Assert.IsType<AbsenceCorrectionSnapshot>(
            await service.GetHistoricalCorrectionSnapshotAsync(db.StudentId, Year, Date));
        Assert.NotNull(added.Day);
        await db.CorrectAsync(service, AbsenceCorrection.CreateRequest(added, null));

        await using Pencil2DbContext check = db.Factory.CreateDbContext();
        AbsenceDay row = await check.AbsenceDays.IgnoreQueryFilters().SingleAsync();
        Assert.NotNull(row.DeletedAt);
        Assert.Equal(7, (await check.Absences.SingleAsync()).Hours);
        Assert.Equal(initialAuditCount + 2, await check.AuditLog.CountAsync());
    }

    [Fact]
    public async Task MonthlyChangeAfterSnapshotRefusesCorrectionAndDoesNotWriteItsAudit()
    {
        await using Database db = await Database.CreateAsync(withDay: true, monthlyHours: 10);
        AbsenceService service = db.CreateService();
        AbsenceCorrectionSnapshot stale = Assert.IsType<AbsenceCorrectionSnapshot>(
            await service.GetHistoricalCorrectionSnapshotAsync(db.StudentId, Year, Date));
        await db.ChangeMonthlyOutsideGuardAsync(11);
        int beforeAuditCount;
        await using (Pencil2DbContext check = db.Factory.CreateDbContext())
        {
            beforeAuditCount = await check.AuditLog.CountAsync();
        }

        AbsenceCorrectionRequest request = AbsenceCorrection.CreateRequest(stale,
            new AbsenceDayCorrectionProposal(true, string.Empty, 0, AbsenceType.Justified, null));
        await Assert.ThrowsAsync<BusinessRuleException>(() => db.CorrectAsync(service, request));

        await using Pencil2DbContext final = db.Factory.CreateDbContext();
        Assert.Equal(11, (await final.Absences.SingleAsync()).Hours);
        Assert.Equal(10, (await final.AbsenceDays.SingleAsync()).Hours);
        Assert.Equal(beforeAuditCount, await final.AuditLog.CountAsync());
    }

    private sealed class Database : IAsyncDisposable
    {
        private readonly string path;
        private readonly Clock clock = new();
        private readonly AmbientDbScope scope;
        private readonly EfUnitOfWork unit;
        private readonly Session session = new();
        public Pencil2DbContextFactory Factory { get; }
        public long StudentId { get; private set; }

        private Database(string path)
        {
            this.path = path;
            Factory = new Pencil2DbContextFactory(path, () => null, false, clock,
                snapshotAccessor: () => Pencil2.Application.Calendar.PermissiveSchoolYearCalendarSnapshot.Instance);
            scope = new AmbientDbScope(Factory);
            unit = new EfUnitOfWork(scope);
        }

        public static async Task<Database> CreateAsync(bool withDay, double monthlyHours)
        {
            string path = Path.Combine(Path.GetTempPath(), "pencil2-absence-correction-" + Guid.NewGuid().ToString("N") + ".db");
            Clock clock = new();
            var seedFactory = new Pencil2DbContextFactory(path, () => null, false, clock);
            await using (Pencil2DbContext seed = seedFactory.CreateDbContext())
            {
                await seed.Database.MigrateAsync();
                seed.Cycles.Add(new Cycle { Code = Cycle, LabelAr = Cycle });
                seed.EducationLevels.Add(new EducationLevel { LevelCode = "L1", CycleCode = Cycle, LabelAr = "L1" });
                seed.Sections.Add(new Section
                {
                    SectionCode = "S1", RawName = "S1", NormalizedName = "s1", CycleCode = Cycle,
                    LevelCode = "L1", SchoolYear = Year,
                });
                Student student = new()
                {
                    Code = "S1", FullName = "تلميذ تجريبي", Section = "S1", Level = "L1",
                    SchoolName = "اختبار", SchoolYear = Year, CycleCode = Cycle,
                };
                seed.Students.Add(student);
                await seed.SaveChangesAsync();
                if (withDay)
                {
                    seed.AbsenceDays.Add(new AbsenceDay
                    {
                        StudentId = student.Id, StudentCode = "S1", AbsenceDate = Date,
                        IsFullDay = false, Slots = "8-9,9-10", Hours = 2,
                        AbsenceType = AbsenceType.Unjustified, Source = "certificate",
                        Reason = "سبب مسجل", SchoolYear = Year, CycleCode = Cycle,
                        CreatedAt = new DateTime(2026, 6, 15, 8, 0, 0, DateTimeKind.Utc),
                    });
                }
                seed.Absences.Add(new Absence
                {
                    StudentCode = "S1", Month = "2026-06", AbsenceType = AbsenceType.Unjustified,
                    Hours = monthlyHours, SchoolYear = Year, CycleCode = Cycle,
                });
                seed.ClassSessionStatuses.Add(new ClassSessionStatus
                {
                    Section = "S1", SessionDate = Date, Slot = "10-11", Status = "not_held",
                    SchoolYear = Year, CycleCode = Cycle,
                });
                await seed.SaveChangesAsync();
                return new Database(path) { StudentId = student.Id };
            }
        }

        public AbsenceService CreateService()
        {
            var resolver = new EfAbsenceStudentResolver(Factory, scope);
            var repository = new EfAbsenceRepository(Factory, scope);
            var guard = new AcademicWriteGuard(session,
                Pencil2.Application.Calendar.PermissiveSchoolYearCalendarSnapshot.Instance, clock);
            var store = new EfAbsenceCorrectionStore(scope, unit);
            return new AbsenceService(repository, resolver, unit, session, clock,
                new ConfiguredHolidayProvider(), guard, store);
        }

        public async Task CorrectAsync(AbsenceService service, AbsenceCorrectionRequest request)
        {
            using PendingCorrection pending = new CorrectionExecution(session, clock)
                .Prepare(AbsenceCorrection.For(request));
            using ConfirmedCorrection confirmed = pending.Confirm("تصحيح حسب وثيقة المدرسة");
            await confirmed.ExecuteAsync(token => service.CorrectHistoricalDayAsync(
                request with { Reason = confirmed.Reason }, token));
        }

        public async Task ChangeMonthlyOutsideGuardAsync(double hours)
        {
            var unguarded = new Pencil2DbContextFactory(path, () => null, false, clock);
            await using Pencil2DbContext context = unguarded.CreateDbContext();
            Absence row = await context.Absences.SingleAsync();
            row.Hours = hours;
            await context.SaveChangesAsync();
        }

        public ValueTask DisposeAsync()
        {
            TestDb.ClearPool(path);
            foreach (string suffix in new[] { string.Empty, "-wal", "-shm", "-journal" })
            {
                string file = path + suffix;
                if (File.Exists(file)) File.Delete(file);
            }
            return ValueTask.CompletedTask;
        }
    }
}
