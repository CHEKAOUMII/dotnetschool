// Step 0 (docs/database-lookups-analysis.md §5): Arabic corpus + negative corpus
// for the canonical LookupNormalizer, both-feeds coverage (Electron text and
// Attadbir matiere/classe/prof), fuzzy-never-auto-applies default checks, and
// routing proofs for NameResolver, TeacherKeyResolver, SubjectCatalog, ArabicText.
using Pencil2.Application.Aliases;
using Pencil2.Application.Timetable;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Xunit;

namespace Pencil2.Application.Tests.Lookups;

public sealed class NormalizerCorpusTests
{
    [Fact]
    public void VersionIsOne()
    {
        Assert.Equal(1, LookupNormalizer.Version);
    }

    [Fact]
    public void NormalizedValuePairsWithVersionStamp()
    {
        (string Normalized, int Version) stamped =
            (LookupNormalizer.Normalize("الأستاذ"), LookupNormalizer.Version);

        Assert.Equal("الاستاذ", stamped.Normalized);
        Assert.Equal(1, stamped.Version);
    }

    [Theory]
    [InlineData("أحمد", "احمد")]
    [InlineData("إلى", "الي")]
    [InlineData("آمال", "امال")]
    [InlineData("ٱلحمد", "الحمد")]
    [InlineData("الأستاذ", "الاستاذ")]
    public void AlefVariantsFoldToBareAlef(string input, string expected)
    {
        Assert.Equal(expected, LookupNormalizer.Normalize(input));
    }

    [Theory]
    [InlineData("فاطمة", "فاطمه")]
    [InlineData("المدرسة", "المدرسه")]
    [InlineData("اللغة العربية", "اللغه العربيه")]
    public void TaaMarbutaFoldsToHeh(string input, string expected)
    {
        Assert.Equal(expected, LookupNormalizer.Normalize(input));
    }

    [Theory]
    [InlineData("مصطفى", "مصطفي")]
    [InlineData("ليلى", "ليلي")]
    public void AlefMaqsuraFoldsToYeh(string input, string expected)
    {
        Assert.Equal(expected, LookupNormalizer.Normalize(input));
    }

    [Theory]
    [InlineData("مُحَمَّد", "محمد")]
    [InlineData("الرِّيَاضِيَّات", "الرياضيات")]
    [InlineData("ا\u0618", "ا")]
    [InlineData("ا\u0670", "ا")]
    public void DiacriticsStripped(string input, string expected)
    {
        Assert.Equal(expected, LookupNormalizer.Normalize(input));
    }

    [Theory]
    [InlineData("محمـد", "محمد")]
    [InlineData("الـلغة", "اللغه")]
    [InlineData("العربيـة", "العربيه")]
    public void TatweelStripped(string input, string expected)
    {
        Assert.Equal(expected, LookupNormalizer.Normalize(input));
    }

    [Theory]
    [InlineData("١٢٣", "123")]
    [InlineData("٢BACSM-١", "2bacsm 1")]
    [InlineData("الفرض ٢", "الفرض 2")]
    public void ArabicIndicDigitsFoldToAscii(string input, string expected)
    {
        Assert.Equal(expected, LookupNormalizer.Normalize(input));
    }

    [Theory]
    [InlineData("Mr. Smith", "mr smith")]
    [InlineData("mme Dupont", "mme dupont")]
    [InlineData("  TC-1  ", "tc 1")]
    [InlineData("Jean_Dupont", "jean dupont")]
    [InlineData("A:B", "a b")]
    public void CaseWhitespaceAndPunctuation(string input, string expected)
    {
        Assert.Equal(expected, LookupNormalizer.Normalize(input));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void NullOrWhitespaceYieldsEmpty(string? input)
    {
        Assert.Equal(string.Empty, LookupNormalizer.Normalize(input));
    }

    [Theory]
    [InlineData("2BACSM-1", "2BACSM-2")]
    [InlineData("أحمد", "أحمر")]
    [InlineData("كريم", "كريمة")]
    [InlineData("حسن", "حسين")]
    [InlineData("محمد", "محمود")]
    [InlineData("Dupont", "Dupond")]
    [InlineData("TC-1", "TC-2")]
    [InlineData("1BAC", "2BAC")]
    [InlineData("2BAC-SM", "2BAC-PC")]
    [InlineData("TC-1:G1", "TC-1:G2")]
    [InlineData("2024", "2025")]
    [InlineData("اللغة العربية", "اللغة الفرنسية")]
    [InlineData("الرياضيات", "الفيزياء")]
    public void NearMissPairsStayDistinct(string first, string second)
    {
        string left = LookupNormalizer.Normalize(first);
        string right = LookupNormalizer.Normalize(second);

        Assert.NotEqual(string.Empty, left);
        Assert.NotEqual(string.Empty, right);
        Assert.NotEqual(left, right);
    }

    [Theory]
    [InlineData("مُحَمَّد أحمد", "محمد احمد")]
    [InlineData("الـفـيـزيـاء والكيمياء", "الفيزياء والكيمياء")]
    [InlineData("الأستاذة فاطمة ٢", "الاستاذه فاطمه 2")]
    public void ElectronFeedValuesNormalizeStably(string input, string expected)
    {
        Assert.Equal(expected, LookupNormalizer.Normalize(input));
        Assert.Equal(
            LookupNormalizer.Normalize(input),
            LookupNormalizer.Normalize(LookupNormalizer.Normalize(input)));
    }

    [Theory]
    [InlineData("Mathématiques", "math matiques")]
    [InlineData("Français", "fran ais")]
    [InlineData("PHYSIQUE-CHIMIE", "physique chimie")]
    [InlineData("2ème BAC SM", "2 me bac sm")]
    [InlineData("TC-1", "tc 1")]
    [InlineData("M. Dupont", "m dupont")]
    [InlineData("Mme Benali", "mme benali")]
    public void AttadbirFeedValuesNormalizeStably(string input, string expected)
    {
        // Attadbir matiere/classe/prof values (columns per AttadbirConceptMapping).
        // Accented Latin maps to a space (NameResolver/JS-port parity); both
        // sides normalize identically, so matching stays consistent.
        Assert.Equal(expected, LookupNormalizer.Normalize(input));
    }

    [Fact]
    public void AttadbirFeedValuesStayDistinctButCaseAndSpaceInsensitive()
    {
        string[] values =
        [
            "Mathématiques", "Français", "PHYSIQUE-CHIMIE",
            "2ème BAC SM", "TC-1", "M. Dupont", "Mme Benali",
        ];

        HashSet<string> normalized = new(values.Select(LookupNormalizer.Normalize));
        Assert.Equal(values.Length, normalized.Count);

        Assert.Equal(
            LookupNormalizer.Normalize("français"),
            LookupNormalizer.Normalize("  FRANÇAIS  "));
        Assert.Equal(
            LookupNormalizer.Normalize("tc-1"),
            LookupNormalizer.Normalize("TC-1"));
    }

    [Fact]
    public void FuzzyDoesNotAutoApplyByDefault()
    {
        NameResolver resolver = new(new List<NameCandidate> { new(9, "Jonathan Smith") });

        NameMatch match = resolver.Resolve("Jonathyn Smyth");

        Assert.Null(match.CandidateId);
        Assert.Equal(0.0, match.Confidence);
        Assert.Equal(NameMatchTypes.Unmatched, match.MatchType);
        Assert.True(match.NeedsReview);
        Assert.Null(match.Candidates);
    }

    [Fact]
    public void FuzzyOptInPreservesSingleMatchEngine()
    {
        NameResolver resolver = new(new List<NameCandidate> { new(9, "Jonathan Smith") });

        NameMatch match = resolver.Resolve("Jonathyn Smyth", allowFuzzy: true);

        Assert.Equal(9, match.CandidateId);
        Assert.Equal(1.0 - (2.0 / 14.0), match.Confidence);
        Assert.Equal(NameMatchTypes.Fuzzy, match.MatchType);
        Assert.False(match.NeedsReview);
    }

    [Fact]
    public void FuzzyMultipleDefaultsToUnmatchedUntilOptIn()
    {
        NameResolver resolver = new(new List<NameCandidate>
        {
            new(1, "abcdefgh"),
            new(2, "abcdefgi"),
        });

        NameMatch byDefault = resolver.Resolve("abcdefgx");
        Assert.Null(byDefault.CandidateId);
        Assert.Equal(NameMatchTypes.Unmatched, byDefault.MatchType);
        Assert.True(byDefault.NeedsReview);
        Assert.Null(byDefault.Candidates);

        NameMatch optedIn = resolver.Resolve("abcdefgx", allowFuzzy: true);
        Assert.Null(optedIn.CandidateId);
        Assert.Equal(NameMatchTypes.Fuzzy, optedIn.MatchType);
        Assert.True(optedIn.NeedsReview);
        Assert.NotNull(optedIn.Candidates);
        Assert.Equal(2, optedIn.Candidates.Count);
    }

    [Fact]
    public void ParallelCodesDoNotFuzzyResolveByDefault()
    {
        NameResolver resolver = new(new List<NameCandidate> { new(1, "2BACSM-1") });

        NameMatch byDefault = resolver.Resolve("2BACSM-2");
        Assert.Null(byDefault.CandidateId);
        Assert.Equal(NameMatchTypes.Unmatched, byDefault.MatchType);
        Assert.True(byDefault.NeedsReview);

        NameMatch optedIn = resolver.Resolve("2BACSM-2", allowFuzzy: true);
        Assert.Equal(1, optedIn.CandidateId);
        Assert.Equal(NameMatchTypes.Fuzzy, optedIn.MatchType);
        Assert.Equal(0.875, optedIn.Confidence);
    }

    [Fact]
    public void ResolveWithAliasesPropagatesFuzzyOptIn()
    {
        NameResolver resolver = new(new List<NameCandidate> { new(9, "Jonathan Smith") });
        List<NameAlias> aliases = new() { new("zzz", 9) };

        NameMatch byDefault = resolver.ResolveWithAliases("Jonathyn Smyth", aliases);
        Assert.Equal(NameMatchTypes.Unmatched, byDefault.MatchType);

        NameMatch optedIn = resolver.ResolveWithAliases("Jonathyn Smyth", aliases, allowFuzzy: true);
        Assert.Equal(NameMatchTypes.Fuzzy, optedIn.MatchType);
        Assert.Equal(9, optedIn.CandidateId);
    }

    [Fact]
    public void ExactMatchesStillApplyByDefault()
    {
        NameResolver resolver = new(new List<NameCandidate> { new(1, "احمد") });

        NameMatch match = resolver.Resolve("أحمد");

        Assert.Equal(1, match.CandidateId);
        Assert.Equal(NameMatchTypes.Exact, match.MatchType);
        Assert.False(match.NeedsReview);
    }

    [Theory]
    [InlineData("  أَحْمَد  ")]
    [InlineData("Mr. Smith")]
    [InlineData("الرياضيـات ١٢٣")]
    [InlineData("TC-1:G1")]
    [InlineData("Français")]
    [InlineData("")]
    [InlineData(null)]
    public void NameResolverNormalizesThroughCanonical(string? input)
    {
        Assert.Equal(LookupNormalizer.Normalize(input), NameResolver.NormalizeName(input));
    }

    [Theory]
    [InlineData("  أَحْمَد  ")]
    [InlineData("المدرسة")]
    [InlineData("Mr. Smith")]
    [InlineData("١٢٣")]
    [InlineData("")]
    [InlineData(null)]
    public void ArabicTextDelegatesToCanonical(string? input)
    {
        Assert.Equal(LookupNormalizer.Normalize(input), ArabicText.Normalize(input));
        Assert.Equal(LookupNormalizer.Normalize(input), ArabicText.NormalizeKey(input));
    }

    [Fact]
    public void SubjectCatalogResolvesThroughCanonical()
    {
        Assert.Equal("MATH", SubjectCatalog.ResolveCode("الرياضيات"));
        Assert.Equal("MATH", SubjectCatalog.ResolveCode("الرِّيَاضِيَّات"));
        Assert.Equal("MATH", SubjectCatalog.ResolveCode("الرياضيـات"));
        Assert.Equal("MATH", SubjectCatalog.ResolveCode("الرياضيات!"));
        Assert.Equal("ENGLISH", SubjectCatalog.ResolveCode("اللغه الانجليزيه"));
        Assert.Equal("MATH", SubjectCatalog.ResolveCode("  math  "));
        Assert.Equal("MATH", SubjectCatalog.ResolveCode("MATH"));
        Assert.Null(SubjectCatalog.ResolveCode(null));
        Assert.Null(SubjectCatalog.ResolveCode("   "));
        Assert.Null(SubjectCatalog.ResolveCode("Klingon"));
    }

    [Fact]
    public void SubjectCatalogLabelsMapToDistinctCanonicalKeys()
    {
        HashSet<string> keys = new(StringComparer.Ordinal);
        foreach (string label in SubjectCatalog.CodeToLabel.Values)
        {
            Assert.True(keys.Add(LookupNormalizer.Normalize(label)), "Collision on: " + label);
        }

        Assert.Equal(SubjectCatalog.CodeToLabel.Count, keys.Count);
    }

    [Fact]
    public void TeacherKeyResolverNormalizesThroughCanonicalPlusArticleStrip()
    {
        // Hamzated article now strips (canonical folds أ→ا first): intended
        // improvement over the old ttNormalizeName port, which missed it.
        Assert.Equal("استاذ محمد", TeacherKeyResolver.NormalizeName("الأستاذ محمد"));
        Assert.Equal("jean dupont", TeacherKeyResolver.NormalizeName("Jean_Dupont"));
        Assert.Equal("معلم", TeacherKeyResolver.NormalizeName("  المُعَلِّم  "));
        Assert.Equal("دار معلم", TeacherKeyResolver.NormalizeName("دار ال معلم"));
        Assert.Equal("احمد", TeacherKeyResolver.NormalizeName("أحمد"));
        Assert.Equal(string.Empty, TeacherKeyResolver.NormalizeName(null));
        Assert.Equal(string.Empty, TeacherKeyResolver.NormalizeName("   "));
    }

    [Theory]
    [InlineData("أحمد", "احمد")]
    [InlineData("Mr. Smith", "mr smith")]
    [InlineData("محمـد ١٢٣", "محمد 123")]
    public void TeacherKeyResolverMatchesCanonicalWithoutArticle(string input, string expected)
    {
        Assert.Equal(expected, TeacherKeyResolver.NormalizeName(input));
        Assert.Equal(LookupNormalizer.Normalize(input), TeacherKeyResolver.NormalizeName(input));
    }
}
