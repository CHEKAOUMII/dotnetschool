using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Grades;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Repositories;
using Pencil2.Infrastructure.Tests.ImportCenter;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Data;

public sealed class GradeTeacherCorrectionIntegrationTests
{
    private const string HistoricalYear = "2024/2025";
    private const string CurrentYear = "2026/2027";
    private const string Cycle = "qualifiant";

    private sealed class AdvancingClock : TimeProvider
    {
        private long _ticks = new DateTimeOffset(2026, 11, 6, 1, 0, 0, TimeSpan.Zero).Ticks;
        public override DateTimeOffset GetUtcNow()
        {
            long current = Interlocked.Add(ref _ticks, TimeSpan.FromSeconds(1).Ticks);
            return new DateTimeOffset(current, TimeSpan.Zero);
        }
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 11, 6, 1, 0, 0, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class TestSession(string role = Roles.Admin, string year = HistoricalYear, string cycle = Cycle) : ICorrectionSession
    {
        public ActorContext Current { get; set; } = new(7, cycle, new HashSet<string> { role });
        public CorrectionSessionStamp CorrectionStamp { get; set; } = new(1, 1, year);
    }

    private sealed class ClosedCalendar : ISchoolYearCalendarSnapshot
    {
        public bool IsClosed(string schoolYear) => schoolYear == HistoricalYear;
    }

    private sealed class Harness
    {
        public Harness(ImportBatchTestDatabase database, bool closed = false, TimeProvider? clock = null)
        {
            Clock = clock ?? new FixedClock();
            ISchoolYearCalendarSnapshot calendar = closed ? new ClosedCalendar()
                : PermissiveSchoolYearCalendarSnapshot.Instance;
            Factory = new Pencil2DbContextFactory(database.DbPath, () => (byte[])database.Key.Clone(), true,
                Clock, new TestCurrentUser(), snapshotAccessor: () => calendar);
            Scope = new AmbientDbScope(Factory);
            Unit = new EfUnitOfWork(Scope);
            var teacherStore = new EfGradeTeacherCorrectionStore(Scope, Unit, Actor, Clock);
            Service = new GradeService(new EfGradeStore(Factory, Scope), Actor,
                new AcademicWriteGuard(Actor, calendar, Clock), null, Clock, teacherStore);
        }

        public TestSession Actor { get; } = new();
        public TimeProvider Clock { get; }
        public Pencil2DbContextFactory Factory { get; }
        public AmbientDbScope Scope { get; }
        public EfUnitOfWork Unit { get; }
        public GradeService Service { get; }
        public CorrectionExecution Execution => new(Actor, Clock);

        public async Task<GradeTeacherCorrectionRequest> CaptureAsync(int gradeId, int targetTeacherId)
        {
            GradeTeacherCorrectionSnapshot snapshot = (await Service.GetTeacherCorrectionSnapshotAsync(gradeId))!;
            var eligible = await Service.ListEligibleTeachersAsync(snapshot.SchoolYear, snapshot.CycleCode);
            var target = eligible.Single(t => t.TeacherId == targetTeacherId);

            var reviewedTarget = new ReviewedTeacherTarget(
                target.TeacherId,
                target.FullName,
                target.SchoolYear,
                true,
                target.AffiliationId,
                target.CycleCode,
                true);

            return new GradeTeacherCorrectionRequest(
                gradeId,
                snapshot.SchoolYear,
                snapshot.CycleCode,
                snapshot.StudentCode,
                snapshot.Subject,
                snapshot.SubjectCode,
                snapshot.Assessment,
                snapshot.Semester,
                snapshot.Section,
                snapshot.TeacherId,
                snapshot.TeacherName,
                snapshot.TeacherResolution,
                snapshot.UpdatedAt,
                target.TeacherId,
                target.FullName,
                reviewedTarget,
                "Authorized historical teacher correction",
                snapshot.StateHash);
        }

        public async Task CorrectAsync(GradeTeacherCorrectionRequest request)
        {
            using PendingCorrection pending = Execution.Prepare(GradeTeacherCorrection.For(request, request.CycleCode));
            using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);
            await confirmed.ExecuteAsync(ct => Service.CorrectHistoricalGradeTeacherAsync(request, ct));
        }
    }

    private static async Task<(int GradeId, int TargetTeacherId)> SeedAsync(ImportBatchTestDatabase database)
    {
        await using Pencil2DbContext seed = database.Open();

        seed.EducationSubjects.Add(new Pencil2.Domain.Lookups.EducationSubject
        {
            SubjectCode = "MATH",
            LabelAr = "Math",
            IsActive = true
        });

        Teacher oldTeacher = new()
        {
            FullName = "Old Initial Teacher",
            SchoolYear = HistoricalYear,
            Active = true,
        };
        seed.Teachers.Add(oldTeacher);

        Teacher targetTeacher = new()
        {
            FullName = "Canonical Target Teacher",
            SchoolYear = HistoricalYear,
            Active = true,
            Subject = "Math",
        };
        seed.Teachers.Add(targetTeacher);

        await seed.SaveChangesAsync();

        TeacherCycleAffiliation aff = new()
        {
            TeacherId = targetTeacher.Id,
            SchoolYear = HistoricalYear,
            CycleCode = Cycle,
            IsActive = true,
        };
        seed.TeacherCycleAffiliations.Add(aff);

        GradeRecord grade = new()
        {
            SchoolYear = HistoricalYear,
            CycleCode = Cycle,
            StudentCode = "S100",
            Section = "A",
            Subject = "Math EXAM1",
            SubjectCode = "MATH",
            Assessment = "EXAM_1",
            Semester = "1",
            Grade = 14.5,
            Absence = null,
            TeacherId = oldTeacher.Id,
            TeacherName = oldTeacher.FullName,
            TeacherResolution = "legacy_unresolved",
            SourceFileName = "orig.xlsx",
            SourceSha256 = "hash123",
            ImportBatchId = 10,
            CreatedAt = new DateTime(2024, 10, 1, 10, 0, 0, DateTimeKind.Utc),
            UpdatedAt = new DateTime(2024, 10, 2, 10, 0, 0, DateTimeKind.Utc),
        };
        seed.Grades.Add(grade);

        await seed.SaveChangesAsync();
        return (grade.Id, targetTeacher.Id);
    }

    [Fact]
    public async Task GuardedCorrectionUpdatesOnlyTeacherAndLegitimateUpdatedAt()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        var (gradeId, targetTeacherId) = await SeedAsync(database);

        var harness = new Harness(database, closed: true);
        GradeTeacherCorrectionRequest request = await harness.CaptureAsync(gradeId, targetTeacherId);
        await harness.CorrectAsync(request);

        await using Pencil2DbContext check = harness.Factory.CreateDbContext();
        GradeRecord grade = await check.Grades.SingleAsync(g => g.Id == gradeId);

        // Teacher identity correctly updated
        Assert.Equal(targetTeacherId, grade.TeacherId);
        Assert.Equal("Canonical Target Teacher", grade.TeacherName);
        Assert.Equal(GradeTeacherCorrection.ResolvedResolution, grade.TeacherResolution);

        // UpdatedAt is updated
        Assert.True(grade.UpdatedAt > new DateTime(2024, 10, 2, 10, 0, 0, DateTimeKind.Utc));

        // Every OTHER mapped scalar remains strictly intact
        Assert.Equal(14.5, grade.Grade);
        Assert.Null(grade.Absence);
        Assert.Equal("S100", grade.StudentCode);
        Assert.Equal("A", grade.Section);
        Assert.Equal("Math EXAM1", grade.Subject);
        Assert.Equal("MATH", grade.SubjectCode);
        Assert.Equal("EXAM_1", grade.Assessment);
        Assert.Equal("1", grade.Semester);
        Assert.Equal("orig.xlsx", grade.SourceFileName);
        Assert.Equal("hash123", grade.SourceSha256);
        Assert.Equal(10, grade.ImportBatchId);
        Assert.Equal(new DateTime(2024, 10, 1, 10, 0, 0, DateTimeKind.Utc), grade.CreatedAt);
        Assert.Null(grade.DeletedAt);

        // Compact teacher-only audit is created atomically
        var audit = Assert.Single(await check.AuditLog.Where(a => a.Reason == request.Reason).ToListAsync());
        Assert.Equal(7, audit.ActorUserId);
        Assert.Equal(Cycle, audit.CycleCode);
        Assert.Equal(nameof(GradeRecord), audit.EntityType);
        Assert.Equal(gradeId.ToString(), audit.EntityId);

        using JsonDocument before = JsonDocument.Parse(audit.BeforeJson!);
        using JsonDocument after = JsonDocument.Parse(audit.AfterJson!);

        Assert.Equal("Old Initial Teacher", before.RootElement.GetProperty("teacherName").GetString());
        Assert.Equal("legacy_unresolved", before.RootElement.GetProperty("teacherResolution").GetString());

        Assert.Equal(targetTeacherId, after.RootElement.GetProperty("teacherId").GetInt32());
        Assert.Equal("Canonical Target Teacher", after.RootElement.GetProperty("teacherName").GetString());
        Assert.Equal("resolved", after.RootElement.GetProperty("teacherResolution").GetString());

        // Assert NO numeric marks or import dumps in compact audit
        Assert.False(after.RootElement.TryGetProperty("Grade", out _));
        Assert.False(after.RootElement.TryGetProperty("SourceFileName", out _));
        Assert.False(after.RootElement.TryGetProperty("ImportBatchId", out _));
    }

    [Fact]
    public async Task AdvancingClockStampsLegitimateTimestampsWithoutFailing()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        var (gradeId, targetTeacherId) = await SeedAsync(database);

        var advancingClock = new AdvancingClock();
        var harness = new Harness(database, closed: true, clock: advancingClock);
        GradeTeacherCorrectionRequest request = await harness.CaptureAsync(gradeId, targetTeacherId);
        await harness.CorrectAsync(request);

        await using Pencil2DbContext check = harness.Factory.CreateDbContext();
        GradeRecord grade = await check.Grades.SingleAsync(g => g.Id == gradeId);
        var audit = Assert.Single(await check.AuditLog.Where(a => a.Reason == request.Reason).ToListAsync());

        Assert.True(grade.UpdatedAt >= new DateTime(2026, 11, 6, 1, 0, 0, DateTimeKind.Utc));
        Assert.True(audit.UtcAt >= new DateTime(2026, 11, 6, 1, 0, 0, DateTimeKind.Utc));
    }

    [Fact]
    public async Task TargetTeacherDriftOrInactivationIsRefused()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        var (gradeId, targetTeacherId) = await SeedAsync(database);

        var harness = new Harness(database);
        GradeTeacherCorrectionRequest request = await harness.CaptureAsync(gradeId, targetTeacherId);

        // Tamper target teacher in DB to inactive
        await using (Pencil2DbContext seed = database.Open())
        {
            var teacher = await seed.Teachers.SingleAsync(t => t.Id == targetTeacherId);
            teacher.Active = false;
            await seed.SaveChangesAsync();
        }

        await Assert.ThrowsAsync<BusinessRuleException>(() => harness.CorrectAsync(request));
    }

    [Fact]
    public async Task TargetAffiliationDriftOrInactivationIsRefused()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        var (gradeId, targetTeacherId) = await SeedAsync(database);

        var harness = new Harness(database);
        GradeTeacherCorrectionRequest request = await harness.CaptureAsync(gradeId, targetTeacherId);

        // Tamper affiliation in DB
        await using (Pencil2DbContext seed = database.Open())
        {
            var aff = await seed.TeacherCycleAffiliations.SingleAsync(a => a.TeacherId == targetTeacherId);
            aff.IsActive = false;
            await seed.SaveChangesAsync();
        }

        await Assert.ThrowsAsync<BusinessRuleException>(() => harness.CorrectAsync(request));
    }

    [Fact]
    public async Task StaleSnapshotAndConcurrentChangesAreRefused()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        var (gradeId, targetTeacherId) = await SeedAsync(database);

        var harness = new Harness(database);
        GradeTeacherCorrectionRequest request = await harness.CaptureAsync(gradeId, targetTeacherId);

        // Mutate grade in DB to invalidate hash
        await using (Pencil2DbContext seed = database.Open())
        {
            var grade = await seed.Grades.SingleAsync(g => g.Id == gradeId);
            grade.TeacherName = "Mid-flight changed teacher";
            await seed.SaveChangesAsync();
        }

        await Assert.ThrowsAsync<BusinessRuleException>(() => harness.CorrectAsync(request));
    }

    [Fact]
    public async Task ForgedTrackerOriginalsAreRefusedAndRolledBack()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        var (gradeId, targetTeacherId) = await SeedAsync(database);

        var harness = new Harness(database);
        GradeTeacherCorrectionRequest request = await harness.CaptureAsync(gradeId, targetTeacherId);

        using PendingCorrection pending = harness.Execution.Prepare(GradeTeacherCorrection.For(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);

        var ex = await Record.ExceptionAsync(() => confirmed.ExecuteAsync(ct => harness.Unit.ExecuteAsync(async token =>
        {
            await using DbContextLease lease = harness.Scope.Lease();
            GradeRecord row = await lease.Context.Grades.SingleAsync(g => g.Id == gradeId, token);
            row.TeacherName = "Forged Name";
            lease.Context.Entry(row).Property(g => g.TeacherName).OriginalValue = "Forged Name";
            await harness.Service.CorrectHistoricalGradeTeacherAsync(request, token);
        }, ct)));

        Assert.NotNull(ex);

        await using Pencil2DbContext check = harness.Factory.CreateDbContext();
        GradeRecord rowAfter = await check.Grades.SingleAsync(g => g.Id == gradeId);
        Assert.Equal("Old Initial Teacher", rowAfter.TeacherName);
    }

    [Fact]
    public async Task AuditFailureOrMissingEvidenceRollsBackGrade()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        var (gradeId, targetTeacherId) = await SeedAsync(database);

        var harness = new Harness(database);
        GradeTeacherCorrectionRequest request = await harness.CaptureAsync(gradeId, targetTeacherId);

        // Add SQLite trigger to abort audit insertion
        await using (Pencil2DbContext seed = database.Open())
        {
            await seed.Database.ExecuteSqlRawAsync(
                "CREATE TRIGGER fail_teacher_audit BEFORE INSERT ON audit_log WHEN NEW.entity_type='GradeRecord' BEGIN SELECT RAISE(ABORT, 'audit-failed'); END;");
        }

        await Assert.ThrowsAnyAsync<Exception>(() => harness.CorrectAsync(request));

        await using Pencil2DbContext check = harness.Factory.CreateDbContext();
        GradeRecord rowAfter = await check.Grades.SingleAsync(g => g.Id == gradeId);
        Assert.Equal("Old Initial Teacher", rowAfter.TeacherName);
        Assert.Equal("legacy_unresolved", rowAfter.TeacherResolution);
    }

    [Fact]
    public async Task HostileExtraAuditIsDetectedAndRolledBack()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        var (gradeId, targetTeacherId) = await SeedAsync(database);

        var harness = new Harness(database);
        GradeTeacherCorrectionRequest request = await harness.CaptureAsync(gradeId, targetTeacherId);

        using PendingCorrection pending = harness.Execution.Prepare(GradeTeacherCorrection.For(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);

        var ex = await Record.ExceptionAsync(() => confirmed.ExecuteAsync(ct => harness.Unit.ExecuteAsync(async token =>
        {
            await using DbContextLease lease = harness.Scope.Lease();
            lease.Context.AuditLog.Add(new Pencil2.Infrastructure.Audit.AuditLogEntry
            {
                EntityType = "GradeRecord",
                EntityId = gradeId.ToString(),
                Reason = "Extra hostile audit",
                UtcAt = DateTime.UtcNow,
            });
            await harness.Service.CorrectHistoricalGradeTeacherAsync(request, token);
        }, ct)));

        Assert.NotNull(ex);

        await using Pencil2DbContext check = harness.Factory.CreateDbContext();
        GradeRecord rowAfter = await check.Grades.SingleAsync(g => g.Id == gradeId);
        Assert.Equal("Old Initial Teacher", rowAfter.TeacherName);
    }

    [Fact]
    public async Task NestedSavepointFailurePreservesOuterCallerWork()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        var (gradeId, targetTeacherId) = await SeedAsync(database);

        var harness = new Harness(database);
        GradeTeacherCorrectionRequest request = await harness.CaptureAsync(gradeId, targetTeacherId);

        // Abort audit for this entity
        await using (Pencil2DbContext seed = database.Open())
        {
            await seed.Database.ExecuteSqlRawAsync(
                "CREATE TRIGGER abort_audit AFTER INSERT ON audit_log WHEN NEW.entity_type='GradeRecord' BEGIN SELECT RAISE(ABORT, 'audit-fail'); END;");
        }

        await harness.Unit.ExecuteAsync(async ct =>
        {
            await using DbContextLease lease = harness.Scope.Lease();
            // Outer caller work
            lease.Context.EducationSubjects.Add(new Pencil2.Domain.Lookups.EducationSubject
            {
                SubjectCode = "OUTER_SUBJECT",
                LabelAr = "Outer",
                IsActive = true
            });
            await lease.Context.SaveChangesAsync(ct);

            // Inner correction fails
            await Assert.ThrowsAnyAsync<Exception>(() => harness.CorrectAsync(request));

            // Outer caller work can still be committed!
            lease.Context.EducationSubjects.Add(new Pencil2.Domain.Lookups.EducationSubject
            {
                SubjectCode = "OUTER_SUBJECT_2",
                LabelAr = "Outer 2",
                IsActive = true
            });
            await lease.Context.SaveChangesAsync(ct);
        });

        await using Pencil2DbContext check = harness.Factory.CreateDbContext();
        Assert.NotNull(await check.EducationSubjects.SingleOrDefaultAsync(s => s.SubjectCode == "OUTER_SUBJECT"));
        Assert.NotNull(await check.EducationSubjects.SingleOrDefaultAsync(s => s.SubjectCode == "OUTER_SUBJECT_2"));
        // Grade correction itself was rolled back
        GradeRecord grade = await check.Grades.SingleAsync(g => g.Id == gradeId);
        Assert.Equal("Old Initial Teacher", grade.TeacherName);
    }

    [Fact]
    public async Task ReusingConsumedConfirmationFails()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        var (gradeId, targetTeacherId) = await SeedAsync(database);

        var harness = new Harness(database);
        GradeTeacherCorrectionRequest request = await harness.CaptureAsync(gradeId, targetTeacherId);

        using PendingCorrection pending = harness.Execution.Prepare(GradeTeacherCorrection.For(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);
        await confirmed.ExecuteAsync(ct => harness.Service.CorrectHistoricalGradeTeacherAsync(request, ct));

        // Replay attempt fails
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            confirmed.ExecuteAsync(ct => harness.Service.CorrectHistoricalGradeTeacherAsync(request, ct)));
    }
}
