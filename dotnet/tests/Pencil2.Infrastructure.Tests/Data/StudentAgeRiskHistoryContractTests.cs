using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Students;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Data;

public sealed class StudentAgeRiskHistoryContractTests
{
    private const string PriorYear = "2025/2026";
    private const string TargetYear = "2026/2027";
    private const string LaterYear = "2027/2028";
    private const string Collegial = CycleCodes.Collegial;
    private const string Qualifiant = CycleCodes.Qualifiant;

    [Fact]
    public async Task ListPriorEnrollmentsByCodesFiltersAndDeduplicatesAcrossBatches()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        string[] historicalCodes = Enumerable.Range(0, 401)
            .Select(index => $"H-{index:D3}")
            .ToArray();

        await using (Pencil2DbContext context = db.Factory.CreateDbContext())
        {
            context.Students.AddRange(historicalCodes.Select((code, index) => StudentRow(
                code,
                PriorYear,
                Collegial,
                level: $"L{index % 4}",
                section: index == 0 ? "HISTORY-1" : null,
                status: StudentStatus.Active)));

            StudentStatus[] nonActiveStatuses =
            [
                StudentStatus.Dropout,
                StudentStatus.Expelled,
                StudentStatus.NotEnrolled,
                StudentStatus.TransferredIn,
                StudentStatus.Inactive,
            ];
            for (int index = 0; index < nonActiveStatuses.Length; index++)
            {
                context.Students.Add(StudentRow(
                    historicalCodes[index],
                    "2024/2025",
                    Collegial,
                    status: nonActiveStatuses[index]));
                context.Students.Add(StudentRow(
                    historicalCodes[index + 5],
                    "2023/2024",
                    Qualifiant,
                    status: StudentStatus.Active));
            }

            context.Students.AddRange(
                StudentRow("OMITTED", PriorYear, Collegial),
                StudentRow(historicalCodes[20], TargetYear, Collegial),
                StudentRow(historicalCodes[20], LaterYear, Collegial));
            await context.SaveChangesAsync();
        }

        var requestCodes = new List<string>(historicalCodes);
        requestCodes.Add(historicalCodes[0]);

        IStudentRepository repository = new EfStudentRepository(db.Factory);
        IReadOnlyList<StudentHistoricalEnrollment> result =
            await repository.ListPriorEnrollmentsByCodesAsync(requestCodes, TargetYear, Collegial);

        Assert.Equal(historicalCodes.Length, result.Count);
        Assert.All(result, row => Assert.Equal(StudentStatus.Active, row.Status));
        Assert.Equal(
            historicalCodes.Order(StringComparer.Ordinal).ToArray(),
            result.Select(row => row.Code).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray());

        Dictionary<string, StudentHistoricalEnrollment> byCode =
            result.ToDictionary(row => row.Code, StringComparer.Ordinal);
        Assert.Null(byCode[historicalCodes[1]].Section);
        Assert.Equal("HISTORY-1", byCode[historicalCodes[0]].Section);
        for (int index = 0; index < historicalCodes.Length; index++)
        {
            StudentHistoricalEnrollment row = byCode[historicalCodes[index]];
            Assert.Equal(PriorYear, row.SchoolYear);
            Assert.Equal($"L{index % 4}", row.Level);
        }
    }

    [Fact]
    public async Task ListPriorEnrollmentsByCodesReturnsEmptyForEmptyRequest()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        IStudentRepository repository = new EfStudentRepository(db.Factory);

        IReadOnlyList<StudentHistoricalEnrollment> result =
            await repository.ListPriorEnrollmentsByCodesAsync([], TargetYear, Collegial);

        Assert.Empty(result);
    }

    private static Student StudentRow(
        string code,
        string schoolYear,
        string cycleCode,
        string level = "L1",
        string? section = null,
        StudentStatus status = StudentStatus.Active) =>
        new()
        {
            Code = code,
            FullName = "Eleve " + code,
            SchoolYear = schoolYear,
            CycleCode = cycleCode,
            Level = level,
            SchoolName = "Test School",
            Section = section,
            Status = status,
        };

    private sealed class TestDatabase : IAsyncDisposable
    {
        private TestDatabase(Pencil2DbContextFactory factory, string directory)
        {
            Factory = factory;
            DirectoryPath = directory;
        }

        public Pencil2DbContextFactory Factory { get; }

        private string DirectoryPath { get; }

        public static async Task<TestDatabase> CreateAsync()
        {
            string directory = Path.Combine(
                Path.GetTempPath(),
                "pencil2-student-age-history-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);

            var factory = new Pencil2DbContextFactory(
                Path.Combine(directory, "history.db"),
                () => null,
                false);
            await using (Pencil2DbContext context = factory.CreateDbContext())
            {
                await context.Database.MigrateAsync();
                context.Cycles.AddRange(
                    new Cycle { Code = Collegial, LabelAr = "Collegial" },
                    new Cycle { Code = Qualifiant, LabelAr = "Qualifiant" });
                context.EducationLevels.Add(
                    new EducationLevel
                    {
                        LevelCode = "HISTORY-LEVEL",
                        CycleCode = Collegial,
                        LabelAr = "History",
                    });
                context.Sections.Add(
                    new Section
                    {
                        SectionCode = "HISTORY-1",
                        RawName = "HISTORY-1",
                        NormalizedName = "history-1",
                        CycleCode = Collegial,
                        LevelCode = "HISTORY-LEVEL",
                        SchoolYear = PriorYear,
                    });
                await context.SaveChangesAsync();
            }

            return new TestDatabase(factory, directory);
        }

        public ValueTask DisposeAsync()
        {
            TestDb.ClearPoolsIn(DirectoryPath);
            try
            {
                Directory.Delete(DirectoryPath, true);
            }
            catch (IOException)
            {
            }

            return ValueTask.CompletedTask;
        }
    }
}
