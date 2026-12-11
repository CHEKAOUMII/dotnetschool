using System.Globalization;
using System.Runtime.CompilerServices;
using Microsoft.Data.Sqlite;
using Pencil2.Infrastructure.Encryption;
using Xunit;

namespace Pencil2.Migrator.Tests;

internal static class MigratorTestSqliteInit
{
    [ModuleInitializer]
    internal static void Initialize()
    {
        SqliteConnectionFactory.EnsureInitialized();
    }
}

public sealed class CanonicalRowHasherAndReconcilerTests
{
    private static readonly string[] SingleIdColumn = ["id"];

    [Fact]
    public void FormatCellNullAndDbNullUseSentinelDistinctFromEmptyStringAndLiteralSentinelText()
    {
        string fromNull = CanonicalRowHasher.FormatCell(null, typeof(string));
        string fromDbNull = CanonicalRowHasher.FormatCell(DBNull.Value, typeof(string));
        string fromNullableIntNull = CanonicalRowHasher.FormatCell(null, typeof(int?));
        string fromEmptyString = CanonicalRowHasher.FormatCell(string.Empty, typeof(string));
        string fromLiteralSentinel = CanonicalRowHasher.FormatCell(CanonicalRowHasher.NullSentinel, typeof(string));

        Assert.Equal(CanonicalRowHasher.NullSentinel, fromNull);
        Assert.Equal(CanonicalRowHasher.NullSentinel, fromDbNull);
        Assert.Equal(CanonicalRowHasher.NullSentinel, fromNullableIntNull);
        Assert.Equal("S:0:", fromEmptyString);
        Assert.NotEqual(fromNull, fromEmptyString);
        Assert.NotEqual(fromNull, fromLiteralSentinel);
    }

    [Theory]
    [InlineData(false, "B:0")]
    [InlineData(true, "B:1")]
    [InlineData(0, "B:0")]
    [InlineData(1, "B:1")]
    [InlineData(0L, "B:0")]
    [InlineData(1L, "B:1")]
    [InlineData("0", "B:0")]
    [InlineData("1", "B:1")]
    [InlineData("false", "B:0")]
    [InlineData("true", "B:1")]
    [InlineData("FALSE", "B:0")]
    [InlineData("TRUE", "B:1")]
    public void FormatCellBooleanNormalizesSqliteAndPostgresRepresentationsIdentically(object rawValue, string expected)
    {
        string formatted = CanonicalRowHasher.FormatCell(rawValue, typeof(bool));
        string formattedNullable = CanonicalRowHasher.FormatCell(rawValue, typeof(bool?));

        Assert.Equal(expected, formatted);
        Assert.Equal(expected, formattedNullable);
    }

    [Fact]
    public void FormatCellBooleanRejectsInvalidValues()
    {
        Assert.Throws<FormatException>(() => CanonicalRowHasher.FormatCell(2, typeof(bool)));
        Assert.Throws<FormatException>(() => CanonicalRowHasher.FormatCell("yes", typeof(bool)));
    }

    [Fact]
    public void FormatCellIntegralTypesNormalizeAcrossDrivers()
    {
        string fromByte = CanonicalRowHasher.FormatCell((byte)42, typeof(int));
        string fromShort = CanonicalRowHasher.FormatCell((short)42, typeof(long));
        string fromInt = CanonicalRowHasher.FormatCell(42, typeof(long));
        string fromLong = CanonicalRowHasher.FormatCell(42L, typeof(int));
        string fromString = CanonicalRowHasher.FormatCell("42", typeof(long));

        Assert.Equal("I:42", fromByte);
        Assert.Equal("I:42", fromShort);
        Assert.Equal("I:42", fromInt);
        Assert.Equal("I:42", fromLong);
        Assert.Equal("I:42", fromString);
    }

    [Fact]
    public void FormatCellFloatingPointAndDecimalNormalizeNegativeZeroAndTrailingZeroes()
    {
        double negativeZeroDouble = -0.0;
        double positiveZeroDouble = 0.0;
        float negativeZeroFloat = -0.0f;
        float positiveZeroFloat = 0.0f;

        Assert.Equal(
            CanonicalRowHasher.FormatCell(positiveZeroDouble, typeof(double)),
            CanonicalRowHasher.FormatCell(negativeZeroDouble, typeof(double)));
        Assert.Equal(
            CanonicalRowHasher.FormatCell(positiveZeroDouble, typeof(double)),
            CanonicalRowHasher.FormatCell("-0.0", typeof(double)));
        Assert.Equal(
            CanonicalRowHasher.FormatCell(positiveZeroFloat, typeof(float)),
            CanonicalRowHasher.FormatCell(negativeZeroFloat, typeof(float)));

        Assert.Equal("M:0", CanonicalRowHasher.FormatCell(-0.00m, typeof(decimal)));
        Assert.Equal("M:0", CanonicalRowHasher.FormatCell(0m, typeof(decimal)));
        Assert.Equal("M:12.5", CanonicalRowHasher.FormatCell(12.5000m, typeof(decimal)));
        Assert.Equal("M:12.5", CanonicalRowHasher.FormatCell(12.5m, typeof(decimal)));
        Assert.Equal("M:12.5", CanonicalRowHasher.FormatCell("12.50", typeof(decimal)));
        Assert.Equal("M:100", CanonicalRowHasher.FormatCell(100.00m, typeof(decimal)));
        Assert.Equal("M:100", CanonicalRowHasher.FormatCell(100m, typeof(decimal)));

        double precise = 19.875d;
        Assert.Equal(
            CanonicalRowHasher.FormatCell(precise, typeof(double)),
            CanonicalRowHasher.FormatCell(precise.ToString("R", CultureInfo.InvariantCulture), typeof(double)));
    }

    [Fact]
    public void FormatCellByteArrayAndTemporalAndUtf8AreCanonical()
    {
        Assert.Equal("X:0A1BFF", CanonicalRowHasher.FormatCell(new byte[] { 0x0A, 0x1B, 0xFF }, typeof(byte[])));
        Assert.Equal("X:", CanonicalRowHasher.FormatCell(Array.Empty<byte>(), typeof(byte[])));

        DateOnly date = new DateOnly(2026, 12, 8);
        Assert.Equal(
            CanonicalRowHasher.FormatCell(date, typeof(DateOnly)),
            CanonicalRowHasher.FormatCell("2026-12-08", typeof(DateOnly)));

        TimeSpan span = new TimeSpan(14, 30, 5);
        Assert.Equal(
            CanonicalRowHasher.FormatCell(span, typeof(TimeSpan)),
            CanonicalRowHasher.FormatCell("14:30:05", typeof(TimeSpan)));

        DateTime utcDt = new DateTime(2026, 12, 8, 20, 15, 30, DateTimeKind.Utc);
        Assert.Equal(
            CanonicalRowHasher.FormatCell(utcDt, typeof(DateTime)),
            CanonicalRowHasher.FormatCell("2026-12-08T20:15:30.0000000Z", typeof(DateTime)));

        string arabic = "فاطمة الزهراء";
        string formattedArabic = CanonicalRowHasher.FormatCell(arabic, typeof(string));
        Assert.StartsWith("S:25:", formattedArabic, StringComparison.Ordinal);
        Assert.EndsWith(arabic, formattedArabic, StringComparison.Ordinal);
    }

    [Fact]
    public void StreamingIncrementalTableHashResistsDelimiterAndBoundaryInjection()
    {
        string hashLeftSplit = ComputeSingleRowHash(
            CanonicalRowHasher.FormatCell("a|b", typeof(string)),
            CanonicalRowHasher.FormatCell("c", typeof(string)));

        string hashRightSplit = ComputeSingleRowHash(
            CanonicalRowHasher.FormatCell("a", typeof(string)),
            CanonicalRowHasher.FormatCell("b|c", typeof(string)));

        string hashNewlineSplit = ComputeSingleRowHash(
            CanonicalRowHasher.FormatCell("a\nb", typeof(string)),
            CanonicalRowHasher.FormatCell("c", typeof(string)));

        string hashEmptySplit = ComputeSingleRowHash(
            CanonicalRowHasher.FormatCell("ab", typeof(string)),
            CanonicalRowHasher.FormatCell(string.Empty, typeof(string)));

        string hashNullVsEmpty = ComputeSingleRowHash(
            CanonicalRowHasher.FormatCell(null, typeof(string)),
            CanonicalRowHasher.FormatCell("c", typeof(string)));

        string hashEmptyVsNull = ComputeSingleRowHash(
            CanonicalRowHasher.FormatCell(string.Empty, typeof(string)),
            CanonicalRowHasher.FormatCell("c", typeof(string)));

        HashSet<string> uniqueHashes = new HashSet<string>(StringComparer.Ordinal)
        {
            hashLeftSplit,
            hashRightSplit,
            hashNewlineSplit,
            hashEmptySplit,
            hashNullVsEmpty,
            hashEmptyVsNull
        };

        Assert.Equal(6, uniqueHashes.Count);
        Assert.All(uniqueHashes, h => Assert.Equal(64, h.Length));
    }

    [Fact]
    public async Task ReconcileAsyncTwoMatchingSqliteDatabasesReturns100PercentMatch()
    {
        await using SqliteConnection source = new SqliteConnection("Data Source=:memory:");
        await using SqliteConnection target = new SqliteConnection("Data Source=:memory:");
        await source.OpenAsync();
        await target.OpenAsync();

        await CreateTestSchemaAsync(source);
        await CreateTestSchemaAsync(target);

        byte[] photoBytes = new byte[] { 0x89, 0x50, 0x4E, 0x47 };

        // Insert identical logical rows in DIFFERENT insertion order and differing SQLite/PG-like encodings
        // (e.g., bool 1 vs "true", -0.0 vs 0.0, decimal "17.50" vs "17.5") to verify canonical normalization and PK ordering.
        await ExecuteNonQueryAsync(
            source,
            """
            INSERT INTO students (id, full_name, national_id, is_active, balance, average_score, notes, photo)
            VALUES
              (2, 'يوسف العمراني', 'CD987654', 0, '17.50', -0.0, NULL, @photo),
              (1, 'فاطمة الزهراء', 'AB123456', 1, '0.00', 16.25, '', NULL);
            """,
            ("@photo", photoBytes));

        await ExecuteNonQueryAsync(
            target,
            """
            INSERT INTO students (id, full_name, national_id, is_active, balance, average_score, notes, photo)
            VALUES
              (1, 'فاطمة الزهراء', 'AB123456', 'true', '0', 16.25, '', NULL),
              (2, 'يوسف العمراني', 'CD987654', 'false', '17.5', 0.0, NULL, @photo);
            """,
            ("@photo", photoBytes));

        await ExecuteNonQueryAsync(
            source,
            """
            INSERT INTO enrollments (student_id, school_year, section_code)
            VALUES (1, '2026/2027', '1BAC-SE-1'), (2, '2026/2027', '2BAC-PC-2');
            """);

        await ExecuteNonQueryAsync(
            target,
            """
            INSERT INTO enrollments (student_id, school_year, section_code)
            VALUES (2, '2026/2027', '2BAC-PC-2'), (1, '2026/2027', '1BAC-SE-1');
            """);

        FixedTimeProvider timeProvider = new FixedTimeProvider(new DateTimeOffset(2026, 12, 8, 20, 30, 0, TimeSpan.Zero));
        MigrationReconciler reconciler = new MigrationReconciler(timeProvider);

        ReconcileTableSpec[] specs = BuildTestSpecs();
        ReconciliationReport report = await reconciler.ReconcileAsync(source, target, specs);

        Assert.True(report.Is100PercentMatch);
        Assert.Equal(timeProvider.GetUtcNow(), report.VerifiedAtUtc);
        Assert.Equal(2, report.TablesChecked);
        Assert.Equal(2, report.MatchedTables);
        Assert.Equal(0, report.MismatchedTables);
        Assert.Equal(4L, report.TotalSourceRows);
        Assert.Equal(4L, report.TotalTargetRows);

        Assert.All(report.Tables, table =>
        {
            Assert.True(table.IsMatch);
            Assert.Equal(table.SourceRowCount, table.TargetRowCount);
            Assert.Equal(table.SourceSha256, table.TargetSha256);
            Assert.Equal(64, table.SourceSha256.Length);
            Assert.Null(table.FirstMismatchDetail);
        });
    }

    [Fact]
    public async Task ReconcileAsyncMissingRowInTargetDetectsCountMismatch()
    {
        await using SqliteConnection source = new SqliteConnection("Data Source=:memory:");
        await using SqliteConnection target = new SqliteConnection("Data Source=:memory:");
        await source.OpenAsync();
        await target.OpenAsync();

        await CreateTestSchemaAsync(source);
        await CreateTestSchemaAsync(target);

        await ExecuteNonQueryAsync(
            source,
            """
            INSERT INTO students (id, full_name, national_id, is_active, balance, average_score, notes, photo)
            VALUES
              (1, 'فاطمة الزهراء', 'AB123456', 1, '10.00', 15.5, NULL, NULL),
              (2, 'يوسف العمراني', 'CD987654', 0, '20.00', 14.0, 'note', NULL);
            """);

        await ExecuteNonQueryAsync(
            target,
            """
            INSERT INTO students (id, full_name, national_id, is_active, balance, average_score, notes, photo)
            VALUES
              (1, 'فاطمة الزهراء', 'AB123456', 1, '10.00', 15.5, NULL, NULL);
            """);

        MigrationReconciler reconciler = new MigrationReconciler();
        ReconciliationReport report = await reconciler.ReconcileAsync(source, target, BuildTestSpecs());

        Assert.False(report.Is100PercentMatch);
        Assert.Equal(2, report.TablesChecked);
        Assert.Equal(1, report.MatchedTables);
        Assert.Equal(1, report.MismatchedTables);
        Assert.Equal(2L, report.TotalSourceRows);
        Assert.Equal(1L, report.TotalTargetRows);

        TableReconciliationResult studentsResult = Assert.Single(report.Tables, t => t.TableName == "students");
        Assert.False(studentsResult.IsMatch);
        Assert.Equal(2L, studentsResult.SourceRowCount);
        Assert.Equal(1L, studentsResult.TargetRowCount);
        Assert.NotEqual(studentsResult.SourceSha256, studentsResult.TargetSha256);
        Assert.NotNull(studentsResult.FirstMismatchDetail);
        Assert.Contains("students", studentsResult.FirstMismatchDetail, StringComparison.Ordinal);
        Assert.Contains("source=2", studentsResult.FirstMismatchDetail, StringComparison.Ordinal);
        Assert.Contains("target=1", studentsResult.FirstMismatchDetail, StringComparison.Ordinal);

        TableReconciliationResult enrollmentsResult = Assert.Single(report.Tables, t => t.TableName == "enrollments");
        Assert.True(enrollmentsResult.IsMatch);
        Assert.Equal(0L, enrollmentsResult.SourceRowCount);
    }

    [Fact]
    public async Task ReconcileAsyncSingleCellValueDriftWithEqualCountsIdentifiesTablePkAndColumnWithoutLeakingPii()
    {
        await using SqliteConnection source = new SqliteConnection("Data Source=:memory:");
        await using SqliteConnection target = new SqliteConnection("Data Source=:memory:");
        await source.OpenAsync();
        await target.OpenAsync();

        await CreateTestSchemaAsync(source);
        await CreateTestSchemaAsync(target);

        const string sourceNationalId = "SECRET_NID_111111";
        const string targetNationalId = "SECRET_NID_999999";

        await ExecuteNonQueryAsync(
            source,
            $"""
            INSERT INTO students (id, full_name, national_id, is_active, balance, average_score, notes, photo)
            VALUES
              (1, 'فاطمة الزهراء', 'AB123456', 1, '10.00', 15.5, NULL, NULL),
              (2, 'أمين العلمي', '{sourceNationalId}', 1, '20.00', 14.0, NULL, NULL);
            """);

        await ExecuteNonQueryAsync(
            target,
            $"""
            INSERT INTO students (id, full_name, national_id, is_active, balance, average_score, notes, photo)
            VALUES
              (1, 'فاطمة الزهراء', 'AB123456', 1, '10.00', 15.5, NULL, NULL),
              (2, 'أمين العلمي', '{targetNationalId}', 1, '20.00', 14.0, NULL, NULL);
            """);

        MigrationReconciler reconciler = new MigrationReconciler();
        ReconciliationReport report = await reconciler.ReconcileAsync(source, target, BuildTestSpecs());

        Assert.False(report.Is100PercentMatch);
        Assert.Equal(1, report.MatchedTables);
        Assert.Equal(1, report.MismatchedTables);

        TableReconciliationResult studentsResult = Assert.Single(report.Tables, t => t.TableName == "students");
        Assert.False(studentsResult.IsMatch);
        Assert.Equal(2L, studentsResult.SourceRowCount);
        Assert.Equal(2L, studentsResult.TargetRowCount);
        Assert.NotEqual(studentsResult.SourceSha256, studentsResult.TargetSha256);
        Assert.NotNull(studentsResult.FirstMismatchDetail);

        Assert.Contains("students", studentsResult.FirstMismatchDetail, StringComparison.Ordinal);
        Assert.Contains("id=2", studentsResult.FirstMismatchDetail, StringComparison.Ordinal);
        Assert.Contains("national_id", studentsResult.FirstMismatchDetail, StringComparison.Ordinal);

        // Must never expose raw PII cell values in diagnostic details.
        Assert.DoesNotContain(sourceNationalId, studentsResult.FirstMismatchDetail, StringComparison.Ordinal);
        Assert.DoesNotContain(targetNationalId, studentsResult.FirstMismatchDetail, StringComparison.Ordinal);
        Assert.DoesNotContain("أمين", studentsResult.FirstMismatchDetail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReconcileAsyncInvalidSqlIdentifierThrowsArgumentException()
    {
        await using SqliteConnection source = new SqliteConnection("Data Source=:memory:");
        await using SqliteConnection target = new SqliteConnection("Data Source=:memory:");
        await source.OpenAsync();
        await target.OpenAsync();

        MigrationReconciler reconciler = new MigrationReconciler();
        ReconcileTableSpec invalidSpec = new ReconcileTableSpec(
            TableName: "students; DROP TABLE users;--",
            OrderedColumns: SingleIdColumn,
            PrimaryKeyColumns: SingleIdColumn,
            ColumnClrTypes: new Dictionary<string, Type> { ["id"] = typeof(int) });

        await Assert.ThrowsAsync<ArgumentException>(
            () => reconciler.ReconcileAsync(source, target, new[] { invalidSpec }));
    }

    private static string ComputeSingleRowHash(params string[] canonicalCells)
    {
        using StreamingIncrementalTableHash hasher = new StreamingIncrementalTableHash();
        hasher.AppendRow(canonicalCells);
        return hasher.FinishHex();
    }

    private static ReconcileTableSpec[] BuildTestSpecs()
    {
        return
        [
            new ReconcileTableSpec(
                TableName: "students",
                OrderedColumns: ["id", "full_name", "national_id", "is_active", "balance", "average_score", "notes", "photo"],
                PrimaryKeyColumns: ["id"],
                ColumnClrTypes: new Dictionary<string, Type>
                {
                    ["id"] = typeof(int),
                    ["full_name"] = typeof(string),
                    ["national_id"] = typeof(string),
                    ["is_active"] = typeof(bool),
                    ["balance"] = typeof(decimal),
                    ["average_score"] = typeof(double),
                    ["notes"] = typeof(string),
                    ["photo"] = typeof(byte[])
                }),
            new ReconcileTableSpec(
                TableName: "enrollments",
                OrderedColumns: ["student_id", "school_year", "section_code"],
                PrimaryKeyColumns: ["student_id", "school_year"],
                ColumnClrTypes: new Dictionary<string, Type>
                {
                    ["student_id"] = typeof(int),
                    ["school_year"] = typeof(string),
                    ["section_code"] = typeof(string)
                })
        ];
    }

    private static async Task CreateTestSchemaAsync(SqliteConnection connection)
    {
        await ExecuteNonQueryAsync(
            connection,
            """
            CREATE TABLE students (
                id INTEGER PRIMARY KEY,
                full_name TEXT NOT NULL,
                national_id TEXT NOT NULL,
                is_active BLOB NOT NULL,
                balance TEXT NOT NULL,
                average_score REAL NOT NULL,
                notes TEXT NULL,
                photo BLOB NULL
            );

            CREATE TABLE enrollments (
                student_id INTEGER NOT NULL,
                school_year TEXT NOT NULL,
                section_code TEXT NOT NULL,
                PRIMARY KEY (student_id, school_year)
            );
            """);
    }

    private static async Task ExecuteNonQueryAsync(
        SqliteConnection connection,
        string sql,
        params (string Name, object? Value)[] parameters)
    {
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;

        foreach ((string name, object? value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        await command.ExecuteNonQueryAsync();
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
