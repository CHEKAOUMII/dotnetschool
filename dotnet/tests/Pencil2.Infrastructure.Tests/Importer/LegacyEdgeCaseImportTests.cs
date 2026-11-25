using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Data.Lookups;
using Pencil2.Infrastructure.Encryption;
using Pencil2.Infrastructure.Importer;
using Pencil2.Infrastructure.Importer.LookupResolve;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Importer;

/// <summary>
/// Gated legacy-importer precondition: a legacy fixture DB carrying every known
/// edge case must import end to end with counted rows/rejects — never an aborted
/// transaction and never a silent drop. Covers the remaining C3 cases (FK level),
/// C4 (alias-only subject), H12 (date), H19/H20 (rollback), H22 (NULL student
/// codes / NULL student_files year), H23 (per-row rejects), H24 (unknown enum),
/// H25 (cross-cycle section name), M37 (batched unresolved rows) and the FNV basis.
/// </summary>
public sealed class LegacyEdgeCaseImportTests : IDisposable
{
    private const string Qualifiant = "secondary_qualifiant";
    private const string Collegial = "secondary_collegial";
    private const string Year = "2025/2026";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pencil2-legacy-" + Guid.NewGuid().ToString("N"));
    private readonly byte[] _key = RandomNumberGenerator.GetBytes(32);

    public LegacyEdgeCaseImportTests()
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

    private Pencil2DbContextFactory Factory(string name) => new(Path.Combine(_dir, name), () => (byte[])_key.Clone(), true);

    private static async Task MigrateAsync(Pencil2DbContextFactory factory)
    {
        await using Pencil2DbContext db = factory.CreateDbContext();
        await db.Database.MigrateAsync();
    }

    [Fact]
    public async Task EveryLegacyEdgeCaseEndsAsACountedRowOrReject()
    {
        string source = CreateLegacySource();
        Pencil2DbContextFactory factory = Factory("target.db");
        await MigrateAsync(factory);

        var sink = new EfUnresolvedReferenceStore(factory);
        var stage = new LookupResolveStage(LookupResolvePolicy.Default, sink);
        var importer = new ElectronDbImporter(TimeProvider.System) { ResolveStage = stage };
        string reportDir = Path.Combine(_dir, "reports");

        ImportReport report;
        SqliteImportTarget target = new(factory, TimeProvider.System);
        await using (target)
        {
            report = await importer.ImportAsync(
                new ImportOptions { SourceDbPath = source, ExpectedSchemaVersion = 93, ReportDirectory = reportDir },
                target);
        }

        // --- Counted outcomes per table (imported + rejected == source rows) ---
        AssertCounts(report, "sections", sourceRows: 4, imported: 3, rejected: 1);
        AssertCounts(report, "students", sourceRows: 5, imported: 3, rejected: 2);
        AssertCounts(report, "student_files", sourceRows: 2, imported: 1, rejected: 1);
        AssertCounts(report, "student_movements", sourceRows: 2, imported: 1, rejected: 1);
        AssertCounts(report, "users", sourceRows: 2, imported: 1, rejected: 1);
        AssertCounts(report, "grades", sourceRows: 1, imported: 1, rejected: 0);

        // C3d: the two recovered NULL/''-level sections no longer count as drops.
        Assert.Equal(0, target.LookupQuarantinedRows.GetValueOrDefault("sections"));

        // H23: per-row context, never a bare abort.
        Assert.Contains(report.Rejects, r =>
            r.Table == "sections" && r.Reason.Contains("لعدم توفر سجل مرتبط", StringComparison.Ordinal));
        Assert.Contains(report.Rejects, r =>
            r.Table == "students" && r.Reason.Contains("invalid converted value for 'status'", StringComparison.Ordinal));
        Assert.Contains(report.Rejects, r =>
            r.Table == "students" && r.Reason.Contains("Unparseable date", StringComparison.Ordinal));
        Assert.Contains(report.Rejects, r =>
            r.Table == "student_files" && (r.Reason.Contains("لمخالفة قيود البيانات", StringComparison.Ordinal)
                || r.Reason.Contains("school_year", StringComparison.Ordinal)));
        Assert.Contains(report.Rejects, r =>
            r.Table == "student_movements" && r.Reason.Contains("invalid converted value for 'movement_type'", StringComparison.Ordinal));
        Assert.Contains(report.Rejects, r =>
            r.Table == "users" && r.Reason.Contains("Unparseable timestamp", StringComparison.Ordinal));

        // H25: the cross-cycle section name never becomes a wrong-cycle code.
        MappingReportEntry crossCycle = stage.MappingEntries.Single(e =>
            e.Table == "students" && e.Column == "section" && e.LegacyKey == "102");
        Assert.Equal(LookupRules.NormalizedCrossCycle, crossCycle.Rule);
        Assert.Null(crossCycle.ResolvedCode);

        await AssertDatabaseAsync(factory, sink);

        Assert.True(File.Exists(Path.Combine(reportDir, "import-report.json")));
        Assert.True(File.Exists(Path.Combine(reportDir, "mapping-report.json")));
    }

    [Fact]
    public async Task AnnualChildrenRejectCrossYearParentLinksWithoutLosingValidRows()
    {
        Pencil2DbContextFactory factory = await CreateAnnualParentFixtureAsync("annual-children.db");
        await using var target = new SqliteImportTarget(factory, TimeProvider.System);
        (string Table, Dictionary<string, object?> Fields)[] cases =
        [
            ("student_files", new() { ["student_id"] = 20, ["doc_key"] = "photo", ["is_present"] = 1, ["cycle_code"] = Collegial }),
            ("student_movements", new() { ["student_id"] = 20, ["movement_type"] = "arrival", ["movement_date"] = "2025-09-01", ["cycle_code"] = Collegial }),
            ("teacher_aliases", new() { ["teacher_id"] = 10, ["alias_name"] = "Teacher Alias", ["alias_normalized"] = "teacher alias", ["normalizer_version"] = 1 }),
            ("teacher_cycle_affiliations", new() { ["teacher_id"] = 10, ["cycle_code"] = Collegial, ["source"] = "manual", ["is_active"] = 1 }),
            ("teacher_teaching_assignments", new() { ["teacher_id"] = 10, ["cycle_code"] = Collegial, ["source"] = "manual", ["is_active"] = 1 }),
        ];

        foreach ((string table, Dictionary<string, object?> fields) in cases)
        {
            var wrongYear = new Dictionary<string, object?>(fields) { ["id"] = 1, ["school_year"] = "2026/2027" };
            var matchingYear = new Dictionary<string, object?>(fields) { ["id"] = 2, ["school_year"] = Year };
            await target.BeginTableAsync(table, wrongYear.Keys.ToArray());
            ImportBatchResult batch = await target.WriteBatchAsync(table, [wrongYear, matchingYear]);
            Assert.Equal(1, batch.WrittenRows);
            ImportReject rejection = Assert.Single(batch.Rejects);
            Assert.Equal(table, rejection.Table);
            Assert.Equal("1", rejection.LegacyKey);
            Assert.Contains("لعدم توفر سجل مرتبط", rejection.Reason, StringComparison.Ordinal);
            await target.CompleteTableAsync(table);
        }

        await target.CommitAsync();
        await using Pencil2DbContext db = factory.CreateDbContext();
        foreach ((string table, _) in cases)
        {
            string idsQuery = $"""SELECT id AS Value FROM "{table}" """;
            long[] ids = await db.Database.SqlQueryRaw<long>(idsQuery).ToArrayAsync();
            Assert.Equal([2L], ids);
        }
    }

    [Fact]
    public async Task GradesKeepOptionalLinksToSoftDeletedParentsInTheSameYear()
    {
        Pencil2DbContextFactory factory = await CreateAnnualParentFixtureAsync("annual-soft-deleted.db");
        await using var target = new SqliteImportTarget(factory, TimeProvider.System);
        var grade = new Dictionary<string, object?>
        {
            ["id"] = 1,
            ["school_year"] = Year,
            ["cycle_code"] = Collegial,
            ["student_id"] = 20,
            ["student_code"] = "S20",
            ["subject"] = "MATH",
            ["subject_code"] = "MATH",
            ["teacher_id"] = 10,
        };
        await target.BeginTableAsync("grades", grade.Keys.ToArray());
        ImportBatchResult batch = await target.WriteBatchAsync("grades", [grade]);
        await target.CompleteTableAsync("grades");
        await target.CommitAsync();
        Assert.Equal(1, batch.WrittenRows);
        Assert.Empty(batch.Rejects);
        Assert.Equal(0, target.OrphanedFkCoercions.GetValueOrDefault("grades"));

        await using Pencil2DbContext db = factory.CreateDbContext();
        Assert.Equal(20L, await db.Database.SqlQueryRaw<long>("SELECT student_id AS Value FROM grades").SingleAsync());
        Assert.Equal(10L, await db.Database.SqlQueryRaw<long>("SELECT teacher_id AS Value FROM grades").SingleAsync());
    }

    private async Task<Pencil2DbContextFactory> CreateAnnualParentFixtureAsync(string name)
    {
        Pencil2DbContextFactory factory = Factory(name);
        await using Pencil2DbContext db = factory.CreateDbContext();
        await db.Database.MigrateAsync();
        await LookupSeeder.SeedAsync(db);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO students (id, code, full_name, birth_place, registration_type, school_name, school_year,
                status, cycle_code, level, created_at, updated_at, deleted_at)
            VALUES (20, 'S20', 'Student 20', '', 'new', '', {Year}, 'active', {Collegial}, '',
                '2025-09-01T00:00:00.000Z', '2025-09-01T00:00:00.000Z', '2025-09-02T00:00:00.000Z');
            INSERT INTO teachers (id, school_year, full_name, is_surplus, is_assigned, active, created_at, updated_at, deleted_at)
            VALUES (10, {Year}, 'Teacher 10', 0, 1, 0, '2025-09-01T00:00:00.000Z',
                '2025-09-01T00:00:00.000Z', '2025-09-02T00:00:00.000Z');
            """);
        return factory;
    }

    private static void AssertCounts(ImportReport report, string table, long sourceRows, long imported, long rejected)
    {
        TableImportResult result = report.Tables.Single(t => t.Table == table);
        Assert.Equal(sourceRows, result.SourceRows);
        Assert.Equal(imported, result.ImportedRows);
        Assert.Equal(rejected, result.RejectedRows);
    }

    private static async Task AssertDatabaseAsync(Pencil2DbContextFactory factory, EfUnresolvedReferenceStore sink)
    {
        await using Pencil2DbContext db = factory.CreateDbContext();

        // H22: both NULL-coded students exist under deterministic surrogates.
        List<string> codes = await db.Students.OrderBy(s => s.Id).Select(s => s.Code).ToListAsync();
        Assert.Equal(["LEGACY-100", "LEGACY-101", "S3"], codes);

        // H25 + H12: cross-cycle section is NULL; the valid birth date is a calendar date.
        Student? crossCycle = await db.Students.SingleAsync(s => s.Code == "S3");
        Assert.Null(crossCycle.Section);
        string birthDate = await db.Database.SqlQueryRaw<string>(
            "SELECT birth_date AS Value FROM students WHERE code = 'LEGACY-100'").SingleAsync();
        Assert.Equal("2010-05-13", birthDate);
        Assert.Null(await db.Students.SingleOrDefaultAsync(s => s.Code == "S4"));
        Assert.Null(await db.Students.SingleOrDefaultAsync(s => s.Code == "S6"));

        // C3: NULL and '' level_code sections were backfilled; the unknown level is not present.
        Section? tcs1 = await db.Sections.SingleAsync(s => s.SectionCode == "TCS-1");
        Section? tcs2 = await db.Sections.SingleAsync(s => s.SectionCode == "TCS-2");
        Assert.Equal("TCS", tcs1.LevelCode);
        Assert.Equal("TCS", tcs2.LevelCode);
        Assert.Null(await db.Sections.SingleOrDefaultAsync(s => s.SectionCode == "BAD-1"));

        // C4: the global legacy alias was migrated into the usage cycle and the
        // alias-only grade resolved through it.
        SubjectAlias? alias = await db.SubjectAliases.SingleOrDefaultAsync(a =>
            a.CycleCode == Qualifiant && a.NormalizedAlias == LookupNormalizer.Normalize("رياضيات"));
        Assert.NotNull(alias);
        Assert.Equal("MATH", alias.SubjectCode);
        string subject = await db.Database.SqlQueryRaw<string>(
            "SELECT subject AS Value FROM grades WHERE id = 1").SingleAsync();
        Assert.Equal("MATH", subject);

        // H22: NULL student_files.school_year rejects, the well-formed file lands.
        StudentFile? file = await db.StudentFiles.SingleAsync();
        Assert.Equal("photo", file.DocKey);
        Assert.Equal(Year, file.SchoolYear);

        // H24: only the valid movement type is present.
        StudentMovement movement = await db.StudentMovements.SingleAsync();
        Assert.Equal(MovementType.Arrival, movement.MovementType);

        // H12: bad last_login_at never lands; the good one is canonical UTC text.
        Assert.Equal(1, await db.Users.CountAsync());
        string login = await db.Database.SqlQueryRaw<string>(
            "SELECT last_login_at AS Value FROM users WHERE name = 'good.user'").SingleAsync();
        Assert.Equal("2025-09-01T08:30:00.000Z", login);

        // Unresolved rows are persisted for the cross-cycle section only (bad user
        // and bad movement rows were rejected before reaching the target).
        IReadOnlyList<UnresolvedReferenceRow> pending = await sink.ListAsync("pending");
        UnresolvedReferenceRow unresolved = pending.Single(
            u => u.EntityType == "students" && u.ColumnName == "section");
        Assert.Equal(102, unresolved.EntityRowId);
    }

    [Fact]
    public async Task FailedImportRollsBackAndReleasesTheWriteLock()
    {
        string source = CreateLegacySource();
        Pencil2DbContextFactory factory = Factory("target.db");
        await MigrateAsync(factory);

        SqliteImportTarget inner = new(factory, TimeProvider.System);
        var failing = new FailingImportTarget(inner, failTable: "student_files");
        try
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => new ElectronDbImporter(TimeProvider.System)
                .ImportAsync(new ImportOptions { SourceDbPath = source, ExpectedSchemaVersion = 93 }, failing));
        }
        finally
        {
            await inner.DisposeAsync();
        }

        Assert.True(failing.RollbackCalled);

        // H20: nothing committed and the RESERVED lock is gone, so a new writer
        // (the DDL below needs the write lock) can proceed immediately.
        await using Pencil2DbContext db = factory.CreateDbContext();
        Assert.Equal(0, await db.Students.CountAsync());
        await db.Database.ExecuteSqlRawAsync("CREATE TABLE lock_probe(value INTEGER);");
        Assert.True(await db.Database.SqlQueryRaw<int>(
            "SELECT COUNT(*) AS Value FROM sqlite_master WHERE name = 'lock_probe'").SingleAsync() == 1);
    }

    [Fact]
    public async Task FailedWorklistFlushRollsBackTheWholeImport()
    {
        string source = CreateLegacySource();
        Pencil2DbContextFactory factory = Factory("target.db");
        await MigrateAsync(factory);

        var sink = new EfUnresolvedReferenceStore(factory);
        var stage = new LookupResolveStage(LookupResolvePolicy.Default, sink);
        var importer = new ElectronDbImporter(TimeProvider.System) { ResolveStage = stage };
        SqliteImportTarget inner = new(factory, TimeProvider.System);
        var failing = new FailingWorklistTarget(inner);
        try
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => importer.ImportAsync(
                new ImportOptions { SourceDbPath = source, ExpectedSchemaVersion = 93 }, failing));
        }
        finally
        {
            await inner.DisposeAsync();
        }

        Assert.True(failing.RollbackCalled);

        // Task 20: the worklist shares the import transaction, so a failed flush
        // cannot leave either the imported rows or the unresolved rows behind.
        await using Pencil2DbContext db = factory.CreateDbContext();
        Assert.Equal(0, await db.Students.CountAsync());
        Assert.Equal(0, await db.Sections.CountAsync());
        Assert.Equal(0, await sink.CountAsync());
        await db.Database.ExecuteSqlRawAsync("CREATE TABLE lock_probe(value INTEGER);");
        Assert.True(await db.Database.SqlQueryRaw<int>(
            "SELECT COUNT(*) AS Value FROM sqlite_master WHERE name = 'lock_probe'").SingleAsync() == 1);
    }

    [Fact]
    public async Task SubjectUsageFallsBackToTheStudentCycleWhenGradesLackIt()
    {
        string path = Path.Combine(_dir, "usage-fallback.db");
        SqliteConnectionStringBuilder csb = new() { DataSource = path, Pooling = false };
        using SqliteConnection connection = new(csb.ToString());
        await connection.OpenAsync();
        foreach (string sql in new[]
        {
            "CREATE TABLE students(id INTEGER PRIMARY KEY, cycle_code TEXT);",
            $"INSERT INTO students VALUES (1,'{Qualifiant}'), (2,'{Collegial}');",
            "CREATE TABLE grades(id INTEGER PRIMARY KEY, student_id INTEGER, subject TEXT);",
            "INSERT INTO grades VALUES (1,1,'رياضيات'), (2,2,'رياضيات');",
        })
        {
            await using SqliteCommand cmd = connection.CreateCommand();
            cmd.CommandText = sql;
            await cmd.ExecuteNonQueryAsync();
        }

        SubjectUsageMap usage = await SubjectUsageAnalyzer.AnalyzeAsync(connection);

        Assert.Equal([Collegial, Qualifiant], usage.CyclesByNormalized[LookupNormalizer.Normalize("رياضيات")]);
        Assert.Contains(usage.Notes, n => n.Contains("students.cycle_code", StringComparison.Ordinal));
    }

    private string CreateLegacySource() =>
        CreateLegacySource(Path.Combine(_dir, "legacy-src-" + Guid.NewGuid().ToString("N") + ".db"));

    private static string CreateLegacySource(string path)
    {
        SqliteConnectionStringBuilder csb = new() { DataSource = path, Pooling = false };
        using SqliteConnection connection = new(csb.ToString());
        connection.Open();
        string[] statements =
        [
            "CREATE TABLE schema_migrations(version INTEGER PRIMARY KEY);",
            "INSERT INTO schema_migrations VALUES (93);",
            "CREATE TABLE institution_cycles(id INTEGER PRIMARY KEY AUTOINCREMENT, cycle_code TEXT NOT NULL UNIQUE, is_active INTEGER NOT NULL DEFAULT 1, seed_profile_version_hint TEXT NOT NULL, sort_order INTEGER NOT NULL DEFAULT 0, created_at DATETIME, updated_at DATETIME);",
            $"INSERT INTO institution_cycles(cycle_code,is_active,seed_profile_version_hint) VALUES ('{Qualifiant}',1,'v1'),('{Collegial}',1,'v1');",
            "CREATE TABLE education_levels(level_code TEXT NOT NULL, cycle_code TEXT NOT NULL, label_ar TEXT NOT NULL DEFAULT '', label_fr TEXT, sort_order INTEGER NOT NULL DEFAULT 0, is_active INTEGER NOT NULL DEFAULT 1, PRIMARY KEY(level_code, cycle_code));",
            $"INSERT INTO education_levels VALUES ('TCS','{Qualifiant}','TCS AR',NULL,1,1), ('1APIC','{Collegial}','1APIC AR',NULL,1,1);",
            "CREATE TABLE education_subjects(subject_code TEXT PRIMARY KEY, label_ar TEXT NOT NULL DEFAULT '', label_fr TEXT, sort_order INTEGER NOT NULL DEFAULT 0, is_active INTEGER NOT NULL DEFAULT 1);",
            "INSERT INTO education_subjects VALUES ('MATH','Math AR','Mathématiques',1,1), ('PHYSICS','Physics AR','Physique',2,1);",
            "CREATE TABLE subject_aliases(id INTEGER PRIMARY KEY AUTOINCREMENT, raw_alias TEXT NOT NULL, normalized_alias TEXT NOT NULL UNIQUE, subject_code TEXT NOT NULL, source TEXT);",
            "INSERT INTO subject_aliases VALUES (1,'رياضيات','ryadyat','MATH','test');",
            "CREATE TABLE sections(id INTEGER PRIMARY KEY AUTOINCREMENT, section_code TEXT NOT NULL, raw_name TEXT NOT NULL, normalized_name TEXT NOT NULL, cycle_code TEXT NOT NULL, level_code TEXT, stream_code TEXT, school_year TEXT NOT NULL, is_active INTEGER NOT NULL DEFAULT 1, UNIQUE(section_code, cycle_code, school_year));",
            $"INSERT INTO sections(id,section_code,raw_name,normalized_name,cycle_code,level_code,stream_code,school_year) VALUES "
                + "(1,'TCS-1','TCS one','tcs one','" + Qualifiant + "',NULL,NULL,'" + Year + "'), "
                + "(2,'TCS-2','TCS two','tcs two','" + Qualifiant + "','','','" + Year + "'), "
                + "(3,'1APIC-1','First APIC Group','first apic group','" + Collegial + "','1APIC',NULL,'" + Year + "'), "
                + "(4,'BAD-1','Bad Level Section','bad level section','" + Qualifiant + "','ZZZ',NULL,'" + Year + "');",
            "CREATE TABLE students(id INTEGER PRIMARY KEY AUTOINCREMENT, code TEXT, full_name TEXT NOT NULL, family_name TEXT, birth_date TEXT, birth_place TEXT, gender TEXT, section TEXT, level TEXT, school_name TEXT, school_year TEXT, status TEXT DEFAULT 'active', registration_type TEXT DEFAULT 'new', cycle_code TEXT, created_at DATETIME, UNIQUE(code, school_year));",
            $"INSERT INTO students(id,code,full_name,birth_date,birth_place,gender,section,level,school_name,school_year,status,registration_type,cycle_code,created_at) VALUES "
                + "(100,NULL,'Null Code One','2010-05-13','Here','M','TCS-1','TCS','S','" + Year + "','active','new','" + Qualifiant + "','2025-09-01 08:30:00'), "
                + "(101,NULL,'Null Code Two',NULL,'Here','F','TCS-1','TCS','S','" + Year + "','active','new','" + Qualifiant + "','2025-09-01 08:30:00'), "
                + "(102,'S3','Cross Cycle','2010-01-01','Here','M','1APIC-1','TCS','S','" + Year + "','active','new','" + Qualifiant + "','2025-09-01 08:30:00'), "
                + "(103,'S4','Unknown Status','2010-01-01','Here','M','TCS-1','TCS','S','" + Year + "','suspended','new','" + Qualifiant + "','2025-09-01 08:30:00'), "
                + "(105,'S6','Bad Birth Date','2010-13-45','Here','F','TCS-1','TCS','S','" + Year + "','active','new','" + Qualifiant + "','2025-09-01 08:30:00');",
            "CREATE TABLE users(id INTEGER PRIMARY KEY, name TEXT NOT NULL, email TEXT, role TEXT, password_hash TEXT, disabled INTEGER DEFAULT 0, must_change_password INTEGER DEFAULT 0, last_login_at DATETIME, created_at DATETIME);",
            "INSERT INTO users VALUES (10,'good.user','good@example.test','admin',NULL,0,0,'2025-09-01 08:30:00','2025-09-01 08:30:00'), "
                + "(11,'bad.user','bad@example.test','admin',NULL,0,0,'garbage','2025-09-01 08:30:00');",
            "CREATE TABLE student_files(id INTEGER PRIMARY KEY AUTOINCREMENT, student_id INTEGER NOT NULL, doc_key TEXT NOT NULL, is_present INTEGER DEFAULT 0, school_year TEXT, cycle_code TEXT, updated_at DATETIME DEFAULT CURRENT_TIMESTAMP, UNIQUE(student_id, doc_key, school_year));",
            $"INSERT INTO student_files VALUES (1,100,'birth_cert',1,NULL,'{Qualifiant}','2025-09-01 08:30:00'), "
                + $"(2,100,'photo',1,'{Year}','{Qualifiant}','2025-09-01 08:30:00');",
            "CREATE TABLE student_movements(id INTEGER PRIMARY KEY AUTOINCREMENT, student_id INTEGER NOT NULL, movement_type TEXT NOT NULL, from_section TEXT, to_section TEXT, movement_date DATE NOT NULL, notes TEXT, school_year TEXT, cycle_code TEXT, created_at DATETIME);",
            $"INSERT INTO student_movements VALUES (1,100,'unknown_type',NULL,'TCS-1','2025-10-01',NULL,'{Year}','{Qualifiant}','2025-09-01 08:30:00'), "
                + $"(2,100,'arrival',NULL,'TCS-1','2025-10-02',NULL,'{Year}','{Qualifiant}','2025-09-01 08:30:00');",
            "CREATE TABLE grades(id INTEGER PRIMARY KEY AUTOINCREMENT, student_id INTEGER, student_code TEXT, teacher_id INTEGER, subject TEXT, grade REAL, semester INTEGER, teacher_name TEXT, level TEXT, section TEXT, school_year TEXT, cycle_code TEXT, created_at DATETIME);",
            $"INSERT INTO grades(student_id,student_code,subject,grade,semester,school_year,cycle_code,created_at) VALUES "
                + "(100,'LEGACY-100','رياضيات',15,1,'" + Year + "','" + Qualifiant + "','2025-09-01 08:30:00');",
        ];
        foreach (string sql in statements)
        {
            using SqliteCommand cmd = connection.CreateCommand();
            cmd.CommandText = sql;
            cmd.ExecuteNonQuery();
        }

        return path;
    }

    /// <summary>H20 probe: delegate everything, then fail mid-table with the write transaction open.</summary>
    private sealed class FailingImportTarget : IImportTarget
    {
        private readonly IImportTarget _inner;
        private readonly string _failTable;

        public FailingImportTarget(IImportTarget inner, string failTable)
        {
            _inner = inner;
            _failTable = failTable;
        }

        public bool RollbackCalled { get; private set; }

        public Task BeginTableAsync(string table, IReadOnlyList<string> columns, CancellationToken ct = default) =>
            _inner.BeginTableAsync(table, columns, ct);

        public Task<ImportBatchResult> WriteBatchAsync(
            string table, IReadOnlyList<IReadOnlyDictionary<string, object?>> rows, CancellationToken ct = default) =>
            string.Equals(table, _failTable, StringComparison.Ordinal)
                ? throw new InvalidOperationException($"boom in {table}")
                : _inner.WriteBatchAsync(table, rows, ct);

        public Task WriteUnresolvedAsync(
            IReadOnlyList<UnresolvedReferenceRow> rows, CancellationToken ct = default) =>
            _inner.WriteUnresolvedAsync(rows, ct);

        public Task CompleteTableAsync(string table, CancellationToken ct = default) =>
            _inner.CompleteTableAsync(table, ct);

        public Task CommitAsync(CancellationToken ct = default) => _inner.CommitAsync(ct);

        public Task RollbackAsync(CancellationToken ct = default)
        {
            RollbackCalled = true;
            return _inner.RollbackAsync(ct);
        }

        public Task<IReadOnlyDictionary<string, ImportColumnKind>> GetColumnKindsAsync(
            string sourceTable, IReadOnlyList<string> columns, CancellationToken ct = default) =>
            _inner.GetColumnKindsAsync(sourceTable, columns, ct);
    }

    /// <summary>Task 20 probe: fail the unresolved-reference flush with the import transaction open.</summary>
    private sealed class FailingWorklistTarget : IImportTarget
    {
        private readonly IImportTarget _inner;

        public FailingWorklistTarget(IImportTarget inner) => _inner = inner;

        public bool RollbackCalled { get; private set; }

        public Task BeginTableAsync(string table, IReadOnlyList<string> columns, CancellationToken ct = default) =>
            _inner.BeginTableAsync(table, columns, ct);

        public Task<ImportBatchResult> WriteBatchAsync(
            string table, IReadOnlyList<IReadOnlyDictionary<string, object?>> rows, CancellationToken ct = default) =>
            _inner.WriteBatchAsync(table, rows, ct);

        public Task WriteUnresolvedAsync(
            IReadOnlyList<UnresolvedReferenceRow> rows, CancellationToken ct = default) =>
            throw new InvalidOperationException("boom in worklist");

        public Task CompleteTableAsync(string table, CancellationToken ct = default) =>
            _inner.CompleteTableAsync(table, ct);

        public Task CommitAsync(CancellationToken ct = default) => _inner.CommitAsync(ct);

        public Task RollbackAsync(CancellationToken ct = default)
        {
            RollbackCalled = true;
            return _inner.RollbackAsync(ct);
        }

        public Task<IReadOnlyDictionary<string, ImportColumnKind>> GetColumnKindsAsync(
            string sourceTable, IReadOnlyList<string> columns, CancellationToken ct = default) =>
            _inner.GetColumnKindsAsync(sourceTable, columns, ct);
    }
}
