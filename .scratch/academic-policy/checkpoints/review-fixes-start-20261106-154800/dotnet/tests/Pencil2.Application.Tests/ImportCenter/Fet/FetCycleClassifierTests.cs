using Pencil2.Application.ImportCenter.Fet;
using Pencil2.Domain.Grading;
using Xunit;

namespace Pencil2.Application.Tests.ImportCenter.Fet;

public sealed class FetCycleClassifierTests
{
    [Theory]
    [InlineData("2A31101110", "TC-1", CycleCodes.Collegial)]
    [InlineData("٣A31101110", "1AC-1", CycleCodes.Qualifiant)]
    public void MassarYearCodeTakesPrecedenceOverTheGroup(string yearName, string groupName, string expected) =>
        Assert.Equal(expected, FetCycleClassifier.Classify(yearName, groupName));

    [Fact]
    public void GroupLookingLikeAMassarPrefixIsNotTreatedAsAYearCode() =>
        Assert.Equal(
            CycleCodes.Collegial,
            FetCycleClassifier.Classify("3APIC", "1APIC-1"));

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
    }
}
