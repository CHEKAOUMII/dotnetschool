using Pencil2.Application.Staff;
using Xunit;

namespace Pencil2.Application.Tests.Staff;

public sealed class SectionNameNormalizerTests
{
    [Theory]
    [InlineData("TC-1:G1", "TC-1")]
    [InlineData("TC-1:g2", "TC-1")]
    [InlineData("TC-1:G12", "TC-1")]
    [InlineData("TC-1", "TC-1")]
    [InlineData("  TC-1:G1  ", "TC-1")]
    public void StripsGroupSuffix(string input, string expected)
    {
        Assert.Equal(expected, SectionNameNormalizer.Normalize(input));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void NullOrWhitespaceYieldsEmpty(string? input)
    {
        Assert.Equal(string.Empty, SectionNameNormalizer.Normalize(input));
    }

    [Fact]
    public void KeepsClassNumbersAndMidStringColons()
    {
        Assert.Equal("2BAC-1", SectionNameNormalizer.Normalize("2BAC-1"));
        Assert.Equal("A:B", SectionNameNormalizer.Normalize("A:B"));
        Assert.Equal("TC-1:G", SectionNameNormalizer.Normalize("TC-1:G"));
    }
}
