using Pencil2.Application.Teachers;
using Xunit;

namespace Pencil2.Application.Tests.Teachers;

public sealed class TeacherNameKeyTests
{
    [Theory]
    [InlineData("الأستاذ أحمد محمد", "محمد أحمد")]
    [InlineData("إيمان فاطمة", "فاطمه ايمان")]
    [InlineData("مُحَمَّد بن إِبْرَاهِيم", "إبراهيم بن محمد")]
    public void IdentityKeyIgnoresTitleOrderAndSupportedArabicVariants(string left, string right) =>
        Assert.Equal(
            TeacherNameKey.NormalizeIdentityKey(left),
            TeacherNameKey.NormalizeIdentityKey(right));

    [Fact]
    public void IdentityKeyDoesNotJoinSeparateArabicNameTokens()
    {
        Assert.NotEqual(
            TeacherNameKey.NormalizeIdentityKey("عبد الله"),
            TeacherNameKey.NormalizeIdentityKey("عبدالله"));
    }

    [Fact]
    public void TitleHelpersOnlyRemoveLeadingStandaloneTitleTokens()
    {
        Assert.Equal("محمد بن احمد", TeacherNameKey.StripTitlePrefix("الأستاذ د. محمد بن أحمد"));
        Assert.True(TeacherNameKey.IsTitleToken("أستاذة"));
        Assert.True(TeacherNameKey.IsTitleToken("M."));
        Assert.False(TeacherNameKey.IsTitleToken("مدير"));
        Assert.Equal(
            TeacherNameKey.NormalizeIdentityKey("أحمد محمد"),
            TeacherNameKey.BuildNameVariants("الأستاذ محمد أحمد")[0]);
    }

    [Fact]
    public void TokenizeNameSplitsPunctuationAndUnicodeWhitespace()
    {
        Assert.Equal(
            ["jean", "dupont", "محمد"],
            TeacherNameKey.TokenizeName("Jean-Dupont\u00A0محمد"));
    }

    [Fact]
    public void BuildNameVariantsKeepsSpaceSeparatedNamesDistinct()
    {
        Assert.DoesNotContain(
            TeacherNameKey.NormalizeIdentityKey("عبدالله"),
            TeacherNameKey.BuildNameVariants("عبد الله"));
    }
}
