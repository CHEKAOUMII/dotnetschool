using Pencil2.Application.Students;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Students;
using Xunit;

namespace Pencil2.Application.Tests.Students;

public sealed class StudentDashboardSummaryBuilderTests
{
    [Fact]
    public void SummaryCountsOnlyActiveEnrollmentAndKnownGenders()
    {
        var today = new DateOnly(2026, 3, 1);
        Student[] rows =
        [
            Student("A", StudentStatus.Active, "1AC-1", "1AC", "ذكر", new DateOnly(2012, 1, 1)),
            Student("B", StudentStatus.Active, "1ac-1", "1AC", "أنثى", new DateOnly(2013, 6, 1)),
            Student("C", StudentStatus.TransferredIn, "1AC-1", "1AC", "ذكر", null),
            Student("D", StudentStatus.Inactive, "1AC-2", "1AC", "other", null),
            Student("E", StudentStatus.Dropout, "1AC-2", "1AC", null, null),
            Student("F", StudentStatus.NotEnrolled, null, "1AC", null, null),
            Student("G", StudentStatus.Active, "  ", "", "ذكر", null),
        ];

        StudentDashboardSummary summary = StudentDashboardSummaryBuilder.Build(
            CycleCodes.Collegial,
            "2025/2026",
            rows,
            new MovementStats(Arrival: 2, Departure: 1, Internal: 0, Dropout: 0),
            today);

        Assert.Equal(7, summary.Total);
        Assert.Equal(3, summary.Active);
        Assert.Equal(2, summary.Sections);
        Assert.Equal(1, summary.Levels);
        Assert.Equal(4, summary.AveragePerSection);
        Assert.Equal(1, summary.NotEnrolled);
        Assert.Equal(1, summary.Dropouts);
        Assert.Equal(3, summary.Males);
        Assert.Equal(1, summary.Females);
        Assert.Equal(2, summary.Arrivals);
        Assert.Equal(1, summary.Departures);
        Assert.Equal("الأولى ثانوي إعدادي", Assert.Single(summary.LevelBreakdowns).Name);
        Assert.Equal(2, Assert.Single(summary.LevelBreakdowns).Classes);
        Assert.Contains(summary.Ages, age => age.Age == 14 && age.Males == 1 && age.Females == 0);
        Assert.Contains(summary.Ages, age => age.Age == 12 && age.Males == 0 && age.Females == 1);
        Assert.Equal(["Success", "Success", "Danger"], summary.Milestones.Select(milestone => milestone.Kind).ToArray());
    }

    private static Student Student(
        string code,
        StudentStatus status,
        string? section,
        string level,
        string? gender,
        DateOnly? birthDate) => new()
    {
        Code = code,
        FullName = code,
        Section = section,
        Level = level,
        Gender = gender,
        BirthDate = birthDate,
        Status = status,
        SchoolYear = "2025/2026",
        CycleCode = CycleCodes.Collegial,
    };
}
