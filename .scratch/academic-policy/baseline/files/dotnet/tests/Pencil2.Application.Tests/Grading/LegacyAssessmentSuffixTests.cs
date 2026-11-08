using Pencil2.Application.Grading;
using Xunit;

namespace Pencil2.Application.Tests.Grading;

public sealed class LegacyAssessmentSuffixTests
{
    [Theory]
    [InlineData("الرياضيات (فرض 1)", "EXAM_1")]
    [InlineData("الرياضيات ( فرض 2 )", "EXAM_2")]
    [InlineData("الفيزياء والكيمياء (فرض ٣)", "EXAM_3")]
    [InlineData("اللغة العربية (فرض ٤)", "EXAM_4")]
    [InlineData("اللغة الفرنسية (الفرض الشفهي)", "ORAL")]
    [InlineData("التاريخ والجغرافيا (الأنشطة المندمجة)", "ACTIVITIES")]
    [InlineData("MATHEMATIQUES (فرض 2)", "EXAM_2")]
    public void ParsesTheLegacyAssessmentSuffix(string subject, string expected)
    {
        Assert.Equal(expected, LegacyAssessmentSuffix.Parse(subject));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("الرياضيات")]
    [InlineData("الرياضيات (فرض 5)")]
    [InlineData("الرياضيات (فرض ٠)")]
    [InlineData("الرياضيات (تقييم 1)")]
    public void SubjectsWithoutASupportedSuffixStayUnresolved(string? subject)
    {
        Assert.Null(LegacyAssessmentSuffix.Parse(subject));
    }
}
