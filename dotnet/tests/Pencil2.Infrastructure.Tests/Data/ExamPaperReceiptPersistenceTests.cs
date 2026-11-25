using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Grades;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grades;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Data;

public sealed class ExamPaperReceiptPersistenceTests
{
    private const string Year = "2026/2027";
    private const string Cycle = CycleCodes.Collegial;

    [Fact]
    public async Task RecordAndCorrectPersistAcrossContextReopenWriteAuditAndEvents()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        (int teacherId, int assignmentId) = await db.SeedBaselineAsync();

        var repo = new EfExamPaperReceiptRepository(db.Factory, db.Scope);
        ExamPaperReceiptMutationResult created = await repo.RecordReceiptAsync(new RecordExamPaperReceiptCommand(
            SchoolYear: Year,
            CycleCode: Cycle,
            Semester: "1",
            Section: "1AC-1",
            LevelCode: "1AC",
            SubjectCode: "MATH",
            SubjectLabel: "الرياضيات",
            AssignmentId: assignmentId,
            TeacherId: teacherId,
            TeacherNameSnapshot: "الأستاذ أحمد",
            ExamNumber: 1,
            ExpectedExamCount: 3,
            ActorUserId: 7,
            ActorUserName: "principal",
            ExpectedUpdatedAt: null));

        Assert.True(created.Ok);
        Assert.NotNull(created.Receipt);
        Assert.Single(created.Events);
        Assert.Equal(ExamPaperReceiptStatus.Received, created.Receipt!.Status);

        // Retry / second window attempting duplicate insert -> rejected as conflict, no duplicate row created
        ExamPaperReceiptMutationResult duplicate = await repo.RecordReceiptAsync(new RecordExamPaperReceiptCommand(
            SchoolYear: Year,
            CycleCode: Cycle,
            Semester: "1",
            Section: "1AC-1",
            LevelCode: "1AC",
            SubjectCode: "MATH",
            SubjectLabel: "الرياضيات",
            AssignmentId: assignmentId,
            TeacherId: teacherId,
            TeacherNameSnapshot: "الأستاذ أحمد",
            ExamNumber: 1,
            ExpectedExamCount: 3,
            ActorUserId: 8,
            ActorUserName: "supervisor",
            ExpectedUpdatedAt: null));

        Assert.False(duplicate.Ok);
        Assert.True(duplicate.IsConflict);

        // Correct to RevertedToPending with reason
        ExamPaperReceiptMutationResult corrected = await repo.CorrectReceiptAsync(new CorrectExamPaperReceiptCommand(
            ReceiptId: created.Receipt.Id,
            SchoolYear: Year,
            CycleCode: Cycle,
            TargetStatus: ExamPaperReceiptStatus.RevertedToPending,
            Reason: "تصحيح خطأ في إدخال رقم الفرض",
            CurrentExpectedExamCount: 3,
            ActorUserId: 7,
            ActorUserName: "principal",
            ExpectedUpdatedAt: created.Receipt.UpdatedAt));

        Assert.True(corrected.Ok);
        Assert.Equal(ExamPaperReceiptStatus.RevertedToPending, corrected.Receipt!.Status);
        Assert.Equal("تصحيح خطأ في إدخال رقم الفرض", corrected.Receipt.CorrectionReason);
        Assert.Equal(2, corrected.Events.Count);

        // Stale concurrency token on second correction -> conflict
        ExamPaperReceiptMutationResult stale = await repo.CorrectReceiptAsync(new CorrectExamPaperReceiptCommand(
            ReceiptId: created.Receipt.Id,
            SchoolYear: Year,
            CycleCode: Cycle,
            TargetStatus: ExamPaperReceiptStatus.Received,
            Reason: "محاولة متأخرة",
            CurrentExpectedExamCount: 3,
            ActorUserId: 8,
            ActorUserName: "supervisor",
            ExpectedUpdatedAt: created.Receipt.UpdatedAt));

        Assert.False(stale.Ok);
        Assert.True(stale.IsConflict);

        // Fresh context verification: data persisted, zero grade rows created, audit_log recorded
        await using Pencil2DbContext verify = db.Factory.CreateDbContext();
        List<ExamPaperReceipt> allReceipts = await verify.Set<ExamPaperReceipt>().AsNoTracking().ToListAsync();
        Assert.Single(allReceipts);
        Assert.Equal(ExamPaperReceiptStatus.RevertedToPending, allReceipts[0].Status);

        List<ExamPaperReceiptEvent> events = await verify.Set<ExamPaperReceiptEvent>().AsNoTracking().ToListAsync();
        Assert.Equal(2, events.Count);

        Assert.Equal(0, await verify.Grades.CountAsync());

        List<AuditLogEntry> audits = await verify.AuditLog.AsNoTracking()
            .Where(a => a.EntityType == nameof(ExamPaperReceipt))
            .OrderBy(a => a.Id)
            .ToListAsync();
        Assert.Equal(2, audits.Count);
        Assert.Equal(AuditAction.Created, audits[0].Action);
        Assert.Equal(AuditAction.Updated, audits[1].Action);
        Assert.Contains("تصحيح خطأ", audits[1].Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ClosedYearBackstopBlocksWritesToClosedYear()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        (int teacherId, int assignmentId) = await db.SeedBaselineAsync();
        db.Calendar.Closed = true;

        var repo = new EfExamPaperReceiptRepository(db.Factory, db.Scope);
        BusinessRuleException ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            repo.RecordReceiptAsync(new RecordExamPaperReceiptCommand(
                SchoolYear: Year,
                CycleCode: Cycle,
                Semester: "1",
                Section: "1AC-1",
                LevelCode: "1AC",
                SubjectCode: "MATH",
                SubjectLabel: "الرياضيات",
                AssignmentId: assignmentId,
                TeacherId: teacherId,
                TeacherNameSnapshot: "الأستاذ أحمد",
                ExamNumber: 1,
                ExpectedExamCount: 2,
                ActorUserId: 7,
                ActorUserName: "principal",
                ExpectedUpdatedAt: null)));

        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, ex.Code);
    }

    private sealed class TestDatabase : IAsyncDisposable
    {
        private TestDatabase(Pencil2DbContextFactory factory, AmbientDbScope scope, string dbPath, MutableCalendarSnapshot calendar)
        {
            Factory = factory;
            Scope = scope;
            DbPath = dbPath;
            Calendar = calendar;
        }

        public Pencil2DbContextFactory Factory { get; }
        public AmbientDbScope Scope { get; }
        public string DbPath { get; }
        public MutableCalendarSnapshot Calendar { get; }

        public static async Task<TestDatabase> CreateAsync()
        {
            byte[] key = RandomNumberGenerator.GetBytes(32);
            string dbPath = Path.Combine(
                Path.GetTempPath(), "pencil2-exam-receipt-" + Guid.NewGuid().ToString("N") + ".db");

            var clock = new FixedClock();
            var calendar = new MutableCalendarSnapshot();
            var factory = new Pencil2DbContextFactory(
                dbPath,
                () => (byte[])key.Clone(),
                true,
                clock,
                new FixedUser(),
                snapshotAccessor: () => calendar);

            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await db.Database.MigrateAsync();
            }

            return new TestDatabase(factory, new AmbientDbScope(factory), dbPath, calendar);
        }

        public async Task<(int TeacherId, int AssignmentId)> SeedBaselineAsync()
        {
            await using Pencil2DbContext db = Factory.CreateDbContext();
            await db.Database.ExecuteSqlRawAsync(
                """
                INSERT OR IGNORE INTO cycles (code, label_ar, sort_order, is_active, created_at, updated_at)
                VALUES ('secondary_collegial', 'الثانوي الإعدادي', 2, 1, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');

                INSERT OR IGNORE INTO education_levels (level_code, cycle_code, label_ar, sort_order, is_active, is_wildcard, created_at, updated_at)
                VALUES ('1AC', 'secondary_collegial', 'الأولى إعدادي', 1, 1, 0, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');

                INSERT OR IGNORE INTO education_subjects (subject_code, label_ar, sort_order, is_active, created_at, updated_at)
                VALUES ('MATH', 'الرياضيات', 1, 1, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');

                INSERT OR IGNORE INTO sections (section_code, raw_name, normalized_name, normalizer_version, cycle_code, school_year, level_code, is_active, created_at, updated_at)
                VALUES ('1AC-1', '1AC-1', '1ac-1', 1, 'secondary_collegial', '2026/2027', '1AC', 1, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');
                """);

            var teacher = new Teacher
            {
                SchoolYear = Year,
                FullName = "الأستاذ أحمد",
                Ppr = "P-100",
            };
            db.Teachers.Add(teacher);
            await db.SaveChangesAsync();

            var assignment = new TeacherTeachingAssignment
            {
                TeacherId = teacher.Id,
                SchoolYear = Year,
                CycleCode = Cycle,
                LevelCode = "1AC",
                Section = "1AC-1",
                SubjectCode = "MATH",
                SubjectLabel = "الرياضيات",
                Source = "manual",
                DecisionSource = AssignmentDecisionSource.PrincipalDecision,
                Confidence = AssignmentConfidence.Confirmed,
                IsActive = true,
            };
            db.Set<TeacherTeachingAssignment>().Add(assignment);
            await db.SaveChangesAsync();

            return (teacher.Id, assignment.Id);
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

    private sealed class FixedClock : TimeProvider
    {
        private long _ticks;
        public override DateTimeOffset GetUtcNow() =>
            new DateTimeOffset(2026, 11, 20, 12, 0, 0, TimeSpan.Zero)
                .AddSeconds(Interlocked.Increment(ref _ticks));
    }

    private sealed class FixedUser : ICurrentUser
    {
        public long? UserId => 7;
        public string? UserName => "principal";
    }

    private sealed class MutableCalendarSnapshot : ISchoolYearCalendarSnapshot
    {
        public bool Closed { get; set; }
        public bool IsClosed(string schoolYear) => Closed;
    }
}
