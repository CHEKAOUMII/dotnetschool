using Pencil2.Domain.Students;
using Xunit;

namespace Pencil2.Domain.Tests.Students;

public sealed class EducationLevelStageResolverTests
{
    [Fact]
    public void LongImportedLabelPreservesItsRecognizedPrefix()
    {
        string label = "2AC " + new string('س', 100_000);
        Assert.Equal("2AC", EducationLevelStageResolver.Canonicalize(label));
    }

    [Theory]
    [InlineData("primaire", "1", "1AP")]
    [InlineData("primaire", "6AP", "6AP")]
    [InlineData("collegial", "1APIC-2", "1AC")]
    [InlineData("collegial", "2AC_3", "2AC")]
    [InlineData("qualifiant", "TCSF", "TC")]
    [InlineData("qualifiant", "1BACSEF", "1BAC")]
    [InlineData("qualifiant", "الثانية بكالوريا علوم الحياة والأرض", "2BAC")]
    [InlineData("qualifiant", "الأولى باكوريا آداب", "1BAC")]
    public void ResolveNormalizesStoredAndSectionRepresentations(
        string cycle, string level, string expected) =>
        Assert.Equal(expected, EducationLevelStageResolver.Resolve(cycle, null, level, level));

    [Theory]
    [InlineData("الأولى ابتدائي", "1AP")]
    [InlineData("الثانية ابتدائي", "2AP")]
    [InlineData("الثالثة ابتدائي", "3AP")]
    [InlineData("الرابعة ابتدائي", "4AP")]
    [InlineData("الخامسة ابتدائي", "5AP")]
    [InlineData("السادسة ابتدائي", "6AP")]
    [InlineData("الأولى ابتداي", "1AP")]
    [InlineData("الثاني ابتدائي", "2AP")]
    public void StandardArabicPrimaryNamesResolveWithoutAUsableSection(
        string level, string expected) =>
        Assert.Equal(
            expected,
            EducationLevelStageResolver.Resolve("primary", null, level, null));

    [Fact]
    public void DerivedSectionLevelHasPriority()
    {
        Assert.Equal("2BAC", EducationLevelStageResolver.Resolve(
            "qualifiant", "2BACSPF", "1BAC", "1BACSEF"));
    }

    [Theory]
    [InlineData("unknown")]
    [InlineData("")]
    [InlineData("BAC42")]
    public void ResolveFailsClosed(string value) =>
        Assert.Null(EducationLevelStageResolver.Resolve(null, null, value, value));

    [Fact]
    public void AllKnownQualifiantCatalogPrefixesCollapseToCanonicalYears()
    {
        string[] codes =
        [
            "TCSF", "TCSA", "TCS", "TCLSH", "TCL", "TCTF",
            "1BACSMF", "1BACSMA", "1BACSM", "1BACSEF", "1BACSEA", "1BACSE", "1BACSH",
            "1BACL", "1BACSEG", "1BACECO", "1BACGE", "2BACSMA", "2BACSMB", "2BACSM",
            "2BACSVTF", "2BACSVT", "2BACPCF", "2BACPC", "2BACSPF", "2BACSP", "2BACSHF",
            "2BACSH", "2BACL", "2BACLETF", "2BACLET", "2BACSECF", "2BACSEC", "2BACSE",
            "2BACECO", "2BACSGCF", "2BACSGC", "2BACGC", "2BACSA", "2BACOAF", "2BACAO",
        ];

        foreach (string code in codes)
        {
            Assert.NotNull(EducationLevelStageResolver.Resolve("qualifiant", null, code, code));
        }
    }
}
