using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Pencil2.App.Common;
using Pencil2.UI.Converters;
using Xunit;

namespace Pencil2.App.Tests.Common;

public sealed class SharedConvertersTests
{
    [Theory]
    [InlineData(20.0, "Pencil.GradeExcellent")]
    [InlineData(16.0, "Pencil.GradeExcellent")]
    [InlineData(15.99, "Pencil.GradeGood")]
    [InlineData(14.0, "Pencil.GradeGood")]
    [InlineData(12.0, "Pencil.GradeAverage")]
    [InlineData(10.0, "Pencil.Warning")]
    [InlineData(9.99, "Pencil.GradePoor")]
    [InlineData(0.0, "Pencil.GradePoor")]
    public void GradeBandsFollowThresholds(double grade, string expectedKey)
    {
        Assert.Equal(expectedKey, GradeColorConverter.BandKey(grade));
    }

    [Fact]
    public void GradeConverterReturnsABrushAndCoercesInput()
    {
        // Brush creation needs an STA thread (the suite has no StaFact package).
        StaRunner.Run(() =>
        {
            var converter = new GradeColorConverter();
            CultureInfo culture = CultureInfo.InvariantCulture;

            Assert.IsAssignableFrom<Brush>(converter.Convert(17.5, typeof(Brush), null, culture));
            Assert.IsAssignableFrom<Brush>(converter.Convert("8", typeof(Brush), null, culture));
            Assert.IsAssignableFrom<Brush>(converter.Convert(null, typeof(Brush), null, culture));
            Assert.IsAssignableFrom<Brush>(converter.Convert("junk", typeof(Brush), null, culture));
            Assert.Throws<NotSupportedException>(() => converter.ConvertBack(null, typeof(object), null, culture));
        });
    }

    [Theory]
    [InlineData("M", "ذكر")]
    [InlineData("F", "أنثى")]
    [InlineData(" m ", "ذكر")]
    [InlineData(null, "-")]
    [InlineData("", "-")]
    [InlineData("X", "-")]
    public void GenderLabelsMapCodes(string? code, string expected)
    {
        Assert.Equal(expected, GenderLabelConverter.ToLabel(code));
        var converter = new GenderLabelConverter();
        Assert.Equal(
            expected,
            converter.Convert(code, typeof(string), null, CultureInfo.InvariantCulture));
    }

    [Fact]
    public void InverseBooleanFlips()
    {
        var converter = new InverseBooleanConverter();
        CultureInfo culture = CultureInfo.InvariantCulture;

        Assert.Equal(false, converter.Convert(true, typeof(bool), null, culture));
        Assert.Equal(true, converter.ConvertBack(false, typeof(bool), null, culture));
    }

    [Theory]
    [InlineData(null, false, Visibility.Collapsed)]
    [InlineData("", false, Visibility.Collapsed)]
    [InlineData("x", false, Visibility.Visible)]
    [InlineData(null, true, Visibility.Visible)]
    [InlineData("x", true, Visibility.Collapsed)]
    public void NullOrEmptyToVisibilityRespectsInvert(object? value, bool invert, Visibility expected)
    {
        var converter = new NullOrEmptyToVisibilityConverter { Invert = invert };

        Assert.Equal(
            expected,
            converter.Convert(value, typeof(Visibility), null, CultureInfo.InvariantCulture));
    }

    private static class StaRunner
    {
        public static void Run(Action action)
        {
            Exception? failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    failure = ex;
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (failure is not null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
            }
        }
    }
}
