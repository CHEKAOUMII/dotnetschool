using Pencil2.Contracts.Tenancy;
using Xunit;

namespace Pencil2.Server.Tests.MultiSchool;

/// <summary>
/// T23 (normalization half): every accepted spelling of one login code
/// normalizes to the single stored form, and every unapproved spelling is
/// rejected before any routing or database work can happen.
/// </summary>
public sealed class LoginCodeTests
{
    [Theory]
    [InlineData("DEMO-A", "DEMO-A")]
    [InlineData("demo-a", "DEMO-A")]
    [InlineData("Demo-A", "DEMO-A")]
    [InlineData("  demo-a  ", "DEMO-A")]
    [InlineData("\tdemo-a\t", "DEMO-A")]
    [InlineData("a", "A")]
    [InlineData("0", "0")]
    [InlineData("A1-B2", "A1-B2")]
    [InlineData("abc-123-def", "ABC-123-DEF")]
    [InlineData("demo-١٢٣", "DEMO-123")]
    [InlineData("demo-۱۲۳", "DEMO-123")]
    [InlineData("١٢٣", "123")]
    [InlineData("۱۲۳", "123")]
    [InlineData("Ab-١٢-۳٤", "AB-12-34")]
    [InlineData("SCHOOL-2026", "SCHOOL-2026")]
    public void NormalizeAcceptedSpellingsMapToCanonicalForm(string input, string expected)
    {
        Assert.Equal(expected, LoginCode.Normalize(input));
    }

    [Theory]
    [InlineData("demo-a", " DEMO-A ")]
    [InlineData("demo-١", "DEMO-1")]
    [InlineData("demo-۱", "DEMO-1")]
    [InlineData("demo-١٢٣", "DEMO-123")]
    [InlineData("demo-۱۲۳", " demo-123 ")]
    public void NormalizeSpellingsThatDifferOnlyByCaseDigitsOrOuterSpacesCollide(string left, string right)
    {
        Assert.Equal(LoginCode.Normalize(left), LoginCode.Normalize(right));
    }

    [Fact]
    public void NormalizeIsIdempotent()
    {
        string once = LoginCode.Normalize("  demo-١٢٣ ");
        Assert.Equal(once, LoginCode.Normalize(once));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t")]
    [InlineData("-")]
    [InlineData("-DEMO")]
    [InlineData("DEMO-")]
    [InlineData("DEMO--A")]
    [InlineData("--")]
    [InlineData("DEMO -A")]
    [InlineData("DEMO- A")]
    [InlineData("DEM O-A")]
    [InlineData("DEMO\tA")]
    [InlineData("DEMO A")]
    [InlineData("DEMO_A")]
    [InlineData("DEMO.A")]
    [InlineData("DEMO/A")]
    [InlineData("DEMO\\A")]
    [InlineData("A+B")]
    [InlineData("A@B")]
    [InlineData("A#B")]
    [InlineData("DEMO–A")]
    [InlineData("DEMO—A")]
    [InlineData("DEMO−A")]
    [InlineData("DEMO‐A")]
    [InlineData("DEMО-A")]
    [InlineData("DEMO-Ä")]
    [InlineData("مدرسة-أ")]
    [InlineData("DEMO-א")]
    [InlineData("DE\u200BMO-A")]
    [InlineData("DEMO\u00ADA")]
    [InlineData("DEMO-A!")]
    public void NormalizeUnapprovedSpellingsThrowArgumentException(string? input)
    {
        Assert.Throws<ArgumentException>(() => LoginCode.Normalize(input!));
    }

    [Fact]
    public void NormalizeInvalidInputDoesNotEchoTheSuppliedCodeInTheExceptionMessage()
    {
        ArgumentException exception =
            Assert.Throws<ArgumentException>(() => LoginCode.Normalize("DISTINCTIVE-SECRET_CODE"));

        Assert.DoesNotContain("DISTINCTIVE", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("SECRET", exception.Message, StringComparison.Ordinal);
    }
}
