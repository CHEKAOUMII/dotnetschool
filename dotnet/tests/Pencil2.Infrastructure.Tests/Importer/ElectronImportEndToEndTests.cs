using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.Application.Auth;
using Pencil2.Domain.Common;
using Pencil2.Domain.Lookups;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Auth;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Encryption;
using Pencil2.Infrastructure.Importer;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Importer;

/// <summary>
/// F10 on a synthetic Electron DB (no real data): counts, timestamp normalization, rejects,
/// idempotent re-run, and a legacy scrypt user that can log in on the encrypted target.
/// </summary>
public sealed class ElectronImportEndToEndTests : IDisposable
{
    private const string Password = "legacy-Passw0rd";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pencil2-import-" + Guid.NewGuid().ToString("N"));
    private readonly byte[] _key = RandomNumberGenerator.GetBytes(32);

    public ElectronImportEndToEndTests()
    {
        SqliteConnectionFactory.EnsureInitialized();
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        TestDb.ClearPoolsIn(_dir);
        try
        {
            Directory.Delete(_dir, true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public async Task ImportsSyntheticElectronDbIntoEncryptedTargetAndLegacyUserCanLogIn()
    {
        string source = CreateSyntheticSource();
        Pencil2DbContextFactory factory = new(Path.Combine(_dir, "target.db"), () => (byte[])_key.Clone(), true);
        await using (Pencil2DbContext migrate = factory.CreateDbContext())
        {
            await migrate.Database.MigrateAsync();
            await SeedLookupParentsAsync(migrate);
        }

        ImportOptions options = new() { SourceDbPath = source, ExpectedSchemaVersion = 1, ReportDirectory = _dir };
        ImportReport report;
        SqliteImportTarget target = new(factory, TimeProvider.System);
        await using (target)
        {
            report = await new ElectronDbImporter(TimeProvider.System).ImportAsync(options, target);
        }

        Assert.Equal(3, report.Tables.Single(t => t.Table == "students").ImportedRows);
        Assert.Equal(1, report.Tables.Single(t => t.Table == "users").ImportedRows);
        // The bad-timestamp absence is rejected, never guessed.
        TableImportResult absences = report.Tables.Single(t => t.Table == "absences");
        Assert.Equal(2, absences.SourceRows);
        Assert.Equal(1, absences.RejectedRows);
        Assert.Contains(report.Rejects, r => r.Table == "absences"
            && r.LegacyKey == "2"
            && r.Reason.StartsWith("Unparseable timestamp", StringComparison.Ordinal));
        // Sync/licensing tables are dropped, not reported as unknown.
        Assert.DoesNotContain(report.Rejects, r => r.Table == "sync_outbox");
        // Grades has a target table now: the subject-less synthetic row
        // quarantines (lookup-bound NULL into NOT NULL) instead of landing.
        Assert.False(target.SkippedTables.ContainsKey("grades"));
        Assert.Equal(1, target.LookupQuarantinedRows["grades"]);
        Assert.Contains("legacy_only_column", target.DroppedColumns["students"]);
        Assert.Contains("firebase_uid", target.DroppedColumns["users"]);
        Assert.True(target.NullCoercions["students"] > 0, "NOT NULL target columns absent from the source are filled and counted");
        Assert.True(File.Exists(Path.Combine(_dir, "import-report.json")));

        await using (Pencil2DbContext db = factory.CreateDbContext())
        {
            Assert.Equal(3, await db.Students.CountAsync());
            var importedAccount = await db.Users.SingleAsync();
            Assert.Equal("legacy.admin", importedAccount.FullName);
            Assert.Equal("directeur", importedAccount.Role);
            Assert.Equal(0L, importedAccount.Revision);
            string created = await db.Database.SqlQueryRaw<string>("SELECT created_at AS Value FROM students WHERE code = 'A1'").SingleAsync();
            Assert.Equal("2025-09-01T08:30:00.000Z", created);
            string updated = await db.Database.SqlQueryRaw<string>("SELECT updated_at AS Value FROM students WHERE code = 'A1'").SingleAsync();
            Assert.Equal(created, updated);
            Assert.Equal(0, await db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM students WHERE deleted_at IS NOT NULL").SingleAsync());
        }

        // Legacy scrypt hash verifies, then is re-hashed to PBKDF2 on login.
        PasswordHasher hasher = new();
        EfUserCredentialStore store = new(factory, TimeProvider.System);
        LoginService login = new(hasher, store, new SessionContext(), TimeProvider.System);
        LoginResult result = await login.LoginAsync("legacy.admin", Password);
        Assert.True(result.Succeeded);
        UserCredential after = Assert.Single(await store.FindByNameAsync("legacy.admin"));
        Assert.StartsWith("pbkdf2$", after!.PasswordHash, StringComparison.Ordinal);
        Assert.False((await login.LoginAsync("legacy.admin", "nope")).Succeeded);
    }

    [Fact]
    public async Task CommittedImportWritesOneImportedAuditRowAndDryRunWritesNone()
    {
        string source = CreateSyntheticSource();
        Pencil2DbContextFactory factory = new(
            Path.Combine(_dir, "audit-target.db"), () => (byte[])_key.Clone(), true);
        await using (Pencil2DbContext migrate = factory.CreateDbContext())
        {
            await migrate.Database.MigrateAsync();
            await SeedLookupParentsAsync(migrate);
        }

        ElectronDbImporter importer = new(TimeProvider.System);
        await using (SqliteImportTarget dry = new(factory, TimeProvider.System))
        {
            await importer.ImportAsync(
                new ImportOptions { SourceDbPath = source, ExpectedSchemaVersion = 1, DryRun = true }, dry);
        }

        await using (Pencil2DbContext db = factory.CreateDbContext())
        {
            Assert.Equal(0, await db.AuditLog.CountAsync(a => a.Action == AuditAction.Imported));
        }

        ImportReport report;
        await using (SqliteImportTarget target = new(factory, TimeProvider.System))
        {
            report = await importer.ImportAsync(
                new ImportOptions { SourceDbPath = source, ExpectedSchemaVersion = 1 }, target);
        }

        await using (Pencil2DbContext db = factory.CreateDbContext())
        {
            AuditLogEntry row = await db.AuditLog.AsNoTracking()
                .SingleAsync(a => a.Action == AuditAction.Imported);

            Assert.Equal("ImportRun", row.EntityType);
            Assert.Equal("ElectronDb", row.EntityId);
            Assert.Null(row.BeforeJson);
            using JsonDocument json = JsonDocument.Parse(row.AfterJson!);
            Assert.Equal(report.TotalImportedRows, json.RootElement.GetProperty("importedRows").GetInt64());
            Assert.True(json.RootElement.GetProperty("rejectedRows").GetInt64() >= 1);
        }
    }

    [Fact]
    public async Task RerunIsIdempotentAndDryRunWritesNothing()
    {
        string source = CreateSyntheticSource();
        Pencil2DbContextFactory factory = new(Path.Combine(_dir, "target.db"), () => (byte[])_key.Clone(), true);
        await using (Pencil2DbContext migrate = factory.CreateDbContext())
        {
            await migrate.Database.MigrateAsync();
            await SeedLookupParentsAsync(migrate);
        }

        ElectronDbImporter importer = new(TimeProvider.System);
        ImportOptions dry = new() { SourceDbPath = source, ExpectedSchemaVersion = 1, DryRun = true };
        await importer.ImportAsync(dry, new SqliteImportTarget(factory, TimeProvider.System));
        await using (Pencil2DbContext db = factory.CreateDbContext())
        {
            Assert.Equal(0, await db.Students.CountAsync());
        }

        for (int i = 0; i < 2; i++)
        {
            SqliteImportTarget target = new(factory, TimeProvider.System);
            await using (target)
            {
                await importer.ImportAsync(new ImportOptions { SourceDbPath = source, ExpectedSchemaVersion = 1 }, target);
            }
        }

        await using (Pencil2DbContext db = factory.CreateDbContext())
        {
            Assert.Equal(3, await db.Students.CountAsync());
            Assert.Equal(1, await db.Users.CountAsync());
        }
    }

    [Fact]
    public async Task RowChecksumUsesTheStandardFnv1aOffsetBasis()
    {
        string source = Path.Combine(_dir, "fnv.db");
        SqliteConnectionStringBuilder csb = new() { DataSource = source, Pooling = false };
        using (SqliteConnection connection = new(csb.ToString()))
        {
            connection.Open();
            foreach (string sql in new[]
            {
                "CREATE TABLE schema_migrations(version INTEGER PRIMARY KEY);",
                "INSERT INTO schema_migrations VALUES (93);",
                "CREATE TABLE settings(key TEXT PRIMARY KEY, value TEXT);",
                "INSERT INTO settings VALUES ('k','v');",
            })
            {
                using SqliteCommand cmd = connection.CreateCommand();
                cmd.CommandText = sql;
                cmd.ExecuteNonQuery();
            }
        }

        Pencil2DbContextFactory factory = new(Path.Combine(_dir, "fnv-target.db"), () => (byte[])_key.Clone(), true);
        ImportReport report = await new ElectronDbImporter(TimeProvider.System).ImportAsync(
            new ImportOptions { SourceDbPath = source, ExpectedSchemaVersion = 1, DryRun = true },
            new SqliteImportTarget(factory, TimeProvider.System));

        TableImportResult settings = report.Tables.Single(t => t.Table == "settings");
        Assert.Equal(1, settings.SourceRows);
        // FNV-1a 64 over "key=k\0value=v\0" with offset basis 14695981039346656037.
        Assert.Equal(0x29C9480447385CAAUL, settings.Checksum);
    }

    [Fact]
    public async Task SourceBelowExpectedSchemaVersionIsRefused()
    {
        string source = CreateSyntheticSource();
        Pencil2DbContextFactory factory = new(Path.Combine(_dir, "target.db"), () => (byte[])_key.Clone(), true);
        await using SqliteImportTarget target = new(factory, TimeProvider.System);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new ElectronDbImporter(TimeProvider.System).ImportAsync(
                new ImportOptions { SourceDbPath = source, ExpectedSchemaVersion = 999 }, target));
    }

    [Fact]
    public async Task ImportReportsAbsenceBackfillFailure()
    {
        string source = CreateSyntheticSourceWithDatedAbsences();
        string targetDb = Path.Combine(_dir, "fail-absence-" + Guid.NewGuid().ToString("N") + ".db");
        Pencil2DbContextFactory factory = new(targetDb, () => (byte[])_key.Clone(), true);
        await using (Pencil2DbContext migrate = factory.CreateDbContext())
        {
            await migrate.Database.MigrateAsync();
            await SeedLookupParentsAsync(migrate);
            await migrate.Database.ExecuteSqlRawAsync(
                "CREATE TRIGGER fail_absence_days BEFORE INSERT ON absence_days BEGIN SELECT RAISE(ABORT, 'boom'); END;");
        }

        ServiceCollection services = new();
        AmbientDbScope scope = new(factory);
        services.AddSingleton(scope);
        using ServiceProvider sp = services.BuildServiceProvider();

        ImportOptions options = new() { SourceDbPath = source, ExpectedSchemaVersion = 1, ReportDirectory = _dir };
        ImportReport report;
        SqliteImportTarget target = new(factory, TimeProvider.System);
        await using (target)
        {
            ElectronDbImporter importer = new(TimeProvider.System, resolveStage: null, services: sp);
            report = await importer.ImportAsync(options, target);
        }

        Assert.Contains(report.PostCommitWarnings, w => w.StartsWith("ABSENCE_DAYS_BACKFILL_FAILED:SqliteException", StringComparison.Ordinal));
        Assert.Equal(3, report.Tables.Single(t => t.Table == "students").ImportedRows);
        Assert.Equal(1, report.Tables.Single(t => t.Table == "users").ImportedRows);
    }

    [Fact]
    public async Task ImportReportsGradeBackfillFailure()
    {
        string source = CreateSyntheticSourceWithDatedAbsences(withValidGrade: true);
        string targetDb = Path.Combine(_dir, "fail-grade-" + Guid.NewGuid().ToString("N") + ".db");
        Pencil2DbContextFactory factory = new(targetDb, () => (byte[])_key.Clone(), true);
        await using (Pencil2DbContext migrate = factory.CreateDbContext())
        {
            await migrate.Database.MigrateAsync();
            await SeedLookupParentsAsync(migrate);
            await migrate.Database.ExecuteSqlRawAsync(
                "CREATE TRIGGER fail_grades BEFORE UPDATE ON grades BEGIN SELECT RAISE(ABORT, 'boom'); END;");
        }

        ServiceCollection services = new();
        AmbientDbScope scope = new(factory);
        services.AddSingleton(scope);
        using ServiceProvider sp = services.BuildServiceProvider();

        ImportOptions options = new() { SourceDbPath = source, ExpectedSchemaVersion = 1, ReportDirectory = _dir };
        ImportReport report;
        SqliteImportTarget target = new(factory, TimeProvider.System);
        await using (target)
        {
            ElectronDbImporter importer = new(TimeProvider.System, resolveStage: null, services: sp);
            report = await importer.ImportAsync(options, target);
        }

        Assert.Contains(report.PostCommitWarnings, w => w.StartsWith("GRADE_ASSESSMENT_BACKFILL_FAILED:DbUpdateException", StringComparison.Ordinal));
        Assert.Equal(3, report.Tables.Single(t => t.Table == "students").ImportedRows);
        Assert.Equal(1, report.Tables.Single(t => t.Table == "users").ImportedRows);
    }

    private string CreateSyntheticSourceWithDatedAbsences(bool withValidGrade = false)
    {
        string path = Path.Combine(_dir, "electron-" + Guid.NewGuid().ToString("N") + ".db");
        string saltHex = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        byte[] derived = Scrypt.DeriveKey(Encoding.UTF8.GetBytes(Password), Encoding.UTF8.GetBytes(saltHex), 16384, 8, 1, 64);
        string hash = $"scrypt${saltHex}${Convert.ToHexString(derived).ToLowerInvariant()}";

        SqliteConnectionStringBuilder csb = new() { DataSource = path, Pooling = false };
        using SqliteConnection connection = new(csb.ToString());
        connection.Open();
        string gradeCreate = withValidGrade
            ? "CREATE TABLE grades(id INTEGER PRIMARY KEY, student_id INTEGER, student_code TEXT, school_year TEXT, cycle_code TEXT, subject TEXT, grade REAL, semester TEXT);"
            : "CREATE TABLE grades(id INTEGER PRIMARY KEY, student_id INTEGER, value REAL);";
        string gradeInsert = withValidGrade
            ? "INSERT INTO grades(id, student_id, student_code, school_year, cycle_code, subject, grade, semester) VALUES (1, 1, 'A1', '2025/2026', 'secondary_collegial', 'الرياضيات (فرض 1)', 15.5, 'S1');"
            : "INSERT INTO grades VALUES (1, 1, 15.5);";

        string[] statements =
        [
            "CREATE TABLE schema_migrations(version INTEGER PRIMARY KEY);",
            "INSERT INTO schema_migrations VALUES (93);",
            "CREATE TABLE users(id INTEGER PRIMARY KEY, name TEXT NOT NULL, email TEXT, role TEXT, password_hash TEXT, firebase_uid TEXT, disabled INTEGER DEFAULT 0, must_change_password INTEGER DEFAULT 0, created_at DATETIME);",
            $"INSERT INTO users(id,name,email,role,password_hash,firebase_uid,created_at) VALUES (10,'legacy.admin','legacy@example.test','admin','{hash}','x','2025-09-01 08:30:00');",
            "CREATE TABLE students(id INTEGER PRIMARY KEY, code TEXT NOT NULL, full_name TEXT NOT NULL, school_year TEXT, level TEXT, school_name TEXT, cycle_code TEXT, status TEXT, created_at DATETIME, legacy_only_column TEXT);",
            "INSERT INTO students(id,code,full_name,school_year,level,school_name,cycle_code,status,created_at,legacy_only_column) VALUES (1,'A1','Student One','2025/2026','1','S','secondary_collegial','active','2025-09-01 08:30:00','x');",
            "INSERT INTO students(id,code,full_name,school_year,level,school_name,cycle_code,status,created_at) VALUES (2,'A2','Student Two','2025/2026','1','S','secondary_collegial','active','2025-09-02 09:00:00');",
            "INSERT INTO students(id,code,full_name,school_year,level,school_name,cycle_code,status,created_at) VALUES (3,'A3','Student Three','2025/2026','2','S','secondary_qualifiant','active','2025-09-03 10:00:00');",
            "CREATE TABLE absences(id INTEGER PRIMARY KEY, student_id INTEGER, student_code TEXT, absence_date TEXT, month TEXT, absence_type TEXT, hours REAL, days REAL, reason TEXT, school_year TEXT, cycle_code TEXT, created_at DATETIME);",
            "INSERT INTO absences VALUES (1,1,'A1','2025-10-12','2025-10','unjustified',2,0,'sick','2025/2026','secondary_collegial','2025-10-05 07:00:00');",
            gradeCreate,
            gradeInsert,
            "CREATE TABLE sync_outbox(id INTEGER PRIMARY KEY, payload TEXT);",
            "INSERT INTO sync_outbox VALUES (1,'{}');",
        ];
        foreach (string sql in statements)
        {
            using SqliteCommand cmd = connection.CreateCommand();
            cmd.CommandText = sql;
            cmd.ExecuteNonQuery();
        }

        return path;
    }

    private static async Task SeedLookupParentsAsync(Pencil2DbContext migrate)
    {
        // FK parents for the cycles the synthetic students reference (the
        // source carries no cycles table; the target enforces the FK).
        migrate.Cycles.AddRange(
            new Cycle { Code = "secondary_collegial", LabelAr = "collegial", SortOrder = 1 },
            new Cycle { Code = "secondary_qualifiant", LabelAr = "qualifiant", SortOrder = 2 });
        migrate.EducationSubjects.Add(
            new EducationSubject { SubjectCode = "الرياضيات (فرض 1)", LabelAr = "الرياضيات (فرض 1)" });
        await migrate.SaveChangesAsync();
    }

    private string CreateSyntheticSource()
    {
        string path = Path.Combine(_dir, "electron-" + Guid.NewGuid().ToString("N") + ".db");
        string saltHex = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        byte[] derived = Scrypt.DeriveKey(Encoding.UTF8.GetBytes(Password), Encoding.UTF8.GetBytes(saltHex), 16384, 8, 1, 64);
        string hash = $"scrypt${saltHex}${Convert.ToHexString(derived).ToLowerInvariant()}";

        SqliteConnectionStringBuilder csb = new() { DataSource = path, Pooling = false };
        using SqliteConnection connection = new(csb.ToString());
        connection.Open();
        string[] statements =
        [
            "CREATE TABLE schema_migrations(version INTEGER PRIMARY KEY);",
            "INSERT INTO schema_migrations VALUES (93);",
            "CREATE TABLE users(id INTEGER PRIMARY KEY, name TEXT NOT NULL, email TEXT, role TEXT, password_hash TEXT, firebase_uid TEXT, disabled INTEGER DEFAULT 0, must_change_password INTEGER DEFAULT 0, created_at DATETIME);",
            $"INSERT INTO users(id,name,email,role,password_hash,firebase_uid,created_at) VALUES (10,'legacy.admin','legacy@example.test','admin','{hash}','x','2025-09-01 08:30:00');",
            "CREATE TABLE students(id INTEGER PRIMARY KEY, code TEXT NOT NULL, full_name TEXT NOT NULL, school_year TEXT, level TEXT, school_name TEXT, cycle_code TEXT, status TEXT, created_at DATETIME, legacy_only_column TEXT);",
            "INSERT INTO students(id,code,full_name,school_year,level,school_name,cycle_code,status,created_at,legacy_only_column) VALUES (1,'A1','Student One','2025/2026','1','S','secondary_collegial','active','2025-09-01 08:30:00','x');",
            "INSERT INTO students(id,code,full_name,school_year,level,school_name,cycle_code,status,created_at) VALUES (2,'A2','Student Two','2025/2026','1','S','secondary_collegial','active','2025-09-02 09:00:00');",
            "INSERT INTO students(id,code,full_name,school_year,level,school_name,cycle_code,status,created_at) VALUES (3,'A3','Student Three','2025/2026','2','S','secondary_qualifiant','active','2025-09-03 10:00:00');",
            "CREATE TABLE absences(id INTEGER PRIMARY KEY, student_id INTEGER, student_code TEXT, month TEXT, absence_type TEXT, hours REAL, days REAL, school_year TEXT, cycle_code TEXT, created_at DATETIME);",
            "INSERT INTO absences VALUES (1,1,'A1','2025-10','unjustified',2,0,'2025/2026','secondary_collegial','2025-10-05 07:00:00');",
            "INSERT INTO absences VALUES (2,2,'A2','2025-10','unjustified',1,0,'2025/2026','secondary_collegial','not-a-date');",
            "CREATE TABLE grades(id INTEGER PRIMARY KEY, student_id INTEGER, value REAL);",
            "INSERT INTO grades VALUES (1,1,15.5);",
            "CREATE TABLE sync_outbox(id INTEGER PRIMARY KEY, payload TEXT);",
            "INSERT INTO sync_outbox VALUES (1,'{}');",
        ];
        foreach (string sql in statements)
        {
            using SqliteCommand cmd = connection.CreateCommand();
            cmd.CommandText = sql;
            cmd.ExecuteNonQuery();
        }

        return path;
    }
}
