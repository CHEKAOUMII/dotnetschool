// Independent acceptance tests for Pencil2 unified plan item 1 & database standards:
// Full-schema synthetic SQLCipher/WAL encrypted backup and restore verification:
// - SHA-256 fingerprint verification and tampered-copy refusal
// - Independent read-only decryption and key-rotation / portable recovery-key restore
// - PRAGMA integrity_check and PRAGMA foreign_key_check
// - Exact primary key ID preservation, sqlite_sequence high-water mark preservation,
//   and cross-table relational & historical data fidelity across cycles and data school years.
// Never touches any real user database; all files live in isolated temp directories.

using System.Data.Common;
using System.Globalization;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Pencil2.Infrastructure.Backup;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Encryption;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Backup;

public sealed class EncryptedBackupRestoreIntegrityAcceptanceTests
{
    private static readonly string[] TrackedTables =
    [
        "users",
        "school_years",
        "cycles",
        "education_levels",
        "education_subjects",
        "sections",
        "teachers",
        "teacher_cycle_affiliations",
        "teacher_teaching_assignments",
        "work_certificates",
        "students",
        "student_files",
        "student_movements",
        "student_massar_transfers",
        "school_file_letters",
        "grade_import_batches",
        "grades",
        "grade_import_changes",
        "import_batches",
        "absences",
        "absence_days",
        "correspondence",
        "audit_log",
    ];

    private static readonly string[] SequenceTables =
    [
        "students",
        "teachers",
        "grades",
        "grade_import_batches",
        "grade_import_changes",
        "import_batches",
        "student_movements",
        "student_massar_transfers",
        "school_file_letters",
        "work_certificates",
        "absences",
        "absence_days",
        "correspondence",
    ];

    [Fact]
    public async Task EncryptedBackupAndInPlaceRestorePreservesHashIntegrityForeignKeysIdsSequencesAndHistory()
    {
        string dir = NewTempDir("inplace");
        string dbPath = Path.Combine(dir, "pencil2.db");
        string keyFilePath = Path.Combine(dir, "keys.json");

        try
        {
            var keys = new DatabaseKeyManager(dir, dbPath: dbPath);
            _ = keys.Initialize("Synthetic-Pass-1!");
            byte[] key = keys.UnlockWithDpapi();

            await CreateAndSeedFullSchemaDatabaseAsync(dbPath, key);
            DatabaseSnapshot beforeBackup = await CaptureSnapshotAsync(dbPath, key);
            Assert.Equal("wal", beforeBackup.JournalMode);
            Assert.False(string.IsNullOrWhiteSpace(beforeBackup.CipherVersion));
            Assert.Equal("ok", beforeBackup.IntegrityCheck);
            Assert.Empty(beforeBackup.ForeignKeyViolations);
            Assert.True(beforeBackup.Sequences["students"] >= 250, "Expected deleted high-water mark to remain in sqlite_sequence.");

            var backupService = new EncryptedBackupService(
                dbPath, dir, () => (byte[])key.Clone(), keyFilePath: keyFilePath);
            BackupManifest manifest = await backupService.CreateBackupAsync(BackupReason.Manual);
            string backupPath = Path.Combine(dir, "backups", manifest.FileName);

            // 1. Fingerprint and independent read-only decryption checks.
            Assert.True(manifest.Encrypted);
            Assert.True(File.Exists(backupPath));
            Assert.True(File.Exists(backupPath + ".manifest.json"));
            Assert.True(File.Exists(backupPath + ".keys.json"));
            Assert.Equal(ComputeSha256(backupPath), manifest.Sha256, StringComparer.OrdinalIgnoreCase);
            Assert.True(SqliteConnectionFactory.TryValidateKeyReadOnly(backupPath, key));
            Assert.Equal("ok", SqliteConnectionFactory.IntegrityCheckReadOnly(backupPath, key));

            BackupValidationResult validation = await backupService.ValidateBackupAsync(backupPath);
            Assert.True(validation.IsValid, validation.Error);
            Assert.Equal(manifest.Sha256, validation.Manifest?.Sha256);

            // 2. Mutate the live database after backup (simulating later drift/writes).
            await MutateLiveDatabaseAfterBackupAsync(dbPath, key);
            DatabaseSnapshot mutated = await CaptureSnapshotAsync(dbPath, key);
            Assert.NotEqual(beforeBackup.RowCounts["students"], mutated.RowCounts["students"]);

            // 3. Restore from encrypted backup.
            await backupService.RestoreBackupAsync(backupPath);
            Assert.True(SqliteConnectionFactory.TryValidateKey(dbPath, key));

            // 4. Verify integrity, FK check, IDs, relationships, history, and sequences.
            DatabaseSnapshot afterRestore = await CaptureSnapshotAsync(dbPath, key);
            AssertSnapshotsEquivalent(beforeBackup, afterRestore);

            // 5. Verify post-restore inserts respect preserved sqlite_sequence high-water marks (no ID reuse).
            await AssertPostRestoreSequenceHighWaterMarksAsync(dbPath, key, beforeBackup.Sequences);
        }
        finally
        {
            Cleanup(dir);
        }
    }

    [Fact]
    public async Task EncryptedBackupPortableRestoreWithRecoveryKeyAndPasswordRotationPreservesRelationalIntegrity()
    {
        string sourceDir = NewTempDir("portable-src");
        string exportDir = NewTempDir("portable-export");
        string destDir = NewTempDir("portable-dst");
        string sourceDbPath = Path.Combine(sourceDir, "pencil2.db");
        string sourceKeyFile = Path.Combine(sourceDir, "keys.json");
        string destDbPath = Path.Combine(destDir, "pencil2.db");
        string destKeyFile = Path.Combine(destDir, "keys.json");

        try
        {
            var sourceKeys = new DatabaseKeyManager(sourceDir, dbPath: sourceDbPath);
            string recoveryKey = sourceKeys.Initialize("Source-Pass-1!");
            byte[] sourceKey = sourceKeys.UnlockWithDpapi();

            await CreateAndSeedFullSchemaDatabaseAsync(sourceDbPath, sourceKey);
            DatabaseSnapshot beforeExport = await CaptureSnapshotAsync(sourceDbPath, sourceKey);

            var sourceService = new EncryptedBackupService(
                sourceDbPath, sourceDir, () => (byte[])sourceKey.Clone(), keyFilePath: sourceKeyFile);
            BackupManifest exported = await sourceService.ExportBackupAsync(exportDir);
            string exportedBackupPath = Path.Combine(exportDir, exported.FileName);

            Assert.True(exported.Encrypted);
            Assert.Equal(ComputeSha256(exportedBackupPath), exported.Sha256, StringComparer.OrdinalIgnoreCase);

            // Rotate password on source machine after export; portable archive must remain self-contained.
            sourceKeys.ChangePassword(sourceKey, "Rotated-Pass-2!");

            // Restore into a completely fresh destination folder using ONLY the exported archive + recovery key.
            var destKeys = new DatabaseKeyManager(destDir, dbPath: destDbPath);
            var destService = new EncryptedBackupService(
                destDbPath, destDir, () => null, keyFilePath: destKeyFile);

            await destService.RestorePortableBackupAsync(exportedBackupPath, recoveryKey, destKeys);

            byte[] destKey = destKeys.UnlockWithRecoveryKey(recoveryKey);
            Assert.True(SqliteConnectionFactory.TryValidateKey(destDbPath, destKey));

            DatabaseSnapshot afterPortableRestore = await CaptureSnapshotAsync(destDbPath, destKey);
            AssertSnapshotsEquivalent(beforeExport, afterPortableRestore);
            await AssertPostRestoreSequenceHighWaterMarksAsync(destDbPath, destKey, beforeExport.Sequences);
        }
        finally
        {
            Cleanup(sourceDir);
            Cleanup(exportDir);
            Cleanup(destDir);
        }
    }

    [Fact]
    public async Task TamperedEncryptedBackupBytesRefusedWithoutCorruptingLiveDatabase()
    {
        string dir = NewTempDir("tampered");
        string dbPath = Path.Combine(dir, "pencil2.db");
        string keyFilePath = Path.Combine(dir, "keys.json");

        try
        {
            var keys = new DatabaseKeyManager(dir, dbPath: dbPath);
            _ = keys.Initialize("Tamper-Pass-1!");
            byte[] key = keys.UnlockWithDpapi();

            await CreateAndSeedFullSchemaDatabaseAsync(dbPath, key);
            DatabaseSnapshot liveBefore = await CaptureSnapshotAsync(dbPath, key);

            var service = new EncryptedBackupService(
                dbPath, dir, () => (byte[])key.Clone(), keyFilePath: keyFilePath);
            BackupManifest manifest = await service.CreateBackupAsync(BackupReason.Manual);
            string backupPath = Path.Combine(dir, "backups", manifest.FileName);

            // Flip bytes inside the encrypted backup copy.
            byte[] bytes = await File.ReadAllBytesAsync(backupPath);
            bytes[bytes.Length / 2] ^= 0xFF;
            await File.WriteAllBytesAsync(backupPath, bytes);

            BackupValidationResult validation = await service.ValidateBackupAsync(backupPath);
            Assert.False(validation.IsValid);
            Assert.Contains("hash", validation.Error, StringComparison.OrdinalIgnoreCase);

            await Assert.ThrowsAsync<InvalidOperationException>(() => service.RestoreBackupAsync(backupPath));

            // Live DB remains completely untouched and valid.
            DatabaseSnapshot liveAfter = await CaptureSnapshotAsync(dbPath, key);
            AssertSnapshotsEquivalent(liveBefore, liveAfter);
        }
        finally
        {
            Cleanup(dir);
        }
    }

    [Fact]
    public async Task TechnicalReopenOfArchivedRecordOnSyntheticCopyPreservesIdentityReservationsAndHistory()
    {
        string dir = NewTempDir("reopen-archived");
        string dbPath = Path.Combine(dir, "pencil2.db");

        try
        {
            byte[] key = RandomNumberGenerator.GetBytes(32);
            await CreateAndSeedFullSchemaDatabaseAsync(dbPath, key);

            using SqliteConnection conn = SqliteConnectionFactory.Create(dbPath);
            await SqliteConnectionFactory.ApplyKeyAndPragmasAsync(conn, key);

            // 1. While archived (archived_at IS NOT NULL, deleted_at IS NULL), student (code, school_year)
            // and teacher non-empty (ppr, school_year) remain reserved.
            SqliteException dupStudent = await Assert.ThrowsAsync<SqliteException>(async () =>
            {
                await using SqliteCommand cmd = conn.CreateCommand();
                cmd.CommandText = """
                    INSERT INTO students (code, full_name, birth_place, registration_type, school_name, school_year, status, cycle_code, level, section, created_at, updated_at)
                    VALUES ('G100001', 'مكرر على مؤرشف', 'الرباط', 'new', 'مؤسسة تجريبية', '2025/2026', 'active', 'secondary_collegial', '1AC', '1AC-1', '2026-10-01T08:00:00.000Z', '2026-10-01T08:00:00.000Z');
                    """;
                await cmd.ExecuteNonQueryAsync();
            });
            Assert.Equal(19, dupStudent.SqliteErrorCode);

            SqliteException dupTeacher = await Assert.ThrowsAsync<SqliteException>(async () =>
            {
                await using SqliteCommand cmd = conn.CreateCommand();
                cmd.CommandText = """
                    INSERT INTO teachers (school_year, full_name, ppr, is_surplus, is_assigned, active, created_at, updated_at)
                    VALUES ('2025/2026', 'أستاذ مكرر على مؤرشف', '123456', 0, 1, 1, '2026-10-01T08:00:00.000Z', '2026-10-01T08:00:00.000Z');
                    """;
                await cmd.ExecuteNonQueryAsync();
            });
            Assert.Equal(19, dupTeacher.SqliteErrorCode);

            // 2. Technical reopen clears archived_at without touching deleted_at, primary keys, or historical dependents.
            await using (SqliteCommand reopen = conn.CreateCommand())
            {
                reopen.CommandText = """
                    UPDATE students SET archived_at = NULL WHERE id = 101;
                    UPDATE teachers SET archived_at = NULL WHERE id = 40;
                    """;
                await reopen.ExecuteNonQueryAsync();
            }

            Assert.Null(await ScalarAsync(conn, "SELECT archived_at FROM students WHERE id = 101;"));
            Assert.Null(await ScalarAsync(conn, "SELECT deleted_at FROM students WHERE id = 101;"));
            Assert.Null(await ScalarAsync(conn, "SELECT archived_at FROM teachers WHERE id = 40;"));
            Assert.Null(await ScalarAsync(conn, "SELECT deleted_at FROM teachers WHERE id = 40;"));
            Assert.Equal(1L, await ScalarInt64Async(conn, "SELECT COUNT(*) FROM grades WHERE student_id = 101 AND school_year = '2025/2026';"));
            Assert.Equal(1L, await ScalarInt64Async(conn, "SELECT COUNT(*) FROM absences WHERE student_id = 101 AND school_year = '2025/2026';"));
            Assert.Equal(1L, await ScalarInt64Async(conn, "SELECT COUNT(*) FROM correspondence WHERE student_id = 101 AND school_year = '2025/2026';"));
            Assert.Equal(1L, await ScalarInt64Async(conn, "SELECT COUNT(*) FROM teacher_teaching_assignments WHERE teacher_id = 40 AND school_year = '2025/2026';"));
            Assert.Equal("ok", await ScalarStringAsync(conn, "PRAGMA integrity_check;"));
            Assert.Empty(await ReadForeignKeyViolationsAsync(conn));
        }
        finally
        {
            Cleanup(dir);
        }
    }

    private static async Task CreateAndSeedFullSchemaDatabaseAsync(string dbPath, byte[] key)
    {
        var factory = new Pencil2DbContextFactory(dbPath, () => (byte[])key.Clone(), encryptionEnabled: true);
        await using Pencil2DbContext db = factory.CreateDbContext();
        await db.Database.MigrateAsync();

        await db.Database.ExecuteSqlRawAsync("""
            INSERT OR IGNORE INTO cycles (code, label_ar, sort_order, is_active, created_at, updated_at)
            VALUES
                ('primary', 'الابتدائي', 1, 1, '2026-09-01T08:00:00.000Z', '2026-09-01T08:00:00.000Z'),
                ('secondary_collegial', 'الثانوي الإعدادي', 2, 1, '2026-09-01T08:00:00.000Z', '2026-09-01T08:00:00.000Z'),
                ('secondary_qualifiant', 'الثانوي التأهيلي', 3, 1, '2026-09-01T08:00:00.000Z', '2026-09-01T08:00:00.000Z');

            INSERT OR IGNORE INTO school_years (id, school_year, state, start_date, end_date, created_at, updated_at)
            VALUES
                (1, '2025/2026', 'closed', '2025-09-01', '2026-07-31', '2025-09-01T08:00:00.000Z', '2026-07-31T08:00:00.000Z'),
                (2, '2026/2027', 'active', '2026-09-01', '2027-07-31', '2026-09-01T08:00:00.000Z', '2026-09-01T08:00:00.000Z');

            INSERT OR IGNORE INTO users (id, name, email, role, password_hash, disabled, must_change_password, created_at)
            VALUES
                (7, 'Principal', 'principal@school.test', 'principal', 'HASH_SYNTHETIC', 0, 0, '2026-09-01T08:00:00.000Z');

            INSERT OR IGNORE INTO education_levels (level_code, cycle_code, label_ar, sort_order, is_active, is_wildcard, created_at, updated_at)
            VALUES
                ('1AP', 'primary', 'الأولى ابتدائي', 1, 1, 0, '2026-09-01T08:00:00.000Z', '2026-09-01T08:00:00.000Z'),
                ('1AC', 'secondary_collegial', 'الأولى إعدادي', 1, 1, 0, '2026-09-01T08:00:00.000Z', '2026-09-01T08:00:00.000Z'),
                ('TCS', 'secondary_qualifiant', 'الجذع المشترك العلمي', 1, 1, 0, '2026-09-01T08:00:00.000Z', '2026-09-01T08:00:00.000Z');

            INSERT OR IGNORE INTO education_subjects (subject_code, label_ar, sort_order, is_active, created_at, updated_at)
            VALUES
                ('MATH', 'الرياضيات', 1, 1, '2026-09-01T08:00:00.000Z', '2026-09-01T08:00:00.000Z'),
                ('ARAB', 'اللغة العربية', 2, 1, '2026-09-01T08:00:00.000Z', '2026-09-01T08:00:00.000Z');

            INSERT OR IGNORE INTO sections (section_code, raw_name, normalized_name, normalizer_version, cycle_code, school_year, level_code, is_active, created_at, updated_at)
            VALUES
                ('1AP-1', '1AP-1', '1ap-1', 1, 'primary', '2026/2027', '1AP', 1, '2026-09-01T08:00:00.000Z', '2026-09-01T08:00:00.000Z'),
                ('1AC-1', '1AC-1', '1ac-1', 1, 'secondary_collegial', '2025/2026', '1AC', 1, '2025-09-01T08:00:00.000Z', '2025-09-01T08:00:00.000Z'),
                ('1AC-1', '1AC-1', '1ac-1', 1, 'secondary_collegial', '2026/2027', '1AC', 1, '2026-09-01T08:00:00.000Z', '2026-09-01T08:00:00.000Z'),
                ('TCS-1', 'TCS-1', 'tcs-1', 1, 'secondary_qualifiant', '2026/2027', 'TCS', 1, '2026-09-01T08:00:00.000Z', '2026-09-01T08:00:00.000Z');

            INSERT INTO teachers (id, school_year, full_name, ppr, is_surplus, is_assigned, active, created_at, updated_at, deleted_at, archived_at)
            VALUES
                (40, '2025/2026', 'الأستاذ عمر الإدريسي', '123456', 0, 1, 1, '2025-09-01T08:00:00.000Z', '2026-06-30T08:00:00.000Z', NULL, '2026-07-01T08:00:00.000Z'),
                (41, '2026/2027', 'الأستاذة سعاد بناني', '654321', 0, 1, 1, '2026-09-01T08:00:00.000Z', '2026-09-01T08:00:00.000Z', NULL, NULL),
                (60, '2026/2027', 'مؤقت للحذف', '999999', 0, 0, 0, '2026-09-01T08:00:00.000Z', '2026-09-01T08:00:00.000Z', NULL, NULL);
            DELETE FROM teachers WHERE id = 60;

            INSERT INTO teacher_cycle_affiliations (id, teacher_id, school_year, cycle_code, source, is_active)
            VALUES
                (70, 40, '2025/2026', 'secondary_collegial', 'ministry', 1),
                (71, 41, '2026/2027', 'secondary_collegial', 'ministry', 1);

            INSERT INTO teacher_teaching_assignments (id, teacher_id, school_year, cycle_code, level_code, section, subject_code, source, is_active)
            VALUES
                (80, 40, '2025/2026', 'secondary_collegial', '1AC', '1AC-1', 'MATH', 'manual', 1),
                (81, 41, '2026/2027', 'secondary_collegial', '1AC', '1AC-1', 'MATH', 'manual', 1);

            INSERT INTO work_certificates (id, school_year, number, language, issue_date, teacher_id, employee_name, ppr, created_at, updated_at)
            VALUES
                (90, '2026/2027', 12, 'Arabic', '2026-10-15', 41, 'الأستاذة سعاد بناني', '654321', '2026-10-15T09:00:00.000Z', '2026-10-15T09:00:00.000Z');

            INSERT INTO students (id, code, full_name, family_name, normalized_full_name, normalizer_version, birth_date, birth_place, gender, registration_type, school_name, school_year, status, cycle_code, level, section, created_at, updated_at, deleted_at, archived_at)
            VALUES
                (101, 'G100001', 'أحمد العلوي', 'العلوي', 'احمد العلوي', 1, '2012-03-14', 'الرباط', 'ذكر', 'new', 'مؤسسة تجريبية', '2025/2026', 'active', 'secondary_collegial', '1AC', '1AC-1', '2025-09-02T08:00:00.000Z', '2025-09-02T08:00:00.000Z', NULL, '2026-07-15T08:00:00.000Z'),
                (102, 'G100001', 'أحمد العلوي', 'العلوي', 'احمد العلوي', 1, '2012-03-14', 'الرباط', 'ذكر', 'new', 'مؤسسة تجريبية', '2026/2027', 'active', 'secondary_collegial', '1AC', '1AC-1', '2026-09-02T08:00:00.000Z', '2026-09-02T08:00:00.000Z', NULL, NULL),
                (205, 'P200005', 'خديجة المنصوري', 'المنصوري', 'خديجة المنصوري', 1, '2019-05-20', 'فاس', 'أنثى', 'new', 'مؤسسة تجريبية', '2026/2027', 'active', 'primary', '1AP', '1AP-1', '2026-09-02T08:00:00.000Z', '2026-09-02T08:00:00.000Z', NULL, NULL),
                (210, 'K300010', 'سجل قديم محذوف', 'قديم', NULL, NULL, '2010-11-01', 'طنجة', 'ذكر', 'new', 'مؤسسة تجريبية', '2026/2027', 'active', 'secondary_qualifiant', 'TCS', 'TCS-1', '2026-09-02T08:00:00.000Z', '2026-09-10T08:00:00.000Z', '2026-09-11T08:00:00.000Z', NULL),
                (250, 'TEMP-HWM', 'صف ذروة تسلسل', 'مؤقت', 'صف ذروة تسلسل', 1, '2012-01-01', 'الرباط', 'ذكر', 'new', 'مؤسسة تجريبية', '2026/2027', 'active', 'secondary_collegial', '1AC', '1AC-1', '2026-09-02T08:00:00.000Z', '2026-09-02T08:00:00.000Z', NULL, NULL);
            DELETE FROM students WHERE id = 250;

            INSERT INTO student_files (id, student_id, doc_key, is_present, school_year, cycle_code, created_at, updated_at)
            VALUES
                (301, 102, 'birth_cert', 1, '2026/2027', 'secondary_collegial', '2026-09-03T08:00:00.000Z', '2026-09-03T08:00:00.000Z');

            INSERT INTO student_movements (id, student_id, movement_type, movement_date, school_year, cycle_code, notes, created_at, updated_at)
            VALUES
                (310, 102, 'arrival', '2026-09-05', '2026/2027', 'secondary_collegial', 'وافد من مؤسسة أخرى', '2026-09-05T08:00:00.000Z', '2026-09-05T08:00:00.000Z');

            INSERT INTO student_massar_transfers (id, student_code, family_name, given_name, direction, transfer_date, transfer_type, origin_school, receiving_school, other_directorate, other_academy, level, school_year, cycle_code, movement_id, created_at, updated_at)
            VALUES
                (320, 'G100001', 'العلوي', 'أحمد', 'arrival', '2026-09-05', 'regular', 'ثانوية سابقة', 'مؤسسة تجريبية', 'المديرية', 'الأكاديمية', '1AC', '2026/2027', 'secondary_collegial', 310, '2026-09-05T08:00:00.000Z', '2026-09-05T08:00:00.000Z'),
                (321, 'G999999', 'الناصري', 'ليلى', 'departure', '2026-09-08', 'regular', 'مؤسسة تجريبية', 'ثانوية مستقبلة', 'المديرية', 'الأكاديمية', '1AC', '2026/2027', 'secondary_collegial', NULL, '2026-09-08T08:00:00.000Z', '2026-09-08T08:00:00.000Z');

            INSERT INTO school_file_letters (id, transfer_id, batch_id, issuance_kind, is_authoritative, supersedes_letter_id, reference, letter_date, recipient_school, recipient_directorate, recipient_academy, student_code, student_name, section, dispatched_on, created_at, updated_at)
            VALUES
                (330, 320, 'BATCH-2026-01', 'initial', 0, NULL, 'REF-2026-001', '2026-09-12', 'ثانوية سابقة', 'المديرية', 'الأكاديمية', 'G100001', 'أحمد العلوي', '1AC-1', '2026-09-13', '2026-09-12T08:00:00.000Z', '2026-09-13T08:00:00.000Z'),
                (331, 320, 'BATCH-2026-02', 'correction', 1, 330, 'REF-2026-002', '2026-09-15', 'ثانوية سابقة مصححة', 'المديرية', 'الأكاديمية', 'G100001', 'أحمد العلوي', '1AC-1', NULL, '2026-09-15T08:00:00.000Z', '2026-09-15T08:00:00.000Z');

            INSERT INTO grade_import_batches (id, school_year, cycle_code, section, subject_code, semester, file_name, actor_user_id, created_at, inserted, updated)
            VALUES
                (401, '2026/2027', 'secondary_collegial', '1AC-1', 'MATH', '1', 'notes-1ac1.xlsx', 7, '2026-10-10T10:00:00.000Z', 2, 0),
                (402, '2026/2027', 'primary', '1AP-1', 'MATH', '1', 'notes-1ap1.xlsx', 7, '2026-10-11T10:00:00.000Z', 2, 0);

            INSERT INTO grades (id, school_year, cycle_code, student_id, student_code, section, subject, subject_code, assessment, semester, grade, absence, teacher_id, import_batch_id, created_at, updated_at)
            VALUES
                (501, '2025/2026', 'secondary_collegial', 101, 'G100001', '1AC-1', 'MATH', 'MATH', 'EXAM_1', '1', 15.5, NULL, 40, NULL, '2025-11-10T10:00:00.000Z', '2025-11-10T10:00:00.000Z'),
                (502, '2026/2027', 'secondary_collegial', 102, 'G100001', '1AC-1', 'MATH', 'MATH', 'EXAM_1', '1', 16.0, NULL, 41, 401, '2026-10-10T10:00:00.000Z', '2026-10-10T10:00:00.000Z'),
                (503, '2026/2027', 'secondary_collegial', 102, 'G100001', '1AC-1', 'MATH', 'MATH', 'EXAM_2', '1', NULL, 'justified', 41, 401, '2026-10-10T10:00:00.000Z', '2026-10-10T10:00:00.000Z'),
                (504, '2026/2027', 'primary', 205, 'P200005', '1AP-1', 'MATH', 'MATH', 'EXAM_1', '1', 9.5, NULL, NULL, 402, '2026-10-11T10:00:00.000Z', '2026-10-11T10:00:00.000Z'),
                (505, '2026/2027', 'primary', 205, 'P200005', '1AP-1', 'MATH', 'MATH', 'EXAM_2', '1', 0.0, NULL, NULL, 402, '2026-10-11T10:00:00.000Z', '2026-10-11T10:00:00.000Z');

            INSERT INTO grade_import_changes (id, batch_id, grade_id, action, old_grade, new_grade, new_absence)
            VALUES
                (601, 401, 502, 'insert', NULL, 16.0, NULL),
                (602, 401, 503, 'insert', NULL, NULL, 'justified'),
                (603, 402, 504, 'insert', NULL, 9.5, NULL),
                (604, 402, 505, 'insert', NULL, 0.0, NULL);

            INSERT INTO import_batches (id, actor_user_id, kind, school_year, cycle_code, source_file_name, executor_instance_id, started_at_utc, finished_at_utc, status, committed_count, skipped_count, rejected_count, count_unit, grade_batch_id, raw_coverage)
            VALUES
                (701, 7, 'Grades', '2026/2027', 'secondary_collegial', 'notes-1ac1.xlsx', 'exec-seed-1', '2026-10-10T09:59:59.000Z', '2026-10-10T10:00:00.000Z', 'Succeeded', 2, 0, 0, 'grade_cell', 401, 'not_captured'),
                (702, 7, 'Grades', '2026/2027', 'primary', 'notes-1ap1.xlsx', 'exec-seed-2', '2026-10-11T09:59:59.000Z', '2026-10-11T10:00:00.000Z', 'Succeeded', 2, 0, 0, 'grade_cell', 402, 'not_captured');

            INSERT INTO absences (id, student_id, student_code, month, absence_type, hours, days, school_year, cycle_code, created_at)
            VALUES
                (801, 101, 'G100001', '2025-11', 'unjustified', 4, 1, '2025/2026', 'secondary_collegial', '2025-11-30T10:00:00.000Z'),
                (802, 102, 'G100001', '2026-10', 'justified', 2, 0, '2026/2027', 'secondary_collegial', '2026-10-30T10:00:00.000Z');

            INSERT INTO absence_days (id, student_id, student_code, absence_date, absence_type, hours, is_full_day, slots, source, school_year, cycle_code, created_at)
            VALUES
                (810, 102, 'G100001', '2026-10-14', 'justified', 2, 0, 'S1,S2', 'manual', '2026/2027', 'secondary_collegial', '2026-10-14T10:00:00.000Z');

            INSERT INTO correspondence (id, student_id, student_code, letter_type, total_hours, school_year, cycle_code, printed, created_at)
            VALUES
                (820, 101, 'G100001', 'notice_1', 4, '2025/2026', 'secondary_collegial', 1, '2025-12-01T10:00:00.000Z');

            INSERT INTO audit_log (id, utc_at, actor_user_id, action, entity_type, entity_id, cycle_code, after_json)
            VALUES
                (901, '2026-10-10T10:00:00.000Z', 7, 'Imported', 'ImportRun', 'Grades', 'secondary_collegial', '{{"importBatchId":701,"committedRows":2}}');
            """);
    }

    private static async Task MutateLiveDatabaseAfterBackupAsync(string dbPath, byte[] key)
    {
        var factory = new Pencil2DbContextFactory(dbPath, () => (byte[])key.Clone(), encryptionEnabled: true);
        await using Pencil2DbContext db = factory.CreateDbContext();
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO students (code, full_name, birth_place, registration_type, school_name, school_year, status, cycle_code, level, section, created_at, updated_at)
            VALUES ('POST-BACKUP-1', 'تلميذ بعد النسخ', 'الرباط', 'new', 'مؤسسة تجريبية', '2026/2027', 'active', 'secondary_collegial', '1AC', '1AC-1', '2026-10-20T08:00:00.000Z', '2026-10-20T08:00:00.000Z');
            UPDATE grades SET grade = 19.0 WHERE id = 502;
            """);
    }

    private static async Task<DatabaseSnapshot> CaptureSnapshotAsync(string dbPath, byte[] key)
    {
        using SqliteConnection connection = SqliteConnectionFactory.Create(dbPath);
        await SqliteConnectionFactory.ApplyKeyAndPragmasAsync(connection, key);

        string cipherVersion = await ScalarStringAsync(connection, "PRAGMA cipher_version;");
        string journalMode = (await ScalarStringAsync(connection, "PRAGMA journal_mode;")).ToLowerInvariant();
        string integrityCheck = await ScalarStringAsync(connection, "PRAGMA integrity_check;");
        List<string> fkViolations = await ReadForeignKeyViolationsAsync(connection);

        var rowCounts = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (string table in TrackedTables)
        {
            rowCounts[table] = await ScalarInt64Async(connection, $"SELECT COUNT(*) FROM \"{table}\";");
        }

        var sequences = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (string table in SequenceTables)
        {
            object? seq = await ScalarAsync(connection, $"SELECT seq FROM sqlite_sequence WHERE name = '{table}';");
            sequences[table] = seq is null ? 0L : Convert.ToInt64(seq, CultureInfo.InvariantCulture);
        }

        List<string> studentIds = await ReadRowsAsync(connection,
            "SELECT id || '|' || code || '|' || school_year || '|' || cycle_code || '|' || COALESCE(deleted_at,'') || '|' || COALESCE(archived_at,'') FROM students ORDER BY id;");
        List<string> gradeRows = await ReadRowsAsync(connection,
            "SELECT id || '|' || school_year || '|' || cycle_code || '|' || COALESCE(student_id,0) || '|' || student_code || '|' || assessment || '|' || COALESCE(CAST(grade AS TEXT),'NULL') || '|' || COALESCE(absence,'NULL') || '|' || COALESCE(teacher_id,0) || '|' || COALESCE(import_batch_id,0) FROM grades ORDER BY id;");
        List<string> transferLetterRows = await ReadRowsAsync(connection,
            "SELECT l.id || '|' || l.transfer_id || '|' || l.issuance_kind || '|' || l.is_authoritative || '|' || COALESCE(l.supersedes_letter_id,0) || '|' || t.student_code || '|' || COALESCE(t.movement_id,0) || '|' || l.reference FROM school_file_letters l JOIN student_massar_transfers t ON t.id = l.transfer_id ORDER BY l.id;");
        List<string> teacherHistoryRows = await ReadRowsAsync(connection,
            "SELECT a.id || '|' || a.teacher_id || '|' || t.full_name || '|' || a.school_year || '|' || a.cycle_code || '|' || COALESCE(t.deleted_at,'') || '|' || COALESCE(t.archived_at,'') FROM teacher_teaching_assignments a JOIN teachers t ON t.id = a.teacher_id AND t.school_year = a.school_year ORDER BY a.id;");
        List<string> importBatchLinks = await ReadRowsAsync(connection,
            "SELECT ib.id || '|' || ib.status || '|' || COALESCE(ib.grade_batch_id,0) || '|' || COALESCE(gb.school_year,'') || '|' || COALESCE(gb.cycle_code,'') FROM import_batches ib LEFT JOIN grade_import_batches gb ON gb.id = ib.grade_batch_id ORDER BY ib.id;");

        return new DatabaseSnapshot(
            cipherVersion,
            journalMode,
            integrityCheck,
            fkViolations,
            rowCounts,
            sequences,
            studentIds,
            gradeRows,
            transferLetterRows,
            teacherHistoryRows,
            importBatchLinks);
    }

    private static void AssertSnapshotsEquivalent(DatabaseSnapshot expected, DatabaseSnapshot actual)
    {
        Assert.Equal("ok", actual.IntegrityCheck);
        Assert.Empty(actual.ForeignKeyViolations);
        Assert.Equal(expected.RowCounts, actual.RowCounts);
        Assert.Equal(expected.StudentRows, actual.StudentRows);
        Assert.Equal(expected.GradeRows, actual.GradeRows);
        Assert.Equal(expected.TransferLetterRows, actual.TransferLetterRows);
        Assert.Equal(expected.TeacherHistoryRows, actual.TeacherHistoryRows);
        Assert.Equal(expected.ImportBatchLinks, actual.ImportBatchLinks);

        foreach (KeyValuePair<string, long> entry in expected.Sequences)
        {
            Assert.True(
                actual.Sequences[entry.Key] >= entry.Value,
                $"sqlite_sequence for '{entry.Key}' regressed: expected >= {entry.Value}, got {actual.Sequences[entry.Key]}.");
        }
    }

    private static async Task AssertPostRestoreSequenceHighWaterMarksAsync(
        string dbPath,
        byte[] key,
        Dictionary<string, long> expectedHighWaterMarks)
    {
        using SqliteConnection connection = SqliteConnectionFactory.Create(dbPath);
        await SqliteConnectionFactory.ApplyKeyAndPragmasAsync(connection, key);

        await using SqliteCommand insertStudent = connection.CreateCommand();
        insertStudent.CommandText = """
            INSERT INTO students (code, full_name, birth_place, registration_type, school_name, school_year, status, cycle_code, level, section, created_at, updated_at)
            VALUES ('AFTER-RESTORE-1', 'تلميذ جديد بعد الاستعادة', 'الرباط', 'new', 'مؤسسة تجريبية', '2026/2027', 'active', 'secondary_collegial', '1AC', '1AC-1', '2026-10-25T08:00:00.000Z', '2026-10-25T08:00:00.000Z');
            SELECT last_insert_rowid();
            """;
        long newStudentId = Convert.ToInt64(await insertStudent.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
        Assert.True(
            newStudentId > expectedHighWaterMarks["students"],
            $"Expected newly inserted student id ({newStudentId}) > pre-backup high-water mark ({expectedHighWaterMarks["students"]}).");

        await using SqliteCommand insertTeacher = connection.CreateCommand();
        insertTeacher.CommandText = """
            INSERT INTO teachers (school_year, full_name, ppr, is_surplus, is_assigned, active, created_at, updated_at)
            VALUES ('2026/2027', 'أستاذ جديد بعد الاستعادة', '777888', 0, 1, 1, '2026-10-25T08:00:00.000Z', '2026-10-25T08:00:00.000Z');
            SELECT last_insert_rowid();
            """;
        long newTeacherId = Convert.ToInt64(await insertTeacher.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
        Assert.True(
            newTeacherId > expectedHighWaterMarks["teachers"],
            $"Expected newly inserted teacher id ({newTeacherId}) > pre-backup high-water mark ({expectedHighWaterMarks["teachers"]}).");

        Assert.Empty(await ReadForeignKeyViolationsAsync(connection));
        Assert.Equal("ok", await ScalarStringAsync(connection, "PRAGMA integrity_check;"));
    }

    private static string ComputeSha256(string path)
    {
        using FileStream stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static async Task<object?> ScalarAsync(DbConnection connection, string sql)
    {
        await using DbCommand cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        object? result = await cmd.ExecuteScalarAsync();
        return result is DBNull ? null : result;
    }

    private static async Task<string> ScalarStringAsync(DbConnection connection, string sql) =>
        Convert.ToString(await ScalarAsync(connection, sql), CultureInfo.InvariantCulture) ?? string.Empty;

    private static async Task<long> ScalarInt64Async(DbConnection connection, string sql) =>
        Convert.ToInt64(await ScalarAsync(connection, sql), CultureInfo.InvariantCulture);

    private static async Task<List<string>> ReadRowsAsync(DbConnection connection, string sql)
    {
        await using DbCommand cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        await using DbDataReader reader = await cmd.ExecuteReaderAsync();
        var rows = new List<string>();
        while (await reader.ReadAsync())
        {
            rows.Add(reader.GetString(0));
        }

        return rows;
    }

    private static async Task<List<string>> ReadForeignKeyViolationsAsync(DbConnection connection)
    {
        await using DbCommand cmd = connection.CreateCommand();
        cmd.CommandText = "PRAGMA foreign_key_check;";
        await using DbDataReader reader = await cmd.ExecuteReaderAsync();
        var violations = new List<string>();
        while (await reader.ReadAsync())
        {
            violations.Add($"{reader.GetString(0)}:{reader.GetInt64(1)}->{reader.GetString(2)}");
        }

        return violations;
    }

    private static string NewTempDir(string suffix)
    {
        string dir = Path.Combine(Path.GetTempPath(), $"p2-backup-acceptance-{suffix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void Cleanup(string dir)
    {
        TestDb.ClearPoolsIn(dir);
        try
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private sealed record DatabaseSnapshot(
        string CipherVersion,
        string JournalMode,
        string IntegrityCheck,
        List<string> ForeignKeyViolations,
        Dictionary<string, long> RowCounts,
        Dictionary<string, long> Sequences,
        List<string> StudentRows,
        List<string> GradeRows,
        List<string> TransferLetterRows,
        List<string> TeacherHistoryRows,
        List<string> ImportBatchLinks);
}
