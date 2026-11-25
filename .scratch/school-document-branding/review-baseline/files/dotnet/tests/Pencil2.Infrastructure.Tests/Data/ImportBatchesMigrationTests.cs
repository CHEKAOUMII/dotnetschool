// Import-boundary ticket 03: additive SQLCipher migration. The test upgrades a
// database that already contains grade-import ledger rows and audit history,
// then rolls back, proving old identities/counts/undo links survive and the new
// table stays metadata-only.

using System.Data.Common;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Data;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Data;

public sealed class ImportBatchesMigrationTests
{
    private const string PreviousMigration = "20261102000000_0019_TimetableRevisionAndConcurrency";
    private const string TargetMigration = "20261104090000_0020_ImportBatches";
    private const string Year = "2025/2026";
    private const string CycleCode = "C";

    private static readonly DateTime SeededAt =
        new(2026, 11, 1, 10, 0, 0, DateTimeKind.Utc);

    private static readonly string[] ExpectedIndexColumns = ["school_year", "cycle_code", "started_at_utc"];
    private static readonly string[] ExpectedBatchColumns =
    [
        "actor_user_id", "committed_count", "count_unit", "cycle_code", "error_code",
        "executor_instance_id", "finished_at_utc", "grade_batch_id", "id", "kind",
        "raw_coverage", "rejected_count", "school_year", "skipped_count",
        "source_file_name", "source_sha256", "started_at_utc", "status",
    ];

    [Fact]
    public async Task MigrationAddsMetadataTableWithoutChangingGradeHistory()
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = Path.Combine(
            Path.GetTempPath(), $"pencil2-import-migration-{Guid.NewGuid():N}.db");
        var factory = new Pencil2DbContextFactory(
            dbPath, () => (byte[])key.Clone(), encryptionEnabled: true);

        int gradeBatchId;
        int changeId;
        int gradeId;
        int auditId;

        try
        {
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await db.Database.GetService<IMigrator>().MigrateAsync(PreviousMigration);

                Assert.DoesNotContain(
                    TargetMigration, await db.Database.GetAppliedMigrationsAsync());
                Assert.Null(await TableNameAsync(db, "import_batches"));

                db.Set<Cycle>().Add(new Cycle { Code = CycleCode, LabelAr = "C" });
                db.Set<EducationSubject>().Add(new EducationSubject
                {
                    SubjectCode = "MATH",
                    LabelAr = "Mathematics",
                });
                await db.SaveChangesAsync();

                var gradeBatch = new GradeImportBatch
                {
                    SchoolYear = Year,
                    CycleCode = CycleCode,
                    SubjectCode = "MATH",
                    FileName = "notescc.xlsx",
                    SourceSha256 = "grade-source-hash",
                    ActorUserId = 7,
                    Inserted = 3,
                    Updated = 1,
                    UndoneAt = SeededAt.AddDays(1),
                    CreatedAt = SeededAt,
                };
                db.GradeImportBatches.Add(gradeBatch);
                await db.SaveChangesAsync();
                gradeBatchId = gradeBatch.Id;

                var grade = new GradeRecord
                {
                    SchoolYear = Year,
                    CycleCode = CycleCode,
                    StudentCode = "S1",
                    Subject = "MATH",
                    SubjectCode = "MATH",
                    Assessment = "EXAM_1",
                    Grade = 12.5,
                    ImportBatchId = gradeBatchId,
                };
                db.Grades.Add(grade);
                await db.SaveChangesAsync();
                gradeId = grade.Id;

                var change = new GradeImportChange
                {
                    BatchId = gradeBatchId,
                    GradeId = gradeId,
                    Action = GradeImportChangeActions.Insert,
                    NewGrade = 12.5,
                };
                db.GradeImportChanges.Add(change);

                var audit = new AuditLogEntry
                {
                    UtcAt = SeededAt,
                    ActorUserId = 7,
                    Action = AuditAction.Imported,
                    EntityType = nameof(GradeImportBatch),
                    EntityId = gradeBatchId.ToString(CultureInfo.InvariantCulture),
                    CycleCode = CycleCode,
                    AfterJson = "{\"batchId\":1}",
                };
                db.AuditLog.Add(audit);
                await db.SaveChangesAsync();

                changeId = change.Id;
                auditId = audit.Id;
            }

            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await db.Database.MigrateAsync();

                Assert.Contains(TargetMigration, await db.Database.GetAppliedMigrationsAsync());
                Assert.Equal("import_batches", (string?)await TableNameAsync(db, "import_batches"));
                Assert.Equal(
                    ExpectedIndexColumns,
                    await IndexColumnsAsync(db, "ix_import_batches_school_year_cycle_code_started_at_utc"));
                Assert.Equal(
                    ExpectedBatchColumns,
                    await ColumnNamesAsync(db, "import_batches"));

                GradeImportBatch storedBatch = await db.GradeImportBatches.AsNoTracking()
                    .SingleAsync(row => row.Id == gradeBatchId);
                Assert.Equal("notescc.xlsx", storedBatch.FileName);
                Assert.Equal("grade-source-hash", storedBatch.SourceSha256);
                Assert.Equal(3, storedBatch.Inserted);
                Assert.Equal(1, storedBatch.Updated);
                Assert.Equal(SeededAt.AddDays(1), storedBatch.UndoneAt);

                GradeImportChange storedChange = await db.GradeImportChanges.AsNoTracking()
                    .SingleAsync(row => row.Id == changeId);
                Assert.Equal(gradeBatchId, storedChange.BatchId);
                Assert.Equal(gradeId, storedChange.GradeId);
                Assert.Equal(GradeImportChangeActions.Insert, storedChange.Action);
                Assert.Equal(12.5, storedChange.NewGrade);

                GradeRecord storedGrade = await db.Grades.AsNoTracking()
                    .SingleAsync(row => row.Id == gradeId);
                Assert.Equal(gradeBatchId, storedGrade.ImportBatchId);
                Assert.Equal(12.5, storedGrade.Grade);

                AuditLogEntry storedAudit = await db.AuditLog.AsNoTracking()
                    .SingleAsync(row => row.Id == auditId);
                Assert.Equal(nameof(GradeImportBatch), storedAudit.EntityType);
                Assert.Equal(
                    gradeBatchId.ToString(CultureInfo.InvariantCulture), storedAudit.EntityId);
                Assert.Equal("{\"batchId\":1}", storedAudit.AfterJson);
            }

            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await db.Database.GetService<IMigrator>().MigrateAsync(PreviousMigration);

                Assert.DoesNotContain(
                    TargetMigration, await db.Database.GetAppliedMigrationsAsync());
                Assert.Null(await TableNameAsync(db, "import_batches"));
                Assert.Equal(
                    1L,
                    Convert.ToInt64(
                        await ScalarAsync(db, "SELECT COUNT(*) FROM grade_import_batches;"),
                        CultureInfo.InvariantCulture));
                Assert.Equal(
                    1L,
                    Convert.ToInt64(
                        await ScalarAsync(db, "SELECT COUNT(*) FROM grade_import_changes;"),
                        CultureInfo.InvariantCulture));
                Assert.Equal(
                    1L,
                    Convert.ToInt64(
                        await ScalarAsync(db, "SELECT COUNT(*) FROM grades;"),
                        CultureInfo.InvariantCulture));
                Assert.Equal(
                    1L,
                    Convert.ToInt64(
                        await ScalarAsync(
                            db, "SELECT COUNT(*) FROM audit_log WHERE id = @p0;", auditId),
                        CultureInfo.InvariantCulture));
            }
        }
        finally
        {
            TestDb.ClearPool(dbPath);
            foreach (string suffix in new[] { string.Empty, "-wal", "-shm", "-journal" })
            {
                string path = dbPath + suffix;
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
        }
    }

    private static async Task<object?> TableNameAsync(Pencil2DbContext db, string table)
    {
        return await ScalarAsync(
            db,
            "SELECT name FROM sqlite_master WHERE type = 'table' AND name = @p0;",
            table);
    }

    private static async Task<List<string>> ColumnNamesAsync(Pencil2DbContext db, string table)
    {
        List<string> names = [];
        await db.Database.OpenConnectionAsync();
        await using DbCommand command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = $"SELECT name FROM pragma_table_info('{table}') ORDER BY name;";
        await using DbDataReader reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            names.Add(reader.GetString(0));
        }

        return names;
    }

    private static async Task<List<string>> IndexColumnsAsync(
        Pencil2DbContext db, string indexName)
    {
        List<string> names = [];
        await db.Database.OpenConnectionAsync();
        await using DbCommand command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText =
            $"SELECT name FROM pragma_index_info('{indexName}') ORDER BY seqno;";
        await using DbDataReader reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            names.Add(reader.GetString(0));
        }

        return names;
    }

    private static async Task<object?> ScalarAsync(
        Pencil2DbContext db, string sql, params object[] parameters)
    {
        await db.Database.OpenConnectionAsync();
        await using DbCommand command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = sql;
        for (int index = 0; index < parameters.Length; index++)
        {
            DbParameter parameter = command.CreateParameter();
            parameter.ParameterName = $"@p{index}";
            parameter.Value = parameters[index];
            command.Parameters.Add(parameter);
        }

        return await command.ExecuteScalarAsync();
    }
}
