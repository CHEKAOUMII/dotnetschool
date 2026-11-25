using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Data;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.Grades;
using Pencil2.Application.ImportCenter.Fet;
using Pencil2.Application.Teachers;
using Pencil2.Application.Timetable;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Data;

public sealed class TimetableGradeSyncIntegrationTests
{
    private const string Year = "2025/2026";
    private const string Cycle = CycleCodes.Qualifiant;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReviewedGradeReassignmentCommitsWithTimetableAndPreservesOtherData(bool legacyZeroTeacher)
    {
        await ExerciseReassignmentAsync(failAudit: false, legacyZeroTeacher);
    }

    [Fact]
    public async Task AuditFailureRollsBackGradeAndTimetableAndKeepsWorkspaceDirty()
    {
        await ExerciseReassignmentAsync(failAudit: true);
    }

    [Fact]
    public async Task MappedTimetableEndToEndGradeSyncEnforcesReviewFiltersAndOptInPersistence()
    {
        await using var db = await TestDatabase.CreateAsync();
        var store = new EfTimetableDataStore(db.Factory, db.Scope);
        var guard = new StubAcademicWriteGuard(false);
        var gradeStore = new EfGradeStore(db.Factory, db.Scope);
        var actor = new ActorContext(1, Cycle,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Roles.Principal, Capability.GradesWrite.Name });
        var actorProvider = new StubActorProvider(actor);
        var audit = new EfTimetableAuditSink(db.Factory, db.Scope);
        var service = new TimetableSaveService(db.Unit, store, new TimetableValidator(), guard, actorProvider, audit,
            new GradeReassignmentParticipantFactory(gradeStore, guard));

        var oldTeacher = new TeacherIdentity("tafwij:ALAMI", 1, "Old", "Old", matchStatus: "matched");
        var newTeacher = new TeacherIdentity("tafwij:BENNANI", 2, "New", "New", matchStatus: "matched");

        // Activity with mapped student groups (canonical "TCSF-1", source "raw-tcs-1")
        var mappedLesson = new TimetableActivity(
            "act-1",
            "tafwij:ALAMI",
            new SubjectIdentity("MATH", "Math"),
            "raw-tcs-1",
            RoomIdentity.Create("R1"),
            TimetableSpan.Create("الاثنين", DayPeriod.Morning, "H1", 1),
            oldTeacher,
            [new StudentGroupReference("TCSF-1", null, "raw-tcs-1")]);

        var baseline = new TimetableDocument
        {
            Activities = [mappedLesson],
            Teachers =
            [
                new TimetableTeacherMeta { Key = "tafwij:ALAMI", TeacherId = 1, DisplayName = "Old", TeacherName = "Old" },
                new TimetableTeacherMeta { Key = "tafwij:BENNANI", TeacherId = 2, DisplayName = "New", TeacherName = "New" }
            ],
        };
        await store.UpsertAsync(Year, Cycle, TimetableDocumentCodec.Encode(baseline));
        var row = (await store.GetAsync(Year, Cycle))!;

        // Seed grades for canonical section "TCSF-1", Old Teacher (Id=1), Semesters 1 and 2
        await using (var context = db.Factory.CreateDbContext())
        {
            context.Grades.AddRange(Grade("1"), Grade("2"));
            await context.SaveChangesAsync();
        }

        var reviewService = new GradeReassignmentReviewService(gradeStore, guard);

        // 1. Candidate evaluation for joint class (multiple distinct classes): must reject CanSync
        var jointGroups = new List<StudentGroupReference>
        {
            new("TCSF-1", null, "raw-tcs-1"),
            new("TCSF-2", null, "raw-tcs-2")
        };
        var jointReview = await reviewService.EvaluateCandidateAsync(
            Year, Cycle, "TCSF-1", "MATH", "Math",
            "tafwij:ALAMI", 1, "Old",
            "tafwij:BENNANI", 2, "New",
            jointGroups, [1], actor);
        Assert.False(jointReview.CanSync);

        // 2. Candidate evaluation for ambiguous subgroup without student attribution: must reject CanSync and mark IsSubgroupAmbiguous
        var subgroupGroups = new List<StudentGroupReference>
        {
            new("TCSF-1", "G1", "raw-tcs-1:G1")
        };
        var subgroupReview = await reviewService.EvaluateCandidateAsync(
            Year, Cycle, "TCSF-1", "MATH", "Math",
            "tafwij:ALAMI", 1, "Old",
            "tafwij:BENNANI", 2, "New",
            subgroupGroups, [1], actor, attributableStudentCodes: null);
        Assert.False(subgroupReview.CanSync);
        Assert.True(subgroupReview.IsSubgroupAmbiguous);

        // 3. Candidate evaluation for valid mapped class: must succeed and preview exact grade ID
        var validReview = await reviewService.EvaluateCandidateAsync(
            Year, Cycle, "TCSF-1", "MATH", "Math",
            "tafwij:ALAMI", 1, "Old",
            "tafwij:BENNANI", 2, "New",
            mappedLesson.StudentGroups, [1], actor);
        Assert.True(validReview.CanSync);
        Assert.Single(validReview.PreviewedGradeIds);

        // 4. Opt-in sync: create workspace, edit lesson, record intent from review, save
        var workspace = new TimetableWorkspace(new TimetableValidator(), Year, Cycle);
        workspace.Initialize(baseline, row.Revision, row.GenerationId);
        workspace.EditLesson(mappedLesson, mappedLesson.WithTeacher("tafwij:BENNANI", newTeacher));

        // Before user opts in, there are no grade sync intents
        Assert.Empty(workspace.GradeSyncIntents);

        // User explicitly opts in
        workspace.RecordGradeSyncIntent(validReview.ToGradeSyncIntent());
        Assert.Single(workspace.GradeSyncIntents);

        TimetableSaveResult saveResult = await workspace.SaveAsync(service);
        Assert.Equal(TimetableSaveStatus.Saved, saveResult.Status);

        // 5. Verify database grades: Semester 1 was updated, Semester 2 was preserved
        await using var checkDb = db.Factory.CreateDbContext();
        var updatedGrades = await checkDb.Grades.AsNoTracking().OrderBy(g => g.Semester).ToListAsync();
        Assert.Equal(2, updatedGrades.Count);

        // Semester 1 updated to new teacher
        Assert.Equal(2, updatedGrades[0].TeacherId);
        Assert.Equal("New", updatedGrades[0].TeacherName);
        Assert.Equal("resolved", updatedGrades[0].TeacherResolution);
        Assert.Equal("1", updatedGrades[0].Semester);
        Assert.Equal("TCSF-1", updatedGrades[0].Section);

        // Semester 2 preserved with old teacher
        Assert.Equal(1, updatedGrades[1].TeacherId);
        Assert.Equal("Old", updatedGrades[1].TeacherName);
        Assert.Equal("2", updatedGrades[1].Semester);
    }

    private static async Task ExerciseReassignmentAsync(bool failAudit, bool legacyZeroTeacher = false)
    {
        await using var db = await TestDatabase.CreateAsync();
        var store = new EfTimetableDataStore(db.Factory, db.Scope);
        var guard = new StubAcademicWriteGuard(false);
        var gradeStore = new EfGradeStore(db.Factory, db.Scope);
        var actor = new StubActorProvider(new ActorContext(1, Cycle,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Roles.Principal }));
        ITimetableAuditSink audit = failAudit ? new ThrowingAuditSink() : new EfTimetableAuditSink(db.Factory, db.Scope);
        var service = new TimetableSaveService(db.Unit, store, new TimetableValidator(), guard, actor, audit,
            new GradeReassignmentParticipantFactory(gradeStore, guard));
        var oldTeacher = new TeacherIdentity("T1", 1, "Old", "Old", matchStatus: "matched");
        var newTeacher = new TeacherIdentity("T2", 2, "New", "New", matchStatus: "matched");
        var lesson = new TimetableActivity("activity", "T1", new SubjectIdentity("MATH", "Math"),
            "TCSF-1", RoomIdentity.Create("R1"), TimetableSpan.Create("الاثنين", DayPeriod.Morning, "H1", 1), oldTeacher);
        var baseline = new TimetableDocument { Activities = [lesson] };
        await store.UpsertAsync(Year, Cycle, TimetableDocumentCodec.Encode(baseline));
        var row = (await store.GetAsync(Year, Cycle))!;
        await using (var context = db.Factory.CreateDbContext())
        {
            var selectedGrade = Grade("1");
            selectedGrade.TeacherId = legacyZeroTeacher ? 0 : 1;
            context.Grades.AddRange(selectedGrade, Grade("2"));
            await context.SaveChangesAsync();
        }
        int gradeId;
        await using (var context = db.Factory.CreateDbContext())
        {
            gradeId = await context.Grades.Where(g => g.Semester == "1").Select(g => g.Id).SingleAsync();
        }
        var workspace = new TimetableWorkspace(new TimetableValidator(), Year, Cycle);
        workspace.Initialize(baseline, row.Revision, row.GenerationId);
        workspace.EditLesson(lesson, lesson.WithTeacher("T2", newTeacher));
        workspace.RecordGradeSyncIntent(TimetableGradeSyncIntent.Create("TCSF-1", "MATH", "T1", "T2", [1], 1,
            oldTeacherName: "Old", newTeacherName: "New", oldTeacherId: 1, newTeacherId: 2, previewedGradeIds: [gradeId]));

        TimetableSaveResult result = await workspace.SaveAsync(service);

        Assert.Equal(failAudit ? TimetableSaveStatus.AuditFailed : TimetableSaveStatus.Saved, result.Status);
        Assert.Equal(failAudit, workspace.IsDirty);
        var stored = (await store.GetAsync(Year, Cycle))!;
        Assert.Equal(failAudit ? 1 : 2, stored.Revision);
        Assert.Equal(failAudit ? "T1" : "T2", Assert.Single(TimetableDocumentCodec.Decode(stored.DataJson).Activities).TeacherKey);
        await using var check = db.Factory.CreateDbContext();
        var grades = await check.Grades.AsNoTracking().OrderBy(g => g.Semester).ToListAsync();
        Assert.Equal(failAudit ? 1 : 2, grades[0].TeacherId);
        Assert.Equal(failAudit ? "Old" : "New", grades[0].TeacherName);
        Assert.Equal("resolved", grades[0].TeacherResolution);
        Assert.All(grades, grade => { Assert.Equal(14, grade.Grade); Assert.Equal(GradeValues.JustifiedAbsence, grade.Absence); Assert.Equal("S1", grade.StudentCode); });
        Assert.Equal(1, grades[1].TeacherId);
        Assert.Equal("Old", grades[1].TeacherName);
        if (failAudit)
        {
            Assert.Single(workspace.GradeSyncIntents);
        }
    }

    private static GradeRecord Grade(string semester) => new()
    {
        SchoolYear = Year, CycleCode = Cycle, StudentCode = "S1", Section = "TCSF-1",
        Subject = "MATH", SubjectCode = "MATH", Assessment = "EXAM_1", Semester = semester,
        Grade = 14, Absence = GradeValues.JustifiedAbsence, TeacherId = 1, TeacherName = "Old", TeacherResolution = "resolved",
    };

    private sealed class ThrowingAuditSink : ITimetableAuditSink
    {
        public Task RecordAsync(
            ActorContext actor,
            string schoolYear,
            string cycleCode,
            int? previousRevision,
            int newRevision,
            string generationId,
            string? changedLessonsSummary,
            TimetableDocument document,
            bool isNew,
            CancellationToken ct = default)
        {
            throw new IOException("Simulated disk error while recording audit log.");
        }
    }

    private sealed class StubActorProvider : IActorProvider
    {
        public ActorContext Current { get; }

        public StubActorProvider(ActorContext actor)
        {
            Current = actor;
        }
    }

    private sealed class StubAcademicWriteGuard : IAcademicWriteGuard
    {
        private readonly bool _isClosed;

        public StubAcademicWriteGuard(bool isClosed)
        {
            _isClosed = isClosed;
        }

        public AcademicWriteDecision Evaluate(AcademicWriteIntent intent) =>
            _isClosed
                ? AcademicWriteDecision.Refused(AcademicWriteGuardErrorCodes.YearClosed, "Closed")
                : AcademicWriteDecision.Allowed;

        public string Require(AcademicWriteIntent intent)
        {
            if (_isClosed)
            {
                throw new BusinessRuleException("Closed", AcademicWriteGuardErrorCodes.YearClosed);
            }

            return CycleCodes.Qualifiant;
        }

        public Task EnsureWritableAsync(string schoolYear, Capability? capability = null, CancellationToken ct = default)
        {
            if (_isClosed)
            {
                throw new BusinessRuleException("Closed", AcademicWriteGuardErrorCodes.YearClosed);
            }

            return Task.CompletedTask;
        }
    }

    private sealed class TestDatabase : IAsyncDisposable
    {
        private TestDatabase(
            Pencil2DbContextFactory factory, AmbientDbScope scope, EfUnitOfWork unit, string dbPath)
        {
            Factory = factory;
            Scope = scope;
            Unit = unit;
            DbPath = dbPath;
        }

        public Pencil2DbContextFactory Factory { get; }
        public AmbientDbScope Scope { get; }
        public EfUnitOfWork Unit { get; }
        public string DbPath { get; }

        public static async Task<TestDatabase> CreateAsync()
        {
            byte[] key = RandomNumberGenerator.GetBytes(32);
            string dbPath = Path.Combine(
                Path.GetTempPath(), "pencil2-timetable-" + Guid.NewGuid().ToString("N") + ".db");
            var factory = new Pencil2DbContextFactory(dbPath, () => (byte[])key.Clone(), true);
            await using (Pencil2DbContext context = factory.CreateDbContext())
            {
                await context.Database.MigrateAsync();
                context.Cycles.AddRange(
                    new Cycle { Code = CycleCodes.Primary, LabelAr = "الابتدائي" },
                    new Cycle { Code = CycleCodes.Collegial, LabelAr = "الإعدادي" },
                    new Cycle { Code = CycleCodes.Qualifiant, LabelAr = "التأهيلي" });
                context.Teachers.AddRange(
                    new Teacher { Id = 1, SchoolYear = Year, FullName = "Old" },
                    new Teacher { Id = 2, SchoolYear = Year, FullName = "New" });
                context.EducationSubjects.Add(new EducationSubject { SubjectCode = "MATH", LabelAr = "Math", IsActive = true });
                context.Students.Add(new Pencil2.Domain.Students.Student
                {
                    Code = "S1", FullName = "Synthetic Student", SchoolYear = Year, CycleCode = Cycle, Level = "1",
                });
                await context.SaveChangesAsync();
            }

            var scope = new AmbientDbScope(factory);
            return new TestDatabase(factory, scope, new EfUnitOfWork(scope), dbPath);
        }

        public ValueTask DisposeAsync()
        {
            TestDb.ClearPool(DbPath);
            foreach (string suffix in new[] { string.Empty, "-wal", "-shm", "-journal" })
            {
                string path = DbPath + suffix;
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }

            return ValueTask.CompletedTask;
        }
    }
}
