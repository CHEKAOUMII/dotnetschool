using Pencil2.Application.ImportCenter.NotesCc;
using Pencil2.Domain.Grading;
using Xunit;

namespace Pencil2.Application.Tests.ImportCenter.NotesCc;

public sealed class NotesCcCycleSemesterYearTests
{
    [Theory]
    [InlineData("2A31101110", CycleCodes.Collegial, "2A")]
    [InlineData("2a31101110", CycleCodes.Collegial, "2A")]
    [InlineData("3A10000000", CycleCodes.Qualifiant, "3A")]
    [InlineData("1A10000000", null, "1A")]
    [InlineData("", null, "")]
    [InlineData(null, null, "")]
    public void ResolvesOnlyTheTwoSupportedCyclePrefixes(
        string? levelCode,
        string? expectedCycle,
        string expectedPrefix)
    {
        NotesCcCycleResolution result = NotesCcCycle.Resolve(levelCode, "مستوى");

        Assert.Equal(expectedCycle, result.CycleCode);
        Assert.Equal(expectedPrefix, result.Prefix);
        Assert.Equal(expectedCycle is not null, result.IsKnown);
        Assert.Equal(NotesCcCycle.IsKnownPrefix(levelCode), result.IsKnown);
    }

    [Theory]
    [InlineData("2A31101110", "الأولى إعدادي", false, CycleCodes.Collegial)]
    [InlineData("2A31101110", "الثالثة إعدادي", false, CycleCodes.Collegial)]
    [InlineData("2A31101110", "الأولى باكالوريا", true, CycleCodes.Qualifiant)]
    [InlineData("3A10000000", "الجذع المشترك", false, CycleCodes.Qualifiant)]
    [InlineData("3A10000000", "الأولى إعدادي", true, CycleCodes.Collegial)]
    [InlineData("2A31101110", "المستوى الأول ابتدائي", true, CycleCodes.Primary)]
    [InlineData("2A31101110", "مستوى غير معروف", false, null)]
    public void CrossChecksTheD9LevelLabel(
        string levelCode,
        string levelLabel,
        bool expectedMismatch,
        string? expectedLabelCycle)
    {
        NotesCcCycleResolution result = NotesCcCycle.Resolve(levelCode, levelLabel);

        Assert.Equal(expectedMismatch, result.LabelMismatch);
        Assert.Equal(expectedLabelCycle, result.LabelCycleCode);
    }

    [Theory]
    [InlineData("الدورة الأولى", "1")]
    [InlineData("الدورة الاولى", "1")]
    [InlineData("الدورة الأولي", "1")]
    [InlineData("الدورة الثانية", "2")]
    [InlineData("الدورة الثانيه", "2")]
    [InlineData("الفصل الأول", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void ResolvesTheSemesterLabel(string? label, string? expected)
    {
        Assert.Equal(expected, NotesCcSemester.Resolve(label));
    }

    [Theory]
    [InlineData("2025/2026", "18", "2025/2026", 2025, 18, true)]
    [InlineData("2026-2027", "19", "2026/2027", 2026, 19, true)]
    [InlineData("2026/2027", "١٩", "2026/2027", 2026, 19, true)]
    [InlineData("2025/2026", "19", "2025/2026", 2025, 19, false)]
    [InlineData("2025/2026", "", "2025/2026", 2025, null, null)]
    [InlineData("سنة غير معروفة", "18", null, null, 18, null)]
    public void ResolvesTheYearAndOnlyWarnsWhenM5Disagrees(
        string? yearLabel,
        string? yearId,
        string? expectedYear,
        int? expectedStartYear,
        int? expectedId,
        bool? expectedMatch)
    {
        NotesCcYearResolution result = NotesCcYear.Resolve(yearLabel, yearId);

        Assert.Equal(expectedYear, result.SchoolYear);
        Assert.Equal(expectedStartYear, result.StartYear);
        Assert.Equal(expectedId, result.YearId);
        Assert.Equal(expectedMatch, result.YearIdMatches);
    }
}
