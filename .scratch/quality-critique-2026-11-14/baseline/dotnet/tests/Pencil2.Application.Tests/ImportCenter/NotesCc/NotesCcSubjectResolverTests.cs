using Pencil2.Application.ImportCenter.NotesCc;
using Xunit;

namespace Pencil2.Application.Tests.ImportCenter.NotesCc;

public sealed class NotesCcSubjectResolverTests
{
    public static TheoryData<string, string> K5Codes => new()
    {
        { "0011", "ARABIC" },
        { "0012", "FRENCH" },
        { "0013", "ENGLISH" },
        { "0018", "SOCIAL_STUDIES" },
        { "0019", "MATH" },
        { "0020", "EARTH_SCIENCES" },
        { "0023", "PHYSICS_CHEMISTRY" },
        { "0024", "ISLAMIC_EDUCATION" },
        { "0026", "PHYSICAL_EDUCATION" },
        { "0030", "COMPUTER_SCIENCE" },
        { "0036", "PHILOSOPHY" },
        { "0095", "LAW" },
        { "0131", "ACCOUNTING_FINANCE" },
        { "0132", "ECONOMICS_STATS" },
        { "0133", "ECONOMICS_MANAGEMENT" },
        { "0134", "MANAGEMENT_COMPUTER_SCIENCE" },
    };

    [Theory]
    [MemberData(nameof(K5Codes))]
    public void ResolvesEveryK5CodeWithOrWithoutHashes(string digits, string expectedCode)
    {
        Assert.Equal(expectedCode, NotesCcSubjectResolver.ResolveK5($"#{digits}#"));
        Assert.Equal(expectedCode, NotesCcSubjectResolver.ResolveK5(digits));
        Assert.Equal(expectedCode, NotesCcSubjectResolver.ResolveK5($"#{digits}"));
        Assert.Equal(expectedCode, NotesCcSubjectResolver.ResolveK5(digits.TrimStart('0')));
    }

    [Theory]
    [InlineData("الاقتصاد العام و الإحصاء", "ECONOMICS_STATS")]
    [InlineData("الاقتصاد و التنظيم الإداري للمقاولات", "ECONOMICS_MANAGEMENT")]
    [InlineData("المحاسبة و الرياضيات المالية", "ACCOUNTING_FINANCE")]
    [InlineData("معلوميات التدبير", "MANAGEMENT_COMPUTER_SCIENCE")]
    [InlineData("اللغة العربية", "ARABIC")]
    [InlineData("الفيزياء والكيمياء", "PHYSICS_CHEMISTRY")]
    public void ResolvesTheLabelFallbackIncludingTheThreeEconomicsLabels(
        string label,
        string expectedCode)
    {
        NotesCcSubjectResolution result = NotesCcSubjectResolver.Resolve("#9999#", label);

        Assert.True(result.IsResolved);
        Assert.Equal(expectedCode, result.Code);
        Assert.Equal(expectedCode, result.FileLabelCode);
        Assert.False(result.LabelMismatch);
    }

    [Fact]
    public void K5WinsAndADisagreeingLabelIsOnlyAWarning()
    {
        NotesCcSubjectResolution result =
            NotesCcSubjectResolver.Resolve("#0019#", "اللغة العربية");

        Assert.Equal("MATH", result.Code);
        Assert.Equal("الرياضيات", result.Label);
        Assert.Equal("ARABIC", result.FileLabelCode);
        Assert.True(result.LabelMismatch);
    }

    [Fact]
    public void MatchingK5AndLabelIsNotAWarning()
    {
        NotesCcSubjectResolution result =
            NotesCcSubjectResolver.Resolve("#0019#", "الرياضيات");

        Assert.Equal("MATH", result.Code);
        Assert.Equal("MATH", result.FileLabelCode);
        Assert.False(result.LabelMismatch);
    }

    [Fact]
    public void UnresolvedK5AndLabelFailClosed()
    {
        NotesCcSubjectResolution result =
            NotesCcSubjectResolver.Resolve("#9999#", "مادة غير معروفة");

        Assert.False(result.IsResolved);
        Assert.Null(result.Code);
        Assert.Null(result.Label);
        Assert.Null(result.FileLabelCode);
        Assert.False(result.LabelMismatch);
    }

    [Fact]
    public void ResolvesFromTheReaderMetadata()
    {
        var metadata = new Dictionary<string, string?>
        {
            [NotesCcMetadataKeys.SubjectCode] = "#0132#",
            [NotesCcMetadataKeys.SubjectLabel] = "الاقتصاد العام و الإحصاء",
        };

        NotesCcSubjectResolution result = NotesCcSubjectResolver.Resolve(metadata);

        Assert.Equal("ECONOMICS_STATS", result.Code);
        Assert.Equal("الاقتصاد العام والإحصاء", result.Label);
    }
}
