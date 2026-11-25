using System.Data.Common;
using System.Globalization;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Pencil2.Application.Grades;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Encryption;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Data;

public sealed class GradeAuditAndUniquenessTests
{
    private const string Year = "2025/2026";
    private const string CycleCode = "qualifiant";

    private static async Task<(Pencil2DbContextFactory Factory, string DbPath)> CreateDatabaseAsync(
        DbCommandInterceptor? interceptor = null)
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = Path.Combine(
            Path.GetTempPath(), $"pencil2-grades-audit-{Guid.NewGuid():N}.db");
        var factory = new Pencil2DbContextFactory(dbPath, () => (byte[])key.Clone(), true);

        await using (Pencil2DbContext db = factory.CreateDbContext())
        {
            await db.Database.MigrateAsync();

            db.Cycles.Add(new Cycle
            {
                Code = CycleCode,
                LabelAr = "تأهيلي",
                IsActive = true,
            });

            db.EducationSubjects.AddRange(
                new EducationSubject { SubjectCode = "MATH", LabelAr = "الرياضيات", IsActive = true },
                new EducationSubject { SubjectCode = "MATH_LEGACY", LabelAr = "رياضيات قديمة", IsActive = true });

            db.Students.Add(new Student
            {
                Code = "S1",
                FullName = "Student 1",
                SchoolYear = Year,
                CycleCode = CycleCode,
                Level = "1",
                SchoolName = "School",
                RegistrationType = "new",
            });

            await db.SaveChangesAsync();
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
    public async Task DeleteAsyncSoftDeletesAndWritesAuditLogAndHidesFromList()
    {
        (Pencil2DbContextFactory factory, string dbPath) = await CreateDatabaseAsync();
        try
        {
            var store = new EfGradeStore(factory);
            var record = new GradeRecord
            {
                SchoolYear = Year,
                CycleCode = CycleCode,
                StudentCode = "S1",
                Subject = "MATH",
                SubjectCode = "MATH",
                Assessment = "EXAM_1",
                Grade = 16.0,
                Semester = "1",
                HasCellValue = true,
            };

            await store.SaveAsync(record, "test-actor");

            GradePage pageBefore = await store.ListAsync(new GradeFilter
            {
                SchoolYear = Year,
                CycleCode = CycleCode,
            });
            GradeRecord inserted = Assert.Single(pageBefore.Rows);
            Assert.Equal(16.0, inserted.Grade);

            // Soft-delete the grade
            await store.DeleteAsync(inserted.Id, "test-actor", "cleaning record");

            // Verify hidden from ListAsync
            GradePage pageAfter = await store.ListAsync(new GradeFilter
            {
                SchoolYear = Year,
                CycleCode = CycleCode,
            });
            Assert.Empty(pageAfter.Rows);

            // Verify DeletedAt is set in DB
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                GradeRecord deleted = await db.Grades.IgnoreQueryFilters().SingleAsync(g => g.Id == inserted.Id);
                Assert.NotNull(deleted.DeletedAt);

                // Verify audit log has Deleted action with reason
                List<AuditLogEntry> auditRows = await db.Set<AuditLogEntry>().AsNoTracking()
                    .Where(a => a.EntityType == nameof(GradeRecord) && a.EntityId == inserted.Id.ToString(CultureInfo.InvariantCulture))
                    .OrderBy(a => a.Id)
                    .ToListAsync();

                Assert.True(auditRows.Count >= 2); // Created + Deleted
                AuditLogEntry deleteEntry = auditRows.Last();
                Assert.Equal(AuditAction.Deleted, deleteEntry.Action);
                Assert.Equal("cleaning record", deleteEntry.Reason);
            }
        }
        finally
        {
            CleanupDatabase(dbPath);
        }
    }

    [Fact]
    public async Task AuditReaderRestoresSoftDeletedGrade()
    {
        (Pencil2DbContextFactory factory, string dbPath) = await CreateDatabaseAsync();
        try
        {
            var store = new EfGradeStore(factory);
            var record = new GradeRecord
            {
                SchoolYear = Year,
                CycleCode = CycleCode,
                StudentCode = "S1",
                Subject = "MATH",
                SubjectCode = "MATH",
                Assessment = "EXAM_1",
                Grade = 17.5,
                Semester = "1",
                HasCellValue = true,
            };

            await store.SaveAsync(record, "test-actor");

            GradePage pageBefore = await store.ListAsync(new GradeFilter
            {
                SchoolYear = Year,
                CycleCode = CycleCode,
            });
            GradeRecord inserted = Assert.Single(pageBefore.Rows);

            await store.DeleteAsync(inserted.Id, "test-actor", "test delete");

            // Restore via AuditReader
            var reader = new AuditReader(factory);
            bool restored = await reader.RestoreAsync(
                nameof(GradeRecord),
                inserted.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
                "accidental deletion");
            Assert.True(restored);

            // Verify restored in ListAsync
            GradePage pageRestored = await store.ListAsync(new GradeFilter
            {
                SchoolYear = Year,
                CycleCode = CycleCode,
            });
            GradeRecord restoredRow = Assert.Single(pageRestored.Rows);
            Assert.Equal(17.5, restoredRow.Grade);
            Assert.Null(restoredRow.DeletedAt);

            // Verify audit log has Restored action
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                List<AuditLogEntry> auditRows = await db.Set<AuditLogEntry>().AsNoTracking()
                    .Where(a => a.EntityType == nameof(GradeRecord) && a.EntityId == inserted.Id.ToString(CultureInfo.InvariantCulture))
                    .OrderBy(a => a.Id)
                    .ToListAsync();

                AuditLogEntry restoreEntry = auditRows.Last();
                Assert.Equal(AuditAction.Restored, restoreEntry.Action);
                Assert.Equal("accidental deletion", restoreEntry.Reason);
            }
        }
        finally
        {
            CleanupDatabase(dbPath);
        }
    }

    [Fact]
    public async Task SoftDeletedGradeAllowsReenteringSameCell()
    {
        (Pencil2DbContextFactory factory, string dbPath) = await CreateDatabaseAsync();
        try
        {
            var store = new EfGradeStore(factory);
            var record1 = new GradeRecord
            {
                SchoolYear = Year,
                CycleCode = CycleCode,
                StudentCode = "S1",
                Subject = "MATH",
                SubjectCode = "MATH",
                Assessment = "EXAM_1",
                Grade = 11.0,
                Semester = "1",
                HasCellValue = true,
            };

            await store.SaveAsync(record1, "test-actor");

            GradePage page1 = await store.ListAsync(new GradeFilter { SchoolYear = Year, CycleCode = CycleCode });
            GradeRecord inserted1 = Assert.Single(page1.Rows);

            // Soft delete
            await store.DeleteAsync(inserted1.Id, "test-actor", "delete first");

            // Re-enter new grade for same cell
            var record2 = new GradeRecord
            {
                SchoolYear = Year,
                CycleCode = CycleCode,
                StudentCode = "S1",
                Subject = "MATH",
                SubjectCode = "MATH",
                Assessment = "EXAM_1",
                Grade = 19.0,
                Semester = "1",
                HasCellValue = true,
            };

            // Must not throw unique constraint violation
            await store.SaveAsync(record2, "test-actor");

            GradePage page2 = await store.ListAsync(new GradeFilter { SchoolYear = Year, CycleCode = CycleCode });
            GradeRecord inserted2 = Assert.Single(page2.Rows);
            Assert.Equal(19.0, inserted2.Grade);
            Assert.NotEqual(inserted1.Id, inserted2.Id);

            // Confirm database has both rows: one soft-deleted, one active
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                List<GradeRecord> all = await db.Grades.IgnoreQueryFilters()
                    .Where(g => g.StudentCode == "S1")
                    .OrderBy(g => g.Id)
                    .ToListAsync();
                Assert.Equal(2, all.Count);
                Assert.NotNull(all[0].DeletedAt);
                Assert.Null(all[1].DeletedAt);
            }
        }
        finally
        {
            CleanupDatabase(dbPath);
        }
    }

    [Fact]
    public async Task SoftDeletedLegacyGradeAllowsReenteringSameCell()
    {
        (Pencil2DbContextFactory factory, string dbPath) = await CreateDatabaseAsync();
        try
        {
            var store = new EfGradeStore(factory);
            var record1 = new GradeRecord
            {
                SchoolYear = Year,
                CycleCode = CycleCode,
                StudentCode = "S1",
                Subject = "MATH_LEGACY",
                SubjectCode = null,
                Assessment = null,
                Grade = 10.0,
                Semester = "1",
                HasCellValue = true,
            };

            await store.SaveAsync(record1, "test-actor");

            GradePage page1 = await store.ListAsync(new GradeFilter { SchoolYear = Year, CycleCode = CycleCode });
            GradeRecord inserted1 = Assert.Single(page1.Rows);

            // Soft delete
            await store.DeleteAsync(inserted1.Id, "test-actor", "delete legacy");

            // Re-enter new legacy grade for same cell
            var record2 = new GradeRecord
            {
                SchoolYear = Year,
                CycleCode = CycleCode,
                StudentCode = "S1",
                Subject = "MATH_LEGACY",
                SubjectCode = null,
                Assessment = null,
                Grade = 14.0,
                Semester = "1",
                HasCellValue = true,
            };

            // Must not throw unique constraint violation
            await store.SaveAsync(record2, "test-actor");

            GradePage page2 = await store.ListAsync(new GradeFilter { SchoolYear = Year, CycleCode = CycleCode });
            GradeRecord inserted2 = Assert.Single(page2.Rows);
            Assert.Equal(14.0, inserted2.Grade);
            Assert.NotEqual(inserted1.Id, inserted2.Id);
        }
        finally
        {
            CleanupDatabase(dbPath);
        }
    }

    [Fact]
    public async Task InterleavedSaveCoreAsyncLeavesOneLiveRowWithSecondValue()
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = Path.Combine(
            Path.GetTempPath(), $"pencil2-grades-interleaved-{Guid.NewGuid():N}.db");

        var latchInterceptor = new ConcurrentInsertLatchInterceptor();

        // Factory 1 with latch interceptor for operation A
        var factoryA = new Pencil2DbContextFactory(
            dbPath, () => (byte[])key.Clone(), true);
        // Factory 2 for operation B
        var factoryB = new Pencil2DbContextFactory(
            dbPath, () => (byte[])key.Clone(), true);

        try
        {
            await using (Pencil2DbContext db = factoryA.CreateDbContext())
            {
                await db.Database.MigrateAsync();

                db.Cycles.Add(new Cycle
                {
                    Code = CycleCode,
                    LabelAr = "تأهيلي",
                    IsActive = true,
                });

                db.EducationSubjects.Add(new EducationSubject
                {
                    SubjectCode = "MATH_LEGACY",
                    LabelAr = "رياضيات قديمة",
                    IsActive = true,
                });

                db.Students.Add(new Student
                {
                    Code = "S1",
                    FullName = "Student 1",
                    SchoolYear = Year,
                    CycleCode = CycleCode,
                    Level = "1",
                    SchoolName = "School",
                    RegistrationType = "new",
                });

                await db.SaveChangesAsync();
            }

            // Create store A with a custom options builder containing latchInterceptor
            var optionsA = new DbContextOptionsBuilder<Pencil2DbContext>()
                .UseSqlite(SqliteConnectionFactory.BuildConnectionString(dbPath))
                .AddInterceptors(
                    new SqlitePragmaInterceptor(() => (byte[])key.Clone(), true),
                    new AuditSaveChangesInterceptor(TimeProvider.System, SystemCurrentUser.Instance),
                    latchInterceptor)
                .Options;

            var customFactoryA = new CustomTestDbContextFactory(optionsA);
            var storeA = new EfGradeStore(customFactoryA);
            var storeB = new EfGradeStore(factoryB);

            var recordA = new GradeRecord
            {
                SchoolYear = Year,
                CycleCode = CycleCode,
                StudentCode = "S1",
                Subject = "MATH_LEGACY",
                SubjectCode = null,
                Assessment = null,
                Grade = 18.0,
                Semester = "2",
                HasCellValue = true,
            };

            var recordB = new GradeRecord
            {
                SchoolYear = Year,
                CycleCode = CycleCode,
                StudentCode = "S1",
                Subject = "MATH_LEGACY",
                SubjectCode = null,
                Assessment = null,
                Grade = 12.0,
                Semester = "2",
                HasCellValue = true,
            };

            // Start Operation A in background.
            // On its first SELECT on grades (Phase 3), latchInterceptor will pause Operation A
            // until Operation B has completed and inserted recordB.
            Task taskA = Task.Run(async () =>
            {
                await storeA.SaveAsync(recordA, "actor-A");
            });

            // Wait until Operation A has read Phase 3
            await latchInterceptor.FirstReadCompleted.Task;

            // Operation B runs completely, inserting recordB with grade 12.0
            await storeB.SaveAsync(recordB, "actor-B");

            // Allow Operation A to continue: its SaveChangesAsync will hit unique constraint,
            // retry once as update, and succeed with grade 18.0
            latchInterceptor.AllowOperationAToSave.SetResult(true);

            await taskA;

            // Verify exactly one live row exists with value 18.0
            await using (Pencil2DbContext db = factoryB.CreateDbContext())
            {
                List<GradeRecord> liveRows = await db.Grades.Where(g => g.StudentCode == "S1").ToListAsync();
                GradeRecord single = Assert.Single(liveRows);
                Assert.Equal(18.0, single.Grade);
            }
        }
        finally
        {
            CleanupDatabase(dbPath);
        }
    }

    private sealed class CustomTestDbContextFactory(DbContextOptions<Pencil2DbContext> options)
        : IDbContextFactory<Pencil2DbContext>
    {
        public Pencil2DbContext CreateDbContext() =>
            new(options, TimeProvider.System, SystemCurrentUser.Instance, null);
    }

    private sealed class ConcurrentInsertLatchInterceptor : DbCommandInterceptor
    {
        public TaskCompletionSource<bool> FirstReadCompleted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource<bool> AllowOperationAToSave { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        private int _readCount;

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("FROM \"grades\"", StringComparison.OrdinalIgnoreCase)
                || command.CommandText.Contains("FROM grades", StringComparison.OrdinalIgnoreCase))
            {
                if (Interlocked.Increment(ref _readCount) == 1)
                {
                    // Signal that Operation A has read Phase 3
                    FirstReadCompleted.TrySetResult(true);

                    // Wait until Operation B has completed its save
                    await AllowOperationAToSave.Task.WaitAsync(cancellationToken);
                }
            }

            return await base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}
