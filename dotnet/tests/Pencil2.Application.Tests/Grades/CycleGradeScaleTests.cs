using Pencil2.Application.StageRules;
using Pencil2.Domain.Grading;
using Xunit;

namespace Pencil2.Application.Tests.Grades;

public sealed class CycleGradeScaleTests
{
    [Theory]
    [InlineData(CycleCodes.Primary, 0, true, false, "0.00/10")]
    [InlineData(CycleCodes.Primary, 4.99, true, false, "4.99/10")]
    [InlineData(CycleCodes.Primary, 5, true, true, "5.00/10")]
    [InlineData(CycleCodes.Primary, 10, true, true, "10.00/10")]
    [InlineData(CycleCodes.Primary, 10.01, false, false, "—")]
    [InlineData(CycleCodes.Collegial, 10.01, true, true, "10.01")]
    [InlineData(CycleCodes.Qualifiant, 20, true, true, "20.00")]
    public void EntryPassingAndDisplayedResultUseTheSelectedCycle(
        string cycle, double mark, bool accepted, bool passing, string text)
    {
        Assert.Equal(accepted, GradeValues.IsValidEntry(mark, null, cycle));
        Assert.Equal(passing, CalculationPolicy.Legacy(1, 1, cycle).IsPassing(mark));
        Assert.Equal(text, GradeValues.FormatResultAverage(mark, cycle));
        Assert.False(GradeValues.IsValidEntry(mark, GradeValues.JustifiedAbsence, cycle));
        Assert.True(GradeValues.IsValidEntry(null, GradeValues.JustifiedAbsence, cycle));
        Assert.Equal(GradeValues.AveragePlaceholder, GradeValues.FormatResultAverage(null, cycle));
    }
}
