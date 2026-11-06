using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Common;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Audit;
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

    private sealed class CurrentUser : ICurrentUser
    {
        public long? UserId => 7;
        public string? UserName => "tester";
    }

    [Fact]
    public async Task JustificationAndSlotsMovePreservesImportedRemainderAndSessionStatus()
    {
        await using Database db = await Database.CreateAsync(withDay: true, monthlyHours: 10);
        AbsenceService service = db.CreateService();
        AbsenceCorrectionSnapshot source = Assert.IsType<AbsenceCorrectionSnapshot>(
            await service.GetHistoricalCorrectionSnapshotAsync(db.StudentId, Year, Date));
        int initialAuditCount = await db.GetAuditCountAsync();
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
        using JsonDocument before = JsonDocument.Parse(audit.BeforeJson!);
        using JsonDocument after = JsonDocument.Parse(audit.AfterJson!);
        Assert.Equal("absence-day.correct", before.RootElement.GetProperty("operation").GetString());
        Assert.False(before.RootElement.GetProperty("reasonChanged").GetBoolean());
        Assert.True(after.RootElement.GetProperty("reasonChanged").GetBoolean());
        Assert.Equal("9-10", after.RootElement.GetProperty("day").GetProperty("Slots").GetString());
        Assert.Equal(1, after.RootElement.GetProperty("day").GetProperty("Hours").GetDouble());
        Assert.Equal(8, Assert.Single(after.RootElement.GetProperty("monthly").EnumerateArray(),
            row => row.GetProperty("Type").GetInt32() == (int)AbsenceType.Unjustified)
            .GetProperty("Hours").GetDouble());
        Assert.DoesNotContain("وثيقة مرفقة", audit.BeforeJson + audit.AfterJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MissedDayCanBeAddedThenClearedWithoutLosingMonthlyImportRemainder()
    {
        await using Database db = await Database.CreateAsync(withDay: false, monthlyHours: 7);
        AbsenceService service = db.CreateService();
        int initialAuditCount = await db.GetAuditCountAsync();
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
    public async Task MissingAggregateKeepsOtherLiveDaysAndCreatesTheMonthTotal()
    {
        await using Database db = await Database.CreateAsync(
            withDay: true, monthlyHours: null, withOtherDay: true, otherDayHours: 3);
        AbsenceService service = db.CreateService();
        AbsenceCorrectionSnapshot source = Assert.IsType<AbsenceCorrectionSnapshot>(
            await service.GetHistoricalCorrectionSnapshotAsync(db.StudentId, Year, Date));
        Assert.Equal(5, source.MonthDayRows.Where(row => row.DeletedAt is null).Sum(row => row.Hours));
        int initialAuditCount = await db.GetAuditCountAsync();

        await db.CorrectAsync(service, AbsenceCorrection.CreateRequest(source,
            new AbsenceDayCorrectionProposal(false, "8-9", 1, AbsenceType.Unjustified, null)));

        await using Pencil2DbContext check = db.Factory.CreateDbContext();
        AbsenceDay selected = await check.AbsenceDays.SingleAsync(row => row.AbsenceDate == Date);
        AbsenceDay other = await check.AbsenceDays.SingleAsync(row => row.AbsenceDate == Date.AddDays(-1));
        Assert.Equal(1, selected.Hours);
        Assert.Equal(3, other.Hours);
        Absence monthly = await check.Absences.SingleAsync();
        Assert.Equal(4, monthly.Hours);
        Assert.Equal(0, monthly.Days);
        Assert.Equal("6", monthly.Month);
        Assert.Equal(AbsenceType.Unjustified, monthly.AbsenceType);
        Assert.Equal(initialAuditCount + 1, await check.AuditLog.CountAsync());
    }

    [Fact]
    public async Task ContributingDayChangedAfterPreviewRefusesCorrection()
    {
        await using Database db = await Database.CreateAsync(
            withDay: true, monthlyHours: null, withOtherDay: true, otherDayHours: 3);
        AbsenceService service = db.CreateService();
        AbsenceCorrectionSnapshot stale = Assert.IsType<AbsenceCorrectionSnapshot>(
            await service.GetHistoricalCorrectionSnapshotAsync(db.StudentId, Year, Date));
        await db.ChangeOtherDayHoursOutsideGuardAsync(5);
        int initialAuditCount = await db.GetAuditCountAsync();

        AbsenceCorrectionRequest request = AbsenceCorrection.CreateRequest(stale,
            new AbsenceDayCorrectionProposal(false, "8-9", 1, AbsenceType.Unjustified, null));
        await Assert.ThrowsAsync<BusinessRuleException>(() => db.CorrectAsync(service, request));

        await using Pencil2DbContext check = db.Factory.CreateDbContext();
        Assert.Equal(2, (await check.AbsenceDays.SingleAsync(row => row.AbsenceDate == Date)).Hours);
        Assert.Equal(5, (await check.AbsenceDays.SingleAsync(row => row.AbsenceDate == Date.AddDays(-1))).Hours);
        Assert.Empty(await check.Absences.ToListAsync());
        Assert.Equal(initialAuditCount, await check.AuditLog.CountAsync());
    }

    [Fact]
    public async Task ForgedOriginalValuesAreRefusedBeforeAnyWrite()
    {
        await using Database db = await Database.CreateAsync(withDay: true, monthlyHours: 10);
        AbsenceService service = db.CreateService();
        AbsenceCorrectionSnapshot source = Assert.IsType<AbsenceCorrectionSnapshot>(
            await service.GetHistoricalCorrectionSnapshotAsync(db.StudentId, Year, Date));
        int initialAuditCount = await db.GetAuditCountAsync();

        await Assert.ThrowsAsync<BusinessRuleException>(() => db.CorrectWithArrangementAsync(
            service,
            AbsenceCorrection.CreateRequest(source,
                new AbsenceDayCorrectionProposal(true, string.Empty, 0, AbsenceType.Justified, null)),
            async context =>
            {
                // Matching forged current/original values leave no pending write for the
                // earlier gate to reject. Only the independent persisted read proves the forgery.
                context.ChangeTracker.AutoDetectChangesEnabled = false;
                AbsenceDay real;
                await using (Pencil2DbContext reader = db.Factory.CreateDbContext())
                {
                    real = await reader.AbsenceDays.AsNoTracking().SingleAsync(row => row.AbsenceDate == Date);
                }
                AbsenceDay forged = new()
                {
                    Id = real.Id,
                    StudentId = real.StudentId,
                    StudentCode = real.StudentCode,
                    AbsenceDate = real.AbsenceDate,
                    IsFullDay = real.IsFullDay,
                    Slots = real.Slots,
                    Hours = 99d,
                    AbsenceType = real.AbsenceType,
                    Reason = real.Reason,
                    Source = real.Source,
                    SchoolYear = real.SchoolYear,
                    CycleCode = real.CycleCode,
                    DeletedAt = real.DeletedAt,
                    CreatedAt = real.CreatedAt,
                };
                context.Attach(forged);
                context.Entry(forged).Property(nameof(AbsenceDay.Hours)).OriginalValue = 99d;
                Assert.Equal(EntityState.Unchanged, context.Entry(forged).State);
            }));

        await using Pencil2DbContext check = db.Factory.CreateDbContext();
        Assert.Equal(2, (await check.AbsenceDays.SingleAsync()).Hours);
        Assert.Equal(10, (await check.Absences.SingleAsync()).Hours);
        Assert.Equal(initialAuditCount, await check.AuditLog.CountAsync());
    }

    [Fact]
    public async Task UnplannedPendingWriteIsRefusedAndOuterWorkSurvivesRollback()
    {
        await using Database db = await Database.CreateAsync(withDay: true, monthlyHours: 10);
        AbsenceService service = db.CreateService();
        AbsenceCorrectionSnapshot source = Assert.IsType<AbsenceCorrectionSnapshot>(
            await service.GetHistoricalCorrectionSnapshotAsync(db.StudentId, Year, Date));
        int initialAuditCount = await db.GetAuditCountAsync();

        bool refused = await db.CorrectionRefusedPreservesOuterWorkAsync(service,
            AbsenceCorrection.CreateRequest(source,
                new AbsenceDayCorrectionProposal(true, string.Empty, 0, AbsenceType.Justified, null)));

        Assert.True(refused);
        await using Pencil2DbContext check = db.Factory.CreateDbContext();
        AbsenceDay day = await check.AbsenceDays.SingleAsync();
        Assert.Equal(2, day.Hours);
        Assert.Equal("سبب مسجل", day.Reason);
        Assert.Equal(10, (await check.Absences.SingleAsync()).Hours);
        Assert.Equal(initialAuditCount, await check.AuditLog.CountAsync());
    }

    [Fact]
    public async Task UnplannedAuditInsertIsRefusedWithoutPersistingAnyCorrection()
    {
        await using Database db = await Database.CreateAsync(withDay: true, monthlyHours: 10);
        AbsenceService service = db.CreateService();
        AbsenceCorrectionSnapshot source = Assert.IsType<AbsenceCorrectionSnapshot>(
            await service.GetHistoricalCorrectionSnapshotAsync(db.StudentId, Year, Date));
        int initialAuditCount = await db.GetAuditCountAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() => db.CorrectWithArrangementAsync(
            service,
            AbsenceCorrection.CreateRequest(source,
                new AbsenceDayCorrectionProposal(true, string.Empty, 0, AbsenceType.Justified, null)),
            context =>
            {
                context.AuditLog.Add(new AuditLogEntry
                {
                    UtcAt = new DateTime(2026, 6, 15, 9, 0, 0, DateTimeKind.Utc),
                    EntityType = "AbsenceDay",
                    EntityId = "extra",
                    CycleCode = Cycle,
                });
                return Task.CompletedTask;
            }));

        await using Pencil2DbContext check = db.Factory.CreateDbContext();
        Assert.Equal(2, (await check.AbsenceDays.SingleAsync()).Hours);
        Assert.Equal(10, (await check.Absences.SingleAsync()).Hours);
        Assert.Equal(initialAuditCount, await check.AuditLog.CountAsync());
    }

    [Fact]
    public async Task AuditInsertFailureRollsBackDailyAndMonthlyEffects()
    {
        await using Database db = await Database.CreateAsync(withDay: true, monthlyHours: 10);
        AbsenceService service = db.CreateService();
        AbsenceCorrectionSnapshot source = Assert.IsType<AbsenceCorrectionSnapshot>(
            await service.GetHistoricalCorrectionSnapshotAsync(db.StudentId, Year, Date));
        int initialAuditCount = await db.GetAuditCountAsync();
        await db.CreateTriggerAsync(
            "CREATE TRIGGER absence_audit_abort BEFORE INSERT ON audit_log BEGIN SELECT RAISE(ABORT, 'audit unavailable'); END;");

        await Assert.ThrowsAsync<DbUpdateException>(() => db.CorrectAsync(service,
            AbsenceCorrection.CreateRequest(source,
                new AbsenceDayCorrectionProposal(true, string.Empty, 0, AbsenceType.Justified, null))));

        await using Pencil2DbContext check = db.Factory.CreateDbContext();
        AbsenceDay day = await check.AbsenceDays.SingleAsync();
        Assert.Equal(2, day.Hours);
        Assert.Equal(AbsenceType.Unjustified, day.AbsenceType);
        Assert.Equal(10, (await check.Absences.SingleAsync()).Hours);
        Assert.Equal(initialAuditCount, await check.AuditLog.CountAsync());
    }

    [Fact]
    public async Task TamperedAuditEvidenceRollsBackTheCorrection()
    {
        await using Database db = await Database.CreateAsync(withDay: true, monthlyHours: 10);
        AbsenceService service = db.CreateService();
        AbsenceCorrectionSnapshot source = Assert.IsType<AbsenceCorrectionSnapshot>(
            await service.GetHistoricalCorrectionSnapshotAsync(db.StudentId, Year, Date));
        int initialAuditCount = await db.GetAuditCountAsync();
        await db.CreateTriggerAsync(
            "CREATE TRIGGER absence_audit_tamper AFTER INSERT ON audit_log "
            + "WHEN NEW.entity_type = 'AbsenceDay' BEGIN "
            + "UPDATE audit_log SET reason = 'tampered' WHERE id = NEW.id; END;");

        await Assert.ThrowsAsync<InvalidOperationException>(() => db.CorrectAsync(service,
            AbsenceCorrection.CreateRequest(source,
                new AbsenceDayCorrectionProposal(true, string.Empty, 0, AbsenceType.Justified, null))));

        await using Pencil2DbContext check = db.Factory.CreateDbContext();
        AbsenceDay day = await check.AbsenceDays.SingleAsync();
        Assert.Equal(2, day.Hours);
        Assert.Equal(AbsenceType.Unjustified, day.AbsenceType);
        Assert.Equal(10, (await check.Absences.SingleAsync()).Hours);
        Assert.Equal(initialAuditCount, await check.AuditLog.CountAsync());
    }

    [Fact]
    public async Task MissingAuditEvidenceRollsBackDailyAndMonthlyEffects()
    {
        await using Database db = await Database.CreateAsync(withDay: true, monthlyHours: 10);
        AbsenceService service = db.CreateService();
        AbsenceCorrectionSnapshot source = Assert.IsType<AbsenceCorrectionSnapshot>(
            await service.GetHistoricalCorrectionSnapshotAsync(db.StudentId, Year, Date));
        int initialAuditCount = await db.GetAuditCountAsync();
        await db.CreateTriggerAsync(
            "CREATE TRIGGER absence_audit_missing AFTER INSERT ON audit_log "
            + "WHEN NEW.entity_type = 'AbsenceDay' BEGIN "
            + "DELETE FROM audit_log WHERE id = NEW.id; END;");

        await Assert.ThrowsAsync<InvalidOperationException>(() => db.CorrectAsync(service,
            AbsenceCorrection.CreateRequest(source,
                new AbsenceDayCorrectionProposal(true, string.Empty, 0, AbsenceType.Justified, null))));

        await using Pencil2DbContext check = db.Factory.CreateDbContext();
        AbsenceDay day = await check.AbsenceDays.SingleAsync();
        Assert.Equal(2, day.Hours);
        Assert.Equal(AbsenceType.Unjustified, day.AbsenceType);
        Assert.Equal(10, (await check.Absences.SingleAsync()).Hours);
        Assert.Equal(initialAuditCount, await check.AuditLog.CountAsync());
    }

    [Fact]
    public async Task SessionChangeAfterTheCorrectionCallFailsTheOuterCommitAndRollsBack()
    {
        await using Database db = await Database.CreateAsync(withDay: true, monthlyHours: 10);
        AbsenceService service = db.CreateService();
        AbsenceCorrectionSnapshot source = Assert.IsType<AbsenceCorrectionSnapshot>(
            await service.GetHistoricalCorrectionSnapshotAsync(db.StudentId, Year, Date));
        int initialAuditCount = await db.GetAuditCountAsync();
        AbsenceCorrectionRequest request = AbsenceCorrection.CreateRequest(source,
            new AbsenceDayCorrectionProposal(true, string.Empty, 0, AbsenceType.Justified, null));

        bool refused = await db.SessionChangeAfterCorrectionIsRefusedAtOuterCommitAsync(service, request);

        Assert.True(refused);
        await using Pencil2DbContext check = db.Factory.CreateDbContext();
        AbsenceDay day = await check.AbsenceDays.SingleAsync();
        Assert.Equal(2, day.Hours);
        Assert.Equal(AbsenceType.Unjustified, day.AbsenceType);
        Assert.Equal(10, (await check.Absences.SingleAsync()).Hours);
        Assert.Equal(initialAuditCount, await check.AuditLog.CountAsync());
    }

    [Fact]
    public async Task ReasonOnlyEditChangesAuditEvidenceWithoutMonthlyDelta()
    {
        await using Database db = await Database.CreateAsync(withDay: true, monthlyHours: 10);
        AbsenceService service = db.CreateService();
        AbsenceCorrectionSnapshot source = Assert.IsType<AbsenceCorrectionSnapshot>(
            await service.GetHistoricalCorrectionSnapshotAsync(db.StudentId, Year, Date));
        int initialAuditCount = await db.GetAuditCountAsync();

        await db.CorrectAsync(service, AbsenceCorrection.CreateRequest(source,
            new AbsenceDayCorrectionProposal(false, "8-9,9-10", 2, AbsenceType.Unjustified, "سبب جديد")));

        await using Pencil2DbContext check = db.Factory.CreateDbContext();
        AbsenceDay day = await check.AbsenceDays.SingleAsync();
        Assert.Equal("سبب جديد", day.Reason);
        Assert.Equal(10, (await check.Absences.SingleAsync()).Hours);
        Assert.Equal(initialAuditCount + 1, await check.AuditLog.CountAsync());
        AuditLogEntry audit = await check.AuditLog.OrderByDescending(row => row.Id).FirstAsync();
        using JsonDocument before = JsonDocument.Parse(audit.BeforeJson!);
        using JsonDocument after = JsonDocument.Parse(audit.AfterJson!);
        Assert.False(before.RootElement.GetProperty("reasonChanged").GetBoolean());
        Assert.True(after.RootElement.GetProperty("reasonChanged").GetBoolean());
        Assert.Empty(before.RootElement.GetProperty("monthly").EnumerateArray());
        Assert.Equal(2, after.RootElement.GetProperty("day").GetProperty("Hours").GetDouble());
        Assert.DoesNotContain("سبب جديد", audit.BeforeJson + audit.AfterJson, StringComparison.Ordinal);
        Assert.DoesNotContain("سبب مسجل", audit.BeforeJson + audit.AfterJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExistingAggregatesOfBothTypesKeepTheirOtherRemainders()
    {
        await using Database db = await Database.CreateAsync(
            withDay: true, monthlyHours: 10, justifiedMonthlyHours: 3);
        AbsenceService service = db.CreateService();
        AbsenceCorrectionSnapshot source = Assert.IsType<AbsenceCorrectionSnapshot>(
            await service.GetHistoricalCorrectionSnapshotAsync(db.StudentId, Year, Date));

        await db.CorrectAsync(service, AbsenceCorrection.CreateRequest(source,
            new AbsenceDayCorrectionProposal(false, "8-9", 1, AbsenceType.Justified, null)));

        await using Pencil2DbContext check = db.Factory.CreateDbContext();
        List<Absence> rows = await check.Absences.ToListAsync();
        Assert.Equal(2, rows.Count);
        Assert.Equal(8, Assert.Single(rows, row => row.AbsenceType == AbsenceType.Unjustified).Hours);
        Assert.Equal(4, Assert.Single(rows, row => row.AbsenceType == AbsenceType.Justified).Hours);
        Assert.Equal(AbsenceType.Justified,
            (await check.AbsenceDays.SingleAsync()).AbsenceType);
    }

    [Fact]
    public async Task DuplicateActiveMonthlyRowsOfTheSameTypeAreRefused()
    {
        await using Database db = await Database.CreateAsync(withDay: true, monthlyHours: 10);
        AbsenceService service = db.CreateService();
        AbsenceCorrectionSnapshot stale = Assert.IsType<AbsenceCorrectionSnapshot>(
            await service.GetHistoricalCorrectionSnapshotAsync(db.StudentId, Year, Date));
        await db.AddExtraMonthlyOutsideGuardAsync(10);
        int initialAuditCount = await db.GetAuditCountAsync();

        await Assert.ThrowsAsync<BusinessRuleException>(() => db.CorrectAsync(service,
            AbsenceCorrection.CreateRequest(stale,
                new AbsenceDayCorrectionProposal(true, string.Empty, 0, AbsenceType.Justified, null))));

        await using Pencil2DbContext check = db.Factory.CreateDbContext();
        Assert.Equal(2, (await check.AbsenceDays.SingleAsync()).Hours);
        Assert.Equal(2, await check.Absences.CountAsync());
        Assert.Equal(initialAuditCount, await check.AuditLog.CountAsync());
    }

    [Fact]
    public async Task MissingConfirmationStaleStampAndNoPlanAreRefusedWithoutWrites()
    {
        await using Database db = await Database.CreateAsync(withDay: true, monthlyHours: 10);
        AbsenceService service = db.CreateService();
        AbsenceCorrectionSnapshot source = Assert.IsType<AbsenceCorrectionSnapshot>(
            await service.GetHistoricalCorrectionSnapshotAsync(db.StudentId, Year, Date));
        int initialAuditCount = await db.GetAuditCountAsync();
        AbsenceCorrectionRequest request = AbsenceCorrection.CreateRequest(source,
            new AbsenceDayCorrectionProposal(true, string.Empty, 0, AbsenceType.Justified, null));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CorrectHistoricalDayAsync(request with { Reason = "سبب كافٍ" }));

        using PendingCorrection pending = db.CreateCorrectionExecution()
            .Prepare(AbsenceCorrection.For(request));
        using ConfirmedCorrection confirmed = pending.Confirm("سبب موثق");
        db.SetSessionStamp(new CorrectionSessionStamp(1, 2, Year));
        await Assert.ThrowsAsync<InvalidOperationException>(() => confirmed.ExecuteAsync(
            token => service.CorrectHistoricalDayAsync(request with { Reason = confirmed.Reason }, token)));

        EfAbsenceCorrectionStore store = db.CreateCorrectionStore();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            store.CorrectAsync(request with { Reason = "سبب كافٍ" }));

        await using Pencil2DbContext check = db.Factory.CreateDbContext();
        Assert.Equal(2, (await check.AbsenceDays.SingleAsync()).Hours);
        Assert.Equal(10, (await check.Absences.SingleAsync()).Hours);
        Assert.Equal(initialAuditCount, await check.AuditLog.CountAsync());
    }

    [Fact]
    public async Task HistoricalYearCycleDateSectionAndStudentChecksAreEnforced()
    {
        await using Database db = await Database.CreateAsync(withDay: true, monthlyHours: 10);
        AbsenceService service = db.CreateService();
        AbsenceCorrectionSnapshot snapshot = Assert.IsType<AbsenceCorrectionSnapshot>(
            await service.GetHistoricalCorrectionSnapshotAsync(db.StudentId, Year, Date));
        Assert.Equal(Year, snapshot.SchoolYear);
        Assert.Equal(Cycle, snapshot.CycleCode);
        Assert.Equal(Date, snapshot.AbsenceDate);
        Assert.True(Date < new DateOnly(2027, 7, 31));

        AbsenceCorrectionRequest source = AbsenceCorrection.CreateRequest(snapshot,
            new AbsenceDayCorrectionProposal(true, string.Empty, 0, AbsenceType.Justified, null));

        await Assert.ThrowsAsync<ArgumentException>(() => db.CorrectAsync(service,
            source with { AbsenceDate = new DateOnly(2027, 7, 31) }));
        await Assert.ThrowsAsync<BusinessRuleException>(() => db.CorrectAsync(service,
            source with { AbsenceDate = Date.AddDays(1) }));
        await Assert.ThrowsAsync<BusinessRuleException>(() => db.CorrectAsync(service,
            source with { Section = "S2" }));
        await Assert.ThrowsAsync<BusinessRuleException>(() => db.CorrectAsync(service,
            source with { StudentCode = "S2" }));
        await Assert.ThrowsAsync<BusinessRuleException>(() => db.CorrectAsync(service,
            source with { StudentId = 999 }));

        await using Pencil2DbContext check = db.Factory.CreateDbContext();
        AbsenceDay day = await check.AbsenceDays.SingleAsync();
        Assert.Equal(2, day.Hours);
        Assert.Equal(AbsenceType.Unjustified, day.AbsenceType);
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
                new CurrentUser(),
                snapshotAccessor: () => Pencil2.Application.Calendar.PermissiveSchoolYearCalendarSnapshot.Instance);
            scope = new AmbientDbScope(Factory);
            unit = new EfUnitOfWork(scope);
        }

        public static async Task<Database> CreateAsync(
            bool withDay, double? monthlyHours = 10, double? justifiedMonthlyHours = null,
            bool withOtherDay = false, double otherDayHours = 3)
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
                if (withOtherDay)
                {
                    seed.AbsenceDays.Add(new AbsenceDay
                    {
                        StudentId = student.Id, StudentCode = "S1", AbsenceDate = Date.AddDays(-1),
                        IsFullDay = false, Slots = string.Empty, Hours = otherDayHours,
                        AbsenceType = AbsenceType.Unjustified, Source = "certificate",
                        Reason = null, SchoolYear = Year, CycleCode = Cycle,
                        CreatedAt = new DateTime(2026, 6, 14, 8, 0, 0, DateTimeKind.Utc),
                    });
                }
                if (monthlyHours is double hours)
                {
                    seed.Absences.Add(new Absence
                    {
                        StudentCode = "S1", Month = "2026-06", AbsenceType = AbsenceType.Unjustified,
                        Hours = hours, SchoolYear = Year, CycleCode = Cycle,
                    });
                }
                if (justifiedMonthlyHours is double justified)
                {
                    seed.Absences.Add(new Absence
                    {
                        StudentCode = "S1", Month = "2026-06", AbsenceType = AbsenceType.Justified,
                        Hours = justified, SchoolYear = Year, CycleCode = Cycle,
                    });
                }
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

        public EfAbsenceCorrectionStore CreateCorrectionStore() => new(scope, unit);
        public CorrectionExecution CreateCorrectionExecution() => new(session, clock);

        public async Task<AbsenceDay> GetActiveDayAsync()
        {
            await using Pencil2DbContext check = Factory.CreateDbContext();
            return await check.AbsenceDays.SingleAsync(row => row.AbsenceDate == Date);
        }

        public async Task<int> GetAuditCountAsync()
        {
            await using Pencil2DbContext check = Factory.CreateDbContext();
            return await check.AuditLog.CountAsync();
        }

        public void SetSessionStamp(CorrectionSessionStamp stamp) => session.CorrectionStamp = stamp;

        public async Task CorrectAsync(AbsenceService service, AbsenceCorrectionRequest request)
        {
            using PendingCorrection pending = CreateCorrectionExecution()
                .Prepare(AbsenceCorrection.For(request));
            using ConfirmedCorrection confirmed = pending.Confirm("تصحيح حسب وثيقة المدرسة");
            await confirmed.ExecuteAsync(token => service.CorrectHistoricalDayAsync(
                request with { Reason = confirmed.Reason }, token));
        }

        public async Task CorrectWithArrangementAsync(AbsenceService service, AbsenceCorrectionRequest request,
            Func<Pencil2DbContext, Task> arrange)
        {
            using PendingCorrection pending = CreateCorrectionExecution()
                .Prepare(AbsenceCorrection.For(request));
            using ConfirmedCorrection confirmed = pending.Confirm("تصحيح حسب وثيقة المدرسة");
            await confirmed.ExecuteAsync(async token =>
            {
                await unit.ExecuteAsync(async unitToken =>
                {
                    await using DbContextLease lease = scope.Lease();
                    await arrange(lease.Context);
                    await service.CorrectHistoricalDayAsync(
                        request with { Reason = confirmed.Reason }, unitToken);
                }, token);
            }, CancellationToken.None);
        }

        public async Task<bool> CorrectionRefusedPreservesOuterWorkAsync(
            AbsenceService service, AbsenceCorrectionRequest request)
        {
            bool refused = false;
            using PendingCorrection pending = CreateCorrectionExecution()
                .Prepare(AbsenceCorrection.For(request));
            using ConfirmedCorrection confirmed = pending.Confirm("تصحيح حسب وثيقة المدرسة");
            await confirmed.ExecuteAsync(async token =>
            {
                await unit.ExecuteAsync(async unitToken =>
                {
                    await using DbContextLease lease = scope.Lease();
                    Pencil2DbContext context = lease.Context;
                    AbsenceDay row = await context.AbsenceDays.SingleAsync(candidate =>
                        candidate.AbsenceDate == Date, unitToken);
                    row.Reason = "تعديل خارجي معلق";
                    try
                    {
                        await service.CorrectHistoricalDayAsync(
                            request with { Reason = confirmed.Reason }, unitToken);
                    }
                    catch (InvalidOperationException)
                    {
                        refused = true;
                    }
                    Assert.Equal("تعديل خارجي معلق", row.Reason);
                    Assert.Equal(EntityState.Modified, context.Entry(row).State);
                    context.Entry(row).State = EntityState.Unchanged;
                }, token);
            }, CancellationToken.None);
            return refused;
        }

        public async Task<bool> SessionChangeAfterCorrectionIsRefusedAtOuterCommitAsync(
            AbsenceService service, AbsenceCorrectionRequest request)
        {
            bool refused = false;
            using PendingCorrection pending = CreateCorrectionExecution()
                .Prepare(AbsenceCorrection.For(request));
            using ConfirmedCorrection confirmed = pending.Confirm("تصحيح حسب وثيقة المدرسة");
            try
            {
                await confirmed.ExecuteAsync(async token =>
                {
                    await unit.ExecuteAsync(async unitToken =>
                    {
                        await service.CorrectHistoricalDayAsync(
                            request with { Reason = confirmed.Reason }, unitToken);
                        session.CorrectionStamp = new CorrectionSessionStamp(1, 2, Year);
                    }, token);
                }, CancellationToken.None);
            }
            catch (InvalidOperationException)
            {
                refused = true;
            }
            return refused;
        }

        public async Task CreateTriggerAsync(string sql)
        {
            var unguarded = new Pencil2DbContextFactory(path, () => null, false, clock);
            await using Pencil2DbContext context = unguarded.CreateDbContext();
            await context.Database.ExecuteSqlRawAsync(sql);
        }

        public async Task ChangeDayHoursOutsideGuardAsync(double hours)
        {
            var unguarded = new Pencil2DbContextFactory(path, () => null, false, clock);
            await using Pencil2DbContext context = unguarded.CreateDbContext();
            AbsenceDay row = await context.AbsenceDays.SingleAsync(candidate => candidate.AbsenceDate == Date);
            row.Hours = hours;
            await context.SaveChangesAsync();
        }

        public async Task ChangeOtherDayHoursOutsideGuardAsync(double hours)
        {
            var unguarded = new Pencil2DbContextFactory(path, () => null, false, clock);
            await using Pencil2DbContext context = unguarded.CreateDbContext();
            AbsenceDay row = await context.AbsenceDays.SingleAsync(candidate =>
                candidate.AbsenceDate == Date.AddDays(-1));
            row.Hours = hours;
            await context.SaveChangesAsync();
        }

        public async Task AddExtraMonthlyOutsideGuardAsync(double hours)
        {
            var unguarded = new Pencil2DbContextFactory(path, () => null, false, clock);
            await using Pencil2DbContext context = unguarded.CreateDbContext();
            context.Absences.Add(new Absence
            {
                StudentCode = "S1", Month = "6", AbsenceType = AbsenceType.Unjustified,
                Hours = hours, SchoolYear = Year, CycleCode = Cycle,
            });
            await context.SaveChangesAsync();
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
                if (File.Exists(file))
                {
                    File.Delete(file);
                }
            }
            return ValueTask.CompletedTask;
        }
    }
}
