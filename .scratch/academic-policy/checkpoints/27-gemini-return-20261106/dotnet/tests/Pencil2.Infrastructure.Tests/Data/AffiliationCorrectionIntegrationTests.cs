using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Common;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Repositories;
using Pencil2.Infrastructure.Tests.ImportCenter;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Data;

public sealed class AffiliationCorrectionIntegrationTests
{
    private const string Year = "2025/2026";
    private const string Cycle = "collegial";

    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 11, 5, 12, 0, 0, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class Session : ICorrectionSession
    {
        public ActorContext Current { get; set; } = new(1, Cycle, new HashSet<string> { Roles.Admin });
        public CorrectionSessionStamp CorrectionStamp { get; set; } = new(1, 1, Year);
    }

    private sealed class ClosedCalendar : ISchoolYearCalendarSnapshot
    {
        public bool IsClosed(string schoolYear) => schoolYear == Year;
    }

    private sealed class Harness
    {
        public Harness(ImportBatchTestDatabase database, bool closed = false)
        {
            ISchoolYearCalendarSnapshot calendar = closed
                ? new ClosedCalendar()
                : PermissiveSchoolYearCalendarSnapshot.Instance;
            Factory = new Pencil2DbContextFactory(
                database.DbPath,
                () => (byte[])database.Key.Clone(),
                true,
                new Clock(),
                new TestCurrentUser(),
                snapshotAccessor: () => calendar);
            Scope = new AmbientDbScope(Factory);
            Unit = new EfUnitOfWork(Scope);
            Store = new EfAffiliationCorrectionStore(Scope, Unit, Actor);
            Repo = new EfAffiliationRepository(Scope);
            TeacherRepo = new EfTeacherRepository(Scope);
            Guard = new AcademicWriteGuard(Actor, calendar, new Clock());
            Service = new AffiliationService(TeacherRepo, Repo, Guard, Store, new Clock());
        }

        public Session Actor { get; } = new();
        public Pencil2DbContextFactory Factory { get; }
        public AmbientDbScope Scope { get; }
        public EfUnitOfWork Unit { get; }
        public EfAffiliationCorrectionStore Store { get; }
        public EfAffiliationRepository Repo { get; }
        public EfTeacherRepository TeacherRepo { get; }
        public AcademicWriteGuard Guard { get; }
        public AffiliationService Service { get; }
        public CorrectionExecution Execution => new(Actor, new Clock());

        public async Task CorrectAsync(AffiliationCorrectionRequest request)
        {
            using PendingCorrection pending = Execution.Prepare(AffiliationCorrection.For(request, Cycle));
            using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);
            await confirmed.ExecuteAsync(ct => Service.CorrectHistoricalAffiliationAsync(request, ct));
        }
    }

    private static async Task<int> SeedTeacherAsync(ImportBatchTestDatabase database)
    {
        await using Pencil2DbContext seed = database.Open();
        seed.Cycles.Add(new Cycle { Code = Cycle, NameAr = "إعدادي", NameFr = "Collégial", DisplayOrder = 1 });
        seed.Cycles.Add(new Cycle { Code = "qualifiant", NameAr = "تأهيلي", NameFr = "Qualifiant", DisplayOrder = 2 });
        var teacher = new Teacher
        {
            FullName = "Ahmed Alami",
            SchoolYear = Year,
            Ppr = "123456",
            Subject = "MATH",
        };
        seed.Teachers.Add(teacher);
        await seed.SaveChangesAsync();
        return teacher.Id;
    }

    [Fact]
    public async Task CreateManualAffiliation_PersistsExactRowAndAudit()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        int teacherId = await SeedTeacherAsync(database);
        var harness = new Harness(database, closed: true);

        AffiliationCorrectionSnapshot snapshot = await harness.Service.CaptureCorrectionAsync(teacherId, Year, Cycle);
        Assert.False(snapshot.Exists);

        var request = new AffiliationCorrectionRequest(
            teacherId, Year, Cycle, snapshot.StateHash, true, "New note", true, "Added by admin");

        await harness.CorrectAsync(request);

        await using Pencil2DbContext verify = database.Open();
        TeacherCycleAffiliation? aff = await verify.TeacherCycleAffiliations
            .SingleOrDefaultAsync(a => a.TeacherId == teacherId && a.SchoolYear == Year && a.CycleCode == Cycle);
        Assert.NotNull(aff);
        Assert.Equal(AffiliationSource.Manual, aff.Source);
        Assert.Equal("New note", aff.Note);
        Assert.True(aff.IsActive);

        AuditLogEntry? audit = await verify.AuditLog
            .SingleOrDefaultAsync(a => a.EntityType == "TeacherCycleAffiliation" && a.EntityId == $"{teacherId}:{Cycle}");
        Assert.NotNull(audit);
        Assert.Equal(AuditAction.Created, audit.Action);
    }

    [Fact]
    public async Task ModifyManualAffiliation_UpdatesNoteAndActive()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        int teacherId = await SeedTeacherAsync(database);

        await using (Pencil2DbContext seed = database.Open())
        {
            seed.TeacherCycleAffiliations.Add(new TeacherCycleAffiliation
            {
                TeacherId = teacherId,
                SchoolYear = Year,
                CycleCode = Cycle,
                Source = AffiliationSource.Manual,
                IsActive = true,
                Note = "Original Note",
            });
            await seed.SaveChangesAsync();
        }

        var harness = new Harness(database, closed: true);
        AffiliationCorrectionSnapshot snapshot = await harness.Service.CaptureCorrectionAsync(teacherId, Year, Cycle);
        Assert.True(snapshot.Exists);

        var request = new AffiliationCorrectionRequest(
            teacherId, Year, Cycle, snapshot.StateHash, true, "Updated Note", false, "Deactivated for correction");

        await harness.CorrectAsync(request);

        await using Pencil2DbContext verify = database.Open();
        TeacherCycleAffiliation? aff = await verify.TeacherCycleAffiliations
            .SingleOrDefaultAsync(a => a.TeacherId == teacherId && a.SchoolYear == Year && a.CycleCode == Cycle);
        Assert.NotNull(aff);
        Assert.Equal("Updated Note", aff.Note);
        Assert.False(aff.IsActive);
    }

    [Fact]
    public async Task DeleteManualAffiliation_RemovesRowAndAuditsDeletion()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        int teacherId = await SeedTeacherAsync(database);

        await using (Pencil2DbContext seed = database.Open())
        {
            seed.TeacherCycleAffiliations.Add(new TeacherCycleAffiliation
            {
                TeacherId = teacherId,
                SchoolYear = Year,
                CycleCode = Cycle,
                Source = AffiliationSource.Manual,
                IsActive = true,
                Note = "To delete",
            });
            await seed.SaveChangesAsync();
        }

        var harness = new Harness(database, closed: true);
        AffiliationCorrectionSnapshot snapshot = await harness.Service.CaptureCorrectionAsync(teacherId, Year, Cycle);

        var request = new AffiliationCorrectionRequest(
            teacherId, Year, Cycle, snapshot.StateHash, false, null, false, "Removed manual affiliation");

        await harness.CorrectAsync(request);

        await using Pencil2DbContext verify = database.Open();
        TeacherCycleAffiliation? aff = await verify.TeacherCycleAffiliations
            .SingleOrDefaultAsync(a => a.TeacherId == teacherId && a.SchoolYear == Year && a.CycleCode == Cycle);
        Assert.Null(aff);
    }

    [Fact]
    public async Task MinistryAffiliation_CannotBeModifiedOrDeleted()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        int teacherId = await SeedTeacherAsync(database);

        await using (Pencil2DbContext seed = database.Open())
        {
            seed.TeacherCycleAffiliations.Add(new TeacherCycleAffiliation
            {
                TeacherId = teacherId,
                SchoolYear = Year,
                CycleCode = Cycle,
                Source = AffiliationSource.Ministry,
                IsActive = true,
            });
            await seed.SaveChangesAsync();
        }

        var harness = new Harness(database, closed: true);
        AffiliationCorrectionSnapshot snapshot = await harness.Service.CaptureCorrectionAsync(teacherId, Year, Cycle);
        Assert.True(snapshot.IsMinistry);

        var request = new AffiliationCorrectionRequest(
            teacherId, Year, Cycle, snapshot.StateHash, false, null, false, "Illegal ministry removal attempt");

        await Assert.ThrowsAsync<BusinessRuleException>(() => harness.CorrectAsync(request));
    }
}
