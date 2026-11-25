using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Councils;
using Pencil2.Domain.Common;
using Pencil2.Domain.Councils;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Councils;

public sealed class ClassCouncilPersistenceTests
{
    private const string SchoolYear = "2026/2027";
    private const string Cycle = CycleCodes.Qualifiant;

    private static DbContextOptions<Pencil2DbContext> CreateSqliteOptions(string path) =>
        new DbContextOptionsBuilder<Pencil2DbContext>()
            .UseSqlite($"Data Source={path};Foreign Keys=True;Pooling=False")
            .Options;

    [Fact]
    public async Task GuardBlocksModifyingOrDeletingApprovedDecisionAndAllowsTrackedRevision()
    {
        string path = Path.Combine(Path.GetTempPath(), $"pencil2-council-persist-{Guid.NewGuid():N}.db");
        try
        {
            DbContextOptions<Pencil2DbContext> options = CreateSqliteOptions(path);
            await using var db = new Pencil2DbContext(options);
            await db.Database.MigrateAsync();

            await SeedLookupsAndStudentAsync(db, "S1", "أحمد");

            var factory = new SimpleFactory(options);
            var repo = new EfClassCouncilRepository(factory);

            ClassCouncilDecision draft = CreateDecision("S1", "أحمد", "تشجيع", ClassCouncilDecisionStatus.Draft, revision: 1);
            ClassCouncilDecision savedDraft = await repo.UpsertDraftAsync(draft);
            Assert.Equal(ClassCouncilDecisionStatus.Draft, savedDraft.Status);

            savedDraft.Status = ClassCouncilDecisionStatus.Approved;
            savedDraft.ApprovedByUserId = "1";
            savedDraft.ApprovedByName = "principal";
            savedDraft.ApprovedAt = DateTime.UtcNow;
            await repo.ApproveBatchAsync([savedDraft]);

            // Direct mutation of an approved row is blocked by ClassCouncilDecisionGuard
            await using (var checkDb = new Pencil2DbContext(options))
            {
                ClassCouncilDecision tracked = await checkDb.Set<ClassCouncilDecision>().SingleAsync(d => d.Id == savedDraft.Id);
                tracked.DecisionLabel = "قرار معدل بدون مراجعة";
                await Assert.ThrowsAsync<InvalidOperationException>(() => checkDb.SaveChangesAsync());
            }

            // Direct delete of an approved row is blocked
            await using (var deleteDb = new Pencil2DbContext(options))
            {
                ClassCouncilDecision tracked = await deleteDb.Set<ClassCouncilDecision>().SingleAsync(d => d.Id == savedDraft.Id);
                deleteDb.Remove(tracked);
                await Assert.ThrowsAsync<InvalidOperationException>(() => deleteDb.SaveChangesAsync());
            }

            // Tracked revision supersedes v1 and creates v2 atomically
            ClassCouncilDecision rev2 = CreateDecision("S1", "أحمد", "لوحة الشرف", ClassCouncilDecisionStatus.Approved, revision: 2);
            rev2.ApprovedByUserId = "1";
            rev2.ApprovedByName = "principal";
            rev2.ApprovedAt = DateTime.UtcNow;
            rev2.RevisionReason = "تصحيح بعد المداولة";

            ClassCouncilDecision createdRev2 = await repo.SupersedeAndCreateRevisionAsync(savedDraft.Id, rev2);
            Assert.Equal(2, createdRev2.Revision);
            Assert.True(createdRev2.IsCurrent);

            IReadOnlyDictionary<string, StudentCouncilDecisionSummary> summaries =
                await repo.ListApprovedByYearAsync(SchoolYear, Cycle);
            StudentCouncilDecisionSummary summary = Assert.Single(summaries).Value;
            Assert.Equal("لوحة الشرف", summary.DecisionLabel);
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

    private static async Task SeedLookupsAndStudentAsync(Pencil2DbContext db, string studentCode, string name)
    {
        if (!await db.Cycles.AnyAsync(c => c.Code == Cycle))
        {
            db.Cycles.Add(new Cycle { Code = Cycle, LabelAr = "التأهيلي", IsActive = true });
        }

        if (!await db.EducationLevels.AnyAsync(l => l.LevelCode == "2BAC" && l.CycleCode == Cycle))
        {
            db.EducationLevels.Add(new EducationLevel { LevelCode = "2BAC", CycleCode = Cycle, LabelAr = "الثانية باك", IsActive = true });
        }

        if (!await db.Sections.AnyAsync(s => s.SectionCode == "2BACSPF-1" && s.CycleCode == Cycle && s.SchoolYear == SchoolYear))
        {
            db.Sections.Add(new Section
            {
                SectionCode = "2BACSPF-1",
                RawName = "2BACSPF-1",
                NormalizedName = "2bacspf-1",
                CycleCode = Cycle,
                LevelCode = "2BAC",
                SchoolYear = SchoolYear,
                IsActive = true,
            });
        }

        db.Students.Add(new Student
        {
            Code = studentCode,
            FullName = name,
            Section = "2BACSPF-1",
            Level = "2BAC",
            SchoolYear = SchoolYear,
            CycleCode = Cycle,
            Status = StudentStatus.Active,
        });

        await db.SaveChangesAsync();
    }

    private static ClassCouncilDecision CreateDecision(
        string studentCode,
        string studentName,
        string decisionLabel,
        string status,
        int revision)
    {
        var payload = new ClassCouncilSnapshotPayload(
            SchoolYear, Cycle, "1", studentCode, studentName, null, "2BACSPF-1", "2BAC", revision,
            1, 1, null, "2026-11-01", "current_date", "تاريخ اليوم",
            15.0, null, 15.0, 1, 1, false, 1, 1, false,
            "حسن جدا", "حسن جداً", "ناجح", false, null,
            null, null, null, decisionLabel, false, null, null, "input-hash", []);
        (string json, string hash) = ClassCouncilSnapshotPayload.SerializeAndHash(payload);

        return new ClassCouncilDecision
        {
            SchoolYear = SchoolYear,
            CycleCode = Cycle,
            TermCode = "1",
            StudentCode = studentCode,
            StudentName = studentName,
            SectionCode = "2BACSPF-1",
            LevelCode = "2BAC",
            Revision = revision,
            IsCurrent = true,
            Status = status,
            Term1Average = 15.0,
            ClassRank = 1,
            ClassCohortSize = 1,
            LevelRank = 1,
            LevelCohortSize = 1,
            DecisionLabel = decisionLabel,
            InputSnapshotHash = "input-hash",
            SnapshotJson = json,
            SnapshotHash = hash,
            ReviewedByUserId = "1",
            ReviewedByName = "principal",
            ReviewedAt = DateTime.UtcNow,
        };
    }

    private sealed class SimpleFactory(DbContextOptions<Pencil2DbContext> options) : IDbContextFactory<Pencil2DbContext>
    {
        public Pencil2DbContext CreateDbContext() => new(options);
    }
}
