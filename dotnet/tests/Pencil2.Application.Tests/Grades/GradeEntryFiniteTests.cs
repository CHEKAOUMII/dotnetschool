using System.Globalization;
using Pencil2.Domain.Grading;
using Xunit;

namespace Pencil2.Application.Tests.Grades;

public sealed class GradeEntryFiniteTests
{
    public static TheoryData<object?, bool> EnteredValues()
    {
        var values = new TheoryData<object?, bool>();
        values.Add(0d, true);
        values.Add(double.MaxValue, true);
        values.Add(double.NaN, false);
        values.Add(double.PositiveInfinity, false);
        values.Add(double.NegativeInfinity, false);
        values.Add(0f, true);
        values.Add(float.NaN, false);
        values.Add(float.PositiveInfinity, false);
        values.Add(float.NegativeInfinity, false);
        values.Add(4, true);
        values.Add(8m, true);
        values.Add(" 0 ", true);
        values.Add("1.5", true);
        values.Add("1e309", false);
        values.Add(null, false);
        values.Add(" ", false);
        values.Add("NaN", false);
        values.Add("Infinity", false);
        values.Add("-Infinity", false);
        values.Add("1,5", false);
        return values;
    }

    [Theory]
    [MemberData(nameof(EnteredValues))]
    public void FiniteNumbersAndInvariantNumericTextCountAsEntered(object? raw, bool entered)
    {
        Assert.Equal(entered, GradeValues.IsGradeEntered(raw));
        Assert.Equal(
            entered ? Convert.ToDouble(raw, CultureInfo.InvariantCulture) : null,
            GradeValues.CoerceEntered(raw));
    }
}
