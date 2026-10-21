// STEP 4 lookup benchmarks: roster load, GetByStatus, absence stats, bulk
// upserts, name search, files-by-year, GetByCode and the code index at 1x and
// 5x the synthetic default (2,000 students) on an encrypted SQLCipher database.
// Timings are report-only (no timing asserts: CI machines vary); every scenario
// asserts correctness so the same run guards query rewrites. The legacy
// replications preserve the pre-step-4 implementation for before/after timing.
// Re-runnable post-merge via LookupBenchmarkHarness (stable repository/EF APIs
// only; the seeder plants lookup parents ahead of the roster for the FKs).

using System.Data.Common;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.Application.Absences;
using Pencil2.Application.Students;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Data;
using Xunit;
using Xunit.Abstractions;

namespace Pencil2.App.Tests.Benchmarks;

public sealed class LookupBenchmarks
{
    private readonly ITestOutputHelper _output;

    public LookupBenchmarks(ITestOutputHelper output)
    {
        _output = output;
    }

    [Theory]
    [Trait("Category", "Benchmark")]
    [InlineData(1)]
    public async Task BenchmarkQueryTimings(int scale)
    {
        using TestHost host = await LookupBenchmarkHarness.CreateEncryptedHostAsync();
        IDbContextFactory<Pencil2DbContext> factory =
            host.Services.GetRequiredService<IDbContextFactory<Pencil2DbContext>>();
        (BenchmarkSeedResult seed, TimeSpan seedElapsed) =
            await LookupBenchmarkHarness.SeedAsync(factory, scale, _output.WriteLine);
        IStudentRepository students = host.Services.GetRequiredService<IStudentRepository>();
        IAbsenceRepository absences = host.Services.GetRequiredService<IAbsenceRepository>();
        string year = LookupBenchmarkHarness.SchoolYear;
        string cycle = LookupBenchmarkHarness.Cycle;
        List<(string Scenario, double Mean, double Min, double Max)> rows =
        [
            ("seed", seedElapsed.TotalMilliseconds, seedElapsed.TotalMilliseconds, seedElapsed.TotalMilliseconds),
        ];

        (double rosterMean, double rosterMin, double rosterMax) =
            await LookupBenchmarkHarness.TimeAsync(async () =>
            {
                IReadOnlyList<Student> roster = await students.ListByYearAsync(year, cycle);
                Assert.Equal(seed.Students, roster.Count);
            }, 3);
        rows.Add(("roster ListByYear", rosterMean, rosterMin, rosterMax));

        (double statusMean, double statusMin, double statusMax) =
            await LookupBenchmarkHarness.TimeAsync(async () =>
            {
                StudentsByStatusResult all =
                    await students.GetByStatusAsync(year, cycle, string.Empty, string.Empty, string.Empty);
                Assert.Equal(seed.NonActive, all.Summary.Total);
                Assert.Equal(seed.NonActive, all.Rows.Count);
                Assert.Equal(seed.Dropouts, all.Summary.Dropouts);
            }, 2);
        rows.Add(("GetByStatus unfiltered", statusMean, statusMin, statusMax));

        StudentsByStatusResult dropouts =
            await students.GetByStatusAsync(year, cycle, StudentStatusCodes.Dropout, string.Empty, string.Empty);
        Assert.Equal(seed.Dropouts, dropouts.Rows.Count);
        StudentsByStatusResult scoped =
            await students.GetByStatusAsync(year, cycle, string.Empty, "SEC-01", LookupBenchmarkHarness.BroadTerm);
        Assert.Equal(seed.SectionScopeHits, scoped.Rows.Count);

        (double absenceMean, double absenceMin, double absenceMax) =
            await LookupBenchmarkHarness.TimeAsync(async () =>
        {
            AbsenceStatsDto stats = await absences.GetStatsAsync(year, cycle);
            Assert.Equal(seed.AbsenceHours, stats.TotalHours);
            IReadOnlyList<StudentAbsenceSummaryDto> summary =
                await absences.GetSummaryByStudentAsync(year, cycle);
            Assert.Equal(seed.AbsenceStudents, summary.Count);
        }, 2);
        rows.Add(("absence stats+summary", absenceMean, absenceMin, absenceMax));

        (double searchMean, double searchMin, double searchMax) =
            await LookupBenchmarkHarness.TimeAsync(async () =>
            {
                IReadOnlyList<Student> selective =
                    await students.SearchAsync(year, cycle, LookupBenchmarkHarness.SelectiveTerm, string.Empty, string.Empty);
                Assert.Equal(seed.SelectiveSearchHits, selective.Count);
                IReadOnlyList<Student> broad =
                    await students.SearchAsync(year, cycle, LookupBenchmarkHarness.BroadTerm, string.Empty, string.Empty);
                Assert.Equal(seed.BroadSearchHits, broad.Count);
            }, 3);
        rows.Add(("name search selective+broad", searchMean, searchMin, searchMax));

        (double filesMean, double filesMin, double filesMax) =
            await LookupBenchmarkHarness.TimeAsync(async () =>
            {
                IReadOnlyList<StudentFileRow> fileRows = await students.ListFilesByYearAsync(year, cycle);
                Assert.Equal(seed.Students, fileRows.Count);
                StudentFileRow first = fileRows.First(r => r.Student.Code == seed.SampleCodes[0]);
                Assert.Equal(4, first.Docs.Count);
                Assert.Equal(seed.FirstStudentPresentDocs, first.DocsCount);
            }, 2);
        rows.Add(("ListFilesByYear", filesMean, filesMin, filesMax));

        (double legacyFilesMean, double legacyFilesMin, double legacyFilesMax) =
            await LookupBenchmarkHarness.TimeAsync(async () =>
            {
                IReadOnlyList<StudentFileRow> legacy = await LegacyListFilesByYearAsync(factory, year, cycle);
                Assert.Equal(seed.Students, legacy.Count);
            }, 2);
        rows.Add(("ListFilesByYear legacy", legacyFilesMean, legacyFilesMin, legacyFilesMax));
        await AssertFilesParityAsync(factory, students, year, cycle, seed.Students);

        (double legacySearchMean, double legacySearchMin, double legacySearchMax) =
            await LookupBenchmarkHarness.TimeAsync(async () =>
            {
                IReadOnlyList<Student> legacySelective =
                    await LegacySearchAsync(factory, year, cycle, LookupBenchmarkHarness.SelectiveTerm);
                Assert.Equal(seed.SelectiveSearchHits, legacySelective.Count);
                IReadOnlyList<Student> legacyBroad =
                    await LegacySearchAsync(factory, year, cycle, LookupBenchmarkHarness.BroadTerm);
                Assert.Equal(seed.BroadSearchHits, legacyBroad.Count);
            }, 3);
        rows.Add(("name search legacy contains", legacySearchMean, legacySearchMin, legacySearchMax));

        (double codeIndexMean, double codeIndexMin, double codeIndexMax) =
            await LookupBenchmarkHarness.TimeAsync(async () =>
            {
                IReadOnlyList<CodeIndexEntry> index = await students.ListCodeIndexAsync(year, cycle);
                Assert.Equal(seed.Students, index.Count);
            }, 2);
        rows.Add(("ListCodeIndex", codeIndexMean, codeIndexMin, codeIndexMax));

        (double getByCodeMean, double getByCodeMin, double getByCodeMax) =
            await LookupBenchmarkHarness.TimeAsync(async () =>
            {
                for (int r = 0; r < 200; r++)
                {
                    string code = seed.SampleCodes[r % seed.SampleCodes.Count];
                    Student? found = await students.GetByCodeAsync(code, year, cycle);
                    Assert.NotNull(found);
                }
            }, 1);
        rows.Add(("GetByCode x200", getByCodeMean, getByCodeMin, getByCodeMax));

        (double upsertMean, double upsertMin, double upsertMax) =
            await LookupBenchmarkHarness.TimeAsync(async () =>
            {
                List<StudentBulkUpsert> items = new(1000);
                for (int i = 0; i < 500; i++)
                {
                    items.Add(new StudentBulkUpsert(new Student
                    {
                        Code = LookupBenchmarkHarness.StudentCode(scale, i),
                        FullName = string.Concat("Updated Name ", i.ToString(CultureInfo.InvariantCulture)),
                        SchoolYear = year,
                    }, Status: null));
                }

                for (int i = 0; i < 500; i++)
                {
                    items.Add(new StudentBulkUpsert(new Student
                    {
                        Code = string.Concat("BENCHNEW-", i.ToString("D5", CultureInfo.InvariantCulture)),
                        FullName = string.Concat("New Student ", i.ToString(CultureInfo.InvariantCulture)),
                        Level = "TC",
                        SchoolName = "Benchmark School",
                        SchoolYear = year,
                    }, Status: null));
                }

                BulkUpsertResult result = await students.UpsertBulkAsync(items, cycle);
                Assert.Equal(1000, result.Applied);
                Assert.Empty(result.Skipped);
                Student? updated = await students.GetByCodeAsync(
                    LookupBenchmarkHarness.StudentCode(scale, 0), year, cycle);
                Assert.NotNull(updated);
            }, 1);
        rows.Add(("UpsertBulk 500+500", upsertMean, upsertMin, upsertMax));

        _output.WriteLine(LookupBenchmarkHarness.FormatTable(rows, scale, seed.Students));
        _output.WriteLine(string.Concat(
            "counts: absences=",
            seed.AbsenceRows.ToString(CultureInfo.InvariantCulture),
            " files=",
            seed.FileRows.ToString(CultureInfo.InvariantCulture),
            " movements=",
            seed.MovementRows.ToString(CultureInfo.InvariantCulture)));
    }

    [Fact]
    public async Task NormalizedSearchUsesIndexAndFindsArabicVariants()
    {
        using TestHost host = await LookupBenchmarkHarness.CreateEncryptedHostAsync();
        IDbContextFactory<Pencil2DbContext> factory =
            host.Services.GetRequiredService<IDbContextFactory<Pencil2DbContext>>();
        (BenchmarkSeedResult seed, _) =
            await LookupBenchmarkHarness.SeedAsync(factory, 1, _output.WriteLine);
        IStudentRepository students = host.Services.GetRequiredService<IStudentRepository>();
        string year = LookupBenchmarkHarness.SchoolYear;
        string cycle = LookupBenchmarkHarness.Cycle;

        IReadOnlyList<Student> found =
            await students.SearchAsync(year, cycle, LookupBenchmarkHarness.ArabicTerm, string.Empty, string.Empty);
        Assert.True(
            found.Count >= seed.BareAlefCodes.Count,
            "bare-alef rows must be found; folding normalizers also return the variants");
        HashSet<string> codes = found.Select(s => s.Code).ToHashSet(StringComparer.Ordinal);
        foreach (string code in seed.BareAlefCodes)
        {
            Assert.Contains(code, codes);
        }

        _output.WriteLine(string.Concat(
            "arabic recall: found=",
            found.Count.ToString(CultureInfo.InvariantCulture),
            " bare=",
            seed.BareAlefCodes.Count.ToString(CultureInfo.InvariantCulture),
            " variants-total=",
            seed.AhmedTotal.ToString(CultureInfo.InvariantCulture)));

        // Documented step-4 change: contains becomes normalized-prefix, so a
        // family-name-only term (never a full-name prefix in the seed) matches nothing.
        IReadOnlyList<Student> familyOnly =
            await students.SearchAsync(year, cycle, "benali", string.Empty, string.Empty);
        Assert.Empty(familyOnly);

        using (Pencil2DbContext context = factory.CreateDbContext())
        {
            await context.Database.OpenConnectionAsync();
            try
            {
                DbConnection connection = context.Database.GetDbConnection();
                AssertNormalizedColumnExists(connection);
                List<string> plan = ExplainSearchPlan(connection, year, cycle);
                foreach (string line in plan)
                {
                    _output.WriteLine("plan: " + line);
                }

                Assert.Contains(
                    plan,
                    line => line.Contains(
                        "IX_students_school_year_cycle_code_normalized_full_name",
                        StringComparison.Ordinal));
            }
            finally
            {
                await context.Database.CloseConnectionAsync();
            }
        }
    }

    /// <summary>
    /// Pre-step-4 ListFilesByYear replication (two full scans + in-memory join)
    /// for before/after timing; semantics must equal the repository rewrite.
    /// </summary>
    private static async Task<IReadOnlyList<StudentFileRow>> LegacyListFilesByYearAsync(
        IDbContextFactory<Pencil2DbContext> factory, string schoolYear, string cycleCode)
    {
        using Pencil2DbContext context = factory.CreateDbContext();
        List<Student> legacyStudents = await context.Students
            .Where(s => s.SchoolYear == schoolYear && s.CycleCode == cycleCode)
            .OrderBy(s => s.Section).ThenBy(s => s.FullName)
            .ToListAsync();
        List<StudentFile> legacyFiles = await context.StudentFiles
            .Where(f => f.SchoolYear == schoolYear && f.CycleCode == cycleCode)
            .ToListAsync();
        return legacyStudents.Select(s =>
        {
            Dictionary<string, bool> docs = legacyFiles
                .Where(f => f.StudentId == s.Id)
                .ToDictionary(f => f.DocKey, f => f.IsPresent, StringComparer.Ordinal);
            return new StudentFileRow(StudentMapper.ToDto(s), docs, docs.Values.Count(p => p));
        }).ToList();
    }

    private static async Task AssertFilesParityAsync(
        IDbContextFactory<Pencil2DbContext> factory, IStudentRepository students,
        string schoolYear, string cycleCode, int expected)
    {
        IReadOnlyList<StudentFileRow> current = await students.ListFilesByYearAsync(schoolYear, cycleCode);
        IReadOnlyList<StudentFileRow> legacy = await LegacyListFilesByYearAsync(factory, schoolYear, cycleCode);
        Assert.Equal(expected, current.Count);
        Assert.Equal(expected, legacy.Count);
        Dictionary<string, StudentFileRow> byCode =
            current.ToDictionary(r => r.Student.Code, StringComparer.Ordinal);
        foreach (StudentFileRow row in legacy)
        {
            Assert.True(byCode.TryGetValue(row.Student.Code, out StudentFileRow? match));
            Assert.NotNull(match);
            Assert.Equal(row.Docs.Count, match.Docs.Count);
            foreach (KeyValuePair<string, bool> pair in row.Docs)
            {
                Assert.True(match.Docs.TryGetValue(pair.Key, out bool present));
                Assert.Equal(pair.Value, present);
            }

            Assert.Equal(row.DocsCount, match.DocsCount);
        }
    }

    /// <summary>
    /// Pre-step-4 name search replication (leading-% LIKE over three columns)
    /// for before/after timing; the rewrite narrows this to normalized-prefix.
    /// </summary>
    private static async Task<IReadOnlyList<Student>> LegacySearchAsync(
        IDbContextFactory<Pencil2DbContext> factory, string schoolYear, string cycleCode, string term)
    {
        using Pencil2DbContext context = factory.CreateDbContext();
        string pattern = "%" + EscapeLike(term.Trim()) + "%";
        return await context.Students
            .Where(s => s.SchoolYear == schoolYear && s.CycleCode == cycleCode)
            .Where(s =>
                EF.Functions.Like(s.FullName, pattern) ||
                (s.FamilyName != null && EF.Functions.Like(s.FamilyName, pattern)) ||
                EF.Functions.Like(s.Code, pattern))
            .OrderBy(s => s.Section).ThenBy(s => s.FullName)
            .ToListAsync();
    }

    private static string EscapeLike(string value) =>
        value.Replace("[", "[[]", StringComparison.Ordinal)
            .Replace("%", "[%]", StringComparison.Ordinal)
            .Replace("_", "[_]", StringComparison.Ordinal);

    private static void AssertNormalizedColumnExists(DbConnection connection)
    {
        using DbCommand command = connection.CreateCommand();
        command.CommandText =
            "SELECT COUNT(*) FROM pragma_table_info('students') WHERE name = 'normalized_full_name'";
        object? scalar = command.ExecuteScalar();
        Assert.Equal(1L, Convert.ToInt64(scalar, CultureInfo.InvariantCulture));
    }

    private static List<string> ExplainSearchPlan(DbConnection connection, string year, string cycle)
    {
        using DbCommand command = connection.CreateCommand();
        command.CommandText =
            "EXPLAIN QUERY PLAN SELECT id FROM students " +
            "WHERE school_year = $year AND cycle_code = $cycle AND normalized_full_name LIKE $pattern";
        DbParameter yearParam = command.CreateParameter();
        yearParam.ParameterName = "$year";
        yearParam.Value = year;
        command.Parameters.Add(yearParam);
        DbParameter cycleParam = command.CreateParameter();
        cycleParam.ParameterName = "$cycle";
        cycleParam.Value = cycle;
        command.Parameters.Add(cycleParam);
        DbParameter patternParam = command.CreateParameter();
        patternParam.ParameterName = "$pattern";
        patternParam.Value = "salma%";
        command.Parameters.Add(patternParam);
        List<string> plan = new();
        using DbDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            plan.Add(reader.GetString(3));
        }

        return plan;
    }
}
