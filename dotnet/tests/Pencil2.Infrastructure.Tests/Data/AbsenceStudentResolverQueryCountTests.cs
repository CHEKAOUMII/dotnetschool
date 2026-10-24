// Task 18: batch owner resolution loads students with chunked IN queries, not one
// query per staged row.
using System.Data.Common;
using System.IO;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Pencil2.Application.Absences;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Encryption;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Data;

public sealed class AbsenceStudentResolverQueryCountTests
{
    private const string Year = "2025-2026";
    private const string CycleCode = "C";

    [Fact]
    public async Task ResolvingTwoThousandRowsIssuesAtMostFourSelects()
    {
        string dbPath = Path.Combine(
            Path.GetTempPath(), "pencil2-absence-resolve-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            DbContextOptions<Pencil2DbContext> setupOptions = new DbContextOptionsBuilder<Pencil2DbContext>()
                .UseSqlite(SqliteConnectionFactory.BuildConnectionString(dbPath))
                .Options;
            await using (var setup = new Pencil2DbContext(setupOptions))
            {
                await setup.Database.EnsureCreatedAsync();
                setup.Cycles.Add(new Cycle { Code = CycleCode, LabelAr = CycleCode });
                setup.EducationLevels.Add(new EducationLevel
                {
                    LevelCode = "L1",
                    CycleCode = CycleCode,
                    LabelAr = "L1",
                });
                setup.Sections.Add(new Section
                {
                    SectionCode = "S1",
                    RawName = "S1",
                    NormalizedName = "s1",
                    CycleCode = CycleCode,
                    LevelCode = "L1",
                    SchoolYear = Year,
                });
                for (int i = 0; i < 2000; i++)
                {
                    setup.Students.Add(new Student
                    {
                        Code = $"S{i:D4}",
                        FullName = "Student " + i,
                        SchoolYear = Year,
                        CycleCode = CycleCode,
                        Section = "S1",
                        Level = "1",
                        SchoolName = "Query School",
                    });
                }

                await setup.SaveChangesAsync();
            }

            var counter = new SelectCounter();
            DbContextOptions<Pencil2DbContext> options = new DbContextOptionsBuilder<Pencil2DbContext>()
                .UseSqlite(SqliteConnectionFactory.BuildConnectionString(dbPath))
                .AddInterceptors(counter)
                .Options;
            var resolver = new EfAbsenceStudentResolver(new InterceptorFactory(options));
            List<(string StudentCode, string SchoolYear)> keys = Enumerable.Range(0, 2000)
                .Select(i => ($"S{i:D4}", Year))
                .ToList();

            IReadOnlyList<AbsenceStudentOwner?> owners =
                await resolver.ResolveManyAsync(keys, CycleCode);

            Assert.Equal(2000, owners.Count(owner => owner is not null));
            Assert.InRange(counter.Selects, 1, 4);
        }
        finally
        {
            TestDb.ClearPool(dbPath);
            foreach (string suffix in new[] { string.Empty, "-wal", "-shm", "-journal" })
            {
                if (File.Exists(dbPath + suffix))
                {
                    File.Delete(dbPath + suffix);
                }
            }
        }
    }

    private sealed class InterceptorFactory(DbContextOptions<Pencil2DbContext> options)
        : IDbContextFactory<Pencil2DbContext>
    {
        public Pencil2DbContext CreateDbContext() => new(options);
    }

    private sealed class SelectCounter : DbCommandInterceptor
    {
        public int Selects { get; private set; }

        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            Count(command);
            return base.ReaderExecuting(command, eventData, result);
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Count(command);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }

        private void Count(DbCommand command)
        {
            if (command.CommandText.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase))
            {
                Selects++;
            }
        }
    }
}
