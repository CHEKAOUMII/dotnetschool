// Phase 2 (docs/page-data-loading-plan.md) bounded-read probe at the real
// EF seam. EfStudentRepository.ListPagedAsync is the existing bounded
// entry point (size + offset): on a real SQLCipher database it must return
// at most the requested page of the scoped (data school year, education
// cycle) roster — excluding other cycles/years, soft-deleted and archived
// rows — and its generated SQL must carry the LIMIT in the database, not
// after materializing the roster.
//
// The production service path verifies that filter choices and the default
// result page are read without materializing the full scoped roster.

using System.Data.Common;
using System.Globalization;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Pencil2.Application.Auth;
using Pencil2.Application.Students;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Encryption;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Students;

public sealed class StudentListBoundedPagingProbeTests
{
    private const string TargetYear = "2025/2026";
    private const string PriorYear = "2024/2025";
    private const string TargetCycle = "C";
    private const string OtherCycle = "Q";
    private const int TargetCount = 60;
    private const int PageSize = 25;
    private static readonly int[] ExpectedPageSizes = [25, 25, 10];

    [Fact]
    public async Task ListPagedAsyncReturnsBoundedScopedPagesThatPartitionTheRoster()
    {
        await using ProbeDatabase db = await ProbeDatabase.CreateAsync();
        var repo = new EfStudentRepository(db.Factory);

        var pages = new List<List<string>>();
        for (int offset = 0; offset < TargetCount; offset += PageSize)
        {
            (IReadOnlyList<Student> rows, int total) =
                await repo.ListPagedAsync(TargetYear, TargetCycle, PageSize, offset);
            Assert.Equal(TargetCount, total);
            Assert.True(rows.Count <= PageSize);
            Assert.All(rows, r =>
            {
                Assert.Equal(TargetYear, r.SchoolYear);
                Assert.Equal(TargetCycle, r.CycleCode);
            });
            pages.Add(rows.Select(r => r.Code).ToList());
        }

        List<string> all = pages.SelectMany(p => p).ToList();
        Assert.Equal(ExpectedPageSizes, pages.Select(p => p.Count));
        Assert.Equal(TargetCount, all.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(
            Enumerable.Range(1, TargetCount).Select(i => $"T{i:D3}").OrderBy(c => c, StringComparer.Ordinal),
            all.OrderBy(c => c, StringComparer.Ordinal));
    }

    [Fact]
    public async Task ListPagedAsyncGeneratedSqlCarriesLimitInTheDatabase()
    {
        await using ProbeDatabase db = await ProbeDatabase.CreateAsync();
        var capture = new SqlCaptureInterceptor();
        var options = new DbContextOptionsBuilder<Pencil2DbContext>()
            .UseSqlite(SqliteConnectionFactory.BuildConnectionString(db.DbPath))
            .AddInterceptors(
                new SqlitePragmaInterceptor(() => (byte[])db.Key.Clone(), encryptionEnabled: true),
                capture)
            .Options;
        var repo = new EfStudentRepository(new InterceptedFactory(options));

        (IReadOnlyList<Student> rows, int total) =
            await repo.ListPagedAsync(TargetYear, TargetCycle, PageSize, 0);

        Assert.Equal(TargetCount, total);
        Assert.Equal(PageSize, rows.Count);
        List<CapturedSql> studentSelects = capture.Captured
            .Where(c => c.CommandText.Contains("\"students\"", StringComparison.OrdinalIgnoreCase))
            .ToList();
        List<CapturedSql> dataSelects = studentSelects
            .Where(c => !c.CommandText.Contains("COUNT", StringComparison.OrdinalIgnoreCase))
            .ToList();
        CapturedSql data = Assert.Single(dataSelects);
        Assert.Contains("LIMIT", data.CommandText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(data.Parameters, p => p.Value?.ToString() == PageSize.ToString(CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task DashboardReadsOnlyFiveStatisticalFieldsForTheLiveRoster()
    {
        await using ProbeDatabase db = await ProbeDatabase.CreateAsync();
        var capture = new SqlCaptureInterceptor();
        var options = new DbContextOptionsBuilder<Pencil2DbContext>()
            .UseSqlite(SqliteConnectionFactory.BuildConnectionString(db.DbPath))
            .AddInterceptors(
                new SqlitePragmaInterceptor(() => (byte[])db.Key.Clone(), encryptionEnabled: true),
                capture)
            .Options;
        IStudentRepository repo = new EfStudentRepository(new InterceptedFactory(options));

        var rows = await repo.ListDashboardRowsAsync(TargetYear, TargetCycle);
        Assert.Equal(TargetCount, rows.Count);
        CapturedSql select = Assert.Single(capture.Captured, sql =>
            sql.CommandText.Contains("\"students\"", StringComparison.OrdinalIgnoreCase));
        string projection = select.CommandText.Split("FROM", StringSplitOptions.None)[0];
        Assert.Equal(5, projection.Split(',').Length);
        Assert.DoesNotContain("name", projection, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("code", projection, StringComparison.OrdinalIgnoreCase);

        var roster = await repo.ListByYearAsync(TargetYear, TargetCycle);
        Assert.Equal(roster.Select(StudentDashboardRow.FromStudent), rows);
    }

    [Fact]
    public async Task DefaultStudentListRequestProjectsAtMost25RowsInSql()
    {
        await using ProbeDatabase db = await ProbeDatabase.CreateAsync();
        var capture = new SqlCaptureInterceptor();
        var options = new DbContextOptionsBuilder<Pencil2DbContext>()
            .UseSqlite(SqliteConnectionFactory.BuildConnectionString(db.DbPath))
            .AddInterceptors(
                new SqlitePragmaInterceptor(() => (byte[])db.Key.Clone(), encryptionEnabled: true),
                capture)
            .Options;
        var factory = new InterceptedFactory(options);
        var service = new StudentListQueryService(new EfStudentRepository(factory), new ScopedActor(),
            pages: new EfStudentListPageStore(factory));

        StudentListBoundedPage? page = await service.TryQueryBoundedPageAsync(new StudentListPageRequest(TargetYear));

        Assert.NotNull(page);
        Assert.True(page.DatabaseBounded);
        Assert.Equal(TargetCount, page.Total);
        Assert.Equal(PageSize, page.Rows.Count);
        Assert.DoesNotContain(page.Rows, row => row.Section == "S2");
        Assert.Contains("S2", page.Options.Classes);
        Assert.All(page.Rows, row => Assert.StartsWith("T", row.Code, StringComparison.Ordinal));
        CapturedSql rowQuery = Assert.Single(capture.Captured, query =>
            query.CommandText.Contains("LIMIT", StringComparison.OrdinalIgnoreCase)
            && query.CommandText.Contains("students", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(rowQuery.Parameters, parameter =>
            parameter.Value?.ToString() == PageSize.ToString(CultureInfo.InvariantCulture));

        Assert.Contains(capture.Captured, query => query.CommandText.Contains(
            "ROW_NUMBER()", StringComparison.OrdinalIgnoreCase));

        StudentListLoad full = await service.LoadListAsync(TargetYear);
        Assert.Equal(full.Options.Levels, page.Options.Levels);
        Assert.Equal(full.Options.Classes, page.Options.Classes);
        Assert.Equal(full.Roster.Take(PageSize).Select(row => row.Code), page.Rows.Select(row => row.Code));
    }

    private sealed class ScopedActor : IActorProvider
    {
        public ActorContext Current { get; } = new(
            7, TargetCycle, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Roles.Directeur });
    }

    [Fact]
    public async Task ListPagedAsyncCancelledTokenAbortsTheRead()
    {
        await using ProbeDatabase db = await ProbeDatabase.CreateAsync();
        var repo = new EfStudentRepository(db.Factory);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            repo.ListPagedAsync(TargetYear, TargetCycle, PageSize, 0, cts.Token));
    }

    private sealed record CapturedSql(
        string CommandText,
        IReadOnlyList<(string Name, object? Value)> Parameters);

    private sealed class SqlCaptureInterceptor : DbCommandInterceptor
    {
        public List<CapturedSql> Captured { get; } = [];

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Record(command);
            return ValueTask.FromResult(result);
        }

        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result)
        {
            Record(command);
            return result;
        }

        private void Record(DbCommand command)
        {
            if (command.CommandText.TrimStart().StartsWith("PRAGMA", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            Captured.Add(new CapturedSql(
                command.CommandText,
                command.Parameters.Cast<DbParameter>()
                    .Select(p => (p.ParameterName, p.Value is DBNull ? null : p.Value))
                    .ToList()));
        }
    }

    private sealed class InterceptedFactory(DbContextOptions<Pencil2DbContext> options)
        : IDbContextFactory<Pencil2DbContext>
    {
        public Pencil2DbContext CreateDbContext() => new(options);
    }

    /// <summary>
    /// Real SQLCipher database: 60 live target students plus background rows
    /// that must never leak into the scoped page — other education cycle,
    /// prior data school year, soft-deleted and archived target rows.
    /// </summary>
    private sealed class ProbeDatabase : IAsyncDisposable
    {
        private ProbeDatabase(Pencil2DbContextFactory factory, string dbPath, byte[] key)
        {
            Factory = factory;
            DbPath = dbPath;
            Key = key;
        }

        public Pencil2DbContextFactory Factory { get; }
        public string DbPath { get; }
        public byte[] Key { get; }

        public static async Task<ProbeDatabase> CreateAsync()
        {
            byte[] key = RandomNumberGenerator.GetBytes(32);
            string dbPath = Path.Combine(
                Path.GetTempPath(), "pencil2-listpaging-probe-" + Guid.NewGuid().ToString("N") + ".db");
            var factory = new Pencil2DbContextFactory(dbPath, () => (byte[])key.Clone(), true);
            await using (Pencil2DbContext context = factory.CreateDbContext())
            {
                await context.Database.MigrateAsync();
                foreach (string cycle in new[] { TargetCycle, OtherCycle })
                {
                    context.Cycles.Add(new Cycle { Code = cycle, LabelAr = cycle });
                    context.EducationLevels.Add(new EducationLevel
                    {
                        LevelCode = "L1",
                        CycleCode = cycle,
                        LabelAr = "L1",
                    });
                }

                foreach ((string cycle, string year) in new[]
                {
                    (TargetCycle, TargetYear), (TargetCycle, PriorYear), (OtherCycle, TargetYear),
                })
                {
                    context.Sections.Add(new Section
                    {
                        SectionCode = "S1",
                        RawName = "S1",
                        NormalizedName = "s1",
                        CycleCode = cycle,
                        LevelCode = "L1",
                        SchoolYear = year,
                    });
                }

                context.Sections.Add(new Section
                {
                    SectionCode = "S2",
                    RawName = "S2",
                    NormalizedName = "s2",
                    CycleCode = TargetCycle,
                    LevelCode = "L1",
                    SchoolYear = TargetYear,
                });
                await context.SaveChangesAsync();
            }

            // Bulk-seed the roster in one save (the repository read path is
            // the subject under test; per-row inserts would only slow the
            // probe). Sections/levels already exist for every combination.
            var repo = new EfStudentRepository(factory);
            await using (Pencil2DbContext context = factory.CreateDbContext())
            {
                for (int i = 1; i <= TargetCount; i++)
                {
                    Student student = Student($"T{i:D3}", $"طالب مميز {i:D3}", TargetYear, TargetCycle);
                    if (i > TargetCount - 5)
                    {
                        student.Section = "S2";
                    }

                    context.Students.Add(student);
                }

                for (int i = 1; i <= 5; i++)
                {
                    context.Students.Add(Student($"P{i:D3}", $"سابق {i}", PriorYear, TargetCycle));
                    context.Students.Add(Student($"O{i:D3}", $"آخر سلك {i}", TargetYear, OtherCycle));
                }

                await context.SaveChangesAsync();
            }

            // Soft-deleted and archived target rows: present in the table,
            // invisible to the scoped live roster.
            for (int i = 1; i <= 3; i++)
            {
                long id = await repo.InsertAsync(Student($"D{i:D3}", $"محذوف {i}", TargetYear, TargetCycle));
                Assert.Equal(1, await repo.SoftDeleteByIdAsync(id, TargetCycle));
            }

            for (int i = 1; i <= 2; i++)
            {
                await repo.InsertAsync(Student($"A{i:D3}", $"مؤرشف {i}", TargetYear, TargetCycle));
            }

            await using (Pencil2DbContext context = factory.CreateDbContext())
            {
                List<Student> archived = await context.Students
                    .Where(s => (s.Code == "A001" || s.Code == "A002") && s.SchoolYear == TargetYear)
                    .ToListAsync();
                Assert.Equal(2, archived.Count);
                foreach (Student student in archived)
                {
                    student.ArchivedAt = DateTime.UtcNow;
                }

                await context.SaveChangesAsync();
            }

            return new ProbeDatabase(factory, dbPath, key);
        }

        private static Student Student(string code, string name, string year, string cycle) => new()
        {
            Code = code,
            FullName = name,
            Gender = "m",
            Section = "S1",
            Level = "L1",
            SchoolYear = year,
            CycleCode = cycle,
            Status = StudentStatus.Active,
        };

        public ValueTask DisposeAsync()
        {
            TestDb.ClearPool(DbPath);
            foreach (string suffix in new[] { string.Empty, "-wal", "-shm", "-journal" })
            {
                string path = DbPath + suffix;
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }

            return ValueTask.CompletedTask;
        }
    }
}
