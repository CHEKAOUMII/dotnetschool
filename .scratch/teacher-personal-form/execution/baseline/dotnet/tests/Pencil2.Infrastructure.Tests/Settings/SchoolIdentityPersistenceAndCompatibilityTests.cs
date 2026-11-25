using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.SettingsMin;
using Pencil2.Infrastructure.Backup;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Encryption;
using Pencil2.Infrastructure.Importer;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Settings;

public sealed class SchoolIdentityPersistenceAndCompatibilityTests : IDisposable
{
    private readonly string _dir = Path.Combine(
        Path.GetTempPath(),
        "pencil2-identity-" + Guid.NewGuid().ToString("N"));

    public SchoolIdentityPersistenceAndCompatibilityTests()
    {
        SqliteConnectionFactory.EnsureInitialized();
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        TestDb.ClearPoolsIn(_dir);
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private static byte[] CreateMinimalPngBytes(int width, int height)
    {
        byte[] bytes =
        [
            0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
            0x00, 0x00, 0x00, 0x0D,
            (byte)'I', (byte)'H', (byte)'D', (byte)'R',
            0, 0, 0, 0,
            0, 0, 0, 0,
            8, 6, 0, 0, 0,
            0, 0, 0, 0,
            0, 0, 0, 0,
            (byte)'I', (byte)'E', (byte)'N', (byte)'D',
            0xAE, 0x42, 0x60, 0x82,
        ];
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(16, 4), width);
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(20, 4), height);
        return bytes;
    }

    [Fact]
    public async Task BackupAndRestoreRoundTripPreservesLogosSealScalesAndLegacySignature()
    {
        string dbPath = Path.Combine(_dir, "school.db");
        string keyFilePath = Path.Combine(_dir, "keys.json");
        var keys = new DatabaseKeyManager(_dir, dbPath: dbPath);
        keys.Initialize("Strong-Pass!2026");
        byte[] key = keys.UnlockWithDpapi();

        Pencil2DbContextFactory factory = new(dbPath, () => (byte[])key.Clone(), true);
        await using (Pencil2DbContext db = factory.CreateDbContext())
        {
            await db.Database.MigrateAsync();
        }

        string ministryBase64 = Convert.ToBase64String(CreateMinimalPngBytes(64, 64));
        string logoBase64 = Convert.ToBase64String(CreateMinimalPngBytes(96, 48));
        string sealBase64 = Convert.ToBase64String(CreateMinimalPngBytes(72, 72));
        string signatureBase64 = Convert.ToBase64String(CreateMinimalPngBytes(110, 36));

        var store = new EfSchoolIdentityStore(factory);
        SchoolIdentity original = SchoolIdentity.Defaults with
        {
            Country = "المملكة المغربية",
            Ministry = "وزارة التربية الوطنية",
            Academy = "أكاديمية الرباط سلا القنيطرة",
            Directorate = "مديرية الصخيرات تمارة",
            SchoolName = "ثانوية المنصور الذهبي",
            SchoolCode = "987654",
            DirectorName = "ذ. محمد الإدريسي",
            DirectorTitle = "مدير المؤسسة",
            City = "تمارة",
            Commune = "تمارة",
            SchoolYear = "2025/2026",
            FooterText = "تذييل رسمي تجريبي",
            MinistryLogoBase64 = ministryBase64,
            MinistryLogoScale = 140,
            LogoBase64 = logoBase64,
            LogoScale = 90,
            SealBase64 = sealBase64,
            SealScale = 115,
            SignatureBase64 = signatureBase64,
            SignatureScale = 80,
        };
        await store.SaveAsync(original);

        SchoolIdentity reloadedBeforeBackup = await store.GetAsync();
        Assert.Equal(original, reloadedBeforeBackup);

        var backupService = new EncryptedBackupService(
            dbPath,
            _dir,
            () => (byte[])key.Clone(),
            keyFilePath: keyFilePath);
        BackupManifest manifest = await backupService.CreateBackupAsync();
        string backupPath = Path.Combine(_dir, "backups", manifest.FileName);

        // Overwrite DB identity with blank assets to confirm restore genuinely recovers everything.
        await store.SaveAsync(SchoolIdentity.Defaults with { SchoolName = "مؤقت", SchoolYear = "2020/2021" });
        Assert.Equal(string.Empty, (await store.GetAsync()).MinistryLogoBase64);

        await backupService.RestoreBackupAsync(backupPath);

        TestDb.ClearPoolsIn(_dir);
        SchoolIdentity restored = await store.GetAsync();
        Assert.Equal(original, restored);
    }

    [Fact]
    public async Task LegacyElectronImportPreservesLogoSealSignatureAndDefaultsAbsentMinistryLogo()
    {
        string legacySourceDb = Path.Combine(_dir, "legacy-electron.db");
        string targetDb = Path.Combine(_dir, "imported-target.db");
        byte[] key = RandomNumberGenerator.GetBytes(32);

        string legacyInstitutionLogo = Convert.ToBase64String(CreateMinimalPngBytes(128, 128));
        string legacySeal = Convert.ToBase64String(CreateMinimalPngBytes(88, 88));
        string legacySignature = Convert.ToBase64String(CreateMinimalPngBytes(120, 44));

        var csb = new SqliteConnectionStringBuilder { DataSource = legacySourceDb, Pooling = false };
        using (var source = new SqliteConnection(csb.ToString()))
        {
            source.Open();
            foreach (string sql in new[]
            {
                "CREATE TABLE schema_migrations(version INTEGER PRIMARY KEY);",
                "INSERT INTO schema_migrations VALUES (93);",
                "CREATE TABLE school_identity(key TEXT PRIMARY KEY, value TEXT);",
                $"INSERT INTO school_identity VALUES ('school_name', 'إعدادية ابن بطوطة');",
                $"INSERT INTO school_identity VALUES ('school_year', '2024/2025');",
                $"INSERT INTO school_identity VALUES ('logo_base64', '{legacyInstitutionLogo}');",
                $"INSERT INTO school_identity VALUES ('logo_scale', '120');",
                $"INSERT INTO school_identity VALUES ('seal_base64', '{legacySeal}');",
                $"INSERT INTO school_identity VALUES ('seal_scale', '95');",
                $"INSERT INTO school_identity VALUES ('signature_base64', '{legacySignature}');",
                $"INSERT INTO school_identity VALUES ('signature_scale', '70');",
            })
            {
                using SqliteCommand cmd = source.CreateCommand();
                cmd.CommandText = sql;
                cmd.ExecuteNonQuery();
            }
        }

        Pencil2DbContextFactory factory = new(targetDb, () => (byte[])key.Clone(), true);
        await using (Pencil2DbContext db = factory.CreateDbContext())
        {
            await db.Database.MigrateAsync();
        }

        SqliteImportTarget target = new(factory, TimeProvider.System);
        ImportReport report;
        await using (target)
        {
            report = await new ElectronDbImporter(TimeProvider.System).ImportAsync(
                new ImportOptions { SourceDbPath = legacySourceDb, ExpectedSchemaVersion = 1, ReportDirectory = _dir },
                target);
        }

        Assert.True(report.Tables.Single(t => t.Table == "school_identity").ImportedRows >= 8);

        var store = new EfSchoolIdentityStore(factory);
        SchoolIdentity imported = await store.GetAsync();

        Assert.Equal("إعدادية ابن بطوطة", imported.SchoolName);
        Assert.Equal("2024/2025", imported.SchoolYear);
        Assert.Equal(legacyInstitutionLogo, imported.LogoBase64);
        Assert.Equal(120, imported.LogoScale);
        Assert.Equal(string.Empty, imported.MinistryLogoBase64);
        Assert.Equal(100, imported.MinistryLogoScale);
        Assert.Equal(legacySeal, imported.SealBase64);
        Assert.Equal(95, imported.SealScale);
        Assert.Equal(legacySignature, imported.SignatureBase64);
        Assert.Equal(70, imported.SignatureScale);
    }
}
