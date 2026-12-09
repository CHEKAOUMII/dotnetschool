using System.Reflection;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.Levels;
using Pencil2.Domain.Grading;
using Xunit;

namespace Pencil2.Application.Tests.ImportCenter;

public sealed class MassarStudentCycleClassifierTests
{
    private static readonly Type ClassifierType =
        typeof(ImportRow).Assembly.GetType(
            "Pencil2.Application.ImportCenter.MassarStudentCycleClassifier",
            throwOnError: true)!;

    [Fact]
    public void ExposesTheInternalClassifierContract()
    {
        MethodInfo? method = ClassifierType.GetMethod(
            "Classify",
            BindingFlags.Public | BindingFlags.Static);

        Assert.True(ClassifierType.IsNotPublic);
        Assert.True(ClassifierType.IsAbstract && ClassifierType.IsSealed);
        Assert.NotNull(method);
        Assert.Equal(typeof(ValueTuple<string, bool>), method.ReturnType);
        Assert.Single(method.GetParameters());
        Assert.Equal(typeof(ImportRow), method.GetParameters()[0].ParameterType);
    }

    [Theory]
    [InlineData("1AP-1", CycleCodes.Primary)]
    [InlineData("6AP_2", CycleCodes.Primary)]
    [InlineData("1APIC-1", CycleCodes.Collegial)]
    [InlineData("3 APIC 2", CycleCodes.Collegial)]
    [InlineData("٢AC-4", CycleCodes.Collegial)]
    [InlineData("1ACSM-1", CycleCodes.Collegial)]
    [InlineData("2ASCG-3", CycleCodes.Collegial)]
    [InlineData("TC-1", CycleCodes.Qualifiant)]
    [InlineData("TCSF-2", CycleCodes.Qualifiant)]
    [InlineData("TCLSH-4", CycleCodes.Qualifiant)]
    [InlineData("TCTF-1", CycleCodes.Qualifiant)]
    [InlineData("1BACSM-2", CycleCodes.Qualifiant)]
    [InlineData("2BAC-PC-1", CycleCodes.Qualifiant)]
    [InlineData("3BAC-1", CycleCodes.Qualifiant)]
    [InlineData("BAC", CycleCodes.Qualifiant)]
    public void ClassifiesAnchoredLatinSourceCodes(string section, string expected)
    {
        var result = Classify(("section", section));

        Assert.Equal(expected, result.CycleCode);
        Assert.False(result.IsConflicting);
    }

    [Theory]
    [InlineData("101", CycleCodes.Primary)]
    [InlineData("2A1", CycleCodes.Collegial)]
    [InlineData("2A31101110", CycleCodes.Collegial)]
    [InlineData("3A3", CycleCodes.Qualifiant)]
    [InlineData("3A10000000", CycleCodes.Qualifiant)]
    public void ClassifiesMassarLevelCodesFromExistingDomainEvidence(string level, string expected)
    {
        var result = Classify(("level", level));

        Assert.Equal(expected, result.CycleCode);
        Assert.False(result.IsConflicting);
    }

    [Theory]
    [InlineData("الأولى ابتدائي", CycleCodes.Primary)]
    [InlineData("السنة السادسة إبتدائي", CycleCodes.Primary)]
    [InlineData("1°Année primaire", CycleCodes.Primary)]
    [InlineData("الأولى إعدادي مسار دولي", CycleCodes.Collegial)]
    [InlineData("الثانية ثانوي إعدادي", CycleCodes.Collegial)]
    [InlineData("3°Année collégial", CycleCodes.Collegial)]
    [InlineData("الجذع المشترك التكنولوجي", CycleCodes.Qualifiant)]
    [InlineData("الأولى باكالوريا", CycleCodes.Qualifiant)]
    [InlineData("السنة الثانية باك", CycleCodes.Qualifiant)]
    [InlineData("Tronc commun Qualifiant", CycleCodes.Qualifiant)]
    [InlineData("2°Année bac", CycleCodes.Qualifiant)]
    public void ClassifiesRealArabicAndFrenchLevelEvidence(string level, string expected)
    {
        var result = Classify(("level", level));

        Assert.Equal(expected, result.CycleCode);
        Assert.False(result.IsConflicting);
    }

    [Theory]
    [InlineData("not-mapped", "2AC-2", CycleCodes.Collegial)]
    [InlineData("TCSF-1", "not-mapped", CycleCodes.Qualifiant)]
    public void UsesEitherRecognizedSourceField(
        string section,
        string level,
        string expected)
    {
        var result = Classify(("section", section), ("level", level));

        Assert.Equal(expected, result.CycleCode);
        Assert.False(result.IsConflicting);
    }

    [Theory]
    [InlineData("1AP-1", "الثالثة إعدادي")]
    [InlineData("2BACSM-1", "1AC-2")]
    [InlineData("1APIC-1", "2°Année bac")]
    public void ReportsConflictingSectionAndLevelEvidence(
        string section,
        string level)
    {
        var result = Classify(("section", section), ("level", level));

        Assert.Null(result.CycleCode);
        Assert.True(result.IsConflicting);
    }

    [Theory]
    [InlineData("section", "1AP / 2BAC")]
    [InlineData("level", "الأولى ابتدائي والثانية باكالوريا")]
    [InlineData("level", "1°Année primaire et 3°Année collégial")]
    public void ReportsMultipleCyclesWithinOneSourceSignal(string key, string value)
    {
        var result = Classify((key, value));

        Assert.Null(result.CycleCode);
        Assert.True(result.IsConflicting);
    }

    [Theory]
    [InlineData("1AP-1", "6AP", CycleCodes.Primary)]
    [InlineData("1AC-1", "3APIC", CycleCodes.Collegial)]
    [InlineData("TC-1", "2BACSM-3", CycleCodes.Qualifiant)]
    public void IgnoresSameCycleLevelDifferences(
        string section,
        string level,
        string expected)
    {
        var result = Classify(("section", section), ("level", level));

        Assert.Equal(expected, result.CycleCode);
        Assert.False(result.IsConflicting);
    }

    [Fact]
    public void IgnoresSheetNameFallbackSignalsIndependently()
    {
        var sectionFallback = Classify(
            ("section", "1APIC-1"),
            ("__section_from_sheet_name", "true"));
        var levelFallback = Classify(
            ("level", "2BAC-1"),
            ("__LEVEL_FROM_SHEET_NAME", "TRUE"));
        var survivingLevel = Classify(
            ("section", "1AP-1"),
            ("level", "2BAC-1"),
            ("__section_from_sheet_name", "true"));
        var bothFallbacks = Classify(
            ("section", "1AP-1"),
            ("level", "2BAC-1"),
            ("__section_from_sheet_name", "true"),
            ("__level_from_sheet_name", "true"));

        Assert.Equal((null, false), sectionFallback);
        Assert.Equal((null, false), levelFallback);
        Assert.Equal((CycleCodes.Qualifiant, false), survivingLevel);
        Assert.Equal((null, false), bothFallbacks);
    }

    [Fact]
    public void UsesFallbacksFromAllowedSourceSectionsWhenNotMarkedAsSheetNames()
    {
        var sectionFallback = Classify(("section", "3APIC-7"));
        var levelFallback = Classify(("level", "Tronc commun Qualifiant"));
        var explicitFalse = Classify(
            ("section", "1AC-2"),
            ("__section_from_sheet_name", "false"));

        Assert.Equal((CycleCodes.Collegial, false), sectionFallback);
        Assert.Equal((CycleCodes.Qualifiant, false), levelFallback);
        Assert.Equal((CycleCodes.Collegial, false), explicitFalse);
    }

    [Fact]
    public void IgnoresArbitraryFileAndWorksheetTitles()
    {
        var result = Classify(
            ("__file", "2BAC-students.xlsx"),
            ("__sheet", "1APIC"),
            ("worksheet_name", "TCSF roster"),
            ("section", null),
            ("level", ""));

        Assert.Equal((null, false), result);
    }

    [Theory]
    [InlineData("7AP-1", "4APIC-1")]
    [InlineData("1API", "BACKUP")]
    [InlineData("X1AP-1", "TCONNECTION")]
    public void ReturnsUnknownForUnrecognizedSignals(string section, string level)
    {
        var result = Classify(("section", section), ("level", level));

        Assert.Equal((null, false), result);
    }

    [Fact]
    public void EvidenceReportsConflictForDisagreeingSectionAndLevel()
    {
        EducationCycleEvidence evidence = MassarStudentCycleClassifier.ClassifyEvidence(
            "1AC-1", "1BAC-1");

        Assert.True(evidence.IsConflict);
        Assert.Null(evidence.CycleCode);
        Assert.Equal(
            new[] { CycleCodes.Collegial, CycleCodes.Qualifiant },
            evidence.CandidateCycles.Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("3APIC-7", null, CycleCodes.Collegial)]
    [InlineData(null, "3A", CycleCodes.Qualifiant)]
    [InlineData(null, "2A", CycleCodes.Collegial)]
    [InlineData(null, "2A31101110", CycleCodes.Collegial)]
    public void EvidenceKeeps3ApicCollegialAndReadsWholeCycleAliases(
        string? section, string? level, string expected)
    {
        EducationCycleEvidence evidence =
            MassarStudentCycleClassifier.ClassifyEvidence(section, level);

        Assert.True(evidence.IsKnown);
        Assert.Equal(expected, evidence.CycleCode);
    }

    [Fact]
    public void EvidenceIsUnknownWhenNoSignalIsRecognized()
    {
        EducationCycleEvidence evidence =
            MassarStudentCycleClassifier.ClassifyEvidence("unmapped section", "unmapped level");

        Assert.True(evidence.IsUnknown);
        Assert.Null(evidence.CycleCode);
        Assert.Empty(evidence.CandidateCycles);
    }

    private static (string? CycleCode, bool IsConflicting) Classify(
        params (string Key, string? Value)[] values)
    {
        var dictionary = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach ((string key, string? value) in values)
        {
            dictionary[key] = value;
        }

        MethodInfo method = ClassifierType.GetMethod(
            "Classify",
            BindingFlags.Public | BindingFlags.Static)!;
        object result = method.Invoke(
            null,
            new object?[] { new ImportRow(1, dictionary) })!;
        var tuple = (ValueTuple<string?, bool>)result;
        return (tuple.Item1, tuple.Item2);
    }
}
