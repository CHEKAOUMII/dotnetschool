using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Staff;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Common;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Repositories;
using Pencil2.Infrastructure.Tests.ImportCenter;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Data;

public sealed class AssignmentCorrectionIntegrationTests
{
    private const string Year = "2025/2026";
    private const string SourceCycle = "collegial";
    private const string TargetCycle = "qualifiant";

    private sealed class YearProvider : ISchoolYearProvider
    {
        public Task<string?> GetActiveAsync(CancellationToken ct = default) => Task.FromResult<string?>(Year);
    }

    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 11, 5, 12, 0, 0, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class Session : ICorrectionSession
    {
        public ActorContext Current { get; set; } = new(1, SourceCycle, new HashSet<string> { Roles.Admin });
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
            Store = new EfAssignmentCorrectionStore(Scope, Unit, Actor, new Clock());
            Repo = new EfAssignmentReviewRepository(Factory, Scope);
            TeacherRepo = new EfTeacherRepository(Factory, Scope);
            Guard = new AcademicWriteGuard(Actor, calendar, new Clock());
            Service = new AssignmentReviewService(Repo, Actor, new YearProvider(),
                teachers: TeacherRepo, clock: new Clock(), guard: Guard, correctionStore: Store);
        }

        public Session Actor { get; } = new();
        public Pencil2DbContextFactory Factory { get; }
        public AmbientDbScope Scope { get; }
        public EfUnitOfWork Unit { get; }
        public EfAssignmentCorrectionStore Store { get; }
        public EfAssignmentReviewRepository Repo { get; }
        public EfTeacherRepository TeacherRepo { get; }
        public AcademicWriteGuard Guard { get; }
        public AssignmentReviewService Service { get; }
        public CorrectionExecution Execution => new(Actor, new Clock());

        public async Task CorrectAsync(AssignmentCorrectionRequest request)
        {
            using PendingCorrection pending = Execution.Prepare(AssignmentCorrection.For(request, SourceCycle));
            using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);
            await confirmed.ExecuteAsync(ct => Service.CorrectHistoricalAssignmentAsync(request, ct));
        }
    }

    private static async Task<(int teacherId, int assignmentId)> SeedAssignmentAsync(
        ImportBatchTestDatabase database, string confidence = AssignmentConfidence.ReviewRequired)
    {
        await using Pencil2DbContext seed = database.Open();
        seed.Cycles.Add(new Cycle { Code = SourceCycle, LabelAr = "إعدادي", LabelFr = "Collégial", SortOrder = 1 });
        seed.Cycles.Add(new Cycle { Code = TargetCycle, LabelAr = "تأهيلي", LabelFr = "Qualifiant", SortOrder = 2 });

        var teacher = new Teacher
        {
            FullName = "Ahmed Alami",
            SchoolYear = Year,
            Ppr = "123456",
            Subject = "MATH",
        };
        seed.Teachers.Add(teacher);
        await seed.SaveChangesAsync();

        var assignment = new TeacherTeachingAssignment
        {
            TeacherId = teacher.Id,
            SchoolYear = Year,
            CycleCode = SourceCycle,
            LevelCode = "1AC",
            Section = "1",
            SubjectCode = "MATH",
            SubjectLabel = "Mathématiques",
            Source = "fet",
            Confidence = confidence,
            DecisionSource = "system",
            IsActive = true,
        };
        seed.Set<TeacherTeachingAssignment>().Add(assignment);
        await seed.SaveChangesAsync();

        return (teacher.Id, assignment.Id);
    }

    [Fact]
    public async Task ModifyDecisionUpdatesDecisionAndAuditsSingleEntry()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        (int teacherId, int assignmentId) = await SeedAssignmentAsync(database);
        var harness = new Harness(database, closed: true);

        AssignmentCorrectionSnapshot? snapshot = await harness.Service.CaptureCorrectionAsync(assignmentId);
        Assert.NotNull(snapshot);

        var request = new AssignmentCorrectionRequest(
            assignmentId,
            Year,
            SourceCycle,
            SourceCycle,
            snapshot.StateHash,
            AssignmentConfidence.Confirmed,
            "Confirmed after administrative review");

        await harness.CorrectAsync(request);

        await using Pencil2DbContext verify = database.Open();
        TeacherTeachingAssignment? updated = await verify.Set<TeacherTeachingAssignment>()
            .SingleOrDefaultAsync(a => a.Id == assignmentId);
        Assert.NotNull(updated);
        Assert.Equal(AssignmentConfidence.Confirmed, updated.Confidence);
        Assert.Equal("admin_decision", updated.DecisionSource);
        Assert.Equal(1, updated.DecidedByUserId);
        Assert.True(updated.IsActive);

        AuditLogEntry? audit = await verify.AuditLog
            .SingleOrDefaultAsync(a => a.EntityType == "TeacherTeachingAssignment" && a.EntityId == assignmentId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.NotNull(audit);
        Assert.Equal(AuditAction.Updated, audit.Action);
        Assert.Equal(1, audit.ActorUserId);
    }

    [Fact]
    public async Task MoveAssignmentToTargetCycleUpdatesCycleCode()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        (int teacherId, int assignmentId) = await SeedAssignmentAsync(database);
        var harness = new Harness(database, closed: true);

        AssignmentCorrectionSnapshot? snapshot = await harness.Service.CaptureCorrectionAsync(assignmentId);
        Assert.NotNull(snapshot);

        var request = new AssignmentCorrectionRequest(
            assignmentId,
            Year,
            SourceCycle,
            TargetCycle,
            snapshot.StateHash,
            AssignmentConfidence.Confirmed,
            "Moved to qualifiant");

        await harness.CorrectAsync(request);

        await using Pencil2DbContext verify = database.Open();
        TeacherTeachingAssignment? updated = await verify.Set<TeacherTeachingAssignment>()
            .SingleOrDefaultAsync(a => a.Id == assignmentId);
        Assert.NotNull(updated);
        Assert.Equal(TargetCycle, updated.CycleCode);
        Assert.Equal(AssignmentConfidence.Confirmed, updated.Confidence);
    }

    [Fact]
    public async Task RejectAssignmentSetsIsActiveToFalse()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        (int teacherId, int assignmentId) = await SeedAssignmentAsync(database);
        var harness = new Harness(database, closed: true);

        AssignmentCorrectionSnapshot? snapshot = await harness.Service.CaptureCorrectionAsync(assignmentId);
        Assert.NotNull(snapshot);

        var request = new AssignmentCorrectionRequest(
            assignmentId,
            Year,
            SourceCycle,
            SourceCycle,
            snapshot.StateHash,
            AssignmentConfidence.Rejected,
            "Rejected by admin");

        await harness.CorrectAsync(request);

        await using Pencil2DbContext verify = database.Open();
        TeacherTeachingAssignment? updated = await verify.Set<TeacherTeachingAssignment>()
            .SingleOrDefaultAsync(a => a.Id == assignmentId);
        Assert.NotNull(updated);
        Assert.Equal(AssignmentConfidence.Rejected, updated.Confidence);
        Assert.False(updated.IsActive);
    }

    [Fact]
    public async Task NonManagerActorThrowsAuthorizationException()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        (int teacherId, int assignmentId) = await SeedAssignmentAsync(database);
        var harness = new Harness(database, closed: true);

        // Change actor to teacher role (not manager)
        harness.Actor.Current = new ActorContext(2, SourceCycle, new HashSet<string> { Roles.Teacher });

        AssignmentCorrectionSnapshot? snapshot = await harness.Service.CaptureCorrectionAsync(assignmentId);
        Assert.NotNull(snapshot);

        var request = new AssignmentCorrectionRequest(
            assignmentId,
            Year,
            SourceCycle,
            SourceCycle,
            snapshot.StateHash,
            AssignmentConfidence.Confirmed,
            "Illegal review attempt");

        await Assert.ThrowsAsync<AuthorizationException>(() => harness.CorrectAsync(request));
    }

    [Fact]
    public async Task MoveToUnknownOrInactiveCycleRefused()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        (int teacherId, int assignmentId) = await SeedAssignmentAsync(database);
        var harness = new Harness(database, closed: true);

        AssignmentCorrectionSnapshot? snapshot = await harness.Service.CaptureCorrectionAsync(assignmentId);
        Assert.NotNull(snapshot);

        var request = new AssignmentCorrectionRequest(
            assignmentId,
            Year,
            SourceCycle,
            "unknown_cycle_dest",
            snapshot.StateHash,
            AssignmentConfidence.Confirmed,
            "Attempt to move to unknown cycle");

        await Assert.ThrowsAsync<BusinessRuleException>(() => harness.CorrectAsync(request));
    }

    [Fact]
    public async Task RepeatedCorrectionUnderFixedClockSucceeds()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        (int teacherId, int assignmentId) = await SeedAssignmentAsync(database);
        var harness = new Harness(database, closed: true);

        // 1st correction: confirm
        AssignmentCorrectionSnapshot? s1 = await harness.Service.CaptureCorrectionAsync(assignmentId);
        Assert.NotNull(s1);
        var req1 = new AssignmentCorrectionRequest(assignmentId, Year, SourceCycle, SourceCycle, s1.StateHash, AssignmentConfidence.Confirmed, "Reason 1");
        await harness.CorrectAsync(req1);

        // 2nd correction under same clock: move
        AssignmentCorrectionSnapshot? s2 = await harness.Service.CaptureCorrectionAsync(assignmentId);
        Assert.NotNull(s2);
        var req2 = new AssignmentCorrectionRequest(assignmentId, Year, SourceCycle, TargetCycle, s2.StateHash, AssignmentConfidence.Confirmed, "Reason 2");
        await harness.CorrectAsync(req2);

        await using Pencil2DbContext verify = database.Open();
        List<AuditLogEntry> audits = await verify.AuditLog
            .Where(a => a.EntityType == "TeacherTeachingAssignment" && a.EntityId == assignmentId.ToString(System.Globalization.CultureInfo.InvariantCulture))
            .ToListAsync();
        Assert.Equal(2, audits.Count);
    }
}
