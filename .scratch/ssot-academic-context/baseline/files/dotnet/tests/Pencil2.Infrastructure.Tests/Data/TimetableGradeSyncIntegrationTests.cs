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
