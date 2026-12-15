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

    private sealed class TestSession(string role = Roles.Directeur, string year = HistoricalYear, string cycle = Cycle) : ICorrectionSession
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

    private static async Task<(int GradeId, int TargetTeacherId, int SiblingGradeId, int StudentId, int AssignmentId, long PriorAuditId)> SeedAsync(ImportBatchTestDatabase database)
    {
        await using Pencil2DbContext seed = database.Open();

        seed.EducationLevels.Add(new Pencil2.Domain.Lookups.EducationLevel
        {
            LevelCode = "1",
            CycleCode = Cycle,
            LabelAr = "First level",
        });

        seed.Sections.Add(new Pencil2.Domain.Lookups.Section
        {
            SectionCode = "A",
            SchoolYear = HistoricalYear,
            CycleCode = Cycle,
            LevelCode = "1",
        });

        seed.EducationSubjects.Add(new Pencil2.Domain.Lookups.EducationSubject
        {
            SubjectCode = "MATH",
            LabelAr = "Math",
            IsActive = true
        });

        seed.EducationSubjects.AddRange(
            new Pencil2.Domain.Lookups.EducationSubject { SubjectCode = "Math EXAM1", LabelAr = "Math first assessment" },
            new Pencil2.Domain.Lookups.EducationSubject { SubjectCode = "Math EXAM2", LabelAr = "Math second assessment" },
            new Pencil2.Domain.Lookups.EducationSubject { SubjectCode = "Other", LabelAr = "Unreviewed subject" },
            new Pencil2.Domain.Lookups.EducationSubject { SubjectCode = "FR", LabelAr = "French" });
        seed.GradeImportBatches.Add(new GradeImportBatch
        {
            Id = 10,
            SchoolYear = HistoricalYear,
            CycleCode = Cycle,
            SubjectCode = "MATH",
            FileName = "orig.xlsx",
            SourceSha256 = "hash123",
        });
        seed.GradeImportBatches.Add(new GradeImportBatch
        {
            Id = 99,
            SchoolYear = HistoricalYear,
            CycleCode = Cycle,
            SubjectCode = "MATH",
            FileName = "unreviewed.xlsx",
        });
        seed.Teachers.Add(new Teacher
        {
            Id = 999,
            FullName = "Unreviewed teacher",
            SchoolYear = HistoricalYear,
            Active = true,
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

        var student = new Pencil2.Domain.Students.Student
        {
            Code = "S100",
            FullName = "Student One Hundred",
            Section = "A",
            Level = "1",
            SchoolName = "Test School",
            SchoolYear = HistoricalYear,
            CycleCode = Cycle,
            Status = Pencil2.Domain.Students.StudentStatus.Active,
            RegistrationType = "new",
        };
        seed.Students.Add(student);

        await seed.SaveChangesAsync();

        TeacherCycleAffiliation aff = new()
        {
            TeacherId = targetTeacher.Id,
            SchoolYear = HistoricalYear,
            CycleCode = Cycle,
            IsActive = true,
        };
        seed.TeacherCycleAffiliations.Add(aff);

        var assignment = new Pencil2.Domain.Lookups.TeacherTeachingAssignment
        {
            TeacherId = targetTeacher.Id,
            SchoolYear = HistoricalYear,
            CycleCode = Cycle,
            Section = "A",
            SubjectCode = "MATH",
            SubjectLabel = "Math",
            Source = "manual",
            Confidence = Pencil2.Domain.Lookups.AssignmentConfidence.Confirmed,
            IsActive = true,
        };
        seed.Set<Pencil2.Domain.Lookups.TeacherTeachingAssignment>().Add(assignment);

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

        var sibling = new GradeRecord
        {
            SchoolYear = HistoricalYear,
            CycleCode = Cycle,
            StudentCode = "S100",
            Section = "A",
            Subject = "Math EXAM2",
            SubjectCode = "MATH",
            Assessment = "EXAM_2",
            Semester = "1",
            Grade = 18.0,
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
        seed.Grades.Add(sibling);

        await seed.SaveChangesAsync();

        var priorAudit = new Pencil2.Infrastructure.Audit.AuditLogEntry
        {
            UtcAt = new DateTime(2024, 9, 1, 8, 0, 0, DateTimeKind.Utc),
            ActorUserId = 3,
            Action = Pencil2.Domain.Common.AuditAction.Created,
            EntityType = nameof(GradeRecord),
            EntityId = grade.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
            CycleCode = Cycle,
            Reason = "Seeded prior audit",
        };
        seed.AuditLog.Add(priorAudit);

        await seed.SaveChangesAsync();
        return (grade.Id, targetTeacher.Id, sibling.Id, student.Id, assignment.Id, priorAudit.Id);
    }

    [Fact]
    public async Task GuardedCorrectionUpdatesOnlyTeacherAndLegitimateUpdatedAt()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        var (gradeId, targetTeacherId, _, _, _, _) = await SeedAsync(database);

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
        Assert.Equal(gradeId.ToString(System.Globalization.CultureInfo.InvariantCulture), audit.EntityId);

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
        var (gradeId, targetTeacherId, _, _, _, _) = await SeedAsync(database);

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
        var (gradeId, targetTeacherId, _, _, _, _) = await SeedAsync(database);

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
        var (gradeId, targetTeacherId, _, _, _, _) = await SeedAsync(database);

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
        var (gradeId, targetTeacherId, _, _, _, _) = await SeedAsync(database);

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
        var (gradeId, targetTeacherId, _, _, _, _) = await SeedAsync(database);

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
        var (gradeId, targetTeacherId, _, _, _, _) = await SeedAsync(database);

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
        var (gradeId, targetTeacherId, _, _, _, _) = await SeedAsync(database);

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
                EntityId = gradeId.ToString(System.Globalization.CultureInfo.InvariantCulture),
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
        var (gradeId, targetTeacherId, _, _, _, _) = await SeedAsync(database);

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
            await Assert.ThrowsAsync<DbUpdateException>(() => harness.CorrectAsync(request));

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
        var (gradeId, targetTeacherId, _, _, _, _) = await SeedAsync(database);

        var harness = new Harness(database);
        GradeTeacherCorrectionRequest request = await harness.CaptureAsync(gradeId, targetTeacherId);

        using PendingCorrection pending = harness.Execution.Prepare(GradeTeacherCorrection.For(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);
        await confirmed.ExecuteAsync(ct => harness.Service.CorrectHistoricalGradeTeacherAsync(request, ct));

        // Replay attempt fails
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            confirmed.ExecuteAsync(ct => harness.Service.CorrectHistoricalGradeTeacherAsync(request, ct)));
    }

    private static async Task<(InvalidOperationException Ex, int GradeId)> PostCompletionMutationFailsAtFinalCommitAsync(
        ImportBatchTestDatabase database, string hostileSql)
    {
        var (gradeId, targetTeacherId, _, _, _, _) = await SeedAsync(database);
        var harness = new Harness(database);
        GradeTeacherCorrectionRequest request = await harness.CaptureAsync(gradeId, targetTeacherId);

        using PendingCorrection pending = harness.Execution.Prepare(GradeTeacherCorrection.For(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);
        bool hostileReached = false;

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await confirmed.ExecuteAsync(async ct =>
            {
                await harness.Unit.ExecuteAsync(async token =>
                {
                    await harness.Service.CorrectHistoricalGradeTeacherAsync(request, token);

                    await using DbContextLease lease = harness.Scope.Lease();
                    await lease.Context.Database.ExecuteSqlRawAsync(
                        hostileSql.Replace("{GRADE_ID}", gradeId.ToString(System.Globalization.CultureInfo.InvariantCulture))
                            .Replace("{TARGET_TEACHER_ID}", targetTeacherId.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                        token);
                    hostileReached = true;
                }, ct);
            });
        });

        Assert.True(hostileReached, "Hostile mutation must reach the post-completion phase.");
        return (ex, gradeId);
    }

    [Theory]
    [InlineData("UPDATE grades SET grade = 19.5 WHERE id = {GRADE_ID}")]
    [InlineData("UPDATE grades SET grade = NULL, absence = 'justified' WHERE id = {GRADE_ID}")]
    [InlineData("UPDATE grades SET student_code = 'EVIL' WHERE id = {GRADE_ID}")]
    [InlineData("UPDATE grades SET section = 'B' WHERE id = {GRADE_ID}")]
    [InlineData("UPDATE grades SET subject = 'Other' WHERE id = {GRADE_ID}")]
    [InlineData("UPDATE grades SET assessment = 'EXAM_9' WHERE id = {GRADE_ID}")]
    [InlineData("UPDATE grades SET semester = '2' WHERE id = {GRADE_ID}")]
    [InlineData("UPDATE grades SET subject_code = 'FR' WHERE id = {GRADE_ID}")]
    [InlineData("UPDATE grades SET massar_student_id = 1 WHERE id = {GRADE_ID}")]
    [InlineData("UPDATE grades SET source_file_name = 'evil.xlsx' WHERE id = {GRADE_ID}")]
    [InlineData("UPDATE grades SET source_sha256 = 'evilhash' WHERE id = {GRADE_ID}")]
    [InlineData("UPDATE grades SET import_batch_id = 99 WHERE id = {GRADE_ID}")]
    [InlineData("UPDATE grades SET created_at = '2024-01-01T00:00:00.000Z' WHERE id = {GRADE_ID}")]
    [InlineData("UPDATE grades SET deleted_at = '2026-11-06T01:00:00.000Z' WHERE id = {GRADE_ID}")]
    [InlineData("UPDATE grades SET updated_at = '2026-11-06T05:00:00.000Z' WHERE id = {GRADE_ID}")]
    public async Task PostCompletionTargetGradeMutationsFailAtFinalCommitAndRollBack(string hostileSql)
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        var (ex, gradeId) = await PostCompletionMutationFailsAtFinalCommitAsync(database, hostileSql);
        Assert.Contains("grade", ex.Message, StringComparison.OrdinalIgnoreCase);

        var harness = new Harness(database);
        await using Pencil2DbContext check = harness.Factory.CreateDbContext();
        GradeRecord row = await check.Grades.SingleAsync(g => g.Id == gradeId);
        Assert.Equal("Old Initial Teacher", row.TeacherName);
        Assert.Equal("legacy_unresolved", row.TeacherResolution);
    }

    [Theory]
    [InlineData("UPDATE grades SET grade = 0 WHERE student_code = 'S100' AND assessment = 'EXAM_2'")]
    [InlineData("UPDATE grades SET student_code = 'S200' WHERE student_code = 'S100' AND assessment = 'EXAM_2'")]
    [InlineData("UPDATE grades SET section = 'Z' WHERE student_code = 'S100' AND assessment = 'EXAM_2'")]
    public async Task PostCompletionSiblingSameCountMutationsFailAtFinalCommit(string hostileSql)
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        var (ex, _) = await PostCompletionMutationFailsAtFinalCommitAsync(database, hostileSql);
        Assert.Contains("sibling", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task PostCompletionAuditTamperingFailsAtFinalCommit()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        var (ex, _) = await PostCompletionMutationFailsAtFinalCommitAsync(
            database,
            "UPDATE audit_log SET reason = 'TAMPERED' WHERE entity_type = 'GradeRecord' AND reason = 'Seeded prior audit'");
        Assert.Contains("audit", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task PostCompletionAuditTimeMutationFailsAtFinalCommit()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        var (ex, _) = await PostCompletionMutationFailsAtFinalCommitAsync(
            database,
            "UPDATE audit_log SET utc_at = '2024-01-01T00:00:00.000Z' WHERE entity_type = 'GradeRecord' AND reason = 'Authorized historical teacher correction'");
        Assert.Contains("audit", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task PostCompletionExtraAuditFailsAtFinalCommit()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        var (ex, _) = await PostCompletionMutationFailsAtFinalCommitAsync(
            database,
            "INSERT INTO audit_log (utc_at, actor_user_id, action, entity_type, entity_id, cycle_code, reason) VALUES ('2026-11-06T01:00:00.000Z', 7, 'Updated', 'GradeRecord', '{GRADE_ID}', 'qualifiant', 'Hostile extra audit')");
        Assert.Contains("audit", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task PostCompletionAffiliationIdentityRetargetFailsAtFinalCommit()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        var (ex, _) = await PostCompletionMutationFailsAtFinalCommitAsync(
            database,
            "UPDATE teacher_cycle_affiliations SET teacher_id = 999 WHERE teacher_id = {TARGET_TEACHER_ID} AND is_active = 1");
        Assert.Contains("affiliation", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task PostCompletionTargetTeacherMutationFailsAtFinalCommit()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        var (ex, _) = await PostCompletionMutationFailsAtFinalCommitAsync(
            database,
            "UPDATE teachers SET full_name = 'Tampered Name' WHERE id = {TARGET_TEACHER_ID}");
        Assert.Contains("teacher", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task PostCompletionStudentMutationFailsAtFinalCommit()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        var (ex, _) = await PostCompletionMutationFailsAtFinalCommitAsync(
            database,
            "UPDATE students SET full_name = 'Tampered Student' WHERE code = 'S100'");
        Assert.Contains("student", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task PostCompletionAssignmentMutationFailsAtFinalCommit()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        var (ex, _) = await PostCompletionMutationFailsAtFinalCommitAsync(
            database,
            "UPDATE teacher_teaching_assignments SET confidence = 'rejected' WHERE teacher_id = {TARGET_TEACHER_ID}");
        Assert.Contains("assignment", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task DirtyCurrentTargetIsRefusedWithoutOverwriting()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        var (gradeId, targetTeacherId, _, _, _, _) = await SeedAsync(database);
        var harness = new Harness(database);
        GradeTeacherCorrectionRequest request = await harness.CaptureAsync(gradeId, targetTeacherId);

        using PendingCorrection pending = harness.Execution.Prepare(GradeTeacherCorrection.For(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);

        // Pre-existing dirty CURRENT teacher value on the tracked target (no forged original).
        var ex = await Record.ExceptionAsync(() => confirmed.ExecuteAsync(ct => harness.Unit.ExecuteAsync(async token =>
        {
            await using DbContextLease lease = harness.Scope.Lease();
            GradeRecord row = await lease.Context.Grades.SingleAsync(g => g.Id == gradeId, token);
            row.TeacherName = "Caller Dirty Edit";
            await harness.Service.CorrectHistoricalGradeTeacherAsync(request, token);
        }, ct)));

        Assert.NotNull(ex);
        await using Pencil2DbContext check = harness.Factory.CreateDbContext();
        GradeRecord rowAfter = await check.Grades.SingleAsync(g => g.Id == gradeId);
        Assert.Equal("Old Initial Teacher", rowAfter.TeacherName);
    }

    [Fact]
    public async Task DirectStoreRefusesCurrentFutureAndMalformedYears()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        var (gradeId, targetTeacherId, _, _, _, _) = await SeedAsync(database);
        var harness = new Harness(database);
        GradeTeacherCorrectionRequest request = await harness.CaptureAsync(gradeId, targetTeacherId);

        // Current year via the store's own clock (service bypass).
        var future = request with
        {
            SchoolYear = CurrentYear,
            ReviewedTarget = request.ReviewedTarget with { SchoolYear = CurrentYear },
        };
        await Assert.ThrowsAsync<BusinessRuleException>(() =>
            new EfGradeTeacherCorrectionStore(harness.Scope, harness.Unit, harness.Actor, harness.Clock)
                .CorrectAsync(future));

        // Malformed year.
        var malformed = request with { SchoolYear = "not-a-year" };
        await Assert.ThrowsAsync<ArgumentException>(() =>
            new EfGradeTeacherCorrectionStore(harness.Scope, harness.Unit, harness.Actor, harness.Clock)
                .CorrectAsync(malformed));
    }

    [Fact]
    public async Task UnconfirmedPlanAndRoleDriftAreRefused()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        var (gradeId, targetTeacherId, _, _, _, _) = await SeedAsync(database);
        var harness = new Harness(database);
        GradeTeacherCorrectionRequest request = await harness.CaptureAsync(gradeId, targetTeacherId);

        // No confirmation at all.
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            harness.Service.CorrectHistoricalGradeTeacherAsync(request));

        // Role drift after completion, before outer commit: valid confirmation
        // cannot resurrect a non-manager.
        using PendingCorrection pending = harness.Execution.Prepare(GradeTeacherCorrection.For(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);
        var ex = await Record.ExceptionAsync(() => confirmed.ExecuteAsync(async ct =>
        {
            await harness.Unit.ExecuteAsync(async token =>
            {
                await harness.Service.CorrectHistoricalGradeTeacherAsync(request, token);
                harness.Actor.Current = new ActorContext(7, Cycle, new HashSet<string> { Roles.Specialiste });
            }, ct);
        }));
        Assert.NotNull(ex);
    }

    [Fact]
    public async Task OuterUnitRollbackDiscardsCorrectionAndRetryWithNewConfirmationSucceeds()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        var (gradeId, targetTeacherId, _, _, _, _) = await SeedAsync(database);
        var harness = new Harness(database);
        GradeTeacherCorrectionRequest request = await harness.CaptureAsync(gradeId, targetTeacherId);

        // Phase 1: correction completes inside an outer unit that then fails.
        // The outer rollback must discard the correction entirely.
        using (PendingCorrection pending = harness.Execution.Prepare(GradeTeacherCorrection.For(request, Cycle)))
        {
            using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);
            await Record.ExceptionAsync(() => confirmed.ExecuteAsync(async ct =>
            {
                await harness.Unit.ExecuteAsync(async token =>
                {
                    await harness.Service.CorrectHistoricalGradeTeacherAsync(request, token);
                    throw new InvalidOperationException("Simulated outer failure after correction.");
                }, ct);
            }));
        }

        await using (Pencil2DbContext rollbackCheck = harness.Factory.CreateDbContext())
        {
            GradeRecord rolledBack = await rollbackCheck.Grades.SingleAsync(g => g.Id == gradeId);
            Assert.Equal("Old Initial Teacher", rolledBack.TeacherName);
            Assert.Equal("legacy_unresolved", rolledBack.TeacherResolution);
            Assert.Empty(await rollbackCheck.AuditLog
                .Where(a => a.Reason == request.Reason).ToListAsync());
        }

        // Phase 2: retry with a fresh confirmation (consumed one cannot replay).
        await harness.CorrectAsync(request);

        await using Pencil2DbContext check = harness.Factory.CreateDbContext();
        GradeRecord grade = await check.Grades.SingleAsync(g => g.Id == gradeId);
        Assert.Equal("Canonical Target Teacher", grade.TeacherName);
    }

    [Fact]
    public async Task NestedSavepointFailurePreservesOuterCallerWorkAndAllowsRetry()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        var (gradeId, targetTeacherId, _, _, _, _) = await SeedAsync(database);
        var harness = new Harness(database);
        GradeTeacherCorrectionRequest validRequest = await harness.CaptureAsync(gradeId, targetTeacherId);
        var staleRequest = validRequest with { ExpectedStateHash = "STALE_HASH" };

        await using Pencil2DbContext outer = harness.Factory.CreateDbContext();
        await using var transaction = await outer.Database.BeginTransactionAsync();
        await using (AmbientDbScope.UnitScope ambient = harness.Scope.Enter(outer, transaction))
        {
            outer.EducationSubjects.Add(new Pencil2.Domain.Lookups.EducationSubject
            {
                SubjectCode = "OUTER_KEEP",
                LabelAr = "Outer",
                IsActive = true,
            });
            await outer.SaveChangesAsync();

            // Failed attempt inside the nested savepoint (stale hash).
            using (PendingCorrection pendingFail = harness.Execution.Prepare(
                GradeTeacherCorrection.For(staleRequest, Cycle)))
            {
                using ConfirmedCorrection confirmedFail = pendingFail.Confirm(staleRequest.Reason);
                await Assert.ThrowsAsync<BusinessRuleException>(() => confirmedFail.ExecuteAsync(
                    t => harness.Service.CorrectHistoricalGradeTeacherAsync(staleRequest, t)));
            }

            // Retry with the valid request inside the same outer unit.
            using (PendingCorrection pendingRetry = harness.Execution.Prepare(
                GradeTeacherCorrection.For(validRequest, Cycle)))
            {
                using ConfirmedCorrection confirmedRetry = pendingRetry.Confirm(validRequest.Reason);
                await confirmedRetry.ExecuteAsync(async token =>
                {
                    await harness.Service.CorrectHistoricalGradeTeacherAsync(validRequest, token);
                    outer.RequireValidCorrections();
                    await transaction.CommitAsync(token);
                });
            }
        }

        await using Pencil2DbContext check = harness.Factory.CreateDbContext();
        Assert.NotNull(await check.EducationSubjects
            .SingleOrDefaultAsync(s => s.SubjectCode == "OUTER_KEEP"));
        GradeRecord grade = await check.Grades.SingleAsync(g => g.Id == gradeId);
        Assert.Equal("Canonical Target Teacher", grade.TeacherName);
    }

    [Theory]
    [InlineData("payload")]        // confirmed digest binds a different payload
    [InlineData("target")]         // different grade record targeted
    [InlineData("reason")]         // different stated reason
    [InlineData("actor")]          // a different actor after confirmation
    [InlineData("session-switch")] // confirmation invalidated after prepare
    public async Task MismatchedConfirmationIsRefusedAndLeavesTheRecordIntact(string mutation)
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        var (gradeId, targetTeacherId, _, _, _, _) = await SeedAsync(database);
        var harness = new Harness(database);
        GradeTeacherCorrectionRequest request = await harness.CaptureAsync(gradeId, targetTeacherId);

        using PendingCorrection pending = harness.Execution.Prepare(GradeTeacherCorrection.For(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);

        GradeTeacherCorrectionRequest attempted = mutation switch
        {
            "payload" => request with { ExpectedStateHash = "TAMPERED" },
            "target" => request with { GradeId = gradeId + 1000 },
            "reason" => request with { Reason = "tampered reason" },
            _ => request,
        };
        if (mutation == "actor")
        {
            harness.Actor.Current = new ActorContext(99, Cycle, new HashSet<string> { Roles.Directeur });
        }
        else if (mutation == "session-switch")
        {
            harness.Actor.CorrectionStamp = new(1, 2, HistoricalYear);
        }

        Exception? failure = await Record.ExceptionAsync(
            () => confirmed.ExecuteAsync(ct => harness.Service.CorrectHistoricalGradeTeacherAsync(attempted, ct)));
        Assert.IsType<InvalidOperationException>(failure);

        await using Pencil2DbContext check = harness.Factory.CreateDbContext();
        GradeRecord row = await check.Grades.SingleAsync(g => g.Id == gradeId);
        Assert.Equal("Old Initial Teacher", row.TeacherName);
        Assert.Equal("legacy_unresolved", row.TeacherResolution);
        Assert.Empty(await check.AuditLog.Where(a => a.Reason == request.Reason).ToListAsync());
    }

    [Fact]
    public async Task DirectAdapterCallWithAbsentOrInvalidConfirmationIsRefused()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        var (gradeId, targetTeacherId, _, _, _, _) = await SeedAsync(database);
        var harness = new Harness(database);
        GradeTeacherCorrectionRequest request = await harness.CaptureAsync(gradeId, targetTeacherId);

        var store = new EfGradeTeacherCorrectionStore(harness.Scope, harness.Unit, harness.Actor, harness.Clock);

        // Absent confirmation: the adapter must fail closed on its own.
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.CorrectAsync(request));

        // Invalid confirmation: confirmed for a different payload than the adapter call.
        using PendingCorrection pending = harness.Execution.Prepare(
            GradeTeacherCorrection.For(request with { ExpectedStateHash = "TAMPERED" }, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => confirmed.ExecuteAsync(ct => store.CorrectAsync(request, ct)));

        await using Pencil2DbContext check = harness.Factory.CreateDbContext();
        GradeRecord row = await check.Grades.SingleAsync(g => g.Id == gradeId);
        Assert.Equal("Old Initial Teacher", row.TeacherName);
        Assert.Equal("legacy_unresolved", row.TeacherResolution);
        Assert.Empty(await check.AuditLog.Where(a => a.Reason == request.Reason).ToListAsync());
    }
}
