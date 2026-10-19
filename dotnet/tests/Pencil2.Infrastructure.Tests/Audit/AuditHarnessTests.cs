// Step-1 acceptance tests: normalized DISTINCT passes (A3/A4/A5/A7),
// A4 no-unresolved-collisions criterion, separated NULL-cycle counts,
// and SQL-kit runnability against a synthetic legacy-schema database.
using System.IO;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Audit;

public sealed class AuditHarnessTests
{
    [Fact]
    public void A3NormalizedPassSplitsExactVariantsAndMismatches()
    {
        string[] observed = ["TC-1", " tc-1 ", "TC-2", "TC-9", "", "  "];
        string[] catalog = ["TC-1", "TC-2"];

        CoverageResult result = AuditHarness.NormalizedCoverage(observed, catalog);

        Assert.Equal(6, result.Total);
        Assert.Equal(2, result.NullOrEmpty);
        Assert.Equal(2, result.ExactHits);
        Assert.Equal(1, result.NormalizedOnlyHits);
        Assert.Equal("TC-1", Assert.Single(result.NormalizedMatches).MatchedCatalog);
        Assert.Equal("TC-9", Assert.Single(result.Unmatched));
        Assert.Equal(75.0, result.CoveragePercent);
    }

    [Fact]
    public void A7CaseVariantsCaughtByNormalizedPass()
    {
        string[] observed = ["math", "PHYS"];
        string[] catalog = ["MATH", "PHYS"];

        CoverageResult result = AuditHarness.NormalizedCoverage(observed, catalog);

        Assert.Equal(1, result.ExactHits);
        Assert.Equal(1, result.NormalizedOnlyHits);
        Assert.Empty(result.Unmatched);
        Assert.Equal(("math", "MATH"), Assert.Single(result.NormalizedMatches));
        Assert.Equal(100.0, result.CoveragePercent);
    }

    [Fact]
    public void A4RerunThroughNormalizerFindsMergedSpellingCollision()
    {
        // Distinct raw spellings that the normalizer merges onto one alias.
        (string Alias, string CanonicalId)[] rows =
        [
            ("أحمد", "T1"),
            ("احمد", "T2"),
        ];

        IReadOnlyList<AliasCollision> collisions = AuditHarness.FindAliasCollisions(rows);

        AliasCollision single = Assert.Single(collisions);
        Assert.Equal("T1,T2", string.Join(",", single.CanonicalIds));
        Assert.Equal(2, single.RawAliases.Count);
    }

    [Fact]
    public void A4SameAliasSameTeacherHasNoCollision()
    {
        // Same alias re-observed for the same teacher across years: evidence
        // for year-less rollover, not a collision.
        (string Alias, string CanonicalId)[] rows =
        [
            ("أحمد", "T1"),
            ("احمد", "T1"),
            ("بن علي", "T2"),
        ];

        Assert.Empty(AuditHarness.FindAliasCollisions(rows));
    }

    [Fact]
    public void A4CriterionEachCollisionResolvedOrQuarantined()
    {
        (string Alias, string CanonicalId)[] rows =
        [
            ("أحمد", "T1"),
            ("احمد", "T2"),
        ];
        IReadOnlyList<AliasCollision> collisions = AuditHarness.FindAliasCollisions(rows);
        Assert.NotEmpty(collisions);

        // Quarantined with policy: criterion holds.
        Assert.True(AuditHarness.NoUnresolvedCollisions(
            collisions, _ => PolicyDecision.Quarantine));
        // Left unresolved: criterion fails.
        Assert.False(AuditHarness.NoUnresolvedCollisions(
            collisions, _ => null));
    }

    [Fact]
    public void A5LevelDerivationCoverageComputesPercentExcludingNulls()
    {
        (string? Section, string? Level)[] pairs =
        [
            ("2BACSM-1", "2BACSM"),
            ("TC-3", "TC"),
            ("XXX", "YYY"),
            ("TC-4", ""),
            (null, "TC"),
        ];
        static string? Derive(string? section) => section?.Split('-')[0];

        DerivationCoverage result = AuditHarness.LevelDerivationCoverage(pairs, Derive);

        Assert.Equal(5, result.Total);
        Assert.Equal(2, result.Excluded);
        Assert.Equal(2, result.Derived);
        Assert.Equal(("XXX", "YYY"), Assert.Single(result.Underived));
        Assert.Equal(200.0 / 3.0, result.Percent, precision: 5);
    }

    [Fact]
    public void PolicyRecordKeepsNullCycleSeparateFromMismatch()
    {
        ColumnPolicy[] policies =
        [
            new("students.section", PolicyDecision.Map, NullCycleCount: 7, MismatchCount: 3,
                CoveragePercent: 96.2, Notes: "3 aliases to add"),
        ];

        string table = AuditHarness.RenderPolicyTable(policies);

        Assert.Contains("students.section", table);
        Assert.Contains("NULL-cycle (A2)", table);
        Assert.Contains("Mismatches (A3/A7)", table);
        // Both counts present and distinct: 7 NULL-cycle, 3 mismatches.
        Assert.Contains("| 7 | 3 |", table);
    }

    [Fact]
    public void SqlKitAllBlocksExecuteAgainstSyntheticLegacyDb()
    {
        string dbPath = NewTempDbPath();
        try
        {
            using (SqliteConnection connection = new($"Data Source={dbPath}"))
            {
                connection.Open();
                CreateLegacySubset(connection);
                SeedLegacySubset(connection);

                IReadOnlyDictionary<string, string> blocks = AuditHarness.LoadAuditBlocks(KitPath());
                string[] expected =
                [
                    "A1", "A2", "A3", "A4", "A5", "A5-EXPORT", "A6",
                    "A7a", "A7b", "A7c", "A8", "A9", "A10", "A11", "A12",
                ];
                Assert.Equal(
                    string.Join(",", expected.Order()),
                    string.Join(",", blocks.Keys.Order()));

                // Every block runs: statements execute without error.
                foreach ((string id, string sql) in blocks)
                {
                    foreach (string statement in SplitStatements(sql))
                    {
                        using SqliteCommand command = connection.CreateCommand();
                        command.CommandText = statement;
                        using SqliteDataReader _ = command.ExecuteReader();
                    }
                    Assert.NotNull(id);
                }

                // A2 counts the NULL-cycle row; A3 must NOT report it (NULL
                // never joins, must not inflate mismatches) but DOES report
                // the bad-section row with a non-NULL cycle.
                List<object?[]> a2 = Query(connection, SingleStatement(blocks["A2"]));
                Assert.Equal(9, a2.Count);
                Assert.Equal(1L, a2.Single(r => Equals(r[0], "students"))[1]);
                Assert.Equal(1L, a2.Single(r => Equals(r[0], "correspondence"))[1]);
                List<object?[]> a3 = Query(connection, SingleStatement(blocks["A3"]));
                Assert.Equal("BAD-SEC", Assert.Single(a3)[0]);

                // A6 empty-string rates.
                List<object?[]> a6 = Query(connection, SingleStatement(blocks["A6"]));
                object?[] counts = Assert.Single(a6);
                Assert.Equal(2L, counts[0]);
                Assert.Equal(1L, counts[1]);
                Assert.Equal(1L, counts[2]);
                Assert.Equal(1L, counts[3]);

                // A7a finds the unknown subject in coefficients only.
                List<string> a7a = SplitStatements(blocks["A7a"]);
                Assert.Equal(3, a7a.Count);
                Assert.Equal("NOPE", Assert.Single(Query(connection, a7a[0]))[0]);
                Assert.Empty(Query(connection, a7a[1]));
                Assert.Empty(Query(connection, a7a[2]));

                // A7b excludes '*' and finds the unknown level.
                List<string> a7b = SplitStatements(blocks["A7b"]);
                Assert.Equal(2, a7b.Count);
                List<object?[]> unknown = Query(connection, a7b[0]);
                Assert.Equal("C", Assert.Single(unknown)[0]);
                Assert.Equal("ZZ", Assert.Single(unknown)[1]);
                Assert.Empty(Query(connection, a7b[1]));

                // A7c lists observed non-sentinel streams.
                Assert.Single(Query(connection, SingleStatement(blocks["A7c"])!));

                // A8 generator emits one line per school_year-bearing table.
                Assert.NotEmpty(Query(connection, SingleStatement(blocks["A8"])!));

                // A9 finds the cross-cycle code.
                List<object?[]> a9 = Query(connection, SingleStatement(blocks["A9"])!);
                Assert.Equal("DUP", Assert.Single(a9)[0]);
                Assert.Equal(2L, Assert.Single(a9)[2]);

                // A10 inventory, A11 fill rates, A12 year-scope evidence.
                Assert.Equal(2, Query(connection, SingleStatement(blocks["A10"])!).Count);
                Assert.Equal(1L, Assert.Single(Query(connection, SplitStatements(blocks["A11"])[0]))[1]);
                Assert.Equal(2, SplitStatements(blocks["A12"]).Count);
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(dbPath))
            {
                File.Delete(dbPath);
            }
        }
    }

    [Fact]
    public void ColumnConfirmationRunsAgainstSyntheticLegacyDb()
    {
        string dbPath = NewTempDbPath();
        try
        {
            using (SqliteConnection connection = new($"Data Source={dbPath}"))
            {
                connection.Open();
                // Mirror the live shape under test: cycle_code ALTER-added on
                // students (inline everywhere else in this fixture).
                Execute(connection, "CREATE TABLE students (id INTEGER PRIMARY KEY, code TEXT);");
                Execute(connection, "ALTER TABLE students ADD COLUMN cycle_code TEXT;");
                Execute(connection, "CREATE TABLE timetable_data (id INTEGER PRIMARY KEY, cycle_code TEXT);");
                Execute(connection, "CREATE TABLE support_sessions (id INTEGER PRIMARY KEY, cycle_code TEXT);");

                string sql = File.ReadAllText(ConfirmationPath());
                IReadOnlyDictionary<string, string> blocks = AuditHarness.LoadAuditBlocks(ConfirmationPath());
                Assert.Equal("C1,C2,C3", string.Join(",", blocks.Keys.Order()));
                Assert.Contains("pragma_table_xinfo", sql, StringComparison.Ordinal);

                // C1 reports presence per table.
                List<object?[]> c1 = Query(connection, SingleStatement(blocks["C1"])!);
                Assert.Equal(3, c1.Count);
                Assert.All(c1, row => Assert.Equal(1L, row[1]));

                // C3 dumps authoritative column lists incl. the ALTER-added column.
                List<string> c3 = SplitStatements(blocks["C3"]);
                Assert.Equal(3, c3.Count);
                List<object?[]> students = Query(connection, c3[0]);
                Assert.Contains(students, row => Equals(row[2], "cycle_code"));
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(dbPath))
            {
                File.Delete(dbPath);
            }
        }
    }

    private static void CreateLegacySubset(SqliteConnection connection)
    {
        Execute(connection, """
            CREATE TABLE students (
                id INTEGER PRIMARY KEY, code TEXT, section TEXT, level TEXT,
                school_year TEXT, cycle_code TEXT);
            CREATE TABLE sections (
                id INTEGER PRIMARY KEY, section_code TEXT, cycle_code TEXT,
                level_code TEXT, school_year TEXT);
            CREATE TABLE grades (
                id INTEGER PRIMARY KEY, subject TEXT, level TEXT, section TEXT,
                school_year TEXT, cycle_code TEXT);
            CREATE TABLE teacher_aliases (
                id INTEGER PRIMARY KEY, teacher_id INTEGER, alias_name TEXT,
                alias_normalized TEXT, school_year TEXT);
            CREATE TABLE teacher_teaching_assignments (
                id INTEGER PRIMARY KEY, level_code TEXT NOT NULL DEFAULT '',
                section TEXT NOT NULL DEFAULT '', subject_code TEXT NOT NULL DEFAULT '');
            CREATE TABLE subject_coefficients (
                subject_code TEXT, cycle_code TEXT, level_code TEXT, stream_code TEXT);
            CREATE TABLE exam_count_rules (
                subject_code TEXT, cycle_code TEXT, level_code TEXT);
            CREATE TABLE subject_weight_rules (subject_code TEXT, cycle_code TEXT);
            CREATE TABLE education_subjects (subject_code TEXT);
            CREATE TABLE education_levels (level_code TEXT, cycle_code TEXT);
            CREATE TABLE name_aliases (entity_type TEXT);
            CREATE TABLE correspondence (cycle_code TEXT);
            CREATE TABLE exams (cycle_code TEXT);
            CREATE TABLE student_files (cycle_code TEXT);
            CREATE TABLE student_movements (cycle_code TEXT);
            CREATE TABLE student_profile_data (cycle_code TEXT);
            CREATE TABLE tests (cycle_code TEXT);
            CREATE TABLE timetable_data (cycle_code TEXT);
            CREATE TABLE support_sessions (cycle_code TEXT);
            """);
    }

    private static void SeedLegacySubset(SqliteConnection connection)
    {
        Execute(connection, """
            INSERT INTO sections (section_code, cycle_code, school_year) VALUES
                ('TC-1', 'C', '2025-2026'), ('TC-1', 'Q', '2025-2026');
            INSERT INTO students (code, section, level, school_year, cycle_code) VALUES
                ('OK', 'TC-1', 'TC', '2025-2026', 'C'),
                ('NULLCYCLE', 'BAD-SEC', 'TC', '2025-2026', NULL),
                ('BADROW', 'BAD-SEC', 'TC', '2025-2026', 'C'),
                ('DUP', 'TC-1', 'TC', '2025-2026', 'C'),
                ('DUP', 'TC-1', 'TC', '2025-2026', 'Q');
            INSERT INTO grades (subject, level, section, school_year, cycle_code) VALUES
                ('MATH', 'TC', 'TC-1', '2025-2026', 'C'),
                (NULL, 'TC', NULL, '2025-2026', 'C');
            INSERT INTO teacher_teaching_assignments (level_code, section, subject_code) VALUES
                ('', 'TC-1', 'MATH'),
                ('TC', '', '');
            INSERT INTO education_subjects (subject_code) VALUES ('MATH');
            INSERT INTO education_levels (level_code, cycle_code) VALUES ('TC', 'C');
            INSERT INTO subject_coefficients (subject_code, cycle_code, level_code, stream_code) VALUES
                ('NOPE', 'C', 'ZZ', 'S1'),
                ('MATH', 'C', '*', '*');
            INSERT INTO exam_count_rules (subject_code, cycle_code, level_code) VALUES ('MATH', 'C', 'TC');
            INSERT INTO subject_weight_rules (subject_code, cycle_code) VALUES ('MATH', 'C');
            INSERT INTO name_aliases (entity_type) VALUES ('teacher'), ('subject');
            INSERT INTO correspondence (cycle_code) VALUES (NULL);
            INSERT INTO teacher_aliases (teacher_id, alias_name, alias_normalized, school_year) VALUES
                (1, 'x', 'x', '2025-2026');
            """);
    }

    private static string KitPath() => FindRepoFile("docs", "audits", "audit-kit-A1-A10.sql");

    private static string ConfirmationPath() => FindRepoFile("docs", "audits", "column-confirmation.sql");

    private static string FindRepoFile(params string[] relative)
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null)
        {
            string candidate = relative.Aggregate(dir.FullName, Path.Combine);
            if (File.Exists(candidate))
            {
                return candidate;
            }
            dir = dir.Parent;
        }
        throw new FileNotFoundException("Repo file not found: " + string.Join('/', relative));
    }

    private static List<string> SplitStatements(string block)
    {
        // The kit embeds `;`-free SQL, but comments may hold semicolons:
        // drop full-line comments before splitting.
        string code = string.Join(
            Environment.NewLine,
            block.Split('\n').Where(l => !l.TrimStart().StartsWith("--", StringComparison.Ordinal)));
        return code.Split(';')
            .Select(s => s.Trim())
            .Where(s => s.Length > 0)
            .ToList();
    }

    private static string SingleStatement(string block) => SplitStatements(block).Single();

    private static List<object?[]> Query(SqliteConnection connection, string sql)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        using SqliteDataReader reader = command.ExecuteReader();
        List<object?[]> rows = new();
        while (reader.Read())
        {
            object?[] row = new object?[reader.FieldCount];
            reader.GetValues(row);
            for (int i = 0; i < row.Length; i++)
            {
                if (row[i] is DBNull)
                {
                    row[i] = null;
                }
            }
            rows.Add(row);
        }
        return rows;
    }

    private static void Execute(SqliteConnection connection, string sql)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static string NewTempDbPath() =>
        Path.Combine(Path.GetTempPath(), "pencil2-audit-" + Guid.NewGuid().ToString("N") + ".db");
}
