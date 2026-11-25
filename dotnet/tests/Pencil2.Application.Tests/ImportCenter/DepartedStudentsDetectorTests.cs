using Pencil2.Application.ImportCenter;
using Pencil2.Domain.Students;
using Xunit;

namespace Pencil2.Application.Tests.ImportCenter;

public sealed class DepartedStudentsDetectorTests
{
    private static ImportRow Row(int n, string? code, string? section) =>
        new(n, new Dictionary<string, string?> { ["code"] = code, ["section"] = section });

    private static Student Active(int id, string code, string? section) =>
        new() { Id = id, Code = code, FullName = code, Section = section };

    [Fact]
    public void ReportsActiveStudentMissingFromFileWithinCoveredSection()
    {
        var file = new[] { Row(1, "G100000001", "1AC-1") };
        var db = new[] { Active(1, "G100000001", "1AC-1"), Active(2, "G100000002", "1AC-1") };

        var departed = DepartedStudentsDetector.Find(file, db);

        Assert.Equal("G100000002", Assert.Single(departed).Code);
    }

    [Fact]
    public void IgnoresSectionsNotCoveredByFile()
    {
        // A per-class file must not flag the rest of the school.
        var file = new[] { Row(1, "G100000001", "1AC-1") };
        var db = new[] { Active(1, "G100000001", "1AC-1"), Active(2, "G200000002", "2AC-3") };

        Assert.Empty(DepartedStudentsDetector.Find(file, db));
    }

    [Fact]
    public void StudentWhoseFileRowWasRejectedIsNotDeparted()
    {
        // Codes of every file row count, even rows the validator later rejects.
        var file = new[] { Row(1, "G100000001", "1AC-1"), Row(2, "G100000002", "1AC-1") };
        var db = new[] { Active(2, "G100000002", "1AC-1") };

        Assert.Empty(DepartedStudentsDetector.Find(file, db));
    }

    [Fact]
    public void StudentMovedToAnotherSectionIsNotDeparted()
    {
        var file = new[] { Row(1, "G100000001", "1AC-2"), Row(2, "G100000003", "1AC-1") };
        var db = new[] { Active(1, "G100000001", "1AC-1") };

        Assert.Empty(DepartedStudentsDetector.Find(file, db));
    }

    [Fact]
    public void EmptyFileCodesReportNobody()
    {
        var db = new[] { Active(1, "G100000001", "1AC-1") };

        Assert.Empty(DepartedStudentsDetector.Find(new[] { Row(1, null, "1AC-1") }, db));
    }

    [Fact]
    public void FindFromTypedCoverageMatchesRowBasedDetectionIncludingRejectedRows()
    {
        var file = new[]
        {
            Row(1, " g100000001 ", "1AC-1"),
            Row(2, "g100000002", " 1AC-1 "), // A rejected row's code still protects the active student.
            Row(3, "G100000001", "1AC-1"),
        };
        var db = new[]
        {
            Active(1, "G100000001", "1AC-1"),
            Active(2, "G100000002", "1AC-1"),
            Active(3, "G100000003", "1AC-1"),
            Active(4, "G200000004", "2AC-1"),
        };

        StudentRosterCoverage coverage = DepartedStudentsDetector.ExtractCoverage(file);

        Assert.Equal(2, coverage.FileCodes.Count);
        Assert.Contains("G100000001", coverage.FileCodes);
        Assert.Contains("G100000002", coverage.FileCodes);
        Assert.Equal(["1ac1"], coverage.CoveredSections);

        IReadOnlyList<Student> rowBased = DepartedStudentsDetector.Find(file, db);
        IReadOnlyList<Student> typed = DepartedStudentsDetector.Find(coverage, db);

        Assert.Equal(
            rowBased.Select(student => student.Code),
            typed.Select(student => student.Code));
        Assert.Equal("G100000003", Assert.Single(typed).Code);
    }
}
