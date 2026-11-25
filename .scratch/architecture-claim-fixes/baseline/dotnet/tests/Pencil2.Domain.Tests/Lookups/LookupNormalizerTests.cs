using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Xunit;

namespace Pencil2.Domain.Tests.Lookups;

public sealed class LookupNormalizerTests
{
    [Fact]
    public void VersionMatchesCanonicalConstant()
    {
        Assert.Equal(1, LookupNormalizer.Version);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void NormalizeReturnsEmptyForNullOrWhitespace(string? input)
    {
        string actual = LookupNormalizer.Normalize(input);
        Assert.Equal(string.Empty, actual);
    }

    [Fact]
    public void NormalizeStripsHarakatDiacriticsAndTatweel()
    {
        // Fatha, damma, kasra, shadda, tanwin, and tatweel (kashida U+0640)
        string text = "مُـحَـمَّـدٌ";
        string normalized = LookupNormalizer.Normalize(text);
        Assert.Equal("محمد", normalized);
    }

    [Fact]
    public void NormalizeStripsDaggerAlefAndQuranicMarks()
    {
        // Dagger alef U+0670
        string text = "هٰذَا";
        string normalized = LookupNormalizer.Normalize(text);
        Assert.Equal("هذا", normalized);
    }

    [Theory]
    [InlineData("آدم", "ادم")] // Alef with madda above (U+0622 -> U+0627)
    [InlineData("أحمد", "احمد")] // Alef with hamza above (U+0623 -> U+0627)
    [InlineData("إبراهيم", "ابراهيم")] // Alef with hamza below (U+0625 -> U+0627)
    [InlineData("ٱبن", "ابن")] // Alef wasla (U+0671 -> U+0627)
    public void NormalizeFoldsAlefVariantsToBareAlef(string input, string expected)
    {
        string actual = LookupNormalizer.Normalize(input);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void NormalizeFoldsTaaMarbutaToHehAndAlefMaqsuraToYeh()
    {
        // Taa marbuta (U+0629 -> U+0647) and Alef maqsura (U+0649 -> U+064A)
        string text = "مدرسة فاطمة ومصطفى";
        string normalized = LookupNormalizer.Normalize(text);
        Assert.Equal("مدرسه فاطمه ومصطفي", normalized);
    }

    [Theory]
    [InlineData("٠١٢٣٤٥٦٧٨٩", "0123456789")]
    [InlineData("الفصل ١/٢", "الفصل 1 2")]
    public void NormalizeFoldsArabicIndicDigitsToAscii(string input, string expected)
    {
        string actual = LookupNormalizer.Normalize(input);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void NormalizeConvertsLatinToLowercaseAndMapsPunctuationToSpaces()
    {
        string input = "Mathématiques - 2BAC / BIOF";
        string normalized = LookupNormalizer.Normalize(input);
        // Accented characters and punctuation map to space and collapse
        Assert.Equal("math matiques 2bac biof", normalized);
    }

    [Fact]
    public void IsJsWhitespaceIdentifiesAsciiAndUnicodeSpaces()
    {
        // Standard ASCII whitespace
        Assert.True(LookupNormalizer.IsJsWhitespace('\t'));
        Assert.True(LookupNormalizer.IsJsWhitespace('\n'));
        Assert.True(LookupNormalizer.IsJsWhitespace('\v'));
        Assert.True(LookupNormalizer.IsJsWhitespace('\f'));
        Assert.True(LookupNormalizer.IsJsWhitespace('\r'));
        Assert.True(LookupNormalizer.IsJsWhitespace(' '));

        // Unicode spaces
        Assert.True(LookupNormalizer.IsJsWhitespace(0x00A0)); // NBSP
        Assert.True(LookupNormalizer.IsJsWhitespace(0x1680)); // Ogham space mark
        Assert.True(LookupNormalizer.IsJsWhitespace(0x2000)); // En quad
        Assert.True(LookupNormalizer.IsJsWhitespace(0x2005)); // Four-per-em space
        Assert.True(LookupNormalizer.IsJsWhitespace(0x2028)); // Line separator
        Assert.True(LookupNormalizer.IsJsWhitespace(0x2029)); // Paragraph separator
        Assert.True(LookupNormalizer.IsJsWhitespace(0x202F)); // Narrow no-break space
        Assert.True(LookupNormalizer.IsJsWhitespace(0x205F)); // Medium mathematical space
        Assert.True(LookupNormalizer.IsJsWhitespace(0x3000)); // Ideographic space
        Assert.True(LookupNormalizer.IsJsWhitespace(0xFEFF)); // Zero width non-breaking space

        // Non-whitespace characters
        Assert.False(LookupNormalizer.IsJsWhitespace('a'));
        Assert.False(LookupNormalizer.IsJsWhitespace('1'));
        Assert.False(LookupNormalizer.IsJsWhitespace(0x0627));
    }

    [Theory]
    [InlineData("hello   world", "hello world")]
    [InlineData("   leading and trailing   ", "leading and trailing")]
    [InlineData("single", "single")]
    [InlineData("   ", "")]
    public void CollapseWhitespaceConsolidatesSpaces(string input, string expected)
    {
        string actual = LookupNormalizer.CollapseWhitespace(input);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void CycleCodesConstantsMatchAuthoritativeValues()
    {
        Assert.Equal("secondary_qualifiant", CycleCodes.Qualifiant);
        Assert.Equal("secondary_collegial", CycleCodes.Collegial);
        Assert.Equal("primary", CycleCodes.Primary);
    }

    [Theory]
    [InlineData(CycleCodes.Qualifiant, true)]
    [InlineData(CycleCodes.Collegial, true)]
    [InlineData(CycleCodes.Primary, true)]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("secondary", false)]
    [InlineData("highschool", false)]
    [InlineData("PRIMARY", false)]
    public void CycleCodesIsKnownValidatesSchoolCycle(string? cycleCode, bool expectedKnown)
    {
        bool actual = CycleCodes.IsKnown(cycleCode);
        Assert.Equal(expectedKnown, actual);
    }

    [Theory]
    [InlineData(AssignmentConfidence.Confirmed, true)]
    [InlineData(AssignmentConfidence.ReviewRequired, true)]
    [InlineData(AssignmentConfidence.Rejected, true)]
    [InlineData("pending", false)]
    [InlineData(null, false)]
    [InlineData("", false)]
    public void AssignmentConfidenceIsValidValidatesAllowedStatuses(string? confidence, bool expectedValid)
    {
        bool actual = AssignmentConfidence.IsValid(confidence);
        Assert.Equal(expectedValid, actual);
    }

    [Fact]
    public void AssignmentDecisionSourceConstantsAreDefined()
    {
        Assert.Equal("import_suggestion", AssignmentDecisionSource.ImportSuggestion);
        Assert.Equal("principal_decision", AssignmentDecisionSource.PrincipalDecision);
        Assert.Equal("admin_decision", AssignmentDecisionSource.AdminDecision);
        Assert.Equal("manual_assignment", AssignmentDecisionSource.ManualAssignment);
    }

    [Fact]
    public void RuleChangeActionsListsAuthoritativeActions()
    {
        Assert.Equal(5, RuleChangeActions.All.Count);
        Assert.Contains(RuleChangeActions.UpsertCustom, RuleChangeActions.All);
        Assert.Contains(RuleChangeActions.ResetOfficial, RuleChangeActions.All);
        Assert.Contains(RuleChangeActions.SeedUpdate, RuleChangeActions.All);
        Assert.Contains(RuleChangeActions.LabelUpdate, RuleChangeActions.All);
        Assert.Contains(RuleChangeActions.LabelReset, RuleChangeActions.All);
    }

    [Fact]
    public void UnresolvedStatusConstantsAreDefined()
    {
        Assert.Equal("pending", UnresolvedStatus.Pending);
        Assert.Equal("accepted", UnresolvedStatus.Accepted);
        Assert.Equal("rejected", UnresolvedStatus.Rejected);
        Assert.Equal("withdrawn", UnresolvedStatus.Withdrawn);
    }
}
