using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.ImportCenter;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.Infrastructure.Tests.ImportCenter;

public sealed class StudentsCommitterTests
{
    private static void SafeDeleteDb(string dbPath)
    {
        SqliteConnection.ClearAllPools();
        string[] suffixes = ["", "-wal", "-shm", "-journal"];
        foreach (string suffix in suffixes)
        {
            string path = dbPath + suffix;
            if (File.Exists(path))
            {
                try
                {
                    File.Delete(path);
                }
                catch
                {
                    // Ignore transient lock during test teardown
                }
            }
        }
    }

    [Fact]
    public async Task StudentsCommitterInsertsStudentsAndReturnsFullySaved()
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = Path.Combine(Path.GetTempPath(), $"pencil2-import-{Guid.NewGuid():N}.db");
        Pencil2DbContextFactory factory = new(dbPath, () => key, true);

        try
        {
            using (Pencil2DbContext context = factory.CreateDbContext())
            {
                await context.Database.MigrateAsync();
            }

            EfStudentRepository repo = new(factory);
            StudentsCommitter committer = new(repo);

            var importContext = new ImportContext(
                SchoolYear: "2025-2026",
                InstitutionCode: "LYCEE_IBN_SINA",
                CycleCode: "qualifiant",
                ActorUserId: 1);

            var validRows = new List<ImportRow>
            {
                new(1, new Dictionary<string, string?>
                {
                    ["code"] = "S0001001",
                    ["first_name"] = "يوسف",
                    ["family_name"] = "بنعلي",
                    ["section"] = "1BACSE-1",
                    ["level"] = "1BAC",
                    ["gender"] = "ذكر"
                }),
                new(2, new Dictionary<string, string?>
                {
                    ["code"] = "S0001002",
                    ["first_name"] = "مريم",
                    ["family_name"] = "الفاسي",
                    ["section"] = "1BACSE-1",
                    ["level"] = "1BAC",
                    ["gender"] = "أنثى"
                })
            };

            var review = new ImportReviewReport(
                Kind: ImportKind.MassarStudents,
                FileName: "students.xlsx",
                TotalRows: 2,
                ValidRows: 2,
                Rejects: Array.Empty<RowReject>(),
                UnmappableCodes: Array.Empty<string>(),
                CanCommit: true);

            var result = await committer.CommitAsync(validRows, review, importContext);

            Assert.Equal(2, result.CommittedRows);
            Assert.Equal(0, result.SkippedRows);
            Assert.Equal(ImportSaveState.FullySaved, result.SaveState);

            var fetched = await repo.GetByCodeAsync("S0001001", "2025-2026", "qualifiant");
            Assert.NotNull(fetched);
            Assert.Equal("يوسف بنعلي", fetched.FullName);
            Assert.Equal("1BACSE-1", fetched.Section);
        }
        finally
        {
            SafeDeleteDb(dbPath);
        }
    }

    [Fact]
    public async Task StudentsCommitterReportsCrossCycleSkipped()
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = Path.Combine(Path.GetTempPath(), $"pencil2-crosscycle-{Guid.NewGuid():N}.db");
        Pencil2DbContextFactory factory = new(dbPath, () => key, true);

        try
        {
            using (Pencil2DbContext context = factory.CreateDbContext())
            {
                await context.Database.MigrateAsync();
            }

            EfStudentRepository repo = new(factory);

            // Pre-insert student in cycle "qualifiant"
            await repo.InsertAsync(new Student
            {
                Code = "CROSS001",
                FullName = "طالب في التأهيلي",
                SchoolYear = "2025-2026",
                CycleCode = "qualifiant",
                Level = "1BAC"
            });

            StudentsCommitter committer = new(repo);

            // Try to import same student code under cycle "collegial"
            var importContext = new ImportContext(
                SchoolYear: "2025-2026",
                InstitutionCode: "COLLEGE_AL_MANSAR",
                CycleCode: "collegial",
                ActorUserId: 1);

            var validRows = new List<ImportRow>
            {
                new(1, new Dictionary<string, string?>
                {
                    ["code"] = "CROSS001",
                    ["first_name"] = "طالب",
                    ["family_name"] = "التأهيلي",
                    ["section"] = "1AC-1",
                    ["level"] = "1AC"
                })
            };

            var review = new ImportReviewReport(
                Kind: ImportKind.MassarStudents,
                FileName: "students.xlsx",
                TotalRows: 1,
                ValidRows: 1,
                Rejects: Array.Empty<RowReject>(),
                UnmappableCodes: Array.Empty<string>(),
                CanCommit: true);

            var result = await committer.CommitAsync(validRows, review, importContext);

            // Should skip the cross-cycle student to preserve cycle isolation
            Assert.Equal(0, result.CommittedRows);
            Assert.Equal(1, result.SkippedRows);
            Assert.Contains(result.Rejects, r => r.Code == "CYCLE_MISMATCH");
        }
        finally
        {
            SafeDeleteDb(dbPath);
        }
    }
}
