using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Staff;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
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

    private sealed class Session : ICorrectionSession, ICurrentUser
    {
        public ActorContext Current { get; set; } = new(1, SourceCycle, new HashSet<string> { Roles.Directeur });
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
        foreach (string cycle in new[] { SourceCycle, TargetCycle })
        {
            seed.EducationLevels.Add(new EducationLevel { LevelCode = "1AC", CycleCode = cycle, LabelAr = "First level" });
            seed.Sections.Add(new Section { SectionCode = "1", CycleCode = cycle, SchoolYear = Year, LevelCode = "1AC" });
        }
        seed.EducationSubjects.AddRange(
            new EducationSubject { SubjectCode = "MATH", LabelAr = "Mathematics" },
            new EducationSubject { SubjectCode = "Mathématiques", LabelAr = "Mathematics source label" });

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
        Assert.Equal(AssignmentDecisionSource.PrincipalDecision, updated.DecisionSource);
        Assert.Equal(1, updated.DecidedByUserId);
        Assert.True(updated.IsActive);

        AuditLogEntry? audit = await verify.AuditLog
            .SingleOrDefaultAsync(a => a.EntityType == "TeacherTeachingAssignment" && a.EntityId == assignmentId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.NotNull(audit);
        Assert.Equal(AuditAction.Updated, audit.Action);
        Assert.Equal(1, audit.ActorUserId);
    }

    [Fact]
    public async Task MoveAssignmentToAnotherCycleIsRefusedInASingleRequest()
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

        // ADR 0004: a request acts only inside the session cycle, so a
        // cross-cycle move cannot be applied in the same request.
        await Assert.ThrowsAsync<AuthorizationException>(() => harness.CorrectAsync(request));

        await using Pencil2DbContext verify = database.Open();
        TeacherTeachingAssignment? updated = await verify.Set<TeacherTeachingAssignment>()
            .SingleOrDefaultAsync(a => a.Id == assignmentId);
        Assert.NotNull(updated);
        Assert.Equal(SourceCycle, updated.CycleCode);
        Assert.NotEqual(AssignmentConfidence.Confirmed, updated.Confidence);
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

        AssignmentCorrectionSnapshot? snapshot = await harness.Service.CaptureCorrectionAsync(assignmentId);
        Assert.NotNull(snapshot);

        // A review opened by a manager cannot be executed after losing that role.
        harness.Actor.Current = new ActorContext(2, SourceCycle, new HashSet<string> { Roles.Specialiste });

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

        // The target is not the session cycle, so the request is refused before
        // any institution-cycle validation can apply.
        await Assert.ThrowsAsync<AuthorizationException>(() => harness.CorrectAsync(request));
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

        // 2nd correction under same clock: change the decision again within the session cycle
        AssignmentCorrectionSnapshot? s2 = await harness.Service.CaptureCorrectionAsync(assignmentId);
        Assert.NotNull(s2);
        var req2 = new AssignmentCorrectionRequest(assignmentId, Year, SourceCycle, SourceCycle, s2.StateHash, AssignmentConfidence.Rejected, "Reason 2");
        await harness.CorrectAsync(req2);

        await using Pencil2DbContext verify = database.Open();
        List<AuditLogEntry> audits = await verify.AuditLog
            .Where(a => a.EntityType == "TeacherTeachingAssignment" && a.EntityId == assignmentId.ToString(System.Globalization.CultureInfo.InvariantCulture))
            .ToListAsync();
        Assert.Equal(2, audits.Count);
    }

    [Fact]
    public async Task HostileSQLTeacherSubjectOrActiveChangeBeforeCompletionFailsAndRollsBack()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        (int teacherId, int assignmentId) = await SeedAssignmentAsync(database);
        var harness = new Harness(database, closed: true);

        AssignmentCorrectionSnapshot? snapshot = await harness.Service.CaptureCorrectionAsync(assignmentId);
        Assert.NotNull(snapshot);

        var request = new AssignmentCorrectionRequest(
            assignmentId, Year, SourceCycle, SourceCycle, snapshot.StateHash, AssignmentConfidence.Confirmed, "Review reason");

        using PendingCorrection pending = harness.Execution.Prepare(AssignmentCorrection.For(request, SourceCycle));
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
                        connection.CreateFunction("mark_hostile_assignment_teacher_reached", () =>
                        {
                            hostileReached = true;
                            return 1;
                        });

                        await lease.Context.Database.ExecuteSqlRawAsync("""
                            CREATE TEMP TRIGGER hostile_assignment_teacher_tamper
                            AFTER INSERT ON audit_log
                            WHEN NEW.entity_type = 'TeacherTeachingAssignment'
                            BEGIN
                                UPDATE teachers
                                SET subject = 'PHYSICS', active = 0
                                WHERE ppr = '123456' AND school_year = '2025/2026'
                                    AND mark_hostile_assignment_teacher_reached() = 1;
                            END;
                            """, token);
                    }

                    await harness.Store.CorrectAsync(request, token);
                }, ct);
            });
        });

        Assert.True(hostileReached);
        Assert.Contains("teacher", ex.Message, StringComparison.OrdinalIgnoreCase);

        // Verify transaction rolled back completely
        await using Pencil2DbContext verify = database.Open();
        Teacher teacher = await verify.Teachers.SingleAsync(t => t.Id == teacherId);
        Assert.Equal("MATH", teacher.Subject);
        Assert.True(teacher.Active);

        TeacherTeachingAssignment assignment = await verify.Set<TeacherTeachingAssignment>().SingleAsync(a => a.Id == assignmentId);
        Assert.Equal(AssignmentConfidence.ReviewRequired, assignment.Confidence);
    }

    [Fact]
    public async Task HostileSQLTeacherFullNameChangeAfterCompletionFailsAtFinalCommitAndRollsBack()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        (int teacherId, int assignmentId) = await SeedAssignmentAsync(database);
        var harness = new Harness(database, closed: true);

        AssignmentCorrectionSnapshot? snapshot = await harness.Service.CaptureCorrectionAsync(assignmentId);
        Assert.NotNull(snapshot);

        var request = new AssignmentCorrectionRequest(
            assignmentId, Year, SourceCycle, SourceCycle, snapshot.StateHash, AssignmentConfidence.Confirmed, "Review reason");

        using PendingCorrection pending = harness.Execution.Prepare(AssignmentCorrection.For(request, SourceCycle));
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

        TeacherTeachingAssignment assignment = await verify.Set<TeacherTeachingAssignment>().SingleAsync(a => a.Id == assignmentId);
        Assert.Equal(AssignmentConfidence.ReviewRequired, assignment.Confidence);
    }

    [Fact]
    public async Task AuditPayloadChangeAfterCompletionFailsFinalCommitAndRollsBack()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        (int teacherId, int assignmentId) = await SeedAssignmentAsync(database);
        var harness = new Harness(database, closed: true);

        AssignmentCorrectionSnapshot? snapshot = await harness.Service.CaptureCorrectionAsync(assignmentId);
        Assert.NotNull(snapshot);

        var request = new AssignmentCorrectionRequest(
            assignmentId, Year, SourceCycle, SourceCycle, snapshot.StateHash, AssignmentConfidence.Confirmed, "Review reason");

        using PendingCorrection pending = harness.Execution.Prepare(AssignmentCorrection.For(request, SourceCycle));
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
                        $"UPDATE audit_log SET after_json = '{{}}' WHERE entity_type = 'TeacherTeachingAssignment' AND entity_id = {assignmentId}", token);
                    Assert.Equal(1, changed);
                }, ct);
            });
        });

        Assert.Contains("audit", ex.Message, StringComparison.OrdinalIgnoreCase);

        await using Pencil2DbContext verify = database.Open();
        TeacherTeachingAssignment assignment = await verify.Set<TeacherTeachingAssignment>().SingleAsync(a => a.Id == assignmentId);
        Assert.Equal(AssignmentConfidence.ReviewRequired, assignment.Confidence);
        Assert.Empty(await verify.AuditLog.Where(a => a.EntityType == "TeacherTeachingAssignment").ToListAsync());
    }

    [Fact]
    public async Task HostileSQLGradeMarkMutatedWithSameCountFailsAndRollsBack()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        (int teacherId, int assignmentId) = await SeedAssignmentAsync(database);

        int gradeId;
        await using (Pencil2DbContext seed = database.Open())
        {
            seed.Students.Add(new Pencil2.Domain.Students.Student
            {
                Id = 1,
                Code = "S100",
                FullName = "Student 100",
                SchoolYear = Year,
                CycleCode = SourceCycle,
            });
            var grade = new GradeRecord
            {
                SchoolYear = Year,
                CycleCode = SourceCycle,
                StudentId = 1,
                StudentCode = "S100",
                Section = "1",
                Subject = "Mathématiques",
                SubjectCode = "MATH",
                Assessment = "CC1",
                Semester = "S1",
                Grade = 14.5,
                TeacherId = teacherId,
                TeacherName = "Ahmed Alami",
                CreatedAt = new DateTime(2025, 9, 1, 8, 0, 0, DateTimeKind.Utc),
                UpdatedAt = new DateTime(2025, 9, 1, 8, 0, 0, DateTimeKind.Utc),
            };
            seed.Grades.Add(grade);
            await seed.SaveChangesAsync();
            gradeId = grade.Id;
        }

        var harness = new Harness(database, closed: true);
        AssignmentCorrectionSnapshot? snapshot = await harness.Service.CaptureCorrectionAsync(assignmentId);
        Assert.NotNull(snapshot);

        var request = new AssignmentCorrectionRequest(
            assignmentId, Year, SourceCycle, SourceCycle, snapshot.StateHash, AssignmentConfidence.Confirmed, "Review reason");

        using PendingCorrection pending = harness.Execution.Prepare(AssignmentCorrection.For(request, SourceCycle));
        using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);
        bool hostileReached = false;

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await confirmed.ExecuteAsync(async ct =>
            {
                await harness.Unit.ExecuteAsync(async token =>
                {
                    await harness.Store.CorrectAsync(request, token);
                    // Hostile SQL modifies grade mark without changing total grade count for this teacher
                    await using DbContextLease lease = harness.Scope.Lease();
                    await lease.Context.Database.ExecuteSqlInterpolatedAsync(
                        $"UPDATE grades SET grade = 19.5 WHERE id = {gradeId}", token);
                    hostileReached = true;
                }, ct);
            });
        });

        Assert.True(hostileReached);
        Assert.Contains("grade", ex.Message, StringComparison.OrdinalIgnoreCase);

        // Verify transaction rolled back completely: grade has original mark
        await using Pencil2DbContext verify = database.Open();
        GradeRecord gradeRow = await verify.Grades.SingleAsync(g => g.Id == gradeId);
        Assert.Equal(14.5, gradeRow.Grade);
    }

    [Fact]
    public async Task HostileSQLGradeRetargetedOutOfScopeWithSameCountFailsAndRollsBack()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        (int teacherId, int assignmentId) = await SeedAssignmentAsync(database);

        int grade1Id;
        int grade2Id;
        await using (Pencil2DbContext seed = database.Open())
        {
            seed.Teachers.Add(new Teacher
            {
                Id = 9999,
                FullName = "Other Teacher",
                SchoolYear = Year,
                Subject = "MATH",
            });
            seed.Students.AddRange(
                new Pencil2.Domain.Students.Student
                {
                    Id = 1,
                    Code = "S100",
                    FullName = "Student 100",
                    SchoolYear = Year,
                    CycleCode = SourceCycle,
                },
                new Pencil2.Domain.Students.Student
                {
                    Id = 2,
                    Code = "S101",
                    FullName = "Student 101",
                    SchoolYear = Year,
                    CycleCode = SourceCycle,
                },
                new Pencil2.Domain.Students.Student
                {
                    Id = 3,
                    Code = "S102",
                    FullName = "Student 102",
                    SchoolYear = Year,
                    CycleCode = SourceCycle,
                });
            var g1 = new GradeRecord
            {
                SchoolYear = Year,
                CycleCode = SourceCycle,
                StudentId = 1,
                StudentCode = "S100",
                Section = "1",
                Subject = "Mathématiques",
                SubjectCode = "MATH",
                Assessment = "CC1",
                Semester = "S1",
                Grade = 12.0,
                TeacherId = teacherId,
                CreatedAt = new DateTime(2025, 9, 1, 8, 0, 0, DateTimeKind.Utc),
                UpdatedAt = new DateTime(2025, 9, 1, 8, 0, 0, DateTimeKind.Utc),
            };
            var g2 = new GradeRecord
            {
                SchoolYear = Year,
                CycleCode = SourceCycle,
                StudentId = 2,
                StudentCode = "S101",
                Section = "1",
                Subject = "Mathématiques",
                SubjectCode = "MATH",
                Assessment = "CC1",
                Semester = "S1",
                Grade = 16.0,
                TeacherId = teacherId,
                CreatedAt = new DateTime(2025, 9, 1, 8, 0, 0, DateTimeKind.Utc),
                UpdatedAt = new DateTime(2025, 9, 1, 8, 0, 0, DateTimeKind.Utc),
            };
            seed.Grades.AddRange(g1, g2);
            await seed.SaveChangesAsync();
            grade1Id = g1.Id;
            grade2Id = g2.Id;
        }

        var harness = new Harness(database, closed: true);
        AssignmentCorrectionSnapshot? snapshot = await harness.Service.CaptureCorrectionAsync(assignmentId);
        Assert.NotNull(snapshot);

        var request = new AssignmentCorrectionRequest(
            assignmentId, Year, SourceCycle, SourceCycle, snapshot.StateHash, AssignmentConfidence.Confirmed, "Review reason");

        using PendingCorrection pending = harness.Execution.Prepare(AssignmentCorrection.For(request, SourceCycle));
        using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);
        bool hostileReached = false;

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await confirmed.ExecuteAsync(async ct =>
            {
                await harness.Unit.ExecuteAsync(async token =>
                {
                    await harness.Store.CorrectAsync(request, token);
                    // Retarget grade1 to another teacher and insert new grade, keeping total count == 2
                    await using DbContextLease lease = harness.Scope.Lease();
                    await lease.Context.Database.ExecuteSqlInterpolatedAsync(
                        $"UPDATE grades SET teacher_id = 9999 WHERE id = {grade1Id}", token);
                    await lease.Context.Database.ExecuteSqlInterpolatedAsync($"""
                        INSERT INTO grades (school_year, cycle_code, student_id, student_code, section, subject, subject_code, assessment, semester, grade, teacher_id, created_at, updated_at)
                        VALUES ({Year}, {SourceCycle}, {3}, {"S102"}, {"1"}, {"Mathématiques"}, {"MATH"}, {"CC1"}, {"S1"}, {18.0}, {teacherId}, {"2025-09-01T08:00:00.000Z"}, {"2025-09-01T08:00:00.000Z"})
                        """, token);
                    hostileReached = true;
                }, ct);
            });
        });

        Assert.True(hostileReached);
        Assert.Contains("grade", ex.Message, StringComparison.OrdinalIgnoreCase);

        // Verify complete rollback
        await using Pencil2DbContext verify = database.Open();
        List<GradeRecord> grades = await verify.Grades.Where(g => g.TeacherId == teacherId).ToListAsync();
        Assert.Equal(2, grades.Count);
        Assert.Contains(grades, g => g.Id == grade1Id);
        Assert.Contains(grades, g => g.Id == grade2Id);
    }
}
