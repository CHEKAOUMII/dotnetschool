using Pencil2.Application.Grades;
using Xunit;

namespace Pencil2.Application.Tests.Grades;

public sealed class SubjectAveragingSuffixTests
{
    [Theory]
    [InlineData("الرياضيات (فرض 1)", "الرياضيات")]
    [InlineData("الرياضيات ( فرض ٢ )", "الرياضيات")]
    [InlineData("الرياضيات (الأنشطة المندمجة)", "الرياضيات")]
    [InlineData("الرياضيات (الفرض الشفهي)", "الرياضيات")]
    [InlineData("الرياضيات", "الرياضيات")]
    public void BaseSubjectStripsEveryLegacySuffix(string subject, string expected)
    {
        Assert.Equal(expected, SubjectAveraging.BaseSubject(subject));
    }

    [Fact]
    public void OralMarksAverageAsExamsUnderTheRightSubject()
    {
        double average = SubjectAveraging.ComputeSubjectAverage(
            "الرياضيات",
            [("الرياضيات (فرض 1)", (object?)10.0), ("الرياضيات (الفرض الشفهي)", (object?)14.0)],
            null);

        Assert.Equal(12, average, precision: 5);
    }
}
