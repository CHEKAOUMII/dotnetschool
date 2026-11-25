using System.Linq;
using Pencil2.Application.ImportCenter.Ministry;
using Xunit;

namespace Pencil2.Application.Tests.ImportCenter.Ministry;

public sealed class MinistryDisciplinesTests
{
    [Theory]
    [InlineData("0011", "اللغة العربية")]
    [InlineData("12", "اللغة الفرنسية")]
    [InlineData("٠٠١٣", "اللغة الإنجليزية")]
    [InlineData("0018", "التاريخ والجغرافيا")]
    [InlineData("0019", "الرياضيات")]
    [InlineData("0022", "الاقتصاد العام والإحصاء")]
    [InlineData("0030", "المعلوميات")]
    [InlineData("0111", "الثقافة الفنية")]
    [InlineData("0119", "المستودع والصيانة")]
    [InlineData("0120", "صيانة الآلات المعلومياتية")]
    [InlineData("9999", "Autres disciplines")]
    public void ResolvesKnownCodesAndPreservesBilingualLabels(string rawCode, string expectedArabic)
    {
        MinistryLabels? labels = MinistryDisciplines.GetLabels(rawCode);

        Assert.NotNull(labels);
        Assert.False(string.IsNullOrWhiteSpace(labels.French));
        Assert.False(string.IsNullOrWhiteSpace(labels.Arabic));
        Assert.Equal(expectedArabic, labels.Arabic);
    }

    [Fact]
    public void ContainsAllFiftyFourMinistryDisciplineCodes()
    {
        string[] expectedCodes =
        [
            "0000",
            "0010", "0011", "0012", "0013", "0014", "0015", "0016", "0017", "0018", "0019",
            "0020", "0021", "0022", "0023", "0024", "0025", "0026", "0027", "0028", "0029",
            "0030", "0033", "0034", "0035", "0036", "0037", "0038", "0039",
            "0111", "0112", "0113", "0114", "0115", "0116", "0117", "0118", "0119", "0120",
            "0310", "0311", "0312", "0313", "0314", "0316", "0317", "0318", "0319", "0320",
            "0321", "0322", "0323", "0324", "9999",
        ];

        Assert.Equal(
            expectedCodes.OrderBy(code => code, StringComparer.Ordinal),
            MinistryDisciplines.ByCode.Keys.OrderBy(code => code, StringComparer.Ordinal));
        Assert.All(
            MinistryDisciplines.ByCode,
            entry =>
            {
                Assert.False(string.IsNullOrWhiteSpace(entry.Value.French), entry.Key);
                Assert.False(string.IsNullOrWhiteSpace(entry.Value.Arabic), entry.Key);
            });
    }

    [Theory]
    [InlineData("0060")]
    [InlineData("0132")]
    [InlineData(null)]
    public void UnknownCodesRemainUnmapped(string? code)
    {
        Assert.Null(MinistryDisciplines.GetLabels(code));
    }
}
