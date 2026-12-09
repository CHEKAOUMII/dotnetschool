using System.Data.Common;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Importing;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Data;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Data;

public sealed class ArchivingCorrespondenceAndImportIntegrityMigrationTests
{
    private const string Migration0033 = "20261206014040_0033_AcademicIntegrity";
    private const string Migration0034 = "20261206153449_0034_ArchivingCorrespondenceAndImportIntegrity";
    private const string Year2026 = "2026/2027";
    private const string Year2025 = "2025/2026";

    private sealed class FixedUser(long id) : ICurrentUser
    {
        public long? UserId => id;
        public string? UserName => "schema-tester";
    }

    private static (string DbPath, Pencil2DbContextFactory Factory) CreateEncryptedFactory(
        string prefix,
        ICurrentUser? user = null)
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = Path.Combine(Path.GetTempPath(), $"pencil2-m0034-{prefix}-{Guid.NewGuid():N}.db");
        var factory = new Pencil2DbContextFactory(
            dbPath,
            () => (byte[])key.Clone(),
            encryptionEnabled: true,
            currentUser: user);
        return (dbPath, factory);
    }

    private static void DeleteDatabase(string dbPath)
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

    private static async Task<object?> ScalarAsync(Pencil2DbContext db, string sql)
    {
        await db.Database.OpenConnectionAsync();
        await using DbCommand cmd = db.Database.GetDbConnection().CreateCommand();
        cmd.CommandText = sql;
        object? result = await cmd.ExecuteScalarAsync();
        return result is DBNull ? null : result;
    }

    private static async Task<List<string>> GetForeignKeyViolationsAsync(Pencil2DbContext db)
    {
        await db.Database.OpenConnectionAsync();
        await using DbCommand cmd = db.Database.GetDbConnection().CreateCommand();
        cmd.CommandText = "PRAGMA foreign_key_check;";
        await using DbDataReader reader = await cmd.ExecuteReaderAsync();
        var rows = new List<string>();
        while (await reader.ReadAsync())
        {
            rows.Add($"{reader.GetString(0)}:{reader.GetInt64(1)}->{reader.GetString(2)}");
        }

        return rows;
    }

    private static async Task SeedLookupsAsync(Pencil2DbContext db)
    {
        await db.Database.ExecuteSqlRawAsync(
            """
            INSERT OR IGNORE INTO cycles (code, label_ar, sort_order, is_active, created_at, updated_at)
            VALUES
                ('primary', 'الابتدائي', 1, 1, '2026-09-01T00:00:00.000Z', '2026-09-01T00:00:00.000Z'),
                ('secondary_collegial', 'الثانوي الإعدادي', 2, 1, '2026-09-01T00:00:00.000Z', '2026-09-01T00:00:00.000Z'),
                ('secondary_qualifiant', 'الثانوي التأهيلي', 3, 1, '2026-09-01T00:00:00.000Z', '2026-09-01T00:00:00.000Z');

            INSERT OR IGNORE INTO education_subjects (subject_code, label_ar, sort_order, is_active, created_at, updated_at)
            VALUES ('MATH', 'الرياضيات', 1, 1, '2026-09-01T00:00:00.000Z', '2026-09-01T00:00:00.000Z');
            """);
    }

    [Fact]
    public async Task UpgradeFrom0033ClassifiesUnambiguousLegacyLettersLeavesAmbiguousUnassignedAndRoundTrips()
    {
        var (dbPath, factory) = CreateEncryptedFactory("upgrade-roundtrip");
        try
        {
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await SqliteMigrationRunner.MigrateToAsync(db, Migration0033);
                await SeedLookupsAsync(db);

                await db.Database.ExecuteSqlRawAsync(
                    """
                    INSERT INTO students (id, code, full_name, family_name, birth_place, level, school_name, school_year, status, registration_type, cycle_code, created_at, updated_at, deleted_at)
                    VALUES
                        (10, 'SYN-STU-01', 'تلميذ اصطناعي 1', 'عائلة 1', 'الرباط', '1AC', 'إعدادية', '2026/2027', 'active', 'new', 'secondary_collegial', '2026-09-01T08:00:00.000Z', '2026-09-01T08:00:00.000Z', NULL),
                        (11, 'SYN-STU-DEL', 'تلميذ محذوف', 'عائلة 2', 'الرباط', '1AC', 'إعدادية', '2026/2027', 'active', 'new', 'secondary_collegial', '2026-09-01T08:00:00.000Z', '2026-09-01T08:00:00.000Z', '2026-09-02T08:00:00.000Z');

                    INSERT INTO teachers (id, school_year, full_name, ppr, is_surplus, is_assigned, active, created_at, updated_at, deleted_at)
                    VALUES
                        (20, '2026/2027', 'أستاذ اصطناعي 1', 'PPR-001', 0, 1, 1, '2026-09-01T08:00:00.000Z', '2026-09-01T08:00:00.000Z', NULL),
                        (21, '2026/2027', 'أستاذ محذوف', 'PPR-DEL', 0, 0, 1, '2026-09-01T08:00:00.000Z', '2026-09-01T08:00:00.000Z', '2026-09-02T08:00:00.000Z');

                    INSERT INTO grade_import_batches (id, school_year, cycle_code, subject_code, file_name, created_at, inserted, updated)
                    VALUES (50, '2026/2027', 'secondary_collegial', 'MATH', 'notes.xlsx', '2026-09-03T10:00:00.000Z', 4, 1);

                    INSERT INTO import_batches (id, actor_user_id, kind, school_year, cycle_code, executor_instance_id, started_at_utc, finished_at_utc, status, committed_count, skipped_count, rejected_count, grade_batch_id, raw_coverage)
                    VALUES
                        (70, 1, 'grades', '2026/2027', 'secondary_collegial', 'exec-1', '2026-09-03T10:00:00.000Z', '2026-09-03T10:01:00.000Z', 'Succeeded', 5, 0, 0, 50, 'not_captured'),
                        (71, 1, 'students', '2026/2027', 'secondary_collegial', 'exec-1', '2026-09-03T10:02:00.000Z', '2026-09-03T10:03:00.000Z', 'NoOp', 0, 2, 0, NULL, 'not_captured');

                    -- Transfers:
                    -- 101: arrival, 1 live letter + 1 soft-deleted letter -> resolved (single live initial authoritative)
                    -- 102: arrival, clean 3-step renewal chain -> resolved (1003 initial->1004 renewal->1005 renewal authoritative)
                    -- 103: departure, 2 live letters -> AMBIGUOUS (no authoritative guessed)
                    -- 104: arrival, 2 live letters where earlier was never dispatched -> AMBIGUOUS
                    -- 105: arrival, 2 live letters where earlier was already received -> AMBIGUOUS
                    INSERT INTO student_massar_transfers (id, student_code, family_name, given_name, direction, transfer_date, transfer_type, origin_school, receiving_school, other_directorate, other_academy, level, school_year, cycle_code, created_at, updated_at)
                    VALUES
                        (101, 'S-101', 'F101', 'G101', 'arrival',   '2026-09-01', 'فردي', 'أصل 1', 'مؤسستنا', 'مديرية', 'أكاديمية', '1AC', '2026/2027', 'secondary_collegial', '2026-09-01T08:00:00.000Z', '2026-09-01T08:00:00.000Z'),
                        (102, 'S-102', 'F102', 'G102', 'arrival',   '2026-09-01', 'فردي', 'أصل 2', 'مؤسستنا', 'مديرية', 'أكاديمية', '1AC', '2026/2027', 'secondary_collegial', '2026-09-01T08:00:00.000Z', '2026-09-01T08:00:00.000Z'),
                        (103, 'S-103-SECRET', 'SECRET-FAM-103', 'SECRET-GIV-103', 'departure', '2026-09-01', 'فردي', 'مؤسستنا', 'استقبال 3', 'مديرية', 'أكاديمية', '1AC', '2026/2027', 'secondary_collegial', '2026-09-01T08:00:00.000Z', '2026-09-01T08:00:00.000Z'),
                        (104, 'S-104-SECRET', 'SECRET-FAM-104', 'SECRET-GIV-104', 'arrival',   '2026-09-01', 'فردي', 'أصل 4', 'مؤسستنا', 'مديرية', 'أكاديمية', '1AC', '2026/2027', 'secondary_collegial', '2026-09-01T08:00:00.000Z', '2026-09-01T08:00:00.000Z'),
                        (105, 'S-105-SECRET', 'SECRET-FAM-105', 'SECRET-GIV-105', 'arrival',   '2026-09-01', 'فردي', 'أصل 5', 'مؤسستنا', 'مديرية', 'أكاديمية', '1AC', '2026/2027', 'secondary_collegial', '2026-09-01T08:00:00.000Z', '2026-09-01T08:00:00.000Z');

                    INSERT INTO school_file_letters (id, transfer_id, batch_id, reference, letter_date, recipient_school, recipient_directorate, recipient_academy, student_code, student_name, section, dispatch_reference, dispatched_on, receipt_reference, received_on, created_at, updated_at, deleted_at)
                    VALUES
                        (1001, 101, '00000000-0000-0000-0000-000000001001', 'REF-101-A', '2026-09-05', 'أصل 1', 'مديرية', 'أكاديمية', 'S-101', 'اسم 101', '1AC-1', 'D-101', '2026-09-06', NULL, NULL, '2026-09-05T08:00:00.000Z', '2026-09-06T08:00:00.000Z', NULL),
                        (1002, 101, '00000000-0000-0000-0000-000000001002', 'REF-101-DEL', '2026-09-04', 'أصل 1', 'مديرية', 'أكاديمية', 'S-101', 'اسم 101', '1AC-1', NULL, NULL, NULL, NULL, '2026-09-04T08:00:00.000Z', '2026-09-04T09:00:00.000Z', '2026-09-04T09:00:00.000Z'),

                        (1003, 102, '00000000-0000-0000-0000-000000001003', 'REF-102-1', '2026-09-05', 'أصل 2', 'مديرية', 'أكاديمية', 'S-102', 'اسم 102', '1AC-1', 'D-102-1', '2026-09-06', NULL, NULL, '2026-09-05T08:00:00.000Z', '2026-09-06T08:00:00.000Z', NULL),
                        (1004, 102, '00000000-0000-0000-0000-000000001004', 'REF-102-2', '2026-09-10', 'أصل 2', 'مديرية', 'أكاديمية', 'S-102', 'اسم 102', '1AC-1', 'D-102-2', '2026-09-11', NULL, NULL, '2026-09-10T08:00:00.000Z', '2026-09-11T08:00:00.000Z', NULL),
                        (1005, 102, '00000000-0000-0000-0000-000000001005', 'REF-102-3', '2026-09-15', 'أصل 2', 'مديرية', 'أكاديمية', 'S-102', 'اسم 102', '1AC-1', NULL, NULL, NULL, NULL, '2026-09-15T08:00:00.000Z', '2026-09-15T08:00:00.000Z', NULL),

                        (1006, 103, '00000000-0000-0000-0000-000000001006', 'REF-103-1', '2026-09-05', 'استقبال 3', 'مديرية', 'أكاديمية', 'S-103-SECRET', 'SECRET-NAME-103', '1AC-1', 'D-103-1', '2026-09-06', NULL, NULL, '2026-09-05T08:00:00.000Z', '2026-09-06T08:00:00.000Z', NULL),
                        (1007, 103, '00000000-0000-0000-0000-000000001007', 'REF-103-2', '2026-09-08', 'استقبال 3', 'مديرية', 'أكاديمية', 'S-103-SECRET', 'SECRET-NAME-103', '1AC-1', NULL, NULL, NULL, NULL, '2026-09-08T08:00:00.000Z', '2026-09-08T08:00:00.000Z', NULL),

                        (1008, 104, '00000000-0000-0000-0000-000000001008', 'REF-104-1', '2026-09-05', 'أصل 4', 'مديرية', 'أكاديمية', 'S-104-SECRET', 'SECRET-NAME-104', '1AC-1', NULL, NULL, NULL, NULL, '2026-09-05T08:00:00.000Z', '2026-09-05T08:00:00.000Z', NULL),
                        (1009, 104, '00000000-0000-0000-0000-000000001009', 'REF-104-2', '2026-09-08', 'أصل 4', 'مديرية', 'أكاديمية', 'S-104-SECRET', 'SECRET-NAME-104', '1AC-1', NULL, NULL, NULL, NULL, '2026-09-08T08:00:00.000Z', '2026-09-08T08:00:00.000Z', NULL),

                        (1010, 105, '00000000-0000-0000-0000-000000001010', 'REF-105-1', '2026-09-05', 'أصل 5', 'مديرية', 'أكاديمية', 'S-105-SECRET', 'SECRET-NAME-105', '1AC-1', 'D-105-1', '2026-09-06', 'R-105-1', '2026-09-07', '2026-09-05T08:00:00.000Z', '2026-09-07T08:00:00.000Z', NULL),
                        (1011, 105, '00000000-0000-0000-0000-000000001011', 'REF-105-2', '2026-09-10', 'أصل 5', 'مديرية', 'أكاديمية', 'S-105-SECRET', 'SECRET-NAME-105', '1AC-1', NULL, NULL, NULL, NULL, '2026-09-10T08:00:00.000Z', '2026-09-10T08:00:00.000Z', NULL);
                    """);
            }

            // Upgrade 0033 -> 0034
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await SqliteMigrationRunner.MigrateToAsync(db, Migration0034);

                Assert.Equal("ok", await ScalarAsync(db, "PRAGMA integrity_check;"));
                Assert.Empty(await GetForeignKeyViolationsAsync(db));

                // Archiving columns added without touching legacy DeletedAt
                Student liveStudent = await db.Students.IgnoreQueryFilters().SingleAsync(s => s.Id == 10);
                Student deletedStudent = await db.Students.IgnoreQueryFilters().SingleAsync(s => s.Id == 11);
                Assert.Null(liveStudent.ArchivedAt);
                Assert.Null(liveStudent.DeletedAt);
                Assert.Null(deletedStudent.ArchivedAt);
                Assert.NotNull(deletedStudent.DeletedAt);

                Teacher liveTeacher = await db.Teachers.IgnoreQueryFilters().SingleAsync(t => t.Id == 20);
                Teacher deletedTeacher = await db.Teachers.IgnoreQueryFilters().SingleAsync(t => t.Id == 21);
                Assert.Null(liveTeacher.ArchivedAt);
                Assert.Null(liveTeacher.DeletedAt);
                Assert.Null(deletedTeacher.ArchivedAt);
                Assert.NotNull(deletedTeacher.DeletedAt);

                // Verify letter classification
                Dictionary<int, SchoolFileLetter> letters = await db.SchoolFileLetters
                    .IgnoreQueryFilters()
                    .AsNoTracking()
                    .ToDictionaryAsync(l => l.Id);

                Assert.Equal(11, letters.Count);

                // Transfer 101: single live letter -> initial + authoritative; deleted row -> initial + non-authoritative
                Assert.Equal(SchoolFileLetterIssuanceKind.Initial, letters[1001].IssuanceKind);
                Assert.True(letters[1001].IsAuthoritative);
                Assert.Null(letters[1001].SupersedesLetterId);
                Assert.Equal(SchoolFileLetterIssuanceKind.Initial, letters[1002].IssuanceKind);
                Assert.False(letters[1002].IsAuthoritative);
                Assert.Null(letters[1002].SupersedesLetterId);

                // Transfer 102: clean 3-step renewal chain
                Assert.Equal(SchoolFileLetterIssuanceKind.Initial, letters[1003].IssuanceKind);
                Assert.False(letters[1003].IsAuthoritative);
                Assert.Null(letters[1003].SupersedesLetterId);

                Assert.Equal(SchoolFileLetterIssuanceKind.Renewal, letters[1004].IssuanceKind);
                Assert.False(letters[1004].IsAuthoritative);
                Assert.Equal(1003, letters[1004].SupersedesLetterId);

                Assert.Equal(SchoolFileLetterIssuanceKind.Renewal, letters[1005].IssuanceKind);
                Assert.True(letters[1005].IsAuthoritative);
                Assert.Equal(1004, letters[1005].SupersedesLetterId);

                // Transfers 103, 104, 105: ambiguous -> NO authoritative row and NO guessed supersedes link
                foreach (int ambiguousLetterId in new[] { 1006, 1007, 1008, 1009, 1010, 1011 })
                {
                    SchoolFileLetter row = letters[ambiguousLetterId];
                    Assert.Equal(SchoolFileLetterIssuanceKind.Initial, row.IssuanceKind);
                    Assert.False(row.IsAuthoritative);
                    Assert.Null(row.SupersedesLetterId);
                }

                // Ambiguous transfers logged to audit_log without PII
                List<AuditLogEntry> reviewEntries = await db.AuditLog
                    .AsNoTracking()
                    .Where(a => a.EntityType == nameof(StudentTransfer)
                        && a.Reason != null
                        && a.Reason.Contains("migration_0034"))
                    .OrderBy(a => a.EntityId)
                    .ToListAsync();

                Assert.Equal(["103", "104", "105"], reviewEntries.Select(e => e.EntityId).ToArray());
                foreach (AuditLogEntry review in reviewEntries)
                {
                    Assert.Equal(CycleCodes.Collegial, review.CycleCode);
                    Assert.NotNull(review.AfterJson);
                    Assert.DoesNotContain("SECRET", review.AfterJson, StringComparison.OrdinalIgnoreCase);
                    using JsonDocument doc = JsonDocument.Parse(review.AfterJson);
                    Assert.True(doc.RootElement.GetProperty("needs_authoritative_review").GetBoolean());
                    Assert.Equal(2, doc.RootElement.GetProperty("live_letter_count").GetInt32());
                }

                // Sequence high-water marks preserved
                Assert.True(Convert.ToInt64(await ScalarAsync(db, "SELECT seq FROM sqlite_sequence WHERE name = 'school_file_letters';"), CultureInfo.InvariantCulture) >= 1011);
                Assert.True(Convert.ToInt64(await ScalarAsync(db, "SELECT seq FROM sqlite_sequence WHERE name = 'import_batches';"), CultureInfo.InvariantCulture) >= 71);
            }

            // Downgrade 0034 -> 0033
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await SqliteMigrationRunner.MigrateToAsync(db, Migration0033);

                Assert.Equal("ok", await ScalarAsync(db, "PRAGMA integrity_check;"));
                Assert.Empty(await GetForeignKeyViolationsAsync(db));
                Assert.Equal(0L, Convert.ToInt64(await ScalarAsync(db, "SELECT COUNT(*) FROM pragma_table_xinfo('students') WHERE name = 'archived_at';"), CultureInfo.InvariantCulture));
                Assert.Equal(0L, Convert.ToInt64(await ScalarAsync(db, "SELECT COUNT(*) FROM pragma_table_xinfo('teachers') WHERE name = 'archived_at';"), CultureInfo.InvariantCulture));
                Assert.Equal(11L, Convert.ToInt64(await ScalarAsync(db, "SELECT COUNT(*) FROM school_file_letters;"), CultureInfo.InvariantCulture));
                Assert.Equal(2L, Convert.ToInt64(await ScalarAsync(db, "SELECT COUNT(*) FROM import_batches;"), CultureInfo.InvariantCulture));
            }

            // Re-upgrade 0033 -> 0034
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await SqliteMigrationRunner.MigrateToAsync(db, Migration0034);
                Assert.Equal("ok", await ScalarAsync(db, "PRAGMA integrity_check;"));
                Assert.Empty(await GetForeignKeyViolationsAsync(db));
                Assert.Equal(11, await db.SchoolFileLetters.IgnoreQueryFilters().CountAsync());
            }
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task ArchivedStudentAndTeacherRetainUniqueIdentityBarriersAndCanBeReopened()
    {
        var (dbPath, factory) = CreateEncryptedFactory("archive-uniqueness");
        try
        {
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await SqliteMigrationRunner.MigrateAsync(db);
                await SeedLookupsAsync(db);

                var student = new Student
                {
                    Code = "SYN-CODE-1",
                    FullName = "تلميذ للأرشفة",
                    BirthPlace = "الدار البيضاء",
                    Level = "1AC",
                    SchoolName = "إعدادية",
                    SchoolYear = Year2026,
                    CycleCode = CycleCodes.Collegial,
                };
                var teacher = new Teacher
                {
                    SchoolYear = Year2026,
                    FullName = "أستاذ للأرشفة",
                    Ppr = "PPR-ARCHIVE-1",
                };
                db.Students.Add(student);
                db.Teachers.Add(teacher);
                await db.SaveChangesAsync();

                DateTime archivedAt = new(2026, 10, 15, 12, 30, 0, DateTimeKind.Utc);
                student.ArchivedAt = archivedAt;
                teacher.ArchivedAt = archivedAt;
                await db.SaveChangesAsync();

                Assert.True(student.IsArchived);
                Assert.Null(student.DeletedAt);
                Assert.True(teacher.IsArchived);
                Assert.Null(teacher.DeletedAt);
            }

            // Duplicate student code in the same school year is blocked by the archived record.
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                db.Students.Add(new Student
                {
                    Code = "SYN-CODE-1",
                    FullName = "تلميذ مكرر",
                    BirthPlace = "الرباط",
                    Level = "1AC",
                    SchoolName = "إعدادية",
                    SchoolYear = Year2026,
                    CycleCode = CycleCodes.Collegial,
                });
                DbUpdateException studentDup = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
                Assert.IsType<SqliteException>(studentDup.InnerException);
                Assert.Equal(19, ((SqliteException)studentDup.InnerException).SqliteErrorCode);
            }

            // Duplicate non-empty teacher PPR in the same school year is blocked by the archived record.
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                db.Teachers.Add(new Teacher
                {
                    SchoolYear = Year2026,
                    FullName = "أستاذ مكرر",
                    Ppr = "PPR-ARCHIVE-1",
                });
                DbUpdateException teacherDup = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
                Assert.IsType<SqliteException>(teacherDup.InnerException);
                Assert.Equal(19, ((SqliteException)teacherDup.InnerException).SqliteErrorCode);
            }

            // Technical reopen on test copy clears ArchivedAt while keeping DeletedAt null;
            // different school year and blank PPR remain allowed.
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                Student archivedStudent = await db.Students.SingleAsync(s => s.Code == "SYN-CODE-1");
                Teacher archivedTeacher = await db.Teachers.SingleAsync(t => t.Ppr == "PPR-ARCHIVE-1");
                Assert.NotNull(archivedStudent.ArchivedAt);
                Assert.NotNull(archivedTeacher.ArchivedAt);

                archivedStudent.ArchivedAt = null;
                archivedTeacher.ArchivedAt = null;

                db.Students.Add(new Student
                {
                    Code = "SYN-CODE-1",
                    FullName = "تلميذ سنة أخرى",
                    BirthPlace = "الرباط",
                    Level = "1AC",
                    SchoolName = "إعدادية",
                    SchoolYear = Year2025,
                    CycleCode = CycleCodes.Collegial,
                });
                db.Teachers.Add(new Teacher
                {
                    SchoolYear = Year2026,
                    FullName = "أستاذ بدون رقم تأجير",
                    Ppr = null,
                });
                await db.SaveChangesAsync();

                Assert.False(archivedStudent.IsArchived);
                Assert.Null(archivedStudent.DeletedAt);
                Assert.False(archivedTeacher.IsArchived);
                Assert.Null(archivedTeacher.DeletedAt);
            }
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task SchoolFileLetterEnforcesLineageSingleAuthoritativeNoBranchingRollbackAndConcurrency()
    {
        var (dbPath, factory) = CreateEncryptedFactory("letter-constraints");
        try
        {
            int t1Id;
            int t2Id;
            int l1Id;
            int l2Id;

            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await SqliteMigrationRunner.MigrateAsync(db);
                await SeedLookupsAsync(db);

                var t1 = new StudentTransfer
                {
                    StudentCode = "T-L1",
                    FamilyName = "F1",
                    GivenName = "G1",
                    Direction = MovementType.Arrival,
                    TransferDate = new DateOnly(2026, 9, 1),
                    TransferType = "فردي",
                    OriginSchool = "أصل 1",
                    ReceivingSchool = "مؤسستنا",
                    Level = "1AC",
                    SchoolYear = Year2026,
                    CycleCode = CycleCodes.Collegial,
                };
                var t2 = new StudentTransfer
                {
                    StudentCode = "T-L2",
                    FamilyName = "F2",
                    GivenName = "G2",
                    Direction = MovementType.Arrival,
                    TransferDate = new DateOnly(2026, 9, 1),
                    TransferType = "فردي",
                    OriginSchool = "أصل 2",
                    ReceivingSchool = "مؤسستنا",
                    Level = "1AC",
                    SchoolYear = Year2026,
                    CycleCode = CycleCodes.Collegial,
                };
                db.StudentTransfers.AddRange(t1, t2);
                await db.SaveChangesAsync();
                t1Id = t1.Id;
                t2Id = t2.Id;

                var l1 = NewLetter(t1Id, "REF-1", SchoolFileLetterIssuanceKind.Initial, authoritative: true, supersedesId: null);
                db.SchoolFileLetters.Add(l1);
                await db.SaveChangesAsync();
                l1Id = l1.Id;
            }

            // 1. Reject second authoritative letter on the same transfer
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                db.SchoolFileLetters.Add(NewLetter(t1Id, "REF-DUP-AUTH", SchoolFileLetterIssuanceKind.Correction, authoritative: true, supersedesId: l1Id));
                DbUpdateException ex = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
                Assert.Equal(19, Assert.IsType<SqliteException>(ex.InnerException).SqliteErrorCode);
            }

            // 2. Reject invalid SQL-level lineage / self-supersede / cross-transfer predecessor / invalid kind
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                async Task RejectSql(string sql)
                {
                    SqliteException ex = await Assert.ThrowsAsync<SqliteException>(() => db.Database.ExecuteSqlRawAsync(sql));
                    Assert.Equal(19, ex.SqliteErrorCode);
                }

                // Invalid issuance_kind
                await RejectSql($"""
                    INSERT INTO school_file_letters (transfer_id, batch_id, issuance_kind, is_authoritative, supersedes_letter_id, reference, letter_date, recipient_school, recipient_directorate, recipient_academy, student_code, student_name, section, created_at, updated_at)
                    VALUES ({t2Id}, '{Guid.NewGuid()}', 'unknown', 1, NULL, 'R-BAD1', '2026-09-05', 'S', 'D', 'A', 'C', 'N', '1AC-1', '2026-09-05T00:00:00.000Z', '2026-09-05T00:00:00.000Z');
                    """);

                // Initial with non-null supersedes_letter_id
                await RejectSql($"""
                    INSERT INTO school_file_letters (transfer_id, batch_id, issuance_kind, is_authoritative, supersedes_letter_id, reference, letter_date, recipient_school, recipient_directorate, recipient_academy, student_code, student_name, section, created_at, updated_at)
                    VALUES ({t1Id}, '{Guid.NewGuid()}', 'initial', 0, {l1Id}, 'R-BAD2', '2026-09-05', 'S', 'D', 'A', 'C', 'N', '1AC-1', '2026-09-05T00:00:00.000Z', '2026-09-05T00:00:00.000Z');
                    """);

                // Correction without supersedes_letter_id
                await RejectSql($"""
                    INSERT INTO school_file_letters (transfer_id, batch_id, issuance_kind, is_authoritative, supersedes_letter_id, reference, letter_date, recipient_school, recipient_directorate, recipient_academy, student_code, student_name, section, created_at, updated_at)
                    VALUES ({t2Id}, '{Guid.NewGuid()}', 'correction', 1, NULL, 'R-BAD3', '2026-09-05', 'S', 'D', 'A', 'C', 'N', '1AC-1', '2026-09-05T00:00:00.000Z', '2026-09-05T00:00:00.000Z');
                    """);

                // Self-supersede
                await RejectSql($"""
                    INSERT INTO school_file_letters (id, transfer_id, batch_id, issuance_kind, is_authoritative, supersedes_letter_id, reference, letter_date, recipient_school, recipient_directorate, recipient_academy, student_code, student_name, section, created_at, updated_at)
                    VALUES (9999, {t2Id}, '{Guid.NewGuid()}', 'correction', 1, 9999, 'R-SELF', '2026-09-05', 'S', 'D', 'A', 'C', 'N', '1AC-1', '2026-09-05T00:00:00.000Z', '2026-09-05T00:00:00.000Z');
                    """);

                // Cross-transfer supersede (t2 trying to supersede t1's letter l1Id)
                await RejectSql($"""
                    INSERT INTO school_file_letters (transfer_id, batch_id, issuance_kind, is_authoritative, supersedes_letter_id, reference, letter_date, recipient_school, recipient_directorate, recipient_academy, student_code, student_name, section, created_at, updated_at)
                    VALUES ({t2Id}, '{Guid.NewGuid()}', 'correction', 1, {l1Id}, 'R-CROSS', '2026-09-05', 'S', 'D', 'A', 'C', 'N', '1AC-1', '2026-09-05T00:00:00.000Z', '2026-09-05T00:00:00.000Z');
                    """);
            }

            // 3. Valid single-transaction handoff: clear L1 authoritative then insert L2 correction
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await using var tx = await db.Database.BeginTransactionAsync();
                SchoolFileLetter predecessor = await db.SchoolFileLetters.SingleAsync(l => l.Id == l1Id);
                predecessor.IsAuthoritative = false;
                await db.SaveChangesAsync();

                var l2 = NewLetter(t1Id, "REF-CORR-1", SchoolFileLetterIssuanceKind.Correction, authoritative: true, supersedesId: l1Id);
                db.SchoolFileLetters.Add(l2);
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                l2Id = l2.Id;
            }

            // 4. Reject branching a live predecessor into two live successors (even when non-authoritative)
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                db.SchoolFileLetters.Add(NewLetter(t1Id, "REF-FORK", SchoolFileLetterIssuanceKind.Correction, authoritative: false, supersedesId: l1Id));
                DbUpdateException ex = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
                Assert.Equal(19, Assert.IsType<SqliteException>(ex.InnerException).SqliteErrorCode);
            }

            // 5. Failed insert inside transaction restores predecessor's authoritative flag on rollback
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await using var tx = await db.Database.BeginTransactionAsync();
                SchoolFileLetter currentAuth = await db.SchoolFileLetters.SingleAsync(l => l.Id == l2Id);
                Guid existingBatch = currentAuth.BatchId;
                currentAuth.IsAuthoritative = false;
                await db.SaveChangesAsync();

                // Trigger unique (batch_id, transfer_id) failure on successor insert
                var badSuccessor = NewLetter(t1Id, "REF-FAIL", SchoolFileLetterIssuanceKind.Correction, authoritative: true, supersedesId: l2Id);
                badSuccessor.BatchId = existingBatch;
                db.SchoolFileLetters.Add(badSuccessor);
                await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
                await tx.RollbackAsync();
            }

            await using (Pencil2DbContext verify = factory.CreateDbContext())
            {
                SchoolFileLetter persistedL2 = await verify.SchoolFileLetters.AsNoTracking().SingleAsync(l => l.Id == l2Id);
                Assert.True(persistedL2.IsAuthoritative);
            }

            // 6. UpdatedAt concurrency token rejects stale concurrent update on the same authoritative letter
            await using (Pencil2DbContext first = factory.CreateDbContext())
            await using (Pencil2DbContext second = factory.CreateDbContext())
            {
                SchoolFileLetter firstRow = await first.SchoolFileLetters.SingleAsync(l => l.Id == l2Id);
                SchoolFileLetter secondRow = await second.SchoolFileLetters.SingleAsync(l => l.Id == l2Id);

                firstRow.DispatchReference = "OUT-1";
                firstRow.DispatchedOn = new DateOnly(2026, 9, 10);
                await first.SaveChangesAsync();

                secondRow.IsAuthoritative = false;
                await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync());
            }
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task ImportBatchGradeBatchLinkEnforcesCompositeScopeAndUniqueness()
    {
        var (dbPath, factory) = CreateEncryptedFactory("import-batch-scope");
        try
        {
            int gradeBatch2026Collegial;
            int gradeBatch2025Primary;

            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await SqliteMigrationRunner.MigrateAsync(db);
                await SeedLookupsAsync(db);

                var gb1 = new GradeImportBatch
                {
                    SchoolYear = Year2026,
                    CycleCode = CycleCodes.Collegial,
                    SubjectCode = "MATH",
                    FileName = "g1.xlsx",
                    CreatedAt = new DateTime(2026, 10, 1, 9, 0, 0, DateTimeKind.Utc),
                };
                var gb2 = new GradeImportBatch
                {
                    SchoolYear = Year2025,
                    CycleCode = CycleCodes.Primary,
                    SubjectCode = "MATH",
                    FileName = "g2.xlsx",
                    CreatedAt = new DateTime(2026, 10, 1, 9, 5, 0, DateTimeKind.Utc),
                };
                db.GradeImportBatches.AddRange(gb1, gb2);
                await db.SaveChangesAsync();
                gradeBatch2026Collegial = gb1.Id;
                gradeBatch2025Primary = gb2.Id;

                // Valid: null grade_batch_id (even with null year/cycle) and matching grade_batch_id
                db.ImportBatches.Add(NewImportBatch(schoolYear: null, cycleCode: null, gradeBatchId: null));
                db.ImportBatches.Add(NewImportBatch(schoolYear: Year2026, cycleCode: CycleCodes.Collegial, gradeBatchId: gradeBatch2026Collegial));
                await db.SaveChangesAsync();
            }

            // Duplicate non-null grade_batch_id rejected
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                db.ImportBatches.Add(NewImportBatch(Year2026, CycleCodes.Collegial, gradeBatch2026Collegial));
                DbUpdateException ex = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
                Assert.Equal(19, Assert.IsType<SqliteException>(ex.InnerException).SqliteErrorCode);
            }

            // Cross-year link rejected
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                db.ImportBatches.Add(NewImportBatch(Year2026, CycleCodes.Primary, gradeBatch2025Primary));
                DbUpdateException ex = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
                Assert.Equal(19, Assert.IsType<SqliteException>(ex.InnerException).SqliteErrorCode);
            }

            // Cross-cycle link rejected
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                db.ImportBatches.Add(NewImportBatch(Year2025, CycleCodes.Collegial, gradeBatch2025Primary));
                DbUpdateException ex = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
                Assert.Equal(19, Assert.IsType<SqliteException>(ex.InnerException).SqliteErrorCode);
            }

            // Non-null grade_batch_id with null school_year rejected by CHECK
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                db.ImportBatches.Add(NewImportBatch(null, CycleCodes.Primary, gradeBatch2025Primary));
                DbUpdateException ex = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
                Assert.Equal(19, Assert.IsType<SqliteException>(ex.InnerException).SqliteErrorCode);
            }

            // Non-null grade_batch_id with null cycle_code rejected by CHECK
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                db.ImportBatches.Add(NewImportBatch(Year2025, null, gradeBatch2025Primary));
                DbUpdateException ex = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
                Assert.Equal(19, Assert.IsType<SqliteException>(ex.InnerException).SqliteErrorCode);
            }
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Theory]
    [InlineData("missing_scope")]
    [InlineData("scope_mismatch")]
    [InlineData("duplicate_grade_batch")]
    public async Task Migration0034PreflightRefusesCorruptImportBatchGradeLinksAndRollsBackCleanly(string defectKind)
    {
        var (dbPath, factory) = CreateEncryptedFactory($"preflight-{defectKind}");
        try
        {
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await SqliteMigrationRunner.MigrateToAsync(db, Migration0033);
                await SeedLookupsAsync(db);

                await db.Database.ExecuteSqlRawAsync(
                    """
                    INSERT INTO grade_import_batches (id, school_year, cycle_code, subject_code, file_name, created_at, inserted, updated)
                    VALUES (88, '2026/2027', 'secondary_collegial', 'MATH', 'notes.xlsx', '2026-09-03T10:00:00.000Z', 1, 0);
                    """);

                string insertSql = defectKind switch
                {
                    "missing_scope" =>
                        """
                        INSERT INTO import_batches (actor_user_id, kind, school_year, cycle_code, executor_instance_id, started_at_utc, status, committed_count, skipped_count, rejected_count, grade_batch_id, raw_coverage)
                        VALUES (1, 'grades', NULL, 'secondary_collegial', 'exec', '2026-09-03T10:00:00.000Z', 'Succeeded', 1, 0, 0, 88, 'not_captured');
                        """,
                    "scope_mismatch" =>
                        """
                        INSERT INTO import_batches (actor_user_id, kind, school_year, cycle_code, executor_instance_id, started_at_utc, status, committed_count, skipped_count, rejected_count, grade_batch_id, raw_coverage)
                        VALUES (1, 'grades', '2026/2027', 'primary', 'exec', '2026-09-03T10:00:00.000Z', 'Succeeded', 1, 0, 0, 88, 'not_captured');
                        """,
                    "duplicate_grade_batch" =>
                        """
                        INSERT INTO import_batches (actor_user_id, kind, school_year, cycle_code, executor_instance_id, started_at_utc, status, committed_count, skipped_count, rejected_count, grade_batch_id, raw_coverage)
                        VALUES
                            (1, 'grades', '2026/2027', 'secondary_collegial', 'exec', '2026-09-03T10:00:00.000Z', 'Succeeded', 1, 0, 0, 88, 'not_captured'),
                            (1, 'grades', '2026/2027', 'secondary_collegial', 'exec', '2026-09-03T10:01:00.000Z', 'Succeeded', 1, 0, 0, 88, 'not_captured');
                        """,
                    _ => throw new ArgumentOutOfRangeException(nameof(defectKind)),
                };
                await db.Database.ExecuteSqlRawAsync(insertSql);
            }

            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                SqliteException ex = await Assert.ThrowsAsync<SqliteException>(
                    () => SqliteMigrationRunner.MigrateToAsync(db, Migration0034));
                Assert.Contains("migration_0034_preflight", ex.Message, StringComparison.Ordinal);

                IReadOnlyList<string> applied = (await db.Database.GetAppliedMigrationsAsync()).ToList();
                Assert.DoesNotContain(Migration0034, applied);
                Assert.Contains(Migration0033, applied);
            }
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task StudentAuditRedactionMasksPersonalFieldsOnCreateAndUpdateAndKeepsEntityId()
    {
        var (dbPath, factory) = CreateEncryptedFactory("student-redaction", new FixedUser(9));
        try
        {
            int studentId;
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await SqliteMigrationRunner.MigrateAsync(db);
                await SeedLookupsAsync(db);

                var student = new Student
                {
                    Code = "M998877665",
                    FullName = "أمين العلمي",
                    FamilyName = "العلمي",
                    NormalizedFullName = "امين العلمي",
                    NormalizerVersion = 1,
                    BirthDate = new DateOnly(2012, 4, 17),
                    BirthPlace = "فاس",
                    Level = "1AC",
                    SchoolName = "إعدادية الاختبار",
                    SchoolYear = Year2026,
                    CycleCode = CycleCodes.Collegial,
                };
                db.Students.Add(student);
                await db.SaveChangesAsync();
                studentId = student.Id;

                AuditLogEntry created = await db.AuditLog.AsNoTracking()
                    .SingleAsync(a => a.EntityType == nameof(Student) && a.Action == AuditAction.Created);

                Assert.Equal(studentId.ToString(CultureInfo.InvariantCulture), created.EntityId);
                Assert.Null(created.BeforeJson);
                Assert.NotNull(created.AfterJson);
                AssertNoStudentPii(created.AfterJson, "M998877665", "أمين العلمي", "العلمي", "امين العلمي", "2012-04-17", "فاس");
                using (JsonDocument doc = JsonDocument.Parse(created.AfterJson))
                {
                    Assert.Equal(studentId, doc.RootElement.GetProperty(nameof(Student.Id)).GetInt32());
                    Assert.Equal(AuditRedaction.Mask, doc.RootElement.GetProperty(nameof(Student.Code)).GetString());
                    Assert.Equal(AuditRedaction.Mask, doc.RootElement.GetProperty(nameof(Student.FullName)).GetString());
                    Assert.Equal(AuditRedaction.Mask, doc.RootElement.GetProperty(nameof(Student.FamilyName)).GetString());
                    Assert.Equal(AuditRedaction.Mask, doc.RootElement.GetProperty(nameof(Student.NormalizedFullName)).GetString());
                    Assert.Equal(AuditRedaction.Mask, doc.RootElement.GetProperty(nameof(Student.BirthDate)).GetString());
                    Assert.Equal(AuditRedaction.Mask, doc.RootElement.GetProperty(nameof(Student.BirthPlace)).GetString());
                }

                // Update PII fields -> Updated audit entry masks all before/after PII values
                student.Code = "M112233445";
                student.FullName = "سلمى الإدريسي";
                student.FamilyName = "الإدريسي";
                student.NormalizedFullName = "سلمى الادريسي";
                student.BirthDate = new DateOnly(2013, 8, 22);
                student.BirthPlace = "مكناس";
                await db.SaveChangesAsync();

                AuditLogEntry updated = await db.AuditLog.AsNoTracking()
                    .SingleAsync(a => a.EntityType == nameof(Student) && a.Action == AuditAction.Updated);

                Assert.Equal(studentId.ToString(CultureInfo.InvariantCulture), updated.EntityId);
                Assert.NotNull(updated.BeforeJson);
                Assert.NotNull(updated.AfterJson);
                AssertNoStudentPii(updated.BeforeJson, "M998877665", "أمين العلمي", "العلمي", "امين العلمي", "2012-04-17", "فاس");
                AssertNoStudentPii(updated.AfterJson, "M112233445", "سلمى الإدريسي", "الإدريسي", "سلمى الادريسي", "2013-08-22", "مكناس");

                using JsonDocument beforeDoc = JsonDocument.Parse(updated.BeforeJson);
                using JsonDocument afterDoc = JsonDocument.Parse(updated.AfterJson);
                foreach (string prop in new[]
                         {
                             nameof(Student.Code),
                             nameof(Student.FullName),
                             nameof(Student.FamilyName),
                             nameof(Student.NormalizedFullName),
                             nameof(Student.BirthDate),
                             nameof(Student.BirthPlace),
                         })
                {
                    Assert.Equal(AuditRedaction.Mask, beforeDoc.RootElement.GetProperty(prop).GetString());
                    Assert.Equal(AuditRedaction.Mask, afterDoc.RootElement.GetProperty(prop).GetString());
                }

                // Archiving stamps ArchivedAt cleanly without exposing PII
                student.ArchivedAt = new DateTime(2026, 11, 1, 14, 0, 0, DateTimeKind.Utc);
                await db.SaveChangesAsync();

                AuditLogEntry archived = await db.AuditLog.AsNoTracking()
                    .SingleAsync(a => a.EntityType == nameof(Student) && a.Action == AuditAction.Archived);
                Assert.Equal(studentId.ToString(CultureInfo.InvariantCulture), archived.EntityId);
                Assert.NotNull(archived.AfterJson);
                AssertNoStudentPii(archived.AfterJson, "M112233445", "سلمى الإدريسي", "الإدريسي", "سلمى الادريسي", "2013-08-22", "مكناس");
                using JsonDocument archivedDoc = JsonDocument.Parse(archived.AfterJson);
                Assert.True(archivedDoc.RootElement.TryGetProperty(nameof(Student.ArchivedAt), out JsonElement archivedEl));
                Assert.Equal(JsonValueKind.String, archivedEl.ValueKind);
            }
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    private static void AssertNoStudentPii(string json, params string[] forbiddenValues)
    {
        foreach (string value in forbiddenValues)
        {
            Assert.DoesNotContain(value, json, StringComparison.Ordinal);
        }
    }

    private static SchoolFileLetter NewLetter(
        int transferId,
        string reference,
        SchoolFileLetterIssuanceKind kind,
        bool authoritative,
        int? supersedesId) => new()
        {
            TransferId = transferId,
            BatchId = Guid.NewGuid(),
            IssuanceKind = kind,
            IsAuthoritative = authoritative,
            SupersedesLetterId = supersedesId,
            Reference = reference,
            LetterDate = new DateOnly(2026, 9, 5),
            RecipientSchool = "مؤسسة أصل",
            RecipientDirectorate = "مديرية",
            RecipientAcademy = "أكاديمية",
            StudentCode = "SYN-S",
            StudentName = "اسم اصطناعي",
            Section = "1AC-1",
        };

    private static ImportBatch NewImportBatch(string? schoolYear, string? cycleCode, int? gradeBatchId) => new()
    {
        ActorUserId = 1,
        Kind = "grades",
        SchoolYear = schoolYear,
        CycleCode = cycleCode,
        ExecutorInstanceId = "exec-test",
        StartedAtUtc = new DateTime(2026, 10, 1, 10, 0, 0, DateTimeKind.Utc),
        FinishedAtUtc = new DateTime(2026, 10, 1, 10, 1, 0, DateTimeKind.Utc),
        Status = ImportBatchStatus.Succeeded,
        CommittedCount = 1,
        SkippedCount = 0,
        RejectedCount = 0,
        GradeBatchId = gradeBatchId,
        RawCoverage = "not_captured",
    };
}
