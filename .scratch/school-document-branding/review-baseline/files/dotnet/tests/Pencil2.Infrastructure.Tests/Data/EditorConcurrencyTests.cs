using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Data;

public sealed class EditorConcurrencyTests
{
    private static async Task<(Pencil2DbContextFactory Factory, string DbPath)> CreateDatabaseAsync()
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = Path.Combine(Path.GetTempPath(), "pencil2-editor-concurrency-" + Guid.NewGuid().ToString("N") + ".db");
        Pencil2DbContextFactory factory = new(dbPath, () => (byte[])key.Clone(), true);
        using (Pencil2DbContext context = factory.CreateDbContext())
        {
            await context.Database.MigrateAsync();
            context.Cycles.Add(new Cycle { Code = CycleCodes.Qualifiant, LabelAr = "تأهيلي" });
            context.EducationLevels.Add(new EducationLevel { LevelCode = "1", CycleCode = CycleCodes.Qualifiant, LabelAr = "الأولى" });
            context.Sections.Add(new Section
            {
                SectionCode = "TC-1",
                RawName = "TC-1",
                NormalizedName = "tc1",
                CycleCode = CycleCodes.Qualifiant,
                LevelCode = "1",
                SchoolYear = "2025/2026"
            });
            context.Students.Add(new Student
            {
                Code = "ST001",
                FullName = "Ahmed Alami",
                SchoolYear = "2025/2026",
                CycleCode = CycleCodes.Qualifiant,
                Level = "1",
                Section = "TC-1",
                Status = StudentStatus.Active,
                RegistrationType = "new"
            });
            context.Teachers.Add(new Teacher
            {
                FullName = "Prof Test",
                SchoolYear = "2025/2026"
            });
            await context.SaveChangesAsync();
        }

        return (factory, dbPath);
    }

    private static void CleanupDatabase(string dbPath)
    {
        TestDb.ClearPool(dbPath);
        string[] suffixes = ["", "-wal", "-shm", "-journal"];
        foreach (string suffix in suffixes)
        {
            string path = dbPath + suffix;
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    [Fact]
    public async Task StudentUpdateWithMismatchedUpdatedAtThrowsConcurrentChange()
    {
        (Pencil2DbContextFactory factory, string dbPath) = await CreateDatabaseAsync();
        try
        {
            EfStudentRepository repo = new(factory);
            Student? student = await repo.GetByCodeAsync("ST001", "2025/2026", CycleCodes.Qualifiant);
            Assert.NotNull(student);

            DateTime staleTimestamp = student.UpdatedAt.AddSeconds(-10);
            var updates = new Dictionary<string, object?> { ["full_name"] = "Ahmed Alami Edited" };

            var ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
                repo.UpdateFieldsAsync(student.Id, CycleCodes.Qualifiant, updates, staleTimestamp));
            Assert.Equal("CONCURRENT_CHANGE", ex.Code);
        }
        finally
        {
            CleanupDatabase(dbPath);
        }
    }

    [Fact]
    public async Task TeacherUpdateWithMismatchedUpdatedAtThrowsConcurrentChange()
    {
        (Pencil2DbContextFactory factory, string dbPath) = await CreateDatabaseAsync();
        try
        {
            EfTeacherRepository repo = new(factory);
            IReadOnlyList<Teacher> teachers = repo.List("2025/2026");
            Teacher teacher = Assert.Single(teachers);

            DateTime staleTimestamp = teacher.UpdatedAt.AddSeconds(-10);
            teacher.FullName = "Prof Test Edited";

            var ex = Assert.Throws<BusinessRuleException>(() =>
                repo.Update(teacher, staleTimestamp));
            Assert.Equal("CONCURRENT_CHANGE", ex.Code);
        }
        finally
        {
            CleanupDatabase(dbPath);
        }
    }

    [Fact]
    public async Task ConcurrentUpdateLeavesEntityUntouched()
    {
        (Pencil2DbContextFactory factory, string dbPath) = await CreateDatabaseAsync();
        try
        {
            EfStudentRepository repo = new(factory);
            Student? original = await repo.GetByCodeAsync("ST001", "2025/2026", CycleCodes.Qualifiant);
            Assert.NotNull(original);

            DateTime staleTimestamp = original.UpdatedAt.AddSeconds(-10);
            var updates = new Dictionary<string, object?> { ["full_name"] = "Malicious Overwrite" };

            await Assert.ThrowsAsync<BusinessRuleException>(() =>
                repo.UpdateFieldsAsync(original.Id, CycleCodes.Qualifiant, updates, staleTimestamp));

            Student? reload = await repo.GetByCodeAsync("ST001", "2025/2026", CycleCodes.Qualifiant);
            Assert.NotNull(reload);
            Assert.Equal("Ahmed Alami", reload.FullName);
            Assert.Equal(original.UpdatedAt, reload.UpdatedAt);
        }
        finally
        {
            CleanupDatabase(dbPath);
        }
    }
}
