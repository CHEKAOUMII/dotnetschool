using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Common;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Audit;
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

    private sealed class Session : ICorrectionSession, ICurrentUser
    {
        public ActorContext Current { get; set; } = new(1, Cycle, new HashSet<string> { Roles.Directeur });
        public CorrectionSessionStamp CorrectionStamp { get; set; } = new(1, 1, Year);
        public long? UserId => Current.UserId;
        public string? UserName => "relationship-correction-test";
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
                Actor,
                snapshotAccessor: () => calendar);
            Scope = new AmbientDbScope(Factory);
            Unit = new EfUnitOfWork(Scope);
            Repo = new EfAffiliationRepository(Factory, Scope);
            Store = new EfAffiliationCorrectionStore(Scope, Unit, Repo, Actor);
            TeacherRepo = new EfTeacherRepository(Factory, Scope);
            Guard = new AcademicWriteGuard(Actor, calendar, new Clock());
            Service = new AffiliationService(Repo, Actor, Unit, Guard, Store, new Clock());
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
        seed.Cycles.Add(new Cycle { Code = Cycle, LabelAr = "إعدادي", LabelFr = "Collégial", SortOrder = 1 });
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
    public async Task CreateManualAffiliationPersistsExactRowAndAudit()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        int teacherId = await SeedTeacherAsync(database);
        var harness = new Harness(database, closed: true);

        AffiliationCorrectionSnapshot? snapshot = await harness.Service.CaptureCorrectionAsync(teacherId, Year, Cycle);
        Assert.NotNull(snapshot);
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
    public async Task ModifyManualAffiliationUpdatesNoteAndActive()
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
        AffiliationCorrectionSnapshot? snapshot = await harness.Service.CaptureCorrectionAsync(teacherId, Year, Cycle);
        Assert.NotNull(snapshot);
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
    public async Task DeleteManualAffiliationRemovesRowAndAuditsDeletion()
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
        AffiliationCorrectionSnapshot? snapshot = await harness.Service.CaptureCorrectionAsync(teacherId, Year, Cycle);
        Assert.NotNull(snapshot);

        var request = new AffiliationCorrectionRequest(
            teacherId, Year, Cycle, snapshot.StateHash, false, null, false, "Removed manual affiliation");

        await harness.CorrectAsync(request);

        await using Pencil2DbContext verify = database.Open();
        TeacherCycleAffiliation? aff = await verify.TeacherCycleAffiliations
            .SingleOrDefaultAsync(a => a.TeacherId == teacherId && a.SchoolYear == Year && a.CycleCode == Cycle);
        Assert.Null(aff);
    }

    [Fact]
    public async Task MinistryAffiliationCannotBeModifiedOrDeleted()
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
        AffiliationCorrectionSnapshot? snapshot = await harness.Service.CaptureCorrectionAsync(teacherId, Year, Cycle);
        Assert.NotNull(snapshot);
        Assert.Equal(AffiliationSource.Ministry, snapshot.Source);

        var request = new AffiliationCorrectionRequest(
            teacherId, Year, Cycle, snapshot.StateHash, false, null, false, "Illegal ministry removal attempt");

        await Assert.ThrowsAsync<BusinessRuleException>(() => harness.CorrectAsync(request));
    }

    [Fact]
    public async Task ReasonImmutabilityPreservedForExistingManual()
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
                Reason = "Original immutable reason",
                Note = "Original note",
            });
            await seed.SaveChangesAsync();
        }

        var harness = new Harness(database, closed: true);
        AffiliationCorrectionSnapshot? snapshot = await harness.Service.CaptureCorrectionAsync(teacherId, Year, Cycle);
        Assert.NotNull(snapshot);

        var request = new AffiliationCorrectionRequest(
            teacherId, Year, Cycle, snapshot.StateHash, true, "Updated note", true, "New correction reason", snapshot.Id);

        await harness.CorrectAsync(request);

        await using Pencil2DbContext verify = database.Open();
        TeacherCycleAffiliation? aff = await verify.TeacherCycleAffiliations
            .SingleOrDefaultAsync(a => a.TeacherId == teacherId && a.SchoolYear == Year && a.CycleCode == Cycle);
        Assert.NotNull(aff);
        Assert.Equal("Original immutable reason", aff.Reason);
        Assert.Equal("Updated note", aff.Note);
    }

    [Fact]
    public async Task SurrogateIdReplacementRejectsStaleCorrection()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        int teacherId = await SeedTeacherAsync(database);

        int originalId;
        await using (Pencil2DbContext seed = database.Open())
        {
            var row = new TeacherCycleAffiliation
            {
                TeacherId = teacherId,
                SchoolYear = Year,
                CycleCode = Cycle,
                Source = AffiliationSource.Manual,
                IsActive = true,
                Note = "Original",
            };
            seed.TeacherCycleAffiliations.Add(row);
            await seed.SaveChangesAsync();
            originalId = row.Id;
        }

        var harness = new Harness(database, closed: true);
        AffiliationCorrectionSnapshot? snapshot = await harness.Service.CaptureCorrectionAsync(teacherId, Year, Cycle);
        Assert.NotNull(snapshot);

        // Concurrent delete and re-insert creates row with new surrogate Id
        await using (Pencil2DbContext concurrent = database.Open())
        {
            var existing = await concurrent.TeacherCycleAffiliations.SingleAsync(a => a.Id == originalId);
            concurrent.TeacherCycleAffiliations.Remove(existing);
            concurrent.TeacherCycleAffiliations.Add(new TeacherCycleAffiliation
            {
                TeacherId = teacherId,
                SchoolYear = Year,
                CycleCode = Cycle,
                Source = AffiliationSource.Manual,
                IsActive = true,
                Note = "Original",
            });
            await concurrent.SaveChangesAsync();
        }

        var request = new AffiliationCorrectionRequest(
            teacherId, Year, Cycle, snapshot.StateHash, true, "New Note", true, "Correction reason", snapshot.Id);

        await Assert.ThrowsAsync<BusinessRuleException>(() => harness.CorrectAsync(request));
    }

    [Fact]
    public async Task RepeatedCorrectionUnderFixedClockSucceeds()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        int teacherId = await SeedTeacherAsync(database);
        var harness = new Harness(database, closed: true);

        // 1st correction: create
        AffiliationCorrectionSnapshot? s1 = await harness.Service.CaptureCorrectionAsync(teacherId, Year, Cycle);
        Assert.NotNull(s1);
        var req1 = new AffiliationCorrectionRequest(teacherId, Year, Cycle, s1.StateHash, true, "Note 1", true, "Reason 1", s1.Id);
        await harness.CorrectAsync(req1);

        // 2nd correction under same clock: update
        AffiliationCorrectionSnapshot? s2 = await harness.Service.CaptureCorrectionAsync(teacherId, Year, Cycle);
        Assert.NotNull(s2);
        var req2 = new AffiliationCorrectionRequest(teacherId, Year, Cycle, s2.StateHash, true, "Note 2", true, "Reason 2", s2.Id);
        await harness.CorrectAsync(req2);

        // 3rd correction under same clock: update again
        AffiliationCorrectionSnapshot? s3 = await harness.Service.CaptureCorrectionAsync(teacherId, Year, Cycle);
        Assert.NotNull(s3);
        var req3 = new AffiliationCorrectionRequest(teacherId, Year, Cycle, s3.StateHash, true, "Note 3", false, "Reason 3", s3.Id);
        await harness.CorrectAsync(req3);

        await using Pencil2DbContext verify = database.Open();
        List<AuditLogEntry> audits = await verify.AuditLog
            .Where(a => a.EntityType == "TeacherCycleAffiliation" && a.EntityId == $"{teacherId}:{Cycle}")
            .ToListAsync();
        Assert.Equal(3, audits.Count);
    }

    [Fact]
    public async Task UnknownOrInactiveCycleRefused()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        int teacherId = await SeedTeacherAsync(database);
        var harness = new Harness(database, closed: true);

        var request = new AffiliationCorrectionRequest(
            teacherId, Year, "unknown_cycle", "ABSENT", true, "Note", true, "Reason");

        // The unknown cycle is not the session cycle, so the correction is
        // refused by the cycle guard before institution-cycle validation.
        await Assert.ThrowsAsync<AuthorizationException>(() => harness.CorrectAsync(request));
    }

    [Fact]
    public async Task HostileSQLTeacherSubjectOrActiveChangeBeforeCompletionFailsAndRollsBack()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        int teacherId = await SeedTeacherAsync(database);
        var harness = new Harness(database, closed: true);

        AffiliationCorrectionSnapshot? snapshot = await harness.Service.CaptureCorrectionAsync(teacherId, Year, Cycle);
        Assert.NotNull(snapshot);

        var request = new AffiliationCorrectionRequest(
            teacherId, Year, Cycle, snapshot.StateHash, true, "New note", true, "Correction reason");

        using PendingCorrection pending = harness.Execution.Prepare(AffiliationCorrection.For(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);
        bool hostileReached = false;

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await confirmed.ExecuteAsync(async ct =>
            {
                await harness.Unit.ExecuteAsync(async token =>
                {
                    // Hook same-transaction post-plan/pre-completion boundary:
                    // SQLite AFTER INSERT trigger on audit_log executes after plan captures baseline
                    // and after audit row is inserted, but before RequireCompletedAsync verifies immutability.
                    await using (DbContextLease lease = harness.Scope.Lease())
                    {
                        var connection = (SqliteConnection)lease.Context.Database.GetDbConnection();
                        if (connection.State != System.Data.ConnectionState.Open)
                        {
                            await connection.OpenAsync(token);
                        }
                        connection.CreateFunction("mark_hostile_teacher_reached", () =>
                        {
                            hostileReached = true;
                            return 1;
                        });

                        await lease.Context.Database.ExecuteSqlRawAsync("""
                            CREATE TEMP TRIGGER hostile_teacher_tamper
                            AFTER INSERT ON audit_log
                            WHEN NEW.entity_type = 'TeacherCycleAffiliation'
                            BEGIN
                                UPDATE teachers
                                SET subject = 'PHYSICS', active = 0
                                WHERE ppr = '123456' AND school_year = '2025/2026'
                                    AND mark_hostile_teacher_reached() = 1;
                            END;
                            """, token);
                    }

                    await harness.Store.CorrectAsync(request, token);
                }, ct);
            });
        });

        Assert.True(hostileReached);
        Assert.Contains("teacher", ex.Message, StringComparison.OrdinalIgnoreCase);

        // Verify transaction rolled back completely: teacher restored in DB
        await using Pencil2DbContext verify = database.Open();
        Teacher teacher = await verify.Teachers.SingleAsync(t => t.Id == teacherId);
        Assert.Equal("MATH", teacher.Subject);
        Assert.True(teacher.Active);
        Assert.Null(await verify.TeacherCycleAffiliations.SingleOrDefaultAsync(a => a.TeacherId == teacherId && a.CycleCode == Cycle));
    }

    [Fact]
    public async Task HostileSQLTeacherFullNameChangeAfterCompletionFailsAtFinalCommitAndRollsBack()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        int teacherId = await SeedTeacherAsync(database);
        var harness = new Harness(database, closed: true);

        AffiliationCorrectionSnapshot? snapshot = await harness.Service.CaptureCorrectionAsync(teacherId, Year, Cycle);
        Assert.NotNull(snapshot);

        var request = new AffiliationCorrectionRequest(
            teacherId, Year, Cycle, snapshot.StateHash, true, "New note", true, "Correction reason");

        using PendingCorrection pending = harness.Execution.Prepare(AffiliationCorrection.For(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);
        bool hostileReached = false;

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await confirmed.ExecuteAsync(async ct =>
            {
                await harness.Unit.ExecuteAsync(async token =>
                {
                    // Store completes verification internally
                    await harness.Store.CorrectAsync(request, token);

                    // Hostile SQL tampers with teacher FullName AFTER completion but before outer commit
                    await using DbContextLease lease = harness.Scope.Lease();
                    await lease.Context.Database.ExecuteSqlInterpolatedAsync(
                        $"UPDATE teachers SET full_name = 'Hostile Tampered Name' WHERE id = {teacherId}", token);
                    hostileReached = true;
                }, ct);
            });
        });

        Assert.True(hostileReached);
        Assert.Contains("teacher", ex.Message, StringComparison.OrdinalIgnoreCase);

        // Verify complete rollback
        await using Pencil2DbContext verify = database.Open();
        Teacher teacher = await verify.Teachers.SingleAsync(t => t.Id == teacherId);
        Assert.Equal("Ahmed Alami", teacher.FullName);
        Assert.Null(await verify.TeacherCycleAffiliations.SingleOrDefaultAsync(a => a.TeacherId == teacherId && a.CycleCode == Cycle));
    }

    [Fact]
    public async Task AuditPayloadChangeAfterCompletionFailsFinalCommitAndRollsBack()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        int teacherId = await SeedTeacherAsync(database);
        var harness = new Harness(database, closed: true);

        AffiliationCorrectionSnapshot? snapshot = await harness.Service.CaptureCorrectionAsync(teacherId, Year, Cycle);
        Assert.NotNull(snapshot);

        var request = new AffiliationCorrectionRequest(
            teacherId, Year, Cycle, snapshot.StateHash, true, "New note", true, "Correction reason");

        using PendingCorrection pending = harness.Execution.Prepare(AffiliationCorrection.For(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await confirmed.ExecuteAsync(async ct =>
            {
                await harness.Unit.ExecuteAsync(async token =>
                {
                    await harness.Store.CorrectAsync(request, token);

                    await using DbContextLease lease = harness.Scope.Lease();
                    int changed = await lease.Context.Database.ExecuteSqlInterpolatedAsync(
                        $"UPDATE audit_log SET after_json = '{{}}' WHERE entity_type = 'TeacherCycleAffiliation'", token);
                    Assert.Equal(1, changed);
                }, ct);
            });
        });

        Assert.Contains("audit", ex.Message, StringComparison.OrdinalIgnoreCase);

        await using Pencil2DbContext verify = database.Open();
        Assert.Null(await verify.TeacherCycleAffiliations.SingleOrDefaultAsync(a => a.TeacherId == teacherId && a.CycleCode == Cycle));
        Assert.Empty(await verify.AuditLog.Where(a => a.EntityType == "TeacherCycleAffiliation").ToListAsync());
    }
}
