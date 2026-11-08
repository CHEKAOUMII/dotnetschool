using Pencil2.Application.Teachers;
using Xunit;

namespace Pencil2.Application.Tests.Teachers;

public sealed class TeacherCodeTests
{
    [Theory]
    [InlineData("Z 012345", "Z|12345")]
    [InlineData("z012345", "Z|12345")]
    [InlineData("AB0000", "AB|0")]
    [InlineData("Z ٠١٢٣٤٥", "Z|12345")]
    public void TryNormalizeCinFoldsPrefixDigitsAndLeadingZeros(string input, string expected) =>
        Assert.Equal(expected, TeacherCode.TryNormalizeCin(input));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("012345")]
    [InlineData("Z-012345")]
    [InlineData("Z12X345")]
    public void TryNormalizeCinRejectsNonLetterPrefixedDecimalValues(string? input)
    {
        Assert.Null(TeacherCode.TryNormalizeCin(input));
    }
}
