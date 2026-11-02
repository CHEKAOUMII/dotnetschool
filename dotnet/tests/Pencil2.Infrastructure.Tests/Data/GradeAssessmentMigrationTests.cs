using System.Data.Common;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Pencil2.Domain.Lookups;
using Pencil2.Infrastructure.Data;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Data;

/// <summary>
/// 0010 adds the assessment columns, the two import-provenance tables and a filtered
/// unique index to a database created by 0009. SQLite has to rebuild the grades table
/// for the new foreign key, so the rows already present must survive both directions.
/// </summary>
public sealed class GradeAssessmentMigrationTests
{
    private const string PreviousMigration = "20261025205958_0009_GradeTeacherResolution";
    private const string GradeMigration = "20261025230951_0010_GradeAssessments";
    private const string Year = "2025/2026";

    private static readonly string[] NewGradeColumns =
    [
        "absence",
        "assessment",
        "import_batch_id",
        "massar_student_id",
        "source_file_name",
        "source_sha256",
        "subject_code",
    ];

    [Fact]
    public async Task PreviousDatabaseMigratesToGradeAssessmentsAndKeepsLegacyRows()
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = Path.Combine(
            Path.GetTempPath(), $"pencil2-grades-migration-{Guid.NewGuid():N}.db");
        var factory = new Pencil2DbContextFactory(
            dbPath, () => (byte[])key.Clone(), true);
        try
        {
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                IMigrator migrator = db.Database.GetService<IMigrator>();
                await migrator.MigrateAsync(PreviousMigration);
                IReadOnlyList<string> applied = (await db.Database.GetAppliedMigrationsAsync()).ToList();
                Assert.Contains(PreviousMigration, applied);
                Assert.DoesNotContain(GradeMigration, applied);
                Assert.DoesNotContain("subject_code", await ColumnsAsync(db, "grades"));
                Assert.Null(await ScalarAsync(
                    db,
                    "SELECT name FROM sqlite_master WHERE type = 'table' AND name = 'grade_import_batches';"));

                db.Cycles.Add(new Cycle { Code = "C", LabelAr = "C", IsActive = true });
                db.EducationSubjects.Add(new EducationSubject
                {
                    SubjectCode = "SUB1",
                    LabelAr = "مادة",
                    IsActive = true,
                });
                await db.SaveChangesAsync();

                // Two pre-import rows: one legacy assessment-suffix row and one plain row.
                await db.Database.ExecuteSqlRawAsync(
                    """
                    INSERT INTO grades
                        (school_year, cycle_code, student_code, section, subject, grade, semester,
                         teacher_id, teacher_name)
                    VALUES
                        ({0}, 'C', 'S1', 'A', 'SUB1', 12.5, 'S1', NULL, 'legacy teacher'),
                        ({0}, 'C', 'S2', 'A', 'SUB1', 9, 'S1', NULL, 'legacy teacher');
                    """,
                    Year);
            }

            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                IMigrator migrator = db.Database.GetService<IMigrator>();
                await migrator.MigrateAsync(GradeMigration);
                IReadOnlyList<string> applied = (await db.Database.GetAppliedMigrationsAsync()).ToList();
                Assert.Contains(GradeMigration, applied);

                IReadOnlyList<string> columns = await ColumnsAsync(db, "grades");
                foreach (string column in NewGradeColumns)
                {
                    Assert.Contains(column, columns);
                }

                Assert.Equal(
                    "grade_import_batches",
                    (string?)await ScalarAsync(
                        db,
                        "SELECT name FROM sqlite_master WHERE type = 'table' AND name = 'grade_import_batches';"));
                Assert.Equal(
                    "grade_import_changes",
                    (string?)await ScalarAsync(
                        db,
                        "SELECT name FROM sqlite_master WHERE type = 'table' AND name = 'grade_import_changes';"));

                Assert.Equal(12.5d, Convert.ToDouble(
                    await ScalarAsync(db, "SELECT grade FROM grades WHERE student_code = 'S1';"),
                    CultureInfo.InvariantCulture));
                Assert.Equal(
                    1L,
                    Convert.ToInt64(
                        await ScalarAsync(
                            db,
                            """
                            SELECT COUNT(*) FROM grades
                            WHERE student_code = 'S1'
                              AND subject_code IS NULL
                              AND assessment IS NULL
                              AND absence IS NULL
                              AND import_batch_id IS NULL;
                            """),
                        CultureInfo.InvariantCulture));

                string? indexSql = (string?)await ScalarAsync(
                    db,
                    """
                    SELECT sql FROM sqlite_master
                    WHERE type = 'index'
                      AND name = 'IX_grades_school_year_student_code_subject_code_assessment_semester';
                    """);
                Assert.NotNull(indexSql);
                Assert.Contains("UNIQUE", indexSql, StringComparison.OrdinalIgnoreCase);
                Assert.Contains(
                    "subject_code IS NOT NULL AND assessment IS NOT NULL",
                    indexSql,
                    StringComparison.OrdinalIgnoreCase);

                Assert.Contains(
                    await ForeignKeysAsync(db, "grades"),
                    fk => fk.From == "import_batch_id"
                        && fk.Table == "grade_import_batches"
                        && fk.OnDelete == "RESTRICT");

                // The filtered index admits several legacy rows with NULL assessment keys,
                // rejects a duplicate new-style cell, and the batch FK stays enforced.
                await db.Database.ExecuteSqlRawAsync(
                    """
                    INSERT INTO grades
                        (school_year, cycle_code, student_code, section, subject, grade, semester,
                         subject_code, assessment, massar_student_id, source_file_name, source_sha256)
                    VALUES
                        ({0}, 'C', 'S1', 'A', 'SUB1', 7.25, 'S1',
                         'SUB1', 'EXAM_1', 1001, 'notes.xlsx', 'abc');
                    """,
                    Year);

                await Assert.ThrowsAnyAsync<SqliteException>(() => db.Database.ExecuteSqlRawAsync(
                    """
                    INSERT INTO grades
                        (school_year, cycle_code, student_code, section, subject, grade, semester,
                         subject_code, assessment)
                    VALUES
                        ({0}, 'C', 'S1', 'A', 'SUB1', 8, 'S1', 'SUB1', 'EXAM_1');
                    """,
                    Year));

                await Assert.ThrowsAnyAsync<SqliteException>(() => db.Database.ExecuteSqlRawAsync(
                    """
                    INSERT INTO grades
                        (school_year, cycle_code, student_code, subject, semester, import_batch_id)
                    VALUES
                        ({0}, 'C', 'S3', 'SUB1', 'S1', 999);
                    """,
                    Year));

                int batchId = Convert.ToInt32(
                    await ScalarAsync(
                        db,
                        """
                        INSERT INTO grade_import_batches
                            (school_year, cycle_code, subject_code, semester, file_name, created_at,
                             inserted, updated)
                        VALUES
                            (@p0, 'C', 'SUB1', 'S1', 'notes.xlsx', '2026-10-25T00:00:00Z', 1, 0)
                        RETURNING id;
                        """,
                        Year),
                    CultureInfo.InvariantCulture);
                await db.Database.ExecuteSqlRawAsync(
                    """
                    INSERT INTO grade_import_changes (batch_id, grade_id, action, new_grade)
                    VALUES ({0}, 1, 'insert', 7.25);
                    """,
                    batchId);
                await Assert.ThrowsAnyAsync<SqliteException>(() => db.Database.ExecuteSqlRawAsync(
                    """
                    INSERT INTO grade_import_changes (batch_id, grade_id, action)
                    VALUES ({0}, 1, 'delete');
                    """,
                    batchId));
            }

            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                IMigrator migrator = db.Database.GetService<IMigrator>();
                await migrator.MigrateAsync(PreviousMigration);
                IReadOnlyList<string> applied = (await db.Database.GetAppliedMigrationsAsync()).ToList();
                Assert.DoesNotContain(GradeMigration, applied);

                IReadOnlyList<string> columns = await ColumnsAsync(db, "grades");
                foreach (string column in NewGradeColumns)
                {
                    Assert.DoesNotContain(column, columns);
                }

                Assert.Null(await ScalarAsync(
                    db,
                    "SELECT name FROM sqlite_master WHERE type = 'table' AND name = 'grade_import_batches';"));
                Assert.Null(await ScalarAsync(
                    db,
                    "SELECT name FROM sqlite_master WHERE type = 'table' AND name = 'grade_import_changes';"));
                Assert.DoesNotContain(
                    await ForeignKeysAsync(db, "grades"),
                    fk => fk.From == "import_batch_id");

                // Rolling back drops the assessment columns but cannot tell imported rows
                // apart afterwards, so all three rows survive as legacy-shaped rows.
                Assert.Equal(3L, Convert.ToInt64(
                    await ScalarAsync(db, "SELECT COUNT(*) FROM grades;"),
                    CultureInfo.InvariantCulture));
                Assert.Equal(12.5d, Convert.ToDouble(
                    await ScalarAsync(
                        db,
                        "SELECT grade FROM grades WHERE student_code = 'S1' AND teacher_name IS NOT NULL;"),
                    CultureInfo.InvariantCulture));
                Assert.Equal("legacy teacher", (string?)await ScalarAsync(
                    db,
                    "SELECT teacher_name FROM grades WHERE student_code = 'S1' AND teacher_name IS NOT NULL;"));
                Assert.Equal(7.25d, Convert.ToDouble(
                    await ScalarAsync(
                        db,
                        "SELECT grade FROM grades WHERE student_code = 'S1' AND teacher_name IS NULL;"),
                    CultureInfo.InvariantCulture));
                Assert.Equal(0L, await ForeignKeyCheckCountAsync(db));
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

    private static async Task<object?> ScalarAsync(Pencil2DbContext db, string sql, params object?[] parameters)
    {
        await db.Database.OpenConnectionAsync();
        await using DbCommand command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = sql;
        for (int i = 0; i < parameters.Length; i++)
        {
            DbParameter parameter = command.CreateParameter();
            parameter.ParameterName = $"@p{i}";
            parameter.Value = parameters[i] ?? DBNull.Value;
            command.Parameters.Add(parameter);
        }

        return await command.ExecuteScalarAsync();
    }

    private static async Task<IReadOnlyList<string>> ColumnsAsync(Pencil2DbContext db, string table)
    {
        await db.Database.OpenConnectionAsync();
        await using DbCommand command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = $"PRAGMA table_info('{table}');";
        await using DbDataReader reader = await command.ExecuteReaderAsync();
        List<string> columns = [];
        while (await reader.ReadAsync())
        {
            columns.Add(reader.GetString(reader.GetOrdinal("name")));
        }

        return columns;
    }

    private static async Task<long> ForeignKeyCheckCountAsync(Pencil2DbContext db)
    {
        await db.Database.OpenConnectionAsync();
        await using DbCommand command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = "PRAGMA foreign_key_check;";
        await using DbDataReader reader = await command.ExecuteReaderAsync();
        long count = 0;
        while (await reader.ReadAsync())
        {
            count++;
        }

        return count;
    }

    private static async Task<List<(string From, string Table, string OnDelete)>> ForeignKeysAsync(
        Pencil2DbContext db, string table)
    {
        await db.Database.OpenConnectionAsync();
        await using DbCommand command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = $"PRAGMA foreign_key_list('{table}');";
        await using DbDataReader reader = await command.ExecuteReaderAsync();
        List<(string, string, string)> keys = [];
        while (await reader.ReadAsync())
        {
            keys.Add((
                reader.GetString(reader.GetOrdinal("from")),
                reader.GetString(reader.GetOrdinal("table")),
                reader.GetString(reader.GetOrdinal("on_delete"))));
        }

        return keys;
    }
}
