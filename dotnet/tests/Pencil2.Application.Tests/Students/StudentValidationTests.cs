using System.Globalization;
using Pencil2.Application.Students;
using Xunit;

namespace Pencil2.Application.Tests.Students;

/// <summary>M3: student dates are invariant, independent of the current culture.</summary>
public sealed class StudentValidationTests
{
    [Theory]
    [InlineData("ar-SA")]
    [InlineData("fr-FR")]
    [InlineData("en-US")]
    public void DatesParseUnderAnyCurrentCulture(string cultureName)
    {
        CultureInfo original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(cultureName);

            Assert.Equal(new DateOnly(2024, 2, 29),
                StudentValidation.RequireDate("birth_date", "2024-02-29"));
            Assert.Equal(new DateOnly(2024, 3, 5),
                StudentValidation.RequireDate("movement_date", "2024/3/5"));
            Assert.Equal(new DateOnly(2024, 12, 31),
                StudentValidation.OptionalDate("birth_date", " 2024-12-31 "));
            Assert.Equal(new DateOnly(2024, 3, 15),
                StudentValidation.RequireDate("birth_date", "15/03/2024"));
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    [Fact]
    public void ValidationErrorsUseArabicLabelsAndDayMonthYearHint()
    {
        var fields = new Dictionary<string, object?>
        {
            ["code"] = "",
            ["full_name"] = "أحمد",
            ["school_year"] = null,
        };

        var missingEx = Assert.Throws<Pencil2.Domain.Students.StudentValidationException>(
            () => StudentValidation.RequireFields(fields, "code", "full_name", "school_year"));
        Assert.Equal("الحقول المطلوبة ناقصة: رمز مسار، السنة الدراسية", missingEx.Message);

        var requiredDateEx = Assert.Throws<Pencil2.Domain.Students.StudentValidationException>(
            () => StudentValidation.RequireDate("birth_date", ""));
        Assert.Equal("تاريخ الازدياد: التاريخ مطلوب.", requiredDateEx.Message);

        var badFormatEx = Assert.Throws<Pencil2.Domain.Students.StudentValidationException>(
            () => StudentValidation.RequireDate("movement_date", "not-a-date"));
        Assert.Equal("تاريخ الحركة: صيغة التاريخ غير صحيحة (dd/MM/yyyy).", badFormatEx.Message);
    }
}
