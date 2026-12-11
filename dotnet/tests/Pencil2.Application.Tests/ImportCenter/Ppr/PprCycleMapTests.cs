using Pencil2.Application.ImportCenter;
using Pencil2.Application.ImportCenter.Ppr;
using Pencil2.Domain.Grading;
using Xunit;

namespace Pencil2.Application.Tests.ImportCenter.Ppr;

public sealed class PprCycleMapTests
{
    [Theory]
    [InlineData("2A", CycleCodes.Collegial)]
    [InlineData("2a", CycleCodes.Collegial)]
    [InlineData("collegial", CycleCodes.Collegial)]
    [InlineData("secondary_collegial", CycleCodes.Collegial)]
    [InlineData("SECONDARY_COLLEGIAL", CycleCodes.Collegial)]
    [InlineData("3A", CycleCodes.Qualifiant)]
    [InlineData("qualifiant", CycleCodes.Qualifiant)]
    [InlineData("secondary_qualifiant", CycleCodes.Qualifiant)]
    [InlineData("00", CycleCodes.Primary)]
    [InlineData("10", CycleCodes.Primary)]
    [InlineData("primary", CycleCodes.Primary)]
    [InlineData(" primary ", CycleCodes.Primary)]
    public void TryMapNormalizesMinistryAliases(string raw, string expected)
    {
        Assert.Equal(expected, PprCycleMap.TryMap(raw));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("99")]
    [InlineData("C")]
    public void TryMapReturnsNullForUnknownOrCustomCodes(string? raw)
    {
        Assert.Null(PprCycleMap.TryMap(raw));
    }

    [Fact]
    public void ParseSeparatesMappedUnmappedAndUnknownCodes()
    {
        PprCycleCodes parsed = PprCycleMap.Parse("2A,secondary_qualifiant,C,X99,2a", "99,7Z");

        Assert.Equal<string>([CycleCodes.Collegial, CycleCodes.Qualifiant], parsed.Mapped);
        Assert.Equal<string>(["C", "X99"], parsed.Unmapped);
        Assert.Equal<string>(["99", "7Z"], parsed.Unknown);
    }

    [Fact]
    public void ParseCandidatesNormalizesAliasesButRetainsConfiguredCustomCodes()
    {
        IReadOnlyList<string> candidates = PprCycleMap.ParseCandidates("2A,secondary_collegial,D,00,00");

        Assert.Equal<string>([CycleCodes.Collegial, "D", CycleCodes.Primary], candidates);
    }

    [Fact]
    public void FrenchFallbackFillsOnlyAMissingStoredName()
    {
        Assert.Equal(
            "Stored Arabic",
            PprTeacherNameResolver.ResolveFullName("Stored Arabic", null, "Stored French"));
        Assert.Equal(
            "Stored French",
            PprTeacherNameResolver.ResolveFullName(null, null, "Stored French"));
        Assert.Equal(
            "Stored French",
            PprTeacherNameResolver.ResolveFullName("  ", " ", "Stored French"));
        Assert.Equal(
            "Source Arabic",
            PprTeacherNameResolver.ResolveFullName("Stored Arabic", "Source Arabic", "Source French"));
    }

    [Fact]
    public void HasAnyNameAcceptsFrenchOnlyNames()
    {
        Assert.True(PprTeacherNameResolver.HasAnyName(null, "Nom Français"));
        Assert.True(PprTeacherNameResolver.HasAnyName("الاسم العربي", null));
        Assert.False(PprTeacherNameResolver.HasAnyName(null, "  "));
        Assert.False(PprTeacherNameResolver.HasAnyName("", null));
    }
}
