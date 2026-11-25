using System.Diagnostics;
using Pencil2.UI.Text;
using Xunit;

namespace Pencil2.App.Tests.Theming;

public sealed class ArabicTextMatcherTests
{
    [Fact]
    public void NormalizeStripsTashkeelAndNormalizesArabicHamzaTaAndYa()
    {
        Assert.Equal("احمد", ArabicTextMatcher.Normalize("أَحْمَد"));
        Assert.Equal("ابراهيم", ArabicTextMatcher.Normalize("إِبْرَاهِيم"));
        Assert.Equal("امينه", ArabicTextMatcher.Normalize("آمِينَة"));
        Assert.Equal("مكتبه", ArabicTextMatcher.Normalize("مَكْتَبَة"));
        Assert.Equal("كري", ArabicTextMatcher.Normalize("كُرَى"));
    }

    [Fact]
    public void NormalizeRemovesFrenchDiacriticsAndMatchesCase()
    {
        Assert.Equal("ecole francaise", ArabicTextMatcher.Normalize("École Française"));
        Assert.Equal("creme brulee", ArabicTextMatcher.Normalize("Crème Brûlée"));
        Assert.True(ArabicTextMatcher.IsMatch("ecole", "École Primaire"));
    }

    [Fact]
    public void ExactIdentifierRanksAheadOfApproximateLabelMatches()
    {
        ArabicTextMatch exact = ArabicTextMatcher.Rank(
            "MATH",
            "الرياضيات",
            "Mathematiques",
            "MATH");

        Assert.Equal(MatchKind.ExactIdentifier, exact.Kind);
        Assert.Equal(12000, exact.Score);

        ArabicTextMatch approximate = ArabicTextMatcher.Rank(
            "math",
            "علوم الرياضيات",
            "Mathematics",
            "PHYS");

        Assert.NotEqual(MatchKind.ExactIdentifier, approximate.Kind);
        Assert.True(approximate.Score < exact.Score);
    }

    [Fact]
    public void ExactAndPrefixRankingIsDeterministic()
    {
        ArabicTextMatch exactCode = ArabicTextMatcher.Rank("ARABIC", "اللغة العربية", null, "ARABIC");
        ArabicTextMatch codePrefix = ArabicTextMatcher.Rank("ARA", "اللغة العربية", null, "ARABIC");
        ArabicTextMatch labelWord = ArabicTextMatcher.Rank("العربية", "اللغة العربية");

        Assert.Equal(MatchKind.ExactIdentifier, exactCode.Kind);
        Assert.Equal(MatchKind.IdentifierPrefix, codePrefix.Kind);
        Assert.Equal(MatchKind.WordStart, labelWord.Kind);
        Assert.True(exactCode.Score > codePrefix.Score);
        Assert.True(codePrefix.Score > labelWord.Score);
    }

    [Fact]
    public void SubsequenceRankingExposesMatchedCharacterRanges()
    {
        IReadOnlyList<MatchRange> ranges =
            ArabicTextMatcher.FindMatchRanges("rh", "Rahman");

        Assert.NotEmpty(ranges);
        Assert.Contains(ranges, range =>
            range.Start == 0 && range.Length >= 1);

        IReadOnlyList<RankedMatch<LookupCandidate>> ranked =
            ArabicTextMatcher.RankCandidates(
                new[]
                {
                    new LookupCandidate("Rhythm", null, "STU-1"),
                    new LookupCandidate("Rahman", null, "STU-2"),
                },
                "rh",
                candidate => candidate.Label,
                candidate => null,
                candidate => candidate.Code);

        Assert.Equal("STU-1", ranked[0].Item.Code);
        Assert.True(ranked[0].Score >= ranked[1].Score);
    }

    [Fact]
    public void RankingAcrossPrimarySecondaryAndIdentifierKeepsCandidateOrderForTies()
    {
        IReadOnlyList<RankedMatch<LookupCandidate>> ranked =
            ArabicTextMatcher.Rank(
                new[]
                {
                    new LookupCandidate("Premier", "École", "SEC-1"),
                    new LookupCandidate("Second", "École", "SEC-2"),
                },
                "ecole",
                candidate => candidate.Label,
                candidate => candidate.Secondary,
                candidate => candidate.Code);

        Assert.Equal(2, ranked.Count);
        Assert.Equal("SEC-1", ranked[0].Item.Code);
        Assert.Equal("SEC-2", ranked[1].Item.Code);
        Assert.All(ranked, candidate => Assert.Equal(MatchKind.Exact, candidate.Kind));
    }

    [Fact]
    public void FifteenHundredCandidateLookupStaysWithinOneInteractionBudget()
    {
        IReadOnlyList<LookupCandidate> candidates =
        [
            .. Enumerable.Range(1, 1500)
                .Select(index => new LookupCandidate(
                    $"القسم {index:D4}",
                    $"Section {index:D4}",
                    $"SEC-{index:D4}")),
        ];

        Stopwatch timer = Stopwatch.StartNew();
        IReadOnlyList<RankedMatch<LookupCandidate>> matches = ArabicTextMatcher.Rank(
            candidates,
            "sec-1499",
            candidate => candidate.Label,
            candidate => candidate.Secondary,
            candidate => candidate.Code);
        timer.Stop();

        Assert.Single(matches);
        Assert.Equal("SEC-1499", matches[0].Item.Code);
        Assert.True(
            timer.Elapsed < TimeSpan.FromSeconds(1),
            $"1500-item lookup took {timer.Elapsed.TotalMilliseconds:0.0} ms.");
    }

    private sealed record LookupCandidate(
        string Label,
        string? Secondary,
        string Code);
}
