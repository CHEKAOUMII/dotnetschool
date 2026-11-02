using Pencil2.Application.ImportCenter.Fet;
using Pencil2.Domain.Lookups;
using Xunit;

namespace Pencil2.Application.Tests.ImportCenter.Fet;

public sealed class FetSubjectResolverTests
{
    private static SubjectAlias Alias(string raw, string code, string cycle = "collegial") =>
        new()
        {
            CycleCode = cycle,
            RawAlias = raw,
            NormalizedAlias = LookupNormalizer.Normalize(raw),
            SubjectCode = code,
            Source = "manual:fet",
            NormalizerVersion = LookupNormalizer.Version,
        };

    [Fact]
    public void NumericCodeResolvesViaK5()
    {
        FetSubjectResolution res = FetSubjectResolver.Resolve("0019", []);
        Assert.Equal("MATH", res.SubjectCode);
        Assert.Equal("catalog", res.MatchStatus);
        Assert.True(res.IsMatched);
    }

    [Fact]
    public void SavedAliasWinsBeforeCatalog()
    {
        var aliases = new[] { Alias("SVT-BIOF", "EARTH_SCIENCES") };
        FetSubjectResolution res = FetSubjectResolver.Resolve("SVT-BIOF", aliases);

        Assert.Equal("EARTH_SCIENCES", res.SubjectCode);
        Assert.Equal("alias", res.MatchStatus);
        Assert.True(res.IsMatched);
    }

    [Fact]
    public void CanonicalNameAndFrenchAliasResolveDirectly()
    {
        FetSubjectResolution arabic = FetSubjectResolver.Resolve("الرياضيات", []);
        Assert.Equal("MATH", arabic.SubjectCode);
        Assert.Equal("catalog", arabic.MatchStatus);
        Assert.True(arabic.IsMatched);

        FetSubjectResolution french = FetSubjectResolver.Resolve("MATHEMATIQUES", []);
        Assert.Equal("MATH", french.SubjectCode);
        Assert.Equal("catalog", french.MatchStatus);
        Assert.True(french.IsMatched);
    }

    [Fact]
    public void TrailingNumericSuffixResolvesCorrectly()
    {
        // "رياضيات6" -> stripped: "رياضيات" -> resolves to MATH
        FetSubjectResolution res = FetSubjectResolver.Resolve("رياضيات6", []);
        Assert.Equal("MATH", res.SubjectCode);
        Assert.Equal("catalog", res.MatchStatus);
        Assert.True(res.IsMatched);
    }

    [Fact]
    public void TrailingSuffixMatchesSavedAlias()
    {
        var aliases = new[] { Alias("مادة_خاصة", "TECHNOLOGY") };
        FetSubjectResolution res = FetSubjectResolver.Resolve("مادة_خاصة 3", aliases);

        Assert.Equal("TECHNOLOGY", res.SubjectCode);
        Assert.Equal("alias", res.MatchStatus);
        Assert.True(res.IsMatched);
    }

    [Fact]
    public void AmbiguousOrPartialNameYieldsSuggestionWithoutAutoMatching()
    {
        // "علوم 4" -> suggested "EARTH_SCIENCES", but SubjectCode must be null
        FetSubjectResolution res = FetSubjectResolver.Resolve("علوم 4", []);
        Assert.Null(res.SubjectCode);
        Assert.Equal("suggested", res.MatchStatus);
        Assert.Equal("EARTH_SCIENCES", res.SuggestedCode);
        Assert.False(res.IsMatched);
    }

    [Fact]
    public void UnmatchedSubjectLeavesSubjectCodeAndSuggestedNull()
    {
        // "EDUCATION PLASTIQUES" has no official code and low similarity
        FetSubjectResolution res = FetSubjectResolver.Resolve("EDUCATION PLASTIQUES", []);
        Assert.Null(res.SubjectCode);
        Assert.Equal("unmatched", res.MatchStatus);
        Assert.Null(res.SuggestedCode);
        Assert.False(res.IsMatched);
    }

    [Fact]
    public void EmptyOrWhitespaceYieldsUnmatched()
    {
        FetSubjectResolution res = FetSubjectResolver.Resolve("   ", []);
        Assert.Null(res.SubjectCode);
        Assert.Equal("unmatched", res.MatchStatus);
        Assert.False(res.IsMatched);
    }
}
