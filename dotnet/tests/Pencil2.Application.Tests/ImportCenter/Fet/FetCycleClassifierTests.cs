using Pencil2.Application.ImportCenter.Fet;
using Pencil2.Domain.Grading;
using Xunit;

namespace Pencil2.Application.Tests.ImportCenter.Fet;

public sealed class FetCycleClassifierTests
{
    [Theory]
    [InlineData("2A31101110", "TC-1", CycleCodes.Qualifiant)]
    [InlineData("٣A31101110", "1AC-1", CycleCodes.Collegial)]
    public void MassarYearConflictsWithACredibleContradictoryGroup(
        string yearName, string groupName, string conflictingCycle)
    {
        FetCycleClassification classification = FetCycleClassifier.ClassifyDetailed(yearName, groupName);

        Assert.Equal(FetCycleClassificationStatus.Conflict, classification.Status);
        Assert.Null(classification.CycleCode);
        Assert.Null(FetCycleClassifier.Classify(yearName, groupName));
        Assert.Contains(conflictingCycle, classification.SignalCycles!);
    }

    [Theory]
    [InlineData("2A31101110", "XYZ-9", CycleCodes.Collegial)]
    [InlineData("3A41101110", "XYZ-9", CycleCodes.Qualifiant)]
    [InlineData("2A31101110", "2A31101110-1", CycleCodes.Collegial)]
    [InlineData("2A31101110:G1", "XYZ-9", CycleCodes.Collegial)]
    [InlineData("3A41101110", "3A41101110-1", CycleCodes.Qualifiant)]
    public void ValidMassarYearWithUnrecognizedGroupStillInheritsTheYear(
        string yearName, string groupName, string expected) =>
        Assert.Equal(
            expected,
            FetCycleClassifier.ClassifyDetailed(yearName, groupName).CycleCode);

    [Fact]
    public void GroupLookingLikeAMassarPrefixIsNotTreatedAsAYearCode()
    {
        Assert.Equal(
            CycleCodes.Collegial,
            FetCycleClassifier.Classify("3APIC", "1APIC-1"));
        Assert.Equal(
            CycleCodes.Collegial,
            FetCycleClassifier.ClassifyDetailed("3APIC", "3APIC-1").CycleCode);
        Assert.Equal(
            CycleCodes.Collegial,
            FetCycleClassifier.Classify(null, "3APIC-1"));
    }

    [Fact]
    public void MassarQualifiantYearConflictsWithCollegialApicGroup()
    {
        FetCycleClassification classification =
            FetCycleClassifier.ClassifyDetailed("3A41101110", "3APIC-1");

        Assert.Equal(FetCycleClassificationStatus.Conflict, classification.Status);
        Assert.Contains(CycleCodes.Qualifiant, classification.SignalCycles!);
        Assert.Contains(CycleCodes.Collegial, classification.SignalCycles!);
    }

    [Theory]
    [InlineData("1AP-1", CycleCodes.Primary)]
    [InlineData("1APIC-1", CycleCodes.Collegial)]
    [InlineData("الثالثة إعدادي", CycleCodes.Collegial)]
    public void DistinguishesPrimaryApicAndArabicGroupLabels(string groupName, string expected) =>
        Assert.Equal(expected, FetCycleClassifier.Classify(null, groupName));

    [Theory]
    [InlineData("TC-1:G1", CycleCodes.Qualifiant)]
    [InlineData("TCSF-1:G1", CycleCodes.Qualifiant)]
    [InlineData("1BACSM-2", CycleCodes.Qualifiant)]
    [InlineData("2BACPC-1", CycleCodes.Qualifiant)]
    [InlineData("1AC-1:G2", CycleCodes.Collegial)]
    [InlineData("2AC-1", CycleCodes.Collegial)]
    [InlineData("3AC-1", CycleCodes.Collegial)]
    [InlineData("1APIC-1:G1", CycleCodes.Collegial)]
    [InlineData("2APIC-2", CycleCodes.Collegial)]
    [InlineData("3APIC-3", CycleCodes.Collegial)]
    [InlineData("1ASCG-1", CycleCodes.Collegial)]
    public void ClassifiesFetGroupPrefixesAndSubgroups(string groupName, string expected) =>
        Assert.Equal(expected, FetCycleClassifier.Classify(null, groupName));

    [Fact]
    public void FallsBackToSharedArabicLevelLabelAndReturnsNullWhenUnknown()
    {
        Assert.Equal(
            CycleCodes.Qualifiant,
            FetCycleClassifier.Classify("الجذع المشترك العلمي", null));
        Assert.Null(FetCycleClassifier.Classify("Unknown year", "Unknown group"));
        Assert.Equal(
            FetCycleClassificationStatus.Unknown,
            FetCycleClassifier.ClassifyDetailed("Unknown year", "Unknown group").Status);
    }
}
