using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Encryption;
using Pencil2.Infrastructure.Importer;
using Pencil2.Infrastructure.Importer.LookupResolve;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Importer.LookupResolve;

/// <summary>
/// Step 2b resolve stage: dry-run + full import through ElectronDbImporter,
/// direct row-resolution units, alias migration, section backfill, usage
/// analysis, writers, and the mapping report. The synthetic source is legacy
/// shaped and built per test (no real data).
/// </summary>
public sealed class ResolveStageTests : IDisposable
{
    private const string Qualifiant = "secondary_qualifiant";
    private const string Collegial = "secondary_collegial";
    private const string Year = "2025/2026";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pencil2-resolve-" + Guid.NewGuid().ToString("N"));
    private readonly byte[] _key = RandomNumberGenerator.GetBytes(32);

    public ResolveStageTests()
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

    private string CreateSource()
    {
        string path = Path.Combine(_dir, "electron-" + Guid.NewGuid().ToString("N") + ".db");
        SqliteConnectionStringBuilder csb = new() { DataSource = path, Pooling = false };
        using SqliteConnection connection = new(csb.ToString());
        connection.Open();
        string[] statements =
        [
            "CREATE TABLE schema_migrations(version INTEGER PRIMARY KEY);",
            "INSERT INTO schema_migrations VALUES (93);",
            "CREATE TABLE institution_cycles(id INTEGER PRIMARY KEY AUTOINCREMENT, cycle_code TEXT NOT NULL UNIQUE, is_active INTEGER NOT NULL DEFAULT 1, seed_profile_version_hint TEXT NOT NULL, sort_order INTEGER NOT NULL DEFAULT 0, created_at DATETIME, updated_at DATETIME);",
            $"INSERT INTO institution_cycles(cycle_code, is_active, seed_profile_version_hint) VALUES ('{Qualifiant}',1,'v1'), ('{Collegial}',1,'v1');",
            "CREATE TABLE education_levels(level_code TEXT NOT NULL, cycle_code TEXT NOT NULL, label_ar TEXT NOT NULL DEFAULT '', label_fr TEXT, sort_order INTEGER NOT NULL DEFAULT 0, is_active INTEGER NOT NULL DEFAULT 1, PRIMARY KEY(level_code, cycle_code));",
            $"INSERT INTO education_levels VALUES ('TCS','{Qualifiant}','الجذع المشترك العلمي',NULL,1,1), ('1BACSM','{Qualifiant}','الأولى باكالوريا العلوم الرياضية',NULL,5,1), ('2BACSM','{Qualifiant}','الثانية باكالوريا علوم رياضية',NULL,11,1), ('1APIC','{Collegial}','الأولى إعدادي',NULL,1,1);",
            "CREATE TABLE education_subjects(subject_code TEXT PRIMARY KEY, label_ar TEXT NOT NULL DEFAULT '', label_fr TEXT, sort_order INTEGER NOT NULL DEFAULT 0, is_active INTEGER NOT NULL DEFAULT 1);",
            "INSERT INTO education_subjects VALUES ('MATH','الرياضيات',NULL,1,1), ('PHYSICS_CHEMISTRY','الفيزياء والكيمياء',NULL,2,1);",
            "CREATE TABLE sections(id INTEGER PRIMARY KEY AUTOINCREMENT, section_code TEXT NOT NULL, raw_name TEXT NOT NULL, normalized_name TEXT NOT NULL, cycle_code TEXT NOT NULL, level_code TEXT, stream_code TEXT, school_year TEXT NOT NULL, is_active INTEGER NOT NULL DEFAULT 1, UNIQUE(section_code, cycle_code, school_year));",
            $"INSERT INTO sections(id, section_code, raw_name, normalized_name, cycle_code, level_code, stream_code, school_year) VALUES (1,'2BACSM-1','2BACSM-1','2bacsm 1','{Qualifiant}',NULL,NULL,'{Year}'), (2,'TCS-1','TCS-1','tcs 1','{Qualifiant}',NULL,NULL,'{Year}'), (3,'1APIC-2','1APIC-2','1apic 2','{Collegial}','1APIC',NULL,'{Year}'), (4,'1APIC-1','First APIC Group','first apic group','{Collegial}',NULL,NULL,'{Year}');",
            "CREATE TABLE level_aliases(id INTEGER PRIMARY KEY AUTOINCREMENT, cycle_code TEXT NOT NULL, raw_alias TEXT NOT NULL, normalized_alias TEXT NOT NULL, level_code TEXT NOT NULL, source TEXT, UNIQUE(cycle_code, normalized_alias));",
            $"INSERT INTO level_aliases VALUES (1,'{Qualifiant}','جذع مشترك','jd3 mchtark','TCS','test'), (2,'{Qualifiant}','Tronc Commun','tronc commun','TCS','test'), (3,'{Qualifiant}','tronc-commun','tronc-commun','1BACSM','test');",
            "CREATE TABLE subject_aliases(id INTEGER PRIMARY KEY AUTOINCREMENT, raw_alias TEXT NOT NULL, normalized_alias TEXT NOT NULL UNIQUE, subject_code TEXT NOT NULL, source TEXT);",
            "INSERT INTO subject_aliases VALUES (1,'رياضيات','ryadyat','MATH','test'), (2,'Unused Alias','unused alias','PHYSICS_CHEMISTRY','test');",
            "CREATE TABLE teachers(id INTEGER PRIMARY KEY AUTOINCREMENT, full_name TEXT NOT NULL, school_year TEXT);",
            $"INSERT INTO teachers(id, full_name, school_year) VALUES (1,'Karim Bennani','{Year}'), (2,'Salma Idrissi','{Year}');",
            "CREATE TABLE teacher_aliases(id INTEGER PRIMARY KEY AUTOINCREMENT, teacher_id INTEGER NOT NULL, alias_name TEXT NOT NULL, alias_normalized TEXT NOT NULL, source TEXT, school_year TEXT NOT NULL, UNIQUE(teacher_id, school_year, alias_normalized));",
            "INSERT INTO teacher_aliases VALUES (1,1,'Karim B.','karim b','test','2024/2025'), (2,1,'Karim B.','karim b','test','2025/2026'), (3,2,'Salma I.','salma i','test','2024/2025');",
            "CREATE TABLE name_aliases(id INTEGER PRIMARY KEY AUTOINCREMENT, entity_type TEXT NOT NULL, canonical_id INTEGER NOT NULL, alias_text TEXT NOT NULL, alias_normalized TEXT NOT NULL, source TEXT NOT NULL, school_year TEXT, confidence REAL DEFAULT 1.0, created_at TEXT DEFAULT (datetime('now')), UNIQUE(entity_type, alias_normalized, school_year));",
            $"INSERT INTO name_aliases(entity_type, canonical_id, alias_text, alias_normalized, source, school_year) VALUES ('teacher',1,'K. Bennani','k bennani','test','{Year}'), ('mystery',9,'Xyz Abc','xyz abc','test','{Year}');",
            "CREATE TABLE students(id INTEGER PRIMARY KEY, code TEXT NOT NULL, full_name TEXT NOT NULL, section TEXT, level TEXT, school_year TEXT, cycle_code TEXT, status TEXT, school_name TEXT, created_at DATETIME);",
            "INSERT INTO students(id,code,full_name,section,level,school_year,cycle_code,status,school_name,created_at) VALUES "
                + "(1,'S1','Exact Section','2BACSM-1','2BACSM','2025/2026','secondary_qualifiant','active','S','2025-09-01 08:30:00'), "
                + "(2,'S2','Alias Level','TCS-1','جذع مشترك','2025/2026','secondary_qualifiant','active','S','2025-09-01 08:30:00'), "
                + "(3,'S3','Ambiguous Level','TCS-1','Tronc Commun','2025/2026','secondary_qualifiant','active','S','2025-09-01 08:30:00'), "
                + "(4,'S4','Empty Section','   ','TCS','2025/2026','secondary_qualifiant','active','S','2025-09-01 08:30:00'), "
                + "(5,'S5','Null Cycle','2BACSM-1','2BACSM','2025/2026',NULL,'active','S','2025-09-01 08:30:00'), "
                + "(6,'S6','Null Cycle Unknown','ZZZ-9','ZZZ','2025/2026',NULL,'active','S','2025-09-01 08:30:00');",
            "CREATE TABLE grades(id INTEGER PRIMARY KEY AUTOINCREMENT, student_id INTEGER, student_code TEXT, teacher_id INTEGER, subject TEXT, grade REAL, semester INTEGER, teacher_name TEXT, level TEXT, section TEXT, school_year TEXT, cycle_code TEXT, created_at DATETIME);",
            "INSERT INTO grades(student_id,student_code,teacher_id,subject,grade,semester,teacher_name,level,section,school_year,cycle_code) VALUES "
                + "(1,'S1',1,'MATH',15,1,'Karim',NULL,NULL,'2025/2026','secondary_qualifiant'), "
                + "(1,'S1',1,'الرياضيات',14,1,'Karim',NULL,NULL,'2025/2026','secondary_qualifiant'), "
                + "(1,'S1',1,'Physics-Chemistry',13,1,'Karim',NULL,NULL,'2025/2026','secondary_qualifiant'), "
                + "(1,'S1',1,'MATHX',12,1,'Karim',NULL,NULL,'2025/2026','secondary_qualifiant'), "
                + "(1,'S1',1,'   ',11,1,'Karim',NULL,NULL,'2025/2026','secondary_qualifiant');",
        ];
        foreach (string sql in statements)
        {
            using SqliteCommand cmd = connection.CreateCommand();
            cmd.CommandText = sql;
            cmd.ExecuteNonQuery();
        }

        return path;
    }

    private static LookupResolvePolicy TestPolicy() => LookupResolvePolicy.Default with
    {
        SubjectAliasCycles = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
        {
            [LookupNormalizer.Normalize("رياضيات")] = [Qualifiant],
        },
        NameAliasHomes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["teacher"] = "teacher_aliases",
        },
    };

    private Pencil2DbContextFactory TargetFactory(string name) =>
        new(Path.Combine(_dir, name), () => (byte[])_key.Clone(), true);

    private static async Task EnsureTargetAsync(Pencil2DbContextFactory factory)
    {
        await using Pencil2DbContext db = factory.CreateDbContext();
        await db.Database.EnsureCreatedAsync();
    }

    [Fact]
    public async Task DryRunResolvesRowsEmitsMappingReportAndWritesNothing()
    {
        string source = CreateSource();
        Pencil2DbContextFactory factory = TargetFactory("target.db");
        await EnsureTargetAsync(factory);

        var sink = new InMemoryUnresolvedReferenceStore();
        var stage = new LookupResolveStage(TestPolicy(), sink);
        var importer = new ElectronDbImporter(TimeProvider.System) { ResolveStage = stage };
        string reportDir = Path.Combine(_dir, "reports");
        ImportReport report = await importer.ImportAsync(
            new ImportOptions { SourceDbPath = source, ExpectedSchemaVersion = 1, DryRun = true, ReportDirectory = reportDir },
            new SqliteImportTarget(factory, TimeProvider.System));

        await using (Pencil2DbContext db = factory.CreateDbContext())
        {
            Assert.Equal(0, await db.Students.CountAsync());
            Assert.Equal(0, await db.UnresolvedReferences.CountAsync());
        }

        Assert.True(File.Exists(Path.Combine(reportDir, "mapping-report.json")));
        Assert.True(File.Exists(Path.Combine(reportDir, "mapping-report.md")));
        HashSet<string> rules = stage.MappingEntries.Select(e => e.Rule).ToHashSet(StringComparer.Ordinal);
        Assert.Contains("exact", rules);
        Assert.Contains("alias", rules);
        Assert.Contains("ambiguous", rules);
        Assert.Contains("normalized:exact", rules);
        Assert.Contains("empty-to-null", rules);
        Assert.Contains("null-cycle-inferred", rules);
        Assert.Contains("null-cycle-review", rules);
        Assert.Contains("unmatched", rules);

        // H19: a dry run keeps the unresolved snapshot in memory (the live sink
        // stays untouched), so the buffer is the inspection surface here.

        // Ambiguous entity value: NULL + unresolved row (never picked).
        UnresolvedReferenceRow ambiguous = stage.BufferedUnresolved.Single(
            r => r.EntityType == "students" && r.EntityRowId == 3 && r.ColumnName == "level");
        Assert.Equal("Tronc Commun", ambiguous.RawText);
        Assert.Equal("pending", ambiguous.Status);
        Assert.Null(ambiguous.SuggestedCanonical);

        // Empty section: NULL, mapping entry, but no unresolved row.
        Assert.DoesNotContain(stage.BufferedUnresolved, r =>
            r.EntityType == "students" && r.EntityRowId == 4 && r.ColumnName == "section");
        Assert.Contains(stage.MappingEntries, e =>
            e.Table == "students" && e.Column == "section" && e.LegacyKey == "4" && e.Rule == "empty-to-null");

        // NULL cycle inferred from section; unknown NULL cycle routed to review.
        Assert.Contains(stage.MappingEntries, e =>
            e.Table == "students" && e.Column == "cycle_code" && e.LegacyKey == "5"
            && e.Rule == "null-cycle-inferred" && e.ResolvedCode == Qualifiant);
        Assert.Contains(stage.BufferedUnresolved, r =>
            r.EntityType == "students" && r.EntityRowId == 6 && r.ColumnName == "cycle_code");

        // Fact rows meaningless without the lookup quarantine with provenance.
        Assert.True(stage.QuarantinedRows >= 2);
        Assert.Contains(report.Rejects, r =>
            r.Table == "grades" && r.Detail != null && r.Detail.Contains("rule=unmatched", StringComparison.Ordinal));
        Assert.Contains(report.Rejects, r =>
            r.Table == "grades" && r.Detail != null && r.Detail.Contains("column=subject", StringComparison.Ordinal)
            && r.Detail.Contains("raw='", StringComparison.Ordinal));
        Assert.Contains(stage.BufferedUnresolved, r =>
            r.EntityType == "grades" && r.EntityRowId == 4 && r.ColumnName == "subject");
        Assert.DoesNotContain(stage.BufferedUnresolved, r =>
            r.EntityType == "grades" && r.EntityRowId == 5 && r.ColumnName == "subject");

        // Alias migration ran (dry-run: computed, reviewed, not written).
        Assert.NotNull(stage.AliasMigration);
        Assert.NotEmpty(stage.AliasMigration!.ReviewedSubjectAliases);
        Assert.Contains(stage.AliasMigration.NameAliasPlan.RemainingTypes, t => t == "mystery");
        Assert.True(stage.AliasMigration.NameAliasPlan.MigratedByType.ContainsKey("teacher"));
        Assert.NotNull(stage.SectionBackfill);
        Assert.True(stage.SectionBackfill!.Updates.Count >= 2);
    }

    [Fact]
    public async Task FullImportLoadsResolvedRowsPopulatesAliasesAndUnresolvedTable()
    {
        string source = CreateSource();
        Pencil2DbContextFactory factory = TargetFactory("target.db");
        await EnsureTargetAsync(factory);

        var stage = new LookupResolveStage(TestPolicy(), new EfUnresolvedReferenceStore(factory));
        var importer = new ElectronDbImporter(TimeProvider.System) { ResolveStage = stage };
        string reportDir = Path.Combine(_dir, "reports");
        SqliteImportTarget target = new(factory, TimeProvider.System);
        await using (target)
        {
            await importer.ImportAsync(
                new ImportOptions { SourceDbPath = source, ExpectedSchemaVersion = 1, ReportDirectory = reportDir }, target);
        }

        await using (Pencil2DbContext db = factory.CreateDbContext())
        {
            Student? s1 = await db.Students.SingleOrDefaultAsync(s => s.Code == "S1");
            Assert.NotNull(s1);
            Assert.Equal("2BACSM-1", s1.Section);
            Assert.Equal(Qualifiant, s1.CycleCode);
            Assert.Equal(LookupNormalizer.Normalize("Exact Section"), s1.NormalizedFullName);
            Assert.Equal(LookupNormalizer.Version, s1.NormalizerVersion);
            Student? s2 = await db.Students.SingleOrDefaultAsync(s => s.Code == "S2");
            Assert.NotNull(s2);
            Assert.Equal("TCS", s2.Level);
            Student? s5 = await db.Students.SingleOrDefaultAsync(s => s.Code == "S5");
            Assert.NotNull(s5);
            Assert.Equal(Qualifiant, s5.CycleCode);
            Student? s4 = await db.Students.SingleOrDefaultAsync(s => s.Code == "S4");
            Assert.NotNull(s4);
            Assert.Null(s4.Section);

            // Ambiguous level NULLs into a NOT NULL column: target quarantine
            // (counted, never neutrally coerced) instead of a silent ''.
            Assert.Null(await db.Students.SingleOrDefaultAsync(s => s.Code == "S3"));

            List<UnresolvedReference> pending =
                await db.UnresolvedReferences.Where(u => u.Status == "pending").ToListAsync();
            Assert.DoesNotContain(pending, u => u.EntityType == "sections");
            Assert.Contains(pending, u => u.EntityType == "students" && u.EntityRowId == 3 && u.ColumnName == "level");
            Assert.Contains(pending, u => u.EntityType == "grades" && u.EntityRowId == 4 && u.ColumnName == "subject");

            LevelAlias? level = await db.LevelAliases.SingleOrDefaultAsync(a =>
                a.CycleCode == Qualifiant && a.NormalizedAlias == LookupNormalizer.Normalize("جذع مشترك"));
            Assert.NotNull(level);
            Assert.Equal("TCS", level.LevelCode);
            Assert.Equal(LookupNormalizer.Version, level.NormalizerVersion);
            SubjectAlias? subject = await db.SubjectAliases.SingleOrDefaultAsync(a =>
                a.CycleCode == Qualifiant && a.NormalizedAlias == LookupNormalizer.Normalize("رياضيات"));
            Assert.NotNull(subject);
            Assert.Equal("MATH", subject.SubjectCode);
            TeacherAlias? rollover = await db.TeacherAliases.SingleOrDefaultAsync(a =>
                a.TeacherId == 2 && a.SchoolYear == Year);
            Assert.NotNull(rollover);
            Assert.Equal("rollover", rollover.Source);
            Assert.True(await db.SectionAliases.AnyAsync(a => a.CycleCode == Collegial));
            TeacherAlias? retired = await db.TeacherAliases.SingleOrDefaultAsync(a =>
                a.TeacherId == 1 && a.AliasNormalized == LookupNormalizer.Normalize("K. Bennani"));
            Assert.NotNull(retired);

            Section? explicitSec = await db.Sections.SingleOrDefaultAsync(
                s => s.SectionCode == "1APIC-2" && s.SchoolYear == Year);
            Assert.NotNull(explicitSec);
            Assert.Equal("1APIC", explicitSec.LevelCode);
            Assert.Equal(Collegial, explicitSec.CycleCode);
            Section? backfilled = await db.Sections.SingleOrDefaultAsync(
                s => s.SectionCode == "2BACSM-1" && s.SchoolYear == Year);
            Assert.NotNull(backfilled);
            Assert.Equal("2BACSM", backfilled.LevelCode);
            Section? tcs = await db.Sections.SingleOrDefaultAsync(
                s => s.SectionCode == "TCS-1" && s.SchoolYear == Year);
            Assert.NotNull(tcs);
            Assert.Equal("TCS", tcs.LevelCode);
        }

        Assert.True(File.Exists(Path.Combine(reportDir, "mapping-report.json")));
        Assert.True(target.LookupQuarantinedRows.GetValueOrDefault("students") >= 1);
    }

    [Fact]
    public async Task DryRunNeverWritesUnresolvedRowsToTheEfSink()
    {
        string source = CreateSource();
        Pencil2DbContextFactory factory = TargetFactory("target.db");
        await EnsureTargetAsync(factory);

        var stage = new LookupResolveStage(TestPolicy(), new EfUnresolvedReferenceStore(factory));
        var importer = new ElectronDbImporter(TimeProvider.System) { ResolveStage = stage };
        SqliteImportTarget target = new(factory, TimeProvider.System);
        await using (target)
        {
            await importer.ImportAsync(
                new ImportOptions { SourceDbPath = source, ExpectedSchemaVersion = 1, DryRun = true },
                target);
        }

        await using Pencil2DbContext db = factory.CreateDbContext();
        Assert.Equal(0, await db.UnresolvedReferences.CountAsync());
        Assert.NotEmpty(stage.BufferedUnresolved);
    }

    [Fact]
    public async Task CompletingFlushesUnresolvedRowsThroughTheBatchedSink()
    {
        var catalog = new LookupCatalog();
        catalog.RegisterCycle(Qualifiant);
        catalog.AddScopedCode(LookupKinds.Level, Qualifiant, "TCS");
        var sink = new RecordingSink();
        var stage = new LookupResolveStage(LookupResolvePolicy.Default, sink);
        stage.UseCatalog(catalog);

        for (int i = 1; i <= 600; i++)
        {
            var row = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["id"] = (long)i,
                ["level"] = "ZZZ",
                ["cycle_code"] = Qualifiant,
            };
            Assert.True(stage.ResolveRow("students", row).Keep);
        }

        Assert.Equal(600, stage.UnresolvedBuffered);
        await stage.CompleteAsync(null, dryRun: false);

        Assert.Equal(0, stage.UnresolvedBuffered);
        Assert.Equal([100, 500], sink.BatchSizes.OrderBy(s => s).ToArray());
        Assert.Equal(0, sink.SingleUpserts);
    }

    [Fact]
    public void CrossCycleNormalizedFallbackIsRefusedNotApplied()
    {
        var catalog = new LookupCatalog();
        catalog.AddScopedCode(LookupKinds.Level, Collegial, "1APIC");
        catalog.AddScopedCode(LookupKinds.Level, Qualifiant, "TCS");
        var resolver = new LookupValueResolver(catalog, LookupResolvePolicy.Default);
        var row = new Dictionary<string, object?>(StringComparer.Ordinal);

        LookupResolution cross = resolver.Resolve(
            "students", new BoundColumn("level", LookupKinds.Level, false), "1APIC", row, Qualifiant);
        Assert.Null(cross.ResolvedCode);
        Assert.Equal(LookupRules.NormalizedCrossCycle, cross.Rule);
        Assert.Equal("1APIC", cross.SuggestedCanonical);
        Assert.False(cross.Quarantine);

        LookupResolution noScope = resolver.Resolve(
            "students", new BoundColumn("level", LookupKinds.Level, false), "1APIC", row, string.Empty);
        Assert.Null(noScope.ResolvedCode);
        Assert.Equal(LookupRules.NormalizedNoScope, noScope.Rule);

        // Fact-critical columns turn the same refusal into a quarantine.
        LookupResolution critical = resolver.Resolve(
            "teacher_teaching_assignments",
            new BoundColumn("level_code", LookupKinds.Level, true), "1APIC", row, Qualifiant);
        Assert.Null(critical.ResolvedCode);
        Assert.Equal(LookupRules.NormalizedCrossCycle, critical.Rule);
        Assert.True(critical.Quarantine);
    }

    [Fact]
    public void MergeSubjectUsageKeepsExplicitPolicyEntries()
    {
        var policy = LookupResolvePolicy.Default with
        {
            SubjectAliasCycles = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
            {
                ["explicit"] = [],
                ["kept"] = [Collegial],
            },
        };
        var usage = new SubjectUsageMap(
            new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
            {
                ["explicit"] = [Qualifiant],
                ["kept"] = [Qualifiant],
                ["derived"] = [Qualifiant],
            },
            []);

        LookupResolvePolicy merged = LookupResolveStage.MergeSubjectUsage(policy, usage);

        Assert.Empty(merged.SubjectAliasCycles["explicit"]);
        Assert.Equal([Collegial], merged.SubjectAliasCycles["kept"]);
        Assert.Equal([Qualifiant], merged.SubjectAliasCycles["derived"]);
    }

    [Fact]
    public void FuzzyNeverAutoAppliesAndSuggestsInstead()
    {
        var catalog = new LookupCatalog();
        catalog.AddGlobalCode(LookupKinds.Subject, "ABCDEFGH");
        var resolver = new LookupValueResolver(catalog, LookupResolvePolicy.Default);
        var row = new Dictionary<string, object?>(StringComparer.Ordinal);

        // Similarity 0.875: inside the fuzzy band, below the transliterated hit.
        LookupResolution resolution = resolver.Resolve(
            "grades", new BoundColumn("subject", LookupKinds.Subject, true), "ABCDEFGX", row, string.Empty);

        Assert.Null(resolution.ResolvedCode);
        Assert.Equal("fuzzy-suggestion", resolution.Rule);
        Assert.Equal("ABCDEFGH", resolution.SuggestedCanonical);
        Assert.Equal(0.875, resolution.Score!.Value, 3);
        Assert.True(resolution.Quarantine);
    }

    [Fact]
    public void AmbiguousTeacherAliasQuarantinesInsteadOfPicking()
    {
        var catalog = new LookupCatalog();
        catalog.AddAlias(LookupKinds.Teacher, Year, "sam", "7");
        catalog.AddAlias(LookupKinds.Teacher, Year, "sam", "9");
        var resolver = new LookupValueResolver(catalog, LookupResolvePolicy.Default);
        var row = new Dictionary<string, object?>(StringComparer.Ordinal) { ["school_year"] = Year };

        LookupResolution resolution = resolver.Resolve(
            "timetable_data", new BoundColumn("teacher_name", LookupKinds.Teacher, false), "Sam", row, string.Empty);

        Assert.Null(resolution.ResolvedCode);
        Assert.Equal("ambiguous", resolution.Rule);
        Assert.True(resolution.Quarantine);
        Assert.Contains("7", resolution.Note);
        Assert.Contains("9", resolution.Note);
    }

    [Fact]
    public void ExplicitUnknownCycleIsReviewedNeverInferredOver()
    {
        var catalog = new LookupCatalog();
        catalog.RegisterCycle(Qualifiant);
        var resolver = new LookupValueResolver(catalog, LookupResolvePolicy.Default);
        var row = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["section"] = "2BACSM-1",
            ["level"] = "2BACSM",
        };

        LookupResolution resolution = resolver.Resolve(
            "students", new BoundColumn("cycle_code", LookupKinds.Cycle, false), "nope", row, string.Empty);

        Assert.Null(resolution.ResolvedCode);
        Assert.Equal("unmatched", resolution.Rule);
        Assert.False(resolution.Quarantine);
    }

    [Fact]
    public void ReviewedDropMapsToNullWithoutFlags()
    {
        var policy = LookupResolvePolicy.Default with
        {
            ReviewedDrops = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal)
            {
                ["students.level"] = new HashSet<string>(StringComparer.Ordinal) { "ZZZ" },
            },
        };
        var resolver = new LookupValueResolver(new LookupCatalog(), policy);
        var row = new Dictionary<string, object?>(StringComparer.Ordinal);

        LookupResolution resolution = resolver.Resolve(
            "students", new BoundColumn("level", LookupKinds.Level, false), "ZZZ", row, string.Empty);

        Assert.Null(resolution.ResolvedCode);
        Assert.Equal("reviewed-drop", resolution.Rule);
        Assert.False(resolution.Quarantine);
        Assert.False(resolution.Reject);
    }

    [Fact]
    public void PolicyRejectRefusesTheRow()
    {
        var policy = LookupResolvePolicy.Default with
        {
            ColumnPolicies = new Dictionary<string, LookupColumnPolicy>(StringComparer.Ordinal)
            {
                ["grades.subject"] = LookupColumnPolicy.Reject,
            },
        };
        var stage = new LookupResolveStage(policy, new InMemoryUnresolvedReferenceStore());
        stage.UseCatalog(new LookupCatalog());
        var row = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["id"] = 1L,
            ["subject"] = "MATHX",
            ["cycle_code"] = Qualifiant,
        };

        LookupRowOutcome outcome = stage.ResolveRow("grades", row);

        Assert.False(outcome.Keep);
        Assert.NotNull(outcome.Reject);
        Assert.Contains("rejected by policy", outcome.Reject.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void PolicyMapLoadsEmptyFactDimensionsAsNull()
    {
        var policy = LookupResolvePolicy.Default with
        {
            ColumnPolicies = new Dictionary<string, LookupColumnPolicy>(StringComparer.Ordinal)
            {
                ["teacher_teaching_assignments.level_code"] = LookupColumnPolicy.Map,
                ["teacher_teaching_assignments.section"] = LookupColumnPolicy.Map,
                ["teacher_teaching_assignments.subject_code"] = LookupColumnPolicy.Map,
            },
        };
        var catalog = new LookupCatalog();
        catalog.RegisterCycle(Qualifiant);
        var stage = new LookupResolveStage(policy, new InMemoryUnresolvedReferenceStore());
        stage.UseCatalog(catalog);
        var row = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["id"] = 1L,
            ["teacher_id"] = 1L,
            ["school_year"] = Year,
            ["cycle_code"] = Qualifiant,
            ["level_code"] = "",
            ["section"] = "",
            ["subject_code"] = "",
        };

        LookupRowOutcome outcome = stage.ResolveRow("teacher_teaching_assignments", row);

        Assert.True(outcome.Keep);
        Assert.Null(row["level_code"]);
        Assert.Null(row["section"]);
        Assert.Null(row["subject_code"]);
        Assert.DoesNotContain(stage.MappingEntries, e => e.Rule == "ambiguous");
    }

    [Fact]
    public void DefaultPolicyQuarantinesEmptyFactDimensions()
    {
        var catalog = new LookupCatalog();
        catalog.RegisterCycle(Qualifiant);
        var stage = new LookupResolveStage(LookupResolvePolicy.Default, new InMemoryUnresolvedReferenceStore());
        stage.UseCatalog(catalog);
        var row = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["id"] = 1L,
            ["teacher_id"] = 1L,
            ["school_year"] = Year,
            ["cycle_code"] = Qualifiant,
            ["level_code"] = "",
            ["section"] = "",
            ["subject_code"] = "",
        };

        LookupRowOutcome outcome = stage.ResolveRow("teacher_teaching_assignments", row);

        Assert.False(outcome.Keep);
        Assert.Contains("quarantined", outcome.Reject!.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CycleScopeIsolationRejectsCrossCycleAliases()
    {
        var catalog = new LookupCatalog();
        catalog.RegisterCycle(Qualifiant);
        catalog.RegisterCycle(Collegial);
        catalog.AddScopedCode(LookupKinds.Level, Collegial, "L1");
        catalog.AddAlias(LookupKinds.Level, Collegial, "ali", "L1");
        var sink = new InMemoryUnresolvedReferenceStore();
        var stage = new LookupResolveStage(LookupResolvePolicy.Default, sink);
        stage.UseCatalog(catalog);
        var row = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["id"] = 9L,
            ["section"] = "2BACSM-1",
            ["level"] = "ali",
            ["cycle_code"] = Qualifiant,
        };

        LookupRowOutcome outcome = stage.ResolveRow("students", row);
        await stage.CompleteAsync(null, dryRun: false);

        Assert.True(outcome.Keep);
        Assert.Null(row["level"]);
        UnresolvedReferenceRow? unresolved = await sink.GetAsync("students", 9, "level");
        Assert.NotNull(unresolved);
        Assert.Equal("ali", unresolved.RawText);
    }

    [Fact]
    public async Task AliasMigrationPopulatesFromLegacyPerPolicy()
    {
        string source = CreateSource();
        SqliteConnectionStringBuilder csb = new() { DataSource = source, Pooling = false };
        using SqliteConnection connection = new(csb.ToString());
        await connection.OpenAsync();

        var writer = new RecordingAliasWriter();
        AliasMigrationResult result = await AliasMigrationService
            .MigrateAsync(connection, writer, TestPolicy());

        Assert.Equal(1, result.LevelAliases);
        Assert.Equal("TCS", writer.Levels.Single().LevelCode);
        Assert.Equal(LookupNormalizer.Version, writer.Levels.Single().NormalizerVersion);
        Assert.Contains(result.Entries, e => e.Table == "level_aliases" && e.Rule == "alias-collision-review");
        Assert.Equal(1, result.SubjectAliases);
        Assert.Equal(Qualifiant, writer.Subjects.Single().CycleCode);
        Assert.Single(result.ReviewedSubjectAliases);
        Assert.Equal(4, result.TeacherAliases);
        Assert.Equal(1, result.TeacherRollover);
        Assert.True(result.SectionAliases >= 1);
        Assert.All(writer.Sections, r => Assert.Equal(LookupNormalizer.Version, r.NormalizerVersion));
        Assert.Equal(1, result.NameAliasPlan.MigratedByType["teacher"]);
        Assert.Contains("mystery", result.NameAliasPlan.RemainingTypes);
    }

    [Fact]
    public async Task SubjectUsageAnalyzerFindsCyclesPerSpelling()
    {
        string source = CreateSource();
        SqliteConnectionStringBuilder csb = new() { DataSource = source, Pooling = false };
        using SqliteConnection connection = new(csb.ToString());
        await connection.OpenAsync();

        SubjectUsageMap usage = await SubjectUsageAnalyzer.AnalyzeAsync(connection);

        Assert.Equal([Qualifiant], usage.CyclesByNormalized[LookupNormalizer.Normalize("MATH")]);
        Assert.Equal([Qualifiant], usage.CyclesByNormalized[LookupNormalizer.Normalize("الرياضيات")]);
        Assert.DoesNotContain(string.Empty, usage.CyclesByNormalized.Keys);
        Assert.Contains(usage.Notes, n => n.Contains("assignments", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SectionBackfillPlansMatchersAndAppliesWithNullGate()
    {
        string source = CreateSource();
        SqliteConnectionStringBuilder csb = new() { DataSource = source, Pooling = false };
        using SqliteConnection connection = new(csb.ToString());
        await connection.OpenAsync();

        SectionLevelBackfillResult plan = await SectionLevelBackfillService
            .PlanAsync(connection, LookupResolvePolicy.Default);

        Assert.Equal(2, plan.Updates.Count);
        Assert.Contains(plan.Updates, u => u.SectionId == 1 && u.LevelCode == "2BACSM" && u.Rule == "backfill:matcher");
        Assert.Contains(plan.Updates, u => u.SectionId == 2 && u.LevelCode == "TCS");
        Assert.Equal(1, plan.AlreadySet);
        Assert.Equal(1, plan.Unmatched);

        await new SqliteSectionLevelWriter(connection).ApplyAsync(plan);
        SectionLevelBackfillResult replan = await SectionLevelBackfillService
            .PlanAsync(connection, LookupResolvePolicy.Default);
        Assert.Empty(replan.Updates);
        Assert.Equal(3, replan.AlreadySet);
    }

    [Fact]
    public async Task SectionBackfillRejectsWildcardPolicyTargets()
    {
        string source = CreateSource();
        SqliteConnectionStringBuilder csb = new() { DataSource = source, Pooling = false };
        using SqliteConnection connection = new(csb.ToString());
        await connection.OpenAsync();

        var policy = LookupResolvePolicy.Default with
        {
            SectionLevelMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["2BACSM-1"] = "*",
            },
        };
        SectionLevelBackfillResult plan = await SectionLevelBackfillService.PlanAsync(connection, policy);

        // The '*' policy target is rejected, but matchers still save the row.
        Assert.Contains(plan.Updates, u => u.SectionId == 1 && u.LevelCode == "2BACSM" && u.Rule == "backfill:matcher");
        Assert.DoesNotContain(plan.Updates, u => u.LevelCode == "*");
        Assert.Equal(1, plan.Unmatched);
    }

    [Fact]
    public async Task ImportTargetAliasWriterDryRunWritesNothing()
    {
        var target = new RecordingImportTarget();
        var writer = new ImportTargetAliasWriter(target, dryRun: true);

        await writer.WriteLevelAliasesAsync([new LevelAliasRow(null, Qualifiant, "r", "r", 1, "L", null)]);
        await writer.WriteSubjectAliasesAsync([new SubjectAliasRow(null, Qualifiant, "r", "r", 1, "S", null)]);
        await writer.WriteTeacherAliasesAsync(
            [new TeacherAliasRow(null, 1, "n", "n", 1, null, Year)]);
        await writer.WriteSectionAliasesAsync([new SectionAliasRow(Qualifiant, "r", "r", 1, "S", null)]);

        Assert.Empty(target.BegunTables);
        Assert.Empty(target.WrittenBatches);
    }

    [Fact]
    public async Task EfAliasWriterRoundTripsAndIgnoresDuplicates()
    {
        Pencil2DbContextFactory factory = TargetFactory("target.db");
        await EnsureTargetAsync(factory);
        await using (Pencil2DbContext db = factory.CreateDbContext())
        {
            db.Cycles.Add(new Cycle { Code = Qualifiant, LabelAr = Qualifiant });
            db.EducationLevels.Add(
                new EducationLevel { LevelCode = "TCS", CycleCode = Qualifiant, LabelAr = "TCS" });
            await db.SaveChangesAsync();
        }

        var writer = new EfAliasWriter(factory);

        await writer.WriteLevelAliasesAsync(
            [new LevelAliasRow(null, Qualifiant, "Raw One", "raw one", LookupNormalizer.Version, "TCS", "test")]);
        await writer.WriteLevelAliasesAsync(
            [new LevelAliasRow(null, Qualifiant, "Raw One", "raw one", LookupNormalizer.Version, "TCS", "test")]);

        await using (Pencil2DbContext db = factory.CreateDbContext())
        {
            Assert.Equal(1, await db.LevelAliases.CountAsync(a => a.NormalizedAlias == "raw one"));
        }
    }

    [Fact]
    public async Task EfAliasWriterFailsClosedOnMissingTable()
    {
        Pencil2DbContextFactory factory = TargetFactory("empty.db");
        var writer = new EfAliasWriter(factory);

        await Assert.ThrowsAsync<InvalidOperationException>(() => writer.WriteLevelAliasesAsync(
            [new LevelAliasRow(null, Qualifiant, "r", "r", 1, "L", null)]));
    }

    [Fact]
    public void ProvenanceRejectCarriesColumnRawSuggestionAndRule()
    {
        ImportReject reject = LookupImportProvenance.ToReject(
            "grades", "7", "subject", "quarantined: subject 'MATHX' unresolvable (unmatched)",
            new LookupProvenance("MATHX", "MATH", 0.8, "unmatched"));

        Assert.Equal("grades", reject.Table);
        Assert.Equal("7", reject.LegacyKey);
        Assert.Contains("column=subject", reject.Detail);
        Assert.Contains("raw='MATHX'", reject.Detail);
        Assert.Contains("suggested='MATH'", reject.Detail);
        Assert.Contains("rule=unmatched", reject.Detail);
    }

    [Fact]
    public void QuarantinePredicateFiresOnlyForNotNullBoundNulls()
    {
        string[] notNull = ["level"];
        string[] empty = [];
        var mapping = new Dictionary<string, string>(StringComparer.Ordinal);

        Assert.True(LookupImportProvenance.QuarantineRow(
            "students", ["code", "level"], new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["code"] = "S1",
                ["level"] = null,
            }, notNull, mapping));
        Assert.False(LookupImportProvenance.QuarantineRow(
            "students", ["code", "level"], new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["code"] = "S1",
                ["level"] = null,
            }, empty, mapping));
        Assert.False(LookupImportProvenance.QuarantineRow(
            "students", ["code", "full_name"], new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["code"] = "S1",
            }, ["full_name"], mapping));
    }

    [Fact]
    public void ResolveTableRegistryCoversLookupPhaseAndBindings()
    {
        Assert.True(LookupResolveTables.IsLookupPhase("sections"));
        Assert.True(LookupResolveTables.IsLookupPhase("teacher_aliases"));
        Assert.False(LookupResolveTables.IsLookupPhase("students"));
        Assert.True(LookupResolveTables.IsBoundTable("grades"));
        Assert.False(LookupResolveTables.IsBoundTable("users"));
        Assert.Contains(
            LookupResolveTables.BoundColumns["students"],
            b => b.Column == "section" && b.Lookup == LookupKinds.Section && !b.FactCritical);
        Assert.Contains(
            LookupResolveTables.BoundColumns["grades"],
            b => b.Column == "subject" && b.Lookup == LookupKinds.Subject && b.FactCritical);
    }

    private sealed class RecordingAliasWriter : IAliasWriter
    {
        public List<LevelAliasRow> Levels { get; } = [];
        public List<SubjectAliasRow> Subjects { get; } = [];
        public List<TeacherAliasRow> Teachers { get; } = [];
        public List<SectionAliasRow> Sections { get; } = [];

        public Task WriteLevelAliasesAsync(IReadOnlyList<LevelAliasRow> rows, CancellationToken ct = default)
        {
            Levels.AddRange(rows);
            return Task.CompletedTask;
        }

        public Task WriteSubjectAliasesAsync(IReadOnlyList<SubjectAliasRow> rows, CancellationToken ct = default)
        {
            Subjects.AddRange(rows);
            return Task.CompletedTask;
        }

        public Task WriteTeacherAliasesAsync(IReadOnlyList<TeacherAliasRow> rows, CancellationToken ct = default)
        {
            Teachers.AddRange(rows);
            return Task.CompletedTask;
        }

        public Task WriteSectionAliasesAsync(IReadOnlyList<SectionAliasRow> rows, CancellationToken ct = default)
        {
            Sections.AddRange(rows);
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingSink : IUnresolvedReferenceSink
    {
        private readonly InMemoryUnresolvedReferenceStore _inner = new();

        public List<int> BatchSizes { get; } = [];
        public int SingleUpserts { get; private set; }

        public Task UpsertAsync(UnresolvedReferenceRow row, CancellationToken ct = default)
        {
            SingleUpserts++;
            return _inner.UpsertAsync(row, ct);
        }

        public Task UpsertBatchAsync(IReadOnlyList<UnresolvedReferenceRow> rows, CancellationToken ct = default)
        {
            BatchSizes.Add(rows.Count);
            return ((IUnresolvedReferenceSink)_inner).UpsertBatchAsync(rows, ct);
        }

        public Task WithdrawForOwnerAsync(string entityType, long entityRowId, CancellationToken ct = default) =>
            _inner.WithdrawForOwnerAsync(entityType, entityRowId, ct);

        public Task<long> CountAsync(string? status = null, CancellationToken ct = default) =>
            _inner.CountAsync(status, ct);

        public Task<IReadOnlyList<UnresolvedReferenceRow>> ListAsync(
            string? status = null, int take = 200, CancellationToken ct = default) =>
            _inner.ListAsync(status, take, ct);

        public Task<UnresolvedReferenceRow?> GetAsync(
            string entityType, long entityRowId, string columnName, CancellationToken ct = default) =>
            _inner.GetAsync(entityType, entityRowId, columnName, ct);

        public Task MarkReviewedAsync(
            string entityType, long entityRowId, string columnName,
            string status, string? reviewedBy, DateTime reviewedAt, CancellationToken ct = default) =>
            _inner.MarkReviewedAsync(entityType, entityRowId, columnName, status, reviewedBy, reviewedAt, ct);
    }

    private sealed class RecordingImportTarget : IImportTarget
    {
        public List<string> BegunTables { get; } = [];
        public List<string> WrittenBatches { get; } = [];

        public Task BeginTableAsync(string table, IReadOnlyList<string> columns, CancellationToken ct = default)
        {
            BegunTables.Add(table);
            return Task.CompletedTask;
        }

        public Task<ImportBatchResult> WriteBatchAsync(
            string table, IReadOnlyList<IReadOnlyDictionary<string, object?>> rows, CancellationToken ct = default)
        {
            WrittenBatches.Add(table);
            return Task.FromResult(new ImportBatchResult(rows.Count, []));
        }

        public Task WriteUnresolvedAsync(
            IReadOnlyList<UnresolvedReferenceRow> rows, CancellationToken ct = default) => Task.CompletedTask;

        public Task CompleteTableAsync(string table, CancellationToken ct = default) => Task.CompletedTask;
        public Task CommitAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task RollbackAsync(CancellationToken ct = default) => Task.CompletedTask;
    }
}
