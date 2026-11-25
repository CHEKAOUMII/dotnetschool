using System.Windows;
using System.Windows.Controls;
using Pencil2.App.Tests.TestSupport;
using Pencil2.UI.Controls;
using Xunit;
using CalendarControl = System.Windows.Controls.Calendar;

namespace Pencil2.App.Tests.Theming;

[Collection(WpfUiCollectionDefinition.Name)]
public sealed class DateRangePickerTests
{
    [Theory]
    [InlineData("05/11/2026", 2026, 11, 5)]
    [InlineData("5/11/2026", 2026, 11, 5)]
    [InlineData("18/11/2026", 2026, 11, 18)]
    [InlineData("2026-11-05", 2026, 11, 5)]
    [InlineData("  05/11/2026  ", 2026, 11, 5)]
    public void TryParseDateParsesDayMonthYearAndIsoWithoutSwappingDayAndMonth(
        string input, int year, int month, int day)
    {
        bool parsed = DateRangePicker.TryParseDate(input, out DateOnly result);

        Assert.True(parsed);
        Assert.Equal(new DateOnly(year, month, day), result);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("11/25/2026")]
    [InlineData("2026/11/05")]
    [InlineData("not-a-date")]
    public void TryParseDateRejectsUsOrderedAndMalformedDates(string input)
    {
        Assert.False(DateRangePicker.TryParseDate(input, out _));
    }

    [Fact]
    public void FormatDateOutputsCanonicalDayMonthYear()
    {
        Assert.Equal("05/11/2026", DateRangePicker.FormatDate(new DateOnly(2026, 11, 5)));
    }

    [Fact]
    public void PickerTemplateUsesDayMonthYearTooltipsAndWritesDayMonthYearOnSelection()
    {
        WpfTestApp.Run(() =>
        {
            var picker = new DateRangePicker
            {
                FromDate = "2026-11-05",
                ToDate = "2026-11-05",
                IsRangeEnabled = false,
                Style = (Style)System.Windows.Application.Current.FindResource(typeof(DateRangePicker)),
            };
            picker.ApplyTemplate();
            picker.Measure(new Size(400, 60));
            picker.Arrange(new Rect(0, 0, 400, 60));

            var fromInput = Assert.IsType<TextBox>(picker.Template.FindName("PART_FromInput", picker));
            var toInput = Assert.IsType<TextBox>(picker.Template.FindName("PART_ToInput", picker));
            var calendar = Assert.IsType<CalendarControl>(picker.Template.FindName("PART_Calendar", picker));

            Assert.Equal("dd/MM/yyyy", fromInput.ToolTip);
            Assert.Equal("dd/MM/yyyy", toInput.ToolTip);
            Assert.Equal(new DateTime(2026, 11, 5), calendar.SelectedDate);

            calendar.SelectedDate = new DateTime(2026, 11, 18);

            Assert.Equal("18/11/2026", picker.FromDate);
            Assert.Equal("18/11/2026", picker.ToDate);
        });
    }
}
