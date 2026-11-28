using Pencil2.Application.ImportCenter;
using Pencil2.Application.Levels;
using Pencil2.Application.Students;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Students;
using Xunit;

namespace Pencil2.Application.Tests.Students;

public sealed class EducationLevelStageResolverCatalogContractTests
{
    private static readonly (string Code, string Stage)[] ExpectedQualifiantStages =
    [
        ("TCSF", "TC"),
        ("TCSA", "TC"),
        ("TCS", "TC"),
        ("TCLSH", "TC"),
        ("TCL", "TC"),
        ("TCTF", "TC"),
        ("1BACSMF", "1BAC"),
        ("1BACSMA", "1BAC"),
        ("1BACSM", "1BAC"),
        ("1BACSEF", "1BAC"),
        ("1BACSEA", "1BAC"),
        ("1BACSE", "1BAC"),
        ("1BACSH", "1BAC"),
        ("1BACL", "1BAC"),
        ("1BACSEG", "1BAC"),
        ("1BACECO", "1BAC"),
        ("1BACGE", "1BAC"),
        ("2BACSMA", "2BAC"),
        ("2BACSMB", "2BAC"),
        ("2BACSM", "2BAC"),
        ("2BACSVTF", "2BAC"),
        ("2BACSVT", "2BAC"),
        ("2BACPCF", "2BAC"),
        ("2BACPC", "2BAC"),
        ("2BACSPF", "2BAC"),
        ("2BACSP", "2BAC"),
        ("2BACSHF", "2BAC"),
        ("2BACSH", "2BAC"),
        ("2BACL", "2BAC"),
        ("2BACLETF", "2BAC"),
        ("2BACLET", "2BAC"),
        ("2BACSECF", "2BAC"),
        ("2BACSEC", "2BAC"),
        ("2BACSE", "2BAC"),
        ("2BACECO", "2BAC"),
        ("2BACSGCF", "2BAC"),
        ("2BACSGC", "2BAC"),
        ("2BACGC", "2BAC"),
        ("2BACSA", "2BAC"),
        ("2BACOAF", "2BAC"),
        ("2BACAO", "2BAC"),
    ];

    public static TheoryData<string, string> QualifiantCatalogCases
    {
        get
        {
            var cases = new TheoryData<string, string>();
            foreach ((string code, string stage) in ExpectedQualifiantStages)
            {
                cases.Add(code, stage);
            }

            return cases;
        }
    }

    public static TheoryData<string, string> ArabicMassarLevelCases => new()
    {
        { "الجذع المشترك العلمي خيار فرنسية", "TC" },
        { "الجذع المشترك للآداب والعلوم الإنسانية", "TC" },
        { "الأولى باكالوريا علوم تجريبية", "1BAC" },
        { "الأولى بكالوريا علوم رياضية", "1BAC" },
        { "الأولى باك آداب وعلوم إنسانية", "1BAC" },
        { "الثانية باكالوريا علوم فيزيائية", "2BAC" },
        { "الثانية بكالوريا علوم التدبير المحاسباتي", "2BAC" },
        { "الثانية باك علوم شرعية", "2BAC" },
    };

    public static TheoryData<string, string, string> ArabicDigitCases => new()
    {
        { "١AP", CycleCodes.Primary, "1AP" },
        { "٢AC", CycleCodes.Collegial, "2AC" },
        { "٣APIC", CycleCodes.Collegial, "3AC" },
        { "١BAC", CycleCodes.Qualifiant, "1BAC" },
        { "٢BACSPF", CycleCodes.Qualifiant, "2BAC" },
        { "٣", CycleCodes.Primary, "3AP" },
        { "٣", CycleCodes.Collegial, "3AC" },
    };

    [Fact]
    public void CatalogContainsExactlyTheSupportedQualifiantCodes()
    {
        HashSet<string> expectedCodes = ExpectedQualifiantStages
            .Select(level => level.Code)
            .ToHashSet(StringComparer.Ordinal);
        HashSet<string> catalogCodes = QualifiantLevels.Levels
            .Select(level => level.Code)
            .ToHashSet(StringComparer.Ordinal);

        Assert.Equal(41, QualifiantLevels.Levels.Count);
        Assert.Equal(41, expectedCodes.Count);
        Assert.Equal(41, catalogCodes.Count);
        Assert.True(expectedCodes.SetEquals(catalogCodes));
    }

    [Theory]
    [MemberData(nameof(QualifiantCatalogCases))]
    public void QualifiantCatalogAndMassarOutputsResolveToTheExpectedStage(
        string code,
        string expectedStage)
    {
        var catalogLevel = Assert.Single(
            QualifiantLevels.Levels,
            level => string.Equals(level.Code, code, StringComparison.Ordinal));
        var sectionMatch = QualifiantLevels.MatchLevelFromSection($"{catalogLevel.Code}-12");
        string massarCodeName = MassarTemplateMatcher.NormalizeLevel(catalogLevel.Code);
        string massarCatalogName = MassarTemplateMatcher.NormalizeLevel(catalogLevel.Name);

        Assert.Equal(catalogLevel.Code.ToLowerInvariant(), sectionMatch.Code);
        Assert.NotEmpty(massarCodeName);
        Assert.NotEmpty(massarCatalogName);
        Assert.Equal(expectedStage, Resolve(CycleCodes.Qualifiant, catalogLevel.Code));
        Assert.Equal(expectedStage, Resolve(CycleCodes.Qualifiant, sectionMatch.Code));
        Assert.Equal(expectedStage, Resolve(CycleCodes.Qualifiant, massarCodeName));
        Assert.Equal(expectedStage, Resolve(CycleCodes.Qualifiant, massarCatalogName));
        Assert.Equal(
            expectedStage,
            Resolve(CycleCodes.Qualifiant, section: $"{catalogLevel.Code}-12"));
    }

    [Theory]
    [MemberData(nameof(ArabicMassarLevelCases))]
    public void ArabicMassarNamesIncludingBothBacSpellingsResolve(
        string arabicName,
        string expectedStage)
    {
        string massarOutput = MassarTemplateMatcher.NormalizeLevel(arabicName);

        Assert.Equal(expectedStage, Resolve(CycleCodes.Qualifiant, arabicName));
        Assert.Equal(expectedStage, Resolve(CycleCodes.Qualifiant, massarOutput));
    }

    [Theory]
    [MemberData(nameof(ArabicDigitCases))]
    public void ArabicDigitsAreNormalizedBeforeResolving(
        string value,
        string cycleCode,
        string expectedStage)
    {
        Assert.Equal(expectedStage, Resolve(cycleCode, value));
    }

    [Fact]
    public void CollegialInternationalCodesDoNotCollapseToPrimary()
    {
        Assert.Equal("1AC", Resolve(CycleCodes.Collegial, "1APIC"));
        Assert.Equal("2AC", Resolve(CycleCodes.Collegial, "2APIC"));
        Assert.Equal("3AC", Resolve(CycleCodes.Collegial, "3APIC"));
        Assert.Equal(
            "1AC",
            Resolve(
                CycleCodes.Collegial,
                MassarTemplateMatcher.NormalizeLevel("1APIC")));
        Assert.Equal("1AP", Resolve(CycleCodes.Primary, "1AP"));
    }

    [Fact]
    public void SectionDerivedLevelWinsThenStoredLevelThenSectionInference()
    {
        IReadOnlyDictionary<string, string> providerOutput =
            StudentListFiltering.SectionLevelMapFromSections(
            [
                ("2BACSPF-4", "1BAC"),
            ]);

        Assert.Equal(
            "1BAC",
            Resolve(
                CycleCodes.Qualifiant,
                storedLevel: "TC",
                section: "2BACSPF-4",
                sectionsDerived: providerOutput));
        Assert.Equal(
            "TC",
            Resolve(
                CycleCodes.Qualifiant,
                storedLevel: "TC",
                section: "2BACSPF-4"));
        Assert.Equal(
            "2BAC",
            Resolve(
                CycleCodes.Qualifiant,
                storedLevel: null,
                section: "2BACSPF-4"));
    }

    [Theory]
    [InlineData("1", "primary", "1AP")]
    [InlineData("2", "primary", "2AP")]
    [InlineData("3", "secondary_collegial", "3AC")]
    [InlineData("١", "primary", "1AP")]
    [InlineData("٢", "secondary_collegial", "2AC")]
    public void BareGradesUseTheCycleContext(
        string storedLevel,
        string cycleCode,
        string expectedStage)
    {
        Assert.Equal(expectedStage, Resolve(cycleCode, storedLevel));
    }

    [Fact]
    public void QualifiantStreamChangesCollapseToTheSameCanonicalStage()
    {
        string?[] stages =
        [
            Resolve(CycleCodes.Qualifiant, "1BACSMF"),
            Resolve(CycleCodes.Qualifiant, "1BACSEF"),
            Resolve(CycleCodes.Qualifiant, "1BACSEG"),
        ];

        Assert.Single(stages.Distinct(StringComparer.Ordinal));
        Assert.All(stages, stage => Assert.Equal("1BAC", stage));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("7")]
    [InlineData("11AP")]
    [InlineData("other")]
    [InlineData("unknown-level")]
    [InlineData("مستوى غير معروف")]
    public void UnknownStoredLevelsFailClosed(string? storedLevel)
    {
        Assert.Null(Resolve(CycleCodes.Qualifiant, storedLevel));
    }

    [Fact]
    public void UnknownSectionsAndUnscopedBareGradesFailClosed()
    {
        var unknownSection = QualifiantLevels.MatchLevelFromSection("UNKNOWN-12");

        Assert.Equal("other", unknownSection.Code);
        Assert.Null(Resolve(CycleCodes.Qualifiant, section: "UNKNOWN-12"));
        Assert.Null(Resolve(CycleCodes.Qualifiant, storedLevel: unknownSection.Code));
        Assert.Null(Resolve(null, storedLevel: "1"));
        Assert.Null(
            Resolve(
                CycleCodes.Collegial,
                sectionsDerived: StudentListFiltering.SectionLevelMapFromSections(
                    [("KNOWN-SECTION", "UNKNOWN-LEVEL")]),
                storedLevel: null,
                section: "KNOWN-SECTION"));
    }

    private static string? Resolve(
        string? cycleCode,
        string? storedLevel = null,
        string? section = null,
        IReadOnlyDictionary<string, string>? sectionsDerived = null) =>
        EducationLevelStageResolver.ResolveFromSections(
            cycleCode, sectionsDerived, section, storedLevel);
}
