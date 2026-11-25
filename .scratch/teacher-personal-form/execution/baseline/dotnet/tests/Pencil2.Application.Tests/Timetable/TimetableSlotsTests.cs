using Pencil2.Application.Timetable;
using Xunit;

namespace Pencil2.Application.Tests.Timetable;

/// <summary>Slot labels shared by the staff pages and the timetable editor.</summary>
public sealed class TimetableSlotsTests
{
    [Theory]
    [InlineData("h1", DayPeriod.Morning, "08:30-09:30")]
    [InlineData("h4", DayPeriod.Morning, "11:30-12:30")]
    [InlineData("h5", DayPeriod.Afternoon, "14:30-15:30")]
    [InlineData("h6", DayPeriod.Afternoon, "15:30-16:30")]
    [InlineData("h8", DayPeriod.Afternoon, "17:30-18:30")]
    public void GlobalSlotKeysMapToTheLegacyPeriodMap(
        string key, DayPeriod period, string expected) =>
        Assert.Equal(expected, TimetableSlots.SlotLabel(key, period));

    [Theory]
    [InlineData("H1", DayPeriod.Morning, "08:30-09:30")]
    [InlineData("H2", DayPeriod.Afternoon, "15:30-16:30")]
    [InlineData("H4", DayPeriod.Afternoon, "17:30-18:30")]
    public void PerPeriodKeysKeepThePeriodSpecificLabel(
        string key, DayPeriod period, string expected) =>
        Assert.Equal(expected, TimetableSlots.SlotLabel(key, period));

    [Fact]
    public void AfternoonGlobalKeysIgnoreThePassedPeriod()
    {
        // The Electron document stores afternoon lessons as h5..h8; the reader passes
        // DayPeriod.Afternoon but legacy PERIOD_MAP is authoritative for those keys.
        Assert.Equal("14:30-15:30", TimetableSlots.SlotLabel("h5", DayPeriod.Morning));
    }

    [Fact]
    public void UnknownKeysFallBackToTheRawKey()
    {
        Assert.Equal("x9", TimetableSlots.SlotLabel("x9", DayPeriod.Morning));
        Assert.Equal(string.Empty, TimetableSlots.SlotLabel(string.Empty, DayPeriod.Morning));
    }
}
