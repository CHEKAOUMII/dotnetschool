using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Pencil2.Application.Councils;
using Pencil2.Domain.Common;
using Pencil2.Domain.Councils;
using Pencil2.Domain.Grades;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Profile;
using Pencil2.Domain.Students;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Data;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Data;

public sealed class ResultsManagementMigrationUpgradeTests
{
    private const string PreviousMigration = "20261116223500_0026_CompositeAnnualForeignKeysRevised";
    private const string TargetMigration = "20261120193854_0027_ResultsManagementPages";
    private const string SchoolYear = "2026/2027";
    private const string Cycle = CycleCodes.Qualifiant;

    private static DbContextOptions<Pencil2DbContext> CreateSqliteOptions(string path) =>
        new DbContextOptionsBuilder<Pencil2DbContext>()
            .UseSqlite($"Data Source={path};Foreign Keys=True;Pooling=False")
            .Options;

    [Fact]
    public async Task UpgradeFrom0026To0027PreservesExistingRecordsAndEnablesAllFourTables()
    {
        string path = Path.Combine(Path.GetTempPath(), $"pencil2-upgrade-0027-{Guid.NewGuid():N}.db");
        try
        {
            DbContextOptions<Pencil2DbContext> options = CreateSqliteOptions(path);

            const int studentId = 20;
            const int teacherId = 10;
            int assignmentId;

            await using (var db0026 = new Pencil2DbContext(options))
            {
                IMigrator migrator = db0026.Database.GetService<IMigrator>();
                await migrator.MigrateAsync(PreviousMigration);

                IReadOnlyList<string> appliedBefore = (await db0026.Database.GetAppliedMigrationsAsync()).ToList();
                Assert.Contains(PreviousMigration, appliedBefore);
                Assert.DoesNotContain(TargetMigration, appliedBefore);

                db0026.Cycles.Add(new Cycle
                {
                    Code = Cycle,
                    LabelAr = "الثانوي التأهيلي",
                    IsActive = true,
                });
                db0026.EducationLevels.Add(new EducationLevel
                {
                    LevelCode = "2BAC",
                    CycleCode = Cycle,
                    LabelAr = "الثانية باكالوريا",
                    IsActive = true,
                });
                db0026.EducationSubjects.Add(new EducationSubject
                {
                    SubjectCode = "MATH",
                    LabelAr = "الرياضيات",
                    IsActive = true,
                });
                db0026.StreamMasters.AddRange(
                    new StreamMaster { CycleCode = Cycle, StreamCode = "2BACSPF", LabelAr = "علوم فيزيائية", IsActive = true },
                    new StreamMaster { CycleCode = Cycle, StreamCode = "2BACSMA", LabelAr = "علوم رياضية أ", IsActive = true });
                db0026.Sections.Add(new Section
                {
                    SectionCode = "2BACSPF-1",
                    RawName = "2BACSPF-1",
                    NormalizedName = "2bacspf-1",
                    CycleCode = Cycle,
                    LevelCode = "2BAC",
                    StreamCode = "2BACSPF",
                    SchoolYear = SchoolYear,
                    IsActive = true,
                });

                await db0026.SaveChangesAsync();
                // Seed these rows using the columns present before archiving was introduced.
                const string createdAt = "2026-11-01T00:00:00.000Z";
                await db0026.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO students (id, code, full_name, section, level, school_year, cycle_code, status, birth_place, registration_type, school_name, created_at, updated_at)
                    VALUES ({studentId}, 'M2026001', 'أمين العلمي', '2BACSPF-1', '2BAC', {SchoolYear}, {Cycle}, 'active', 'الرباط', 'new', 'المؤسسة', {createdAt}, {createdAt});
                    INSERT INTO teachers (id, full_name, ppr, school_year, is_surplus, is_assigned, active, created_at, updated_at)
                    VALUES ({teacherId}, 'الأستاذة مريم', 'PPR-901', {SchoolYear}, 0, 1, 1, {createdAt}, {createdAt});
                    """);

                var assignment = new TeacherTeachingAssignment
                {
                    TeacherId = teacherId,
                    SchoolYear = SchoolYear,
                    CycleCode = Cycle,
                    LevelCode = "2BAC",
                    Section = "2BACSPF-1",
                    SubjectCode = "MATH",
                    SubjectLabel = "الرياضيات",
                    Source = "manual",
                    DecisionSource = AssignmentDecisionSource.PrincipalDecision,
                    Confidence = AssignmentConfidence.Confirmed,
                    IsActive = true,
                };
                db0026.Set<TeacherTeachingAssignment>().Add(assignment);
                db0026.Grades.Add(new GradeRecord
                {
                    SchoolYear = SchoolYear,
                    CycleCode = Cycle,
                    StudentId = studentId,
                    StudentCode = "M2026001",
                    Section = "2BACSPF-1",
                    Subject = "MATH",
                    SubjectCode = "MATH",
                    Semester = "1",
                    Grade = 16.25,
                });
                await db0026.SaveChangesAsync();
                assignmentId = assignment.Id;
            }

            await using (var db0027 = new Pencil2DbContext(options))
            {
                await db0027.Database.MigrateAsync();

                IReadOnlyList<string> appliedAfter = (await db0027.Database.GetAppliedMigrationsAsync()).ToList();
                Assert.Contains(TargetMigration, appliedAfter);

                // Pre-existing 0026 data survives intact
                Student existingStudent = await db0027.Students.SingleAsync(s => s.Id == studentId);
                Assert.Equal("M2026001", existingStudent.Code);
                Assert.Equal("أمين العلمي", existingStudent.FullName);

                GradeRecord existingGrade = await db0027.Grades.SingleAsync(g => g.StudentCode == "M2026001");
                Assert.Equal(16.25, existingGrade.Grade);

                Teacher existingTeacher = await db0027.Teachers.SingleAsync(t => t.Id == teacherId);
                Assert.Equal("الأستاذة مريم", existingTeacher.FullName);

                TeacherTeachingAssignment existingAssignment = await db0027
                    .Set<TeacherTeachingAssignment>()
                    .SingleAsync(a => a.Id == assignmentId);
                Assert.Equal("MATH", existingAssignment.SubjectCode);

                // All 4 new tables accept valid writes & queries after upgrade
                DateTime now = new(2026, 11, 20, 12, 0, 0, DateTimeKind.Utc);

                var receipt = new ExamPaperReceipt
                {
                    SchoolYear = SchoolYear,
                    CycleCode = Cycle,
                    Semester = "1",
                    Section = "2BACSPF-1",
                    LevelCode = "2BAC",
                    SubjectCode = "MATH",
                    SubjectLabel = "الرياضيات",
                    AssignmentId = assignmentId,
                    TeacherId = teacherId,
                    TeacherNameSnapshot = "الأستاذة مريم",
                    ExamNumber = 1,
                    ExpectedExamCountAtRecord = 2,
                    Status = ExamPaperReceiptStatus.Received,
                    ReceivedAt = now,
                    RecordedByUserId = 1,
                    RecordedByUserName = "principal",
                };
                db0027.ExamPaperReceipts.Add(receipt);
                await db0027.SaveChangesAsync();

                db0027.ExamPaperReceiptEvents.Add(new ExamPaperReceiptEvent
                {
                    ReceiptId = receipt.Id,
                    SchoolYear = SchoolYear,
                    CycleCode = Cycle,
                    Action = ExamPaperReceiptEventActions.Recorded,
                    NewStatus = ExamPaperReceiptStatus.Received,
                    ActorUserId = 1,
                    ActorUserName = "principal",
                    OccurredAt = now,
                });

                var payload = new ClassCouncilSnapshotPayload(
                    SchoolYear, Cycle, "1", "M2026001", "أمين العلمي", studentId, "2BACSPF-1", "2BAC", 1,
                    1, 1, null, "2026-11-20", "current_date", "تاريخ اليوم",
                    16.25, null, 16.25, 1, 1, false, 1, 1, false,
                    "حسن جداً", "حسن جداً", "ناجح", false, null,
                    null, null, null, "لوحة الشرف", false, null, null, "hash-1", []);
                (string snapshotJson, string snapshotHash) = ClassCouncilSnapshotPayload.SerializeAndHash(payload);

                db0027.ClassCouncilDecisions.Add(new ClassCouncilDecision
                {
                    SchoolYear = SchoolYear,
                    CycleCode = Cycle,
                    TermCode = "1",
                    StudentId = studentId,
                    StudentCode = "M2026001",
                    StudentName = "أمين العلمي",
                    SectionCode = "2BACSPF-1",
                    LevelCode = "2BAC",
                    Revision = 1,
                    IsCurrent = true,
                    Status = ClassCouncilDecisionStatus.Approved,
                    DecisionLabel = "لوحة الشرف",
                    InputSnapshotHash = "hash-1",
                    SnapshotJson = snapshotJson,
                    SnapshotHash = snapshotHash,
                    ApprovedByUserId = "1",
                    ApprovedByName = "principal",
                    ApprovedAt = now,
                });

                db0027.StudentOrientations.Add(new StudentOrientation
                {
                    StudentId = studentId,
                    StudentCode = "M2026001",
                    FullName = "أمين العلمي",
                    Section = "2BACSPF-1",
                    Level = "2BAC",
                    OriginStream = "2BACSPF",
                    Choice1 = "2BACSMA",
                    AssignedStream = "2BACSMA",
                    DecisionStatus = OrientationDecisionStatus.Approved,
                    SchoolYear = SchoolYear,
                    CycleCode = Cycle,
                    ApprovedByUserId = 1,
                    ApprovedByName = "principal",
                    ApprovedAtUtc = now,
                });

                await db0027.SaveChangesAsync();
            }

            await using (var verifyDb = new Pencil2DbContext(options))
            {
                Assert.Equal(1, await verifyDb.ExamPaperReceipts.CountAsync());
                Assert.Equal(1, await verifyDb.ExamPaperReceiptEvents.CountAsync());
                Assert.Equal(1, await verifyDb.ClassCouncilDecisions.CountAsync());
                Assert.Equal(1, await verifyDb.StudentOrientations.CountAsync());
            }
        }
        finally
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
        }
    }
}
