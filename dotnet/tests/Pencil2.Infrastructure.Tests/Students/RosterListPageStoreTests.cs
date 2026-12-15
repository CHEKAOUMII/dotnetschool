using System.Data.Common;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Pencil2.Application.Students;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Encryption;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Students;

/// <summary>
/// H2 roster list paging. The oracle below is the December 2026 in-memory
/// roster list: trimmed section, status code, raw contains, and the
/// normalized-name fallback. Filtered pages must match it, including an
/// out-of-range page.
/// </summary>
public sealed class RosterListPageStoreTests(RosterListDatabase db) : IClassFixture<RosterListDatabase>
{
    private const int PageSize = 4;

    [Fact]
    public async Task FilteredPagesMatchTheOriginalRosterList()
    {
        (string Section, string Status, string Search)[] requests =
        [
            ("", "active", ""),
            ("", "DROPOUT", ""),
            ("", "inactive", ""),
            ("", "expelled", ""),
            ("", "transferred_in", ""),
            ("", "", "élodie"),
            ("", "", "ÉLODIE"),
            ("", "", "elodie"),
            ("", "", "ELODIE"),
            ("", "", "احمد"),
            ("", "", "\u0627\u062D\u0645\u0640\u062F"),
            ("", "", "فاطمه"),
            ("", "", "stored key"),
            ("", "", "TOKEN"),
            ("", "", "100%"),
            ("", "", "%"),
            ("", "", "_"),
            ("", "", "benn"),
            ("", "", "130"),
            ("", "", "jean pierre"),
            ("", "", "\\"),
            ("1AP", "ACTIVE", "Martin"),
            ("1ap", "active", ""),
            ("1AP", "dropout", ""),
            ("2AP", "", "أحمد"),
            ("", "nope", ""),
            ("", "", "***"),
        ];

        foreach ((string section, string status, string search) in requests)
        {
            List<Student> matched = Order(Filter(db.Rows, section, status, search));
            int pages = Math.Max(1, (int)Math.Ceiling(matched.Count / (double)PageSize));
            for (int page = 1; page <= pages; page++)
            {
                StudentListScopeReadResult result = await ReadAsync(section, status, search, page, PageSize);
                int[] expected = matched.Skip((page - 1) * PageSize).Take(PageSize).Select(student => student.Id).ToArray();
                Assert.Equal(expected, result.Rows.Select(row => (int)row.Id).ToArray());
                Assert.Equal(matched.Count, result.Total);
                Assert.Equal(page, result.Page);
                Assert.Equal(PageSize, result.PageSize);
                Assert.Empty(result.Choices.StoredPairs);
            }

            StudentListScopeReadResult past = await ReadAsync(section, status, search, pages + 3, PageSize);
            Assert.Empty(past.Rows);
            Assert.Equal(matched.Count, past.Total);
            Assert.Equal(pages + 3, past.Page);
        }
    }

    [Fact]
    public async Task FrenchAndArabicRowsKeepProjectedRosterFields()
    {
        StudentListScopeReadResult result = await ReadAsync("", "", "élodie", page: 1, pageSize: 10);
        StudentDto elodie = Assert.Single(result.Rows, row => row.Code == "C001");
        Assert.Equal("F", elodie.Gender);
        Assert.Equal("2012-03-04", elodie.BirthDate);
        Assert.Equal("1AP", elodie.Level);
        Assert.Equal("active", elodie.Status);
    }

    [Fact]
    public async Task UnfilteredPageKeepsSectionOrderAndChoices()
    {
        List<Student> live = db.Rows
            .Where(student => student.DeletedAt == null
                && student.ArchivedAt == null
                && student.SchoolYear == RosterListDatabase.Year
                && student.CycleCode == RosterListDatabase.Cycle)
            .OrderBy(student => student.Section, StringComparer.Ordinal)
            .ThenBy(student => student.FullName, StringComparer.Ordinal)
            .ThenBy(student => student.Id)
            .ToList();

        StudentListScopeReadResult page = await db.Store.ReadAsync(new StudentListScopeRead(
            RosterListDatabase.Year,
            RosterListDatabase.Cycle,
            ClassName: "",
            Page: 1,
            PageSize: PageSize,
            DatabasePage: true));

        Assert.Equal(live.Count, page.Total);
        Assert.Equal(live.Take(PageSize).Select(student => student.Id), page.Rows.Select(row => (int)row.Id));
        Assert.Contains(page.Choices.StoredPairs, pair => pair.Section == "1AP" && pair.Level == "1AP");
        Assert.DoesNotContain(page.Choices.StoredPairs, pair => pair.Section == "9AP");
        Assert.Equal("1AP", page.Choices.FirstStoredLevelBySection["1AP"]);

        int totalPages = (int)Math.Ceiling(live.Count / (double)PageSize);
        StudentListScopeReadResult clamped = await db.Store.ReadAsync(new StudentListScopeRead(
            RosterListDatabase.Year,
            RosterListDatabase.Cycle,
            "",
            Page: 50,
            PageSize: PageSize,
            DatabasePage: true,
            IncludeChoices: false));
        Assert.Equal(totalPages, clamped.Page);
        Assert.Equal(live.Skip((totalPages - 1) * PageSize).Select(student => student.Id), clamped.Rows.Select(row => (int)row.Id));
    }

    private Task<StudentListScopeReadResult> ReadAsync(
        string section, string status, string search, int page, int pageSize) =>
        db.Store.ReadAsync(new StudentListScopeRead(
            RosterListDatabase.Year,
            RosterListDatabase.Cycle,
            section,
            page,
            pageSize,
            DatabasePage: true,
            Status: status,
            Search: search,
            IncludeChoices: false));

    private static List<Student> Filter(
        IReadOnlyList<Student> rows, string section, string status, string search)
    {
        IEnumerable<Student> filtered = rows.Where(student =>
            student.DeletedAt == null
            && student.ArchivedAt == null
            && student.SchoolYear == RosterListDatabase.Year
            && student.CycleCode == RosterListDatabase.Cycle);
        if (section.Length > 0)
        {
            filtered = filtered.Where(student =>
                string.Equals(student.Section?.Trim(), section, StringComparison.Ordinal));
        }

        if (status.Length > 0)
        {
            if (!Enum.GetValues<StudentStatus>().Any(candidate =>
                    string.Equals(StudentStatusCodes.ToCode(candidate), status, StringComparison.OrdinalIgnoreCase)))
            {
                return [];
            }

            filtered = filtered.Where(student =>
                string.Equals(StudentStatusCodes.ToCode(student.Status), status, StringComparison.OrdinalIgnoreCase));
        }

        if (search.Length > 0)
        {
            string normalized = LookupNormalizer.Normalize(search);
            filtered = filtered.Where(student => OriginalRosterSearch(student, search, normalized));
        }

        return filtered.ToList();
    }

    private static List<Student> Order(List<Student> rows) =>
        rows.OrderBy(student => student.FullName, StringComparer.Ordinal)
            .ThenBy(student => student.Id)
            .ToList();

    /// <summary>Copy of the roster list match before SQL paging, kept independent of the store.</summary>
    private static bool OriginalRosterSearch(Student student, string query, string normalizedQuery)
    {
        if (student.Code.Contains(query, StringComparison.OrdinalIgnoreCase)
            || student.FullName.Contains(query, StringComparison.OrdinalIgnoreCase)
            || (!string.IsNullOrEmpty(student.FamilyName)
                && student.FamilyName.Contains(query, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        if (normalizedQuery.Length == 0)
        {
            return false;
        }

        string normalizedName = !string.IsNullOrEmpty(student.NormalizedFullName)
            ? student.NormalizedFullName
            : LookupNormalizer.Normalize(student.FullName);
        return normalizedName.Contains(normalizedQuery, StringComparison.OrdinalIgnoreCase);
    }
}

public sealed class RosterListSqlPagingTests
{
    [Fact]
    public async Task StatusAndStampedSearchPageInsideSql()
    {
        string dbPath = Path.Combine(Path.GetTempPath(), $"pencil2-roster-sql-{Guid.NewGuid():N}.db");
        var capture = new SqlCapture();
        try
        {
            DbContextOptions<Pencil2DbContext> options = new DbContextOptionsBuilder<Pencil2DbContext>()
                .UseSqlite(SqliteConnectionFactory.BuildConnectionString(dbPath))
                .AddInterceptors(capture)
                .Options;
            var factory = new ListFactory(options);
            await using (Pencil2DbContext seed = factory.CreateDbContext())
            {
                await seed.Database.EnsureCreatedAsync();
                seed.Cycles.Add(new Cycle { Code = "C", LabelAr = "إعدادي", IsActive = true });
                seed.EducationLevels.Add(new EducationLevel { LevelCode = "1AP", CycleCode = "C", LabelAr = "1AP" });
                seed.Sections.AddRange(
                    SectionRow("1AP", "C", "2025/2026", "1AP"),
                    SectionRow("1AP", "C", "2020/2021", "1AP"));
                for (int i = 1; i <= 36; i++)
                {
                    seed.Students.Add(Student(i, $"Paged {i:00}", StudentStatus.Active, $"paged {i:00}"));
                }

                for (int i = 1; i <= 8; i++)
                {
                    seed.Students.Add(Student(100 + i, $"Drop {i:00}", StudentStatus.Dropout, $"drop {i:00}"));
                }

                seed.Students.Add(Student(200, "Other Year", StudentStatus.Active, "other year", year: "2020/2021"));
                await seed.SaveChangesAsync();
            }

            var store = new EfStudentListPageStore(factory);
            capture.Clear();
            StudentListScopeReadResult firstStatusPage = await store.ReadAsync(new StudentListScopeRead(
                "2025/2026", "C", "", Page: 1, PageSize: 5, DatabasePage: true,
                Status: "dropout", IncludeChoices: false));
            Assert.Equal(
                ["Drop 01", "Drop 02", "Drop 03", "Drop 04", "Drop 05"],
                firstStatusPage.Rows.Select(row => row.FullName).ToArray());
            AssertSqlPage(capture, pageSize: 5, statusCode: "dropout");

            capture.Clear();
            StudentListScopeReadResult statusPage = await store.ReadAsync(new StudentListScopeRead(
                "2025/2026", "C", "", Page: 2, PageSize: 5, DatabasePage: true,
                Status: "dropout", IncludeChoices: false));

            Assert.Equal(8, statusPage.Total);
            Assert.Equal(["Drop 06", "Drop 07", "Drop 08"], statusPage.Rows.Select(row => row.FullName).ToArray());
            AssertSqlPage(capture, pageSize: 5, statusCode: "dropout");
            Assert.DoesNotContain(capture.Commands, command =>
                command.Text.Contains("normalized_full_name", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(capture.Commands, command =>
                command.Text.Contains("ROW_NUMBER", StringComparison.OrdinalIgnoreCase));

            capture.Clear();
            StudentListScopeReadResult searchPage = await store.ReadAsync(new StudentListScopeRead(
                "2025/2026", "C", "", Page: 1, PageSize: 7, DatabasePage: true,
                Search: "Paged", IncludeChoices: false));

            Assert.Equal(36, searchPage.Total);
            Assert.Equal(7, searchPage.Rows.Count);
            AssertSqlPage(capture, pageSize: 7, statusCode: null);
        }
        finally
        {
            TestDb.ClearPool(dbPath);
            foreach (string suffix in new[] { "", "-wal", "-shm", "-journal" })
            {
                string path = dbPath + suffix;
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
        }
    }

    private static void AssertSqlPage(SqlCapture capture, int pageSize, string? statusCode)
    {
        List<CapturedSql> studentReads = capture.Commands
            .Where(command => command.Text.Contains("students", StringComparison.OrdinalIgnoreCase)
                && !command.Text.Contains("COUNT", StringComparison.OrdinalIgnoreCase))
            .ToList();
        CapturedSql page = Assert.Single(studentReads);
        Assert.Contains("LIMIT", page.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(page.Parameters, parameter =>
            parameter.Value?.ToString() == pageSize.ToString(CultureInfo.InvariantCulture));
        if (statusCode is not null)
        {
            Assert.Contains(capture.Commands, command => command.Parameters.Any(parameter =>
                string.Equals(parameter.Value?.ToString(), statusCode, StringComparison.Ordinal)));
        }
    }

    private static Section SectionRow(string code, string cycle, string year, string level) => new()
    {
        SectionCode = code,
        RawName = code,
        NormalizedName = code,
        CycleCode = cycle,
        LevelCode = level,
        SchoolYear = year,
    };

    private static Student Student(
        int number, string name, StudentStatus status, string normalized, string year = "2025/2026") => new()
    {
        Code = $"P{number:000}",
        FullName = name,
        NormalizedFullName = normalized,
        Section = "1AP",
        Level = "1AP",
        SchoolName = "Test",
        SchoolYear = year,
        Status = status,
        RegistrationType = "new",
        CycleCode = "C",
    };

    private sealed class ListFactory(DbContextOptions<Pencil2DbContext> options) : IDbContextFactory<Pencil2DbContext>
    {
        public Pencil2DbContext CreateDbContext() => new(options);
    }

    private sealed record CapturedSql(string Text, IReadOnlyList<(string Name, object? Value)> Parameters);

    private sealed class SqlCapture : DbCommandInterceptor
    {
        public List<CapturedSql> Commands { get; } = [];

        public void Clear() => Commands.Clear();

        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            Record(command);
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Record(command);
            return ValueTask.FromResult(result);
        }

        private void Record(DbCommand command)
        {
            if (command.CommandText.TrimStart().StartsWith("PRAGMA", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            Commands.Add(new CapturedSql(
                command.CommandText,
                command.Parameters.Cast<DbParameter>()
                    .Select(parameter => (parameter.ParameterName, parameter.Value is DBNull ? null : parameter.Value))
                    .ToList()));
        }
    }
}

public sealed class RosterListDatabase : IAsyncLifetime
{
    public const string Year = "2025/2026";
    public const string Cycle = "C";

    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"pencil2-roster-h2-{Guid.NewGuid():N}.db");

    public EfStudentListPageStore Store { get; private set; } = null!;

    public IReadOnlyList<Student> Rows { get; private set; } = [];

    public async Task InitializeAsync()
    {
        DbContextOptions<Pencil2DbContext> options = new DbContextOptionsBuilder<Pencil2DbContext>()
            .UseSqlite(SqliteConnectionFactory.BuildConnectionString(_dbPath))
            .Options;
        var factory = new ListFactory(options);
        await using (Pencil2DbContext seed = factory.CreateDbContext())
        {
            await seed.Database.EnsureCreatedAsync();
            seed.Cycles.Add(new Cycle { Code = Cycle, LabelAr = "إعدادي", IsActive = true });
            seed.Cycles.Add(new Cycle { Code = "Q", LabelAr = "تأهيلي", IsActive = true });
            foreach ((string level, string cycle) in new[] { ("1AP", Cycle), ("2AP", Cycle), ("3AP", Cycle), ("8AP", Cycle), ("9AP", Cycle), ("1AP", "Q") })
            {
                seed.EducationLevels.Add(new EducationLevel { LevelCode = level, CycleCode = cycle, LabelAr = level });
            }

            seed.Sections.AddRange(
                SectionRow("1AP", Cycle, Year, "1AP"),
                SectionRow(" 1AP ", Cycle, Year, "1AP"),
                SectionRow("2AP", Cycle, Year, "2AP"),
                SectionRow("3AP", Cycle, Year, "3AP"),
                SectionRow("8AP", Cycle, Year, "8AP"),
                SectionRow("9AP", Cycle, Year, "9AP"),
                SectionRow("1AP", "Q", Year, "1AP"),
                SectionRow("1AP", Cycle, "2020/2021", "1AP"));
            seed.Students.AddRange(
                Row("C001", "Élodie Martin", "Martin", "1AP", "1AP", StudentStatus.Active, "lodie martin", gender: "F", birth: new DateOnly(2012, 3, 4)),
                Row("C002", "Élodie Martin", "Martin", "2AP", "2AP", StudentStatus.Active, "lodie martin"),
                Row("C003", "أحمد العلوي", "العلوي", " 1AP ", "1AP", StudentStatus.Dropout, normalized: null),
                Row("C100%", "نسبة مئوية", null, "1AP", "1AP", StudentStatus.Active, LookupNormalizer.Normalize("نسبة مئوية")),
                Row("C005", "A_B Student", "Wild_Card", "1AP", "1AP", StudentStatus.Active, "a b student"),
                Row("M130042", "Code Holder", null, "1AP", "1AP", StudentStatus.Active, "code holder"),
                Row("C007", "Jean-Pierre", null, "1AP", "1AP", StudentStatus.Active, normalized: null),
                Row("C008", "XXTOKENYY", null, "3AP", "3AP", StudentStatus.Active, "xxtokenyy"),
                Row("C009", "martin", null, "3AP", "3AP", StudentStatus.Active, "martin"),
                Row("C010", "Adam", null, "3AP", "3AP", StudentStatus.Inactive, "adam"),
                Row("C011", "Other Person", "Bennani", "1AP", "1AP", StudentStatus.Active, "other person"),
                Row("C012", "فاطمة", null, "2AP", "2AP", StudentStatus.TransferredIn, "فاطمه"),
                Row("C013", "Slash\\Name", null, "3AP", "3AP", StudentStatus.Active, LookupNormalizer.Normalize("Slash\\Name")),
                Row("C-STALE", "أحمد المحفوظ", null, "2AP", "2AP", StudentStatus.Active, "stored key"),
                Row("C014", "Student 01", null, "3AP", "3AP", StudentStatus.Active, "student 01"),
                Row("C015", "Student 02", null, "3AP", "3AP", StudentStatus.Active, "student 02"),
                Row("C016", "Student 03", null, "3AP", "3AP", StudentStatus.Active, "student 03"),
                Row("C017", "Expelled Pupil", null, "3AP", "3AP", StudentStatus.Expelled, "expelled pupil"),
                Row("C-ARCH", "Archived Pupil", null, "9AP", "9AP", StudentStatus.Active, "archived pupil", archived: true),
                Row("C-DEL", "Deleted Pupil", null, "8AP", "8AP", StudentStatus.Active, "deleted pupil", deleted: true),
                Row("C-OTH", "Other Cycle", null, "1AP", "1AP", StudentStatus.Active, "other cycle", cycle: "Q"),
                Row("C-YEAR", "Other Year", null, "1AP", "1AP", StudentStatus.Active, "other year", year: "2020/2021"));
            await seed.SaveChangesAsync();
        }

        await using (Pencil2DbContext read = factory.CreateDbContext())
        {
            Rows = await read.Students.IgnoreQueryFilters().AsNoTracking().ToListAsync();
        }

        Store = new EfStudentListPageStore(factory);
    }

    public Task DisposeAsync()
    {
        TestDb.ClearPool(_dbPath);
        foreach (string suffix in new[] { "", "-wal", "-shm", "-journal" })
        {
            string path = _dbPath + suffix;
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }

        return Task.CompletedTask;
    }

    private static Section SectionRow(string code, string cycle, string year, string level) => new()
    {
        SectionCode = code,
        RawName = code,
        NormalizedName = code,
        CycleCode = cycle,
        LevelCode = level,
        SchoolYear = year,
    };

    private static Student Row(
        string code,
        string name,
        string? family,
        string section,
        string level,
        StudentStatus status,
        string? normalized,
        string? gender = null,
        DateOnly? birth = null,
        bool archived = false,
        bool deleted = false,
        string? cycle = null,
        string? year = null) => new()
    {
        Code = code,
        FullName = name,
        FamilyName = family,
        Section = section,
        Level = level,
        SchoolName = "Test",
        SchoolYear = year ?? Year,
        Status = status,
        RegistrationType = "new",
        CycleCode = cycle ?? Cycle,
        NormalizedFullName = normalized,
        Gender = gender,
        BirthDate = birth,
        ArchivedAt = archived ? DateTime.UtcNow : null,
        DeletedAt = deleted ? DateTime.UtcNow : null,
    };

    private sealed class ListFactory(DbContextOptions<Pencil2DbContext> options) : IDbContextFactory<Pencil2DbContext>
    {
        public Pencil2DbContext CreateDbContext() => new(options);
    }
}
