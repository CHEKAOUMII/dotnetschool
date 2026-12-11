using System.Data.Common;
using System.IO;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Pencil2.Application.Absences;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Encryption;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Repositories;

public sealed class AbsenceAnalyticsRepositoryTests
{
    private const string Year = "2025-2026";
    private const string Cycle = "C";

    [Fact]
    public async Task GetAnalyticsAsyncReadsEachSourceOnceAndPreservesAnalyticsSemantics()
    {
        string dbPath = Path.Combine(
            Path.GetTempPath(), $"pencil2-absence-analytics-{Guid.NewGuid():N}.db");
        try
        {
            await SeedAsync(dbPath);
            var counter = new SourceReadCounter();
            var factory = new TestFactory(Options(dbPath, counter));
            var repository = new EfAbsenceRepository(factory);

            AbsenceAnalyticsDto analytics =
                await repository.GetAnalyticsAsync(Year, Cycle);

            Assert.Collection(
                counter.Reads,
                read =>
                {
                    Assert.Equal("absences", read.Source);
                    Assert.True(read.InTransaction);
                },
                read =>
                {
                    Assert.Equal("students", read.Source);
                    Assert.True(read.InTransaction);
                });
            Assert.Equal(70, analytics.Stats.TotalHours);
            Assert.Collection(
                analytics.Stats.BySection,
                section =>
                {
                    Assert.Equal("S1", section.Section);
                    Assert.Equal(15, section.TotalHours);
                    Assert.Equal(2, section.StudentsCount);
                },
                section =>
                {
                    Assert.Equal("S2", section.Section);
                    Assert.Equal(55, section.TotalHours);
                    Assert.Equal(2, section.StudentsCount);
                });
            Assert.Equal(
                ["2025-07", "2025-08", "2025-09", "2025-10", "2025-11"],
                analytics.Stats.ByMonth.Select(month => month.Month));
            Assert.Equal(
                ["C", "A", "B", "Z"],
                analytics.Stats.TopAbsentees.Select(student => student.StudentCode));
            TopAbsenteeDto fallbackOwner = analytics.Stats.TopAbsentees[3];
            Assert.True(fallbackOwner.StudentId > 0);
            Assert.Equal("Z Name", fallbackOwner.FullName);
            Assert.Equal("S1", fallbackOwner.Section);
            Assert.Equal([15, 15, 40, 0], analytics.StudentAbsenceHours);

            AbsenceStatsDto stats = await repository.GetStatsAsync(Year, Cycle);
            IReadOnlyList<StudentAbsenceSummaryDto> summaries =
                await repository.GetSummaryByStudentAsync(Year, Cycle);

            Assert.Equal(analytics.Stats.TotalHours, stats.TotalHours);
            Assert.Equal(
                analytics.Stats.TopAbsentees.Select(student => student.StudentCode),
                stats.TopAbsentees.Select(student => student.StudentCode));
            Assert.Equal(
                analytics.StudentAbsenceHours,
                summaries.Select(student => student.TotalHours));
            Assert.DoesNotContain(
                summaries,
                summary => string.Equals(
                    summary.StudentCode, "LEGACY-B", StringComparison.Ordinal));
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    private static async Task SeedAsync(string dbPath)
    {
        await using var context = new Pencil2DbContext(Options(dbPath));
        await context.Database.EnsureCreatedAsync();
        context.Cycles.AddRange(
            new Cycle { Code = Cycle, LabelAr = Cycle },
            new Cycle { Code = "Q", LabelAr = "Q" });
        context.EducationLevels.AddRange(
            new EducationLevel
            {
                LevelCode = "L1", CycleCode = Cycle, LabelAr = "L1",
            },
            new EducationLevel
            {
                LevelCode = "L1", CycleCode = "Q", LabelAr = "L1",
            });
        context.Sections.AddRange(
            Section("S1", Cycle),
            Section("S2", Cycle),
            Section("Q1", "Q"));
        var studentA = Student("A", "A Name", "S2", Cycle);
        var studentB = Student("B", "B Name", "S1", Cycle);
        var studentC = Student("C", "C Name", "S2", Cycle);
        var studentZ = Student("Z", "Z Name", "S1", Cycle);
        var foreignStudent = Student("Q1", "Foreign", "Q1", "Q");
        context.Students.AddRange(studentA, studentB, studentC, studentZ, foreignStudent);
        await context.SaveChangesAsync();

        context.Absences.AddRange(
            Absence(studentA, "2025-10", AbsenceType.Unjustified, 5),
            Absence(studentA, "2025-11", AbsenceType.Justified, 10),
            Absence(studentB, "2025-09", AbsenceType.Justified, 15),
            Absence(studentC, "2025-08", AbsenceType.Unjustified, 40),
            new Absence
            {
                StudentId = studentB.Id,
                StudentCode = "LEGACY-B",
                Month = "2025-07",
                AbsenceType = AbsenceType.Unjustified,
                Hours = 0,
                SchoolYear = Year,
                CycleCode = Cycle,
            },
            new Absence
            {
                StudentId = 999_999,
                StudentCode = studentZ.Code,
                Month = "2025-10",
                AbsenceType = AbsenceType.Unjustified,
                Hours = 0,
                SchoolYear = Year,
                CycleCode = Cycle,
            },
            Absence(foreignStudent, "2025-01", AbsenceType.Unjustified, 500),
            new Absence
            {
                StudentCode = "OTHER-YEAR",
                Month = "2026-01",
                AbsenceType = AbsenceType.Unjustified,
                Hours = 500,
                SchoolYear = "2026-2027",
                CycleCode = Cycle,
            },
            new Absence
            {
                StudentId = studentA.Id,
                StudentCode = studentA.Code,
                Month = "2025-12",
                AbsenceType = AbsenceType.Unjustified,
                Hours = 500,
                SchoolYear = Year,
                CycleCode = Cycle,
                DeletedAt = DateTime.UtcNow,
            });
        await context.SaveChangesAsync();
    }

    private static Section Section(string code, string cycle) =>
        new()
        {
            SectionCode = code,
            RawName = code,
            NormalizedName = code.ToLowerInvariant(),
            CycleCode = cycle,
            LevelCode = "L1",
            SchoolYear = Year,
        };

    private static Student Student(
        string code, string fullName, string section, string cycle) =>
        new()
        {
            Code = code,
            FullName = fullName,
            FamilyName = fullName + " Family",
            Section = section,
            Level = "1",
            SchoolName = "Analytics School",
            SchoolYear = Year,
            CycleCode = cycle,
        };

    private static Absence Absence(
        Student student, string month, AbsenceType type, double hours) =>
        new()
        {
            StudentId = student.Id,
            StudentCode = student.Code,
            Month = month,
            AbsenceType = type,
            Hours = hours,
            SchoolYear = Year,
            CycleCode = student.CycleCode,
        };

    private static DbContextOptions<Pencil2DbContext> Options(
        string dbPath, DbCommandInterceptor? interceptor = null)
    {
        DbContextOptionsBuilder<Pencil2DbContext> builder =
            new DbContextOptionsBuilder<Pencil2DbContext>()
                .UseSqlite(SqliteConnectionFactory.BuildConnectionString(dbPath));
        if (interceptor is not null)
        {
            builder.AddInterceptors(interceptor);
        }

        return builder.Options;
    }

    private static void DeleteDatabase(string dbPath)
    {
        TestDb.ClearPool(dbPath);
        foreach (string suffix in new[] { string.Empty, "-wal", "-shm", "-journal" })
        {
            string path = dbPath + suffix;
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    private sealed class TestFactory(DbContextOptions<Pencil2DbContext> options)
        : IDbContextFactory<Pencil2DbContext>
    {
        public Pencil2DbContext CreateDbContext() => new(options);
    }

    private sealed class SourceReadCounter : DbCommandInterceptor
    {
        public List<(string Source, bool InTransaction)> Reads { get; } = [];

        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result)
        {
            Record(command);
            return base.ReaderExecuting(command, eventData, result);
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Record(command);
            return base.ReaderExecutingAsync(
                command, eventData, result, cancellationToken);
        }

        private void Record(DbCommand command)
        {
            if (!command.CommandText.TrimStart()
                .StartsWith("SELECT", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            string? source = command.CommandText.Contains(
                "\"absences\"", StringComparison.OrdinalIgnoreCase)
                ? "absences"
                : command.CommandText.Contains(
                    "\"students\"", StringComparison.OrdinalIgnoreCase)
                    ? "students"
                    : null;
            if (source is not null)
            {
                Reads.Add((source, command.Transaction is not null));
            }
        }
    }
}
