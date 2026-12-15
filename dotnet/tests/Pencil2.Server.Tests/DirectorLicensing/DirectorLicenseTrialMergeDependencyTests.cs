using Pencil2.Server.DirectorLicensing;
using Xunit;

namespace Pencil2.Server.Tests.DirectorLicensing;

public sealed class DirectorLicenseTrialMergeDependencyTests
{
    [Theory]
    [InlineData(true, "ContentMismatch")]
    [InlineData(false, "DuplicateBusinessKey")]
    public void ConflictingStudentBlocksRelatedRowsOnly(bool sameId, string reason)
    {
        var student = new TrialDatasetEntryMeta("SchoolWork", "students/1", "trial", 1)
            { Keys = ["student-1", "unique-code"] };
        var destination = student with
        {
            NaturalKey = sameId ? "students/1" : "students/2",
            PayloadHash = "school",
            Keys = [sameId ? "student-1" : "student-2", "unique-code"],
        };
        var file = new TrialDatasetEntryMeta("SchoolWork", "files/1", "file", 1)
            { Keys = ["file-1"], References = ["student-1"] };
        var receipt = new TrialDatasetEntryMeta("SchoolWork", "receipts/1", "receipt", 1)
            { References = ["file-1"] };
        var independent = new TrialDatasetEntryMeta("SchoolWork", "students/3", "new", 1)
            { Keys = ["student-3"] };
        var plan = TrialMergeAnalysis.Analyze(
            new("from", 0, [receipt, file, student, independent]), new("to", 0, [destination]), ["SchoolWork"]).Plan;

        Assert.Equal(independent, Assert.Single(plan.Inserts));
        Assert.Equal(3, plan.Conflicts.Count);
        Assert.Contains(plan.Conflicts, x => x.NaturalKey == student.NaturalKey && x.Kind == reason);
        Assert.Equal(2, plan.Conflicts.Count(x => x.Kind == "ParentConflict"));
    }

    [Fact]
    public void MatchingIntermediateRowDoesNotHideAConflictingAncestor()
    {
        var student = new TrialDatasetEntryMeta("SchoolWork", "students/1", "trial", 1) { Keys = ["student-1"] };
        var file = new TrialDatasetEntryMeta("SchoolWork", "files/1", "same", 1)
            { Keys = ["file-1"], References = ["student-1"] };
        var receipt = new TrialDatasetEntryMeta("SchoolWork", "receipts/1", "new", 1)
            { References = ["file-1"] };
        var plan = TrialMergeAnalysis.Analyze(new("from", 0, [student, file, receipt]),
            new("to", 0, [student with { PayloadHash = "different" }, file]), ["SchoolWork"]).Plan;

        Assert.Empty(plan.Inserts);
        Assert.Equal(file, Assert.Single(plan.AlreadyPresent));
        Assert.Equal(2, plan.Conflicts.Count);
        Assert.Contains(plan.Conflicts, x => x.NaturalKey == receipt.NaturalKey && x.Kind == "ParentConflict");
    }
}
