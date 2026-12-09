using Pencil2.Application.ImportCenter;
using Xunit;

namespace Pencil2.Application.Tests.ImportCenter;

public sealed class ImportNormalizerTests
{
    [Fact]
    public void NormalizeDigitsConvertsEasternArabicAndPersianDigitsToLatin()
    {
        string easternArabic = "٠١٢٣٤٥٦٧٨٩";
        string persian = "۰۱۲۳۴۵۶۷۸۹";
        string mixed = "Code: ١٢٣-۴۵";

        Assert.Equal("0123456789", ImportNormalizer.ToLatinDigits(easternArabic));
        Assert.Equal("0123456789", ImportNormalizer.ToLatinDigits(persian));
        Assert.Equal("Code: 123-45", ImportNormalizer.ToLatinDigits(mixed));
    }

    [Fact]
    public void NormalizeDigitsReturnsNullOrEmptyForNullOrEmptyInput()
    {
        Assert.Equal(string.Empty, ImportNormalizer.ToLatinDigits(null));
        Assert.Equal(string.Empty, ImportNormalizer.ToLatinDigits(string.Empty));
    }

    [Fact]
    public void NormalizeKeyStripsTashkeelDiacriticsAndNormalizesAlef()
    {
        // Alef with hamza above, below, madda -> bare Alef, and alef maksura -> yaa
        Assert.Equal("الاسم", ImportNormalizer.NormalizeKey("الإسم"));
        Assert.Equal("الاسم", ImportNormalizer.NormalizeKey("الْإِسْمُ"));
        Assert.Equal("اولي", ImportNormalizer.NormalizeKey("أُولَى"));
        Assert.Equal("اخر", ImportNormalizer.NormalizeKey("آخر"));
    }

    [Fact]
    public void FoldArabicConvertsDigitsAndCollapsesNonBreakingWhitespace()
    {
        Assert.Equal(
            "احمد ابراهيمه 12",
            ImportNormalizer.FoldArabic("  أَحْمَد\u00A0إِبْرَاهِيمَة ١٢ "));
    }

    [Fact]
    public void NormalizeKeyAndFoldArabicShareLetterFoldingButKeepTheirOwnContracts()
    {
        // Alef-hamza with harakat and tatweel, precomposed Latin accents, NBSP,
        // Arabic-Indic (U+0661..) and Persian (U+06F4..) digits, and punctuation.
        string input = "  \u0623\u064E\u062D\u0652\u0645\u064E\u062F\u0640 Caf\u00E9\u00A0\u00C9 \u0661\u0662\u0663-\u06F4\u06F5! ";

        // Shared folding (Form D, combining-mark/diacritic/tatweel stripping,
        // alef unification) applies to both; FoldArabic keeps case and
        // punctuation, collapses whitespace, and transliterates the digits.
        Assert.Equal("احمد Cafe E 123-45!", ImportNormalizer.FoldArabic(input));

        // NormalizeKey lowercases and drops every space/punctuation run, but
        // leaves Arabic-Indic and Persian digits untouched (no transliteration).
        Assert.Equal("احمدcafee\u0661\u0662\u0663\u06F4\u06F5", ImportNormalizer.NormalizeKey(input));
    }

    [Fact]
    public void NormalizeStudentCodePreservesStringAndUppercases()
    {
        Assert.Equal("G140130899", ImportNormalizer.NormalizeStudentCode(" g140130899 "));
        Assert.Equal("R123456789", ImportNormalizer.NormalizeStudentCode("r123456789"));
        Assert.Equal("0012345", ImportNormalizer.NormalizeStudentCode("0012345"));
        Assert.Equal(string.Empty, ImportNormalizer.NormalizeStudentCode(null));
    }

    [Fact]
    public void ParseDateSupportsIsoFormats()
    {
        var date1 = ImportNormalizer.ParseDateOnly("2008-03-12");
        Assert.NotNull(date1);
        Assert.Equal(2008, date1.Value.Year);
        Assert.Equal(3, date1.Value.Month);
        Assert.Equal(12, date1.Value.Day);

        var date2 = ImportNormalizer.ParseDateOnly("12/03/2008");
        Assert.NotNull(date2);
        Assert.Equal(2008, date2.Value.Year);
        Assert.Equal(3, date2.Value.Month);
        Assert.Equal(12, date2.Value.Day);
    }

    [Fact]
    public void ParseDateSupportsExcelSerialNumbers()
    {
        // 39519 is 2008-03-12 in Excel 1900 date system
        var date = ImportNormalizer.ParseDateOnly("39519");
        Assert.NotNull(date);
        Assert.Equal(2008, date.Value.Year);
        Assert.Equal(3, date.Value.Month);
        Assert.Equal(12, date.Value.Day);
    }

    [Fact]
    public void ParseDecimalSupportsCommaAndDotSeparators()
    {
        Assert.Equal(15.5, ImportNormalizer.ParseStrictNumber("15.5"));
        Assert.Equal(15.5, ImportNormalizer.ParseStrictNumber("15,5"));
        Assert.Equal(10.0, ImportNormalizer.ParseStrictNumber("10"));
        Assert.Null(ImportNormalizer.ParseStrictNumber("not-a-number"));
        Assert.Null(ImportNormalizer.ParseStrictNumber(null));
    }

    [Theory]
    [InlineData("1 234,56", 1234.56)]
    [InlineData("1\u00A0234,56", 1234.56)]
    [InlineData("1\u202F234,56", 1234.56)]
    [InlineData("1,234.56", 1234.56)]
    [InlineData("1.234,56", 1234.56)]
    [InlineData("-2 500,25", -2500.25)]
    [InlineData("1 234", 1234)]
    public void ParseDecimalAcceptsFrenchAndEnglishGrouping(string input, double expected) =>
        Assert.Equal(expected, ImportNormalizer.ParseStrictNumber(input));

    [Theory]
    [InlineData("12,3,4")]
    [InlineData("1.2.3")]
    [InlineData(",5")]
    [InlineData("5,")]
    public void ParseDecimalRejectsMalformedGrouping(string input) =>
        Assert.Null(ImportNormalizer.ParseStrictNumber(input));
}
