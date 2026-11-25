using Pencil2.Application.ImportCenter.Fet;
using Xunit;

namespace Pencil2.Application.Tests.ImportCenter.Fet;

public sealed class ArabicNameSimilarityTests
{
    [Theory]
    [InlineData("أحمد", "احمد", 1.0)]
    [InlineData("إبراهيم", "ابراهيم", 1.0)]
    [InlineData("آمنة", "امنه", 1.0)]
    [InlineData("مؤمن", "مومن", 1.0)]
    [InlineData("شاطئ", "شاطي", 1.0)]
    public void NormalizationUnifiesHamzas(string a, string b, double expectedMin)
    {
        double score = ArabicNameSimilarity.Compute(a, b);
        Assert.True(score >= expectedMin, $"Expected similarity >= {expectedMin} for '{a}' and '{b}', but got {score}");
    }

    [Theory]
    [InlineData("فاطمة", "فاطمه", 1.0)]
    [InlineData("خديجة", "خديجه", 1.0)]
    public void NormalizationUnifiesTaaMarbutaAndHaa(string a, string b, double expectedMin)
    {
        double score = ArabicNameSimilarity.Compute(a, b);
        Assert.True(score >= expectedMin, $"Expected similarity >= {expectedMin} for '{a}' and '{b}', but got {score}");
    }

    [Theory]
    [InlineData("منى", "مني", 1.0)]
    [InlineData("مصطفى", "مصطفي", 1.0)]
    public void NormalizationUnifiesAlefMaqsuraAndYaa(string a, string b, double expectedMin)
    {
        double score = ArabicNameSimilarity.Compute(a, b);
        Assert.True(score >= expectedMin, $"Expected similarity >= {expectedMin} for '{a}' and '{b}', but got {score}");
    }

    [Fact]
    public void NormalizationIgnoresWordOrderTokenSet()
    {
        string nameA = "دمسيري أحمد";
        string nameB = "أحمد دمسيري";

        double score = ArabicNameSimilarity.Score(nameA, nameB);
        Assert.True(score >= 0.9, $"Expected score >= 0.9 for reversed tokens, but got {score}");
    }

    [Theory]
    [InlineData("أحمد دمسيري", "احمد الدمسيري", 0.85)]
    [InlineData("العلمي محمد", "محمد العلمي", 0.9)]
    [InlineData("الحسن", "حسن", 0.9)]
    public void NormalizationStripsDefiniteArticleAl(string a, string b, double expectedMin)
    {
        double score = ArabicNameSimilarity.Compute(a, b);
        Assert.True(score >= expectedMin, $"Expected similarity >= {expectedMin} for '{a}' and '{b}', but got {score}");
    }

    [Theory]
    [InlineData("أحمد ١", "أحمد", 1.0)]
    [InlineData("محمد 2", "محمد", 1.0)]
    [InlineData("أستاذ 12", "أستاذ ١٢", 1.0)]
    public void NormalizationHandlesIndicAndLatinDigits(string a, string b, double expectedMin)
    {
        double score = ArabicNameSimilarity.Compute(a, b);
        Assert.True(score >= expectedMin, $"Expected similarity >= {expectedMin} for '{a}' and '{b}', but got {score}");
    }

    [Theory]
    [InlineData("Jean-Pierre", "jean pierre", 1.0)]
    [InlineData("DUPONT MARC", "dupont marc", 1.0)]
    [InlineData("Marc Dupont", "DUPONT Marc", 1.0)]
    public void NormalizationHandlesFrenchNames(string a, string b, double expectedMin)
    {
        double score = ArabicNameSimilarity.Compute(a, b);
        Assert.True(score >= expectedMin, $"Expected similarity >= {expectedMin} for '{a}' and '{b}', but got {score}");
    }

    [Fact]
    public void DifferentNamesReturnLowScore()
    {
        double score = ArabicNameSimilarity.Compute("خالد البقالي", "يوسف المنصوري");
        Assert.True(score < 0.6, $"Expected low similarity (< 0.6) but got {score}");
    }
}
