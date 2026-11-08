using Pencil2.Application.ImportCenter.Fet;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Xunit;

namespace Pencil2.Application.Tests.ImportCenter.Fet;

public sealed class FetSectionResolverTests
{
    [Fact]
    public void ResolvesUniqueExactMatchOnSectionCodeRegardlessOfCase()
    {
        Section section = Active("TCSF-A", "الفصل أ");
        FetSectionResolution resolution = FetSectionResolver.Resolve("tcsf-a", [section]);

        Assert.Equal("TCSF-A", resolution.SectionCode);
        Assert.Equal("exact", resolution.MatchStatus);
        Assert.True(resolution.IsMatched);
        Assert.Null(resolution.SuggestedCode);
        Assert.Equal(["TCSF-A"], resolution.CandidateSectionCodes);
    }

    [Fact]
    public void ResolvesExactMatchOnRawName()
    {
        Section section = Active("SCI-1", "القسم العلمي 1");
        FetSectionResolution resolution = FetSectionResolver.Resolve("القسم العلمي 1", [section]);

        Assert.Equal("SCI-1", resolution.SectionCode);
        Assert.Equal("exact", resolution.MatchStatus);
    }

    [Fact]
    public void ResolvesMatchWhenSourceCarriesSubgroupSuffix()
    {
        Section section = Active("2/1", "2/1");
        FetSectionResolution resolution = FetSectionResolver.Resolve("2/1:G1", [section]);

        Assert.Equal("2/1", resolution.SectionCode);
        Assert.Equal("exact", resolution.MatchStatus);
    }

    [Fact]
    public void ColonLabelWithoutSubgroupIsPreservedAndNotStripped()
    {
        // "2/1:المعهد" must not collapse to "2/1"; only FET subgroup suffixes (:G<digits>) split.
        Section section = Active("2/1", "2/1");
        FetSectionResolution resolution = FetSectionResolver.Resolve("2/1:المعهد", [section]);

        Assert.Null(resolution.SectionCode);
        Assert.Equal("unmatched", resolution.MatchStatus);
        Assert.False(resolution.IsMatched);
    }

    [Fact]
    public void DuplicateNormalizedMatchesAreAmbiguousAndNeverAutoResolved()
    {
        Section first = Active("TCSF-1", "قسم أ");
        Section second = Active("TCSF-2", "قسم ب");
        FetSectionResolution resolution = FetSectionResolver.Resolve("TCSF", [first, second]);

        Assert.Null(resolution.SectionCode);
        Assert.Equal("ambiguous", resolution.MatchStatus);
        Assert.Equal(["TCSF-1", "TCSF-2"], resolution.CandidateSectionCodes);
        Assert.False(resolution.IsMatched);
    }

    [Fact]
    public void YearLessAliasSuggestsButNeverAutoConfirms()
    {
        Section target = Active("TCSF-1", "Field Sciences");
        var aliases = new List<SectionAlias>
        {
            new() { CycleCode = CycleCodes.Collegial, RawAlias = "Imported class 1", NormalizedAlias = "importedclass1", SectionCode = "TCSF-1" },
        };

        FetSectionResolution resolution = FetSectionResolver.Resolve("Imported class 1", [target], aliases);

        Assert.Null(resolution.SectionCode);
        Assert.Equal("alias-suggested", resolution.MatchStatus);
        Assert.Equal("TCSF-1", resolution.SuggestedCode);
        Assert.Equal(["TCSF-1"], resolution.CandidateSectionCodes);
        Assert.False(resolution.IsMatched);
    }

    [Fact]
    public void SimilarityProducesSuggestionWithoutAutoResolve()
    {
        Section target = Active("PHI-1", "الفيزياء");
        FetSectionResolution resolution = FetSectionResolver.Resolve("الفيزياي", [target]);

        Assert.Null(resolution.SectionCode);
        Assert.Equal("suggested", resolution.MatchStatus);
        Assert.Equal("PHI-1", resolution.SuggestedCode);
        Assert.False(resolution.IsMatched);
    }

    [Fact]
    public void ConfirmedMappingBeatsOtherResolutions()
    {
        Section other = Active("MAT-1", "رياضيات 1");
        Section mapped = Active("MAT-2", "رياضيات 2");
        var confirmed = new List<FetSectionMapping>
        {
            new() { SchoolYear = "2026/2027", CycleCode = CycleCodes.Collegial, SourceName = "MATH", SectionCode = "MAT-2" },
        };

        FetSectionResolution resolution = FetSectionResolver.Resolve("MATH", [other, mapped], confirmedMappings: confirmed);

        Assert.Equal("MAT-2", resolution.SectionCode);
        Assert.Equal("confirmed", resolution.MatchStatus);
    }

    [Fact]
    public void ConfirmedMappingWithStaleTargetIsNotHonoured()
    {
        // The confirmed annual row points at a section that is no longer active/existing
        // for the captured year; the resolver must fall through instead of trusting it.
        Section active = Active("MAT-1", "رياضيات 1");
        var staleConfirmed = new List<FetSectionMapping>
        {
            new() { SchoolYear = "2026/2027", CycleCode = CycleCodes.Collegial, SourceName = "MATH", SectionCode = "MAT-DELETED" },
        };

        FetSectionResolution resolution = FetSectionResolver.Resolve("MATH", [active], confirmedMappings: staleConfirmed);

        Assert.NotEqual("confirmed", resolution.MatchStatus);
        Assert.Null(resolution.SectionCode);
    }

    [Fact]
    public void ConflictingCaseVariantMappingsRequireManualReview()
    {
        Section first = Active("FIRST", "First");
        Section second = Active("SECOND", "Second");
        FetSectionMapping[] confirmed =
        [
            new() { SourceName = "Source", SectionCode = "FIRST" },
            new() { SourceName = "source", SectionCode = "SECOND" },
        ];

        FetSectionResolution resolution = FetSectionResolver.Resolve("source:G1", [first, second], confirmedMappings: confirmed);

        Assert.Null(resolution.SectionCode);
        Assert.Equal("ambiguous", resolution.MatchStatus);
        Assert.Equal(["FIRST", "SECOND"], resolution.CandidateSectionCodes);
    }

    [Fact]
    public void InactiveSectionsAreNeverTargets()
    {
        Section inactive = Active("OLD-1", "قسم قديم", isActive: false);
        FetSectionResolution resolution = FetSectionResolver.Resolve("OLD-1", [inactive]);

        Assert.Equal("unmatched", resolution.MatchStatus);
        Assert.Null(resolution.SectionCode);
    }

    [Fact]
    public void ResolvesExactMatchPreservingDigitsAcrossSimilarSectionCodes()
    {
        Section[] sections =
        [
            Active("1APIC-1", "1APIC-1"),
            Active("1APIC-2", "1APIC-2"),
            Active("1APIC-10", "1APIC-10"),
            Active("2APIC-1", "2APIC-1"),
            Active("3APIC-1", "3APIC-1"),
        ];

        FetSectionResolution exactResolution = FetSectionResolver.Resolve("1APIC-1", sections);
        Assert.Equal("1APIC-1", exactResolution.SectionCode);
        Assert.Equal("exact", exactResolution.MatchStatus);
        Assert.True(exactResolution.IsMatched);
        Assert.Equal(["1APIC-1"], exactResolution.CandidateSectionCodes);

        FetSectionResolution subgroupResolution = FetSectionResolver.Resolve("1APIC-1 G1", sections);
        Assert.Equal("1APIC-1", subgroupResolution.SectionCode);
        Assert.Equal("exact", subgroupResolution.MatchStatus);
        Assert.True(subgroupResolution.IsMatched);
        Assert.Equal(["1APIC-1"], subgroupResolution.CandidateSectionCodes);
    }

    private static Section Active(string code, string rawName, bool isActive = true) =>
        new()
        {
            SectionCode = code,
            RawName = rawName,
            NormalizedName = rawName,
            CycleCode = CycleCodes.Collegial,
            SchoolYear = "2026/2027",
            LevelCode = "L1",
            IsActive = isActive,
            NormalizerVersion = 1,
        };
}
