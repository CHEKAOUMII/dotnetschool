using Pencil2.Application.Timetable;
using Xunit;

namespace Pencil2.Application.Tests.Timetable;

public sealed class TimetableSpanAndSlotTests
{
    [Theory]
    [InlineData("H1", DayPeriod.Morning, DayPeriod.Morning, "H1", 1)]
    [InlineData("h1", DayPeriod.Morning, DayPeriod.Morning, "H1", 1)]
    [InlineData("H2", DayPeriod.Morning, DayPeriod.Morning, "H2", 2)]
    [InlineData("H3", DayPeriod.Morning, DayPeriod.Morning, "H3", 3)]
    [InlineData("H4", DayPeriod.Morning, DayPeriod.Morning, "H4", 4)]
    [InlineData("H1", DayPeriod.Afternoon, DayPeriod.Afternoon, "H1", 1)]
    [InlineData("H4", DayPeriod.Afternoon, DayPeriod.Afternoon, "H4", 4)]
    public void StandardHalfDaySlotsNormalizeAccurately(
        string inputSlot,
        DayPeriod inputPeriod,
        DayPeriod expectedPeriod,
        string expectedSlot,
        int expectedIndex)
    {
        NormalizedSlot slot = TimetableSlotNormalizer.Normalize(inputSlot, inputPeriod);
        Assert.Equal(expectedPeriod, slot.Period);
        Assert.Equal(expectedSlot, slot.SlotKey);
        Assert.Equal(expectedIndex, slot.PeriodIndex);
    }

    [Theory]
    [InlineData("H5", DayPeriod.Morning, "H1", 1)]
    [InlineData("h5", DayPeriod.Morning, "H1", 1)]
    [InlineData("H6", DayPeriod.Morning, "H2", 2)]
    [InlineData("h6", DayPeriod.Afternoon, "H2", 2)]
    [InlineData("H7", DayPeriod.Morning, "H3", 3)]
    [InlineData("h7", DayPeriod.Afternoon, "H3", 3)]
    [InlineData("H8", DayPeriod.Morning, "H4", 4)]
    [InlineData("h8", DayPeriod.Afternoon, "H4", 4)]
    public void LegacyGlobalSlotsMapToAfternoonHalfDay(
        string inputSlot,
        DayPeriod inputPeriod,
        string expectedSlot,
        int expectedIndex)
    {
        NormalizedSlot slot = TimetableSlotNormalizer.Normalize(inputSlot, inputPeriod);
        Assert.Equal(DayPeriod.Afternoon, slot.Period);
        Assert.Equal(expectedSlot, slot.SlotKey);
        Assert.Equal(expectedIndex, slot.PeriodIndex);
    }

    [Theory]
    [InlineData("H0")]
    [InlineData("h0")]
    [InlineData("H9")]
    [InlineData("h9")]
    [InlineData("H10")]
    [InlineData("P1")]
    [InlineData("invalid")]
    [InlineData("")]
    [InlineData(null)]
    public void InvalidSlotKeysFailVisibly(string? invalidSlot)
    {
        Assert.False(TimetableSlotNormalizer.TryNormalize(invalidSlot, DayPeriod.Morning, out _, out string? error));
        Assert.NotNull(error);

        TimetableSlotException ex = Assert.Throws<TimetableSlotException>(
            () => TimetableSlotNormalizer.Normalize(invalidSlot, DayPeriod.Morning));
        Assert.Contains(invalidSlot ?? string.Empty, ex.Message);
    }

    [Theory]
    [InlineData("الاثنين", "الاثنين", DayOfWeek.Monday, 0)]
    [InlineData("الثلاثاء", "الثلاثاء", DayOfWeek.Tuesday, 1)]
    [InlineData("الأربعاء", "الأربعاء", DayOfWeek.Wednesday, 2)]
    [InlineData("الخميس", "الخميس", DayOfWeek.Thursday, 3)]
    [InlineData("الجمعة", "الجمعة", DayOfWeek.Friday, 4)]
    [InlineData("السبت", "السبت", DayOfWeek.Saturday, 5)]
    [InlineData("الأحد", "الأحد", DayOfWeek.Sunday, 6)]
    [InlineData("monday", "الاثنين", DayOfWeek.Monday, 0)]
    [InlineData("saturday", "السبت", DayOfWeek.Saturday, 5)]
    public void DayNormalizationHandlesStandardMoroccanWeekAndAliases(
        string input,
        string expectedArabic,
        DayOfWeek expectedDayOfWeek,
        int expectedIndex)
    {
        Assert.True(TimetableDays.TryNormalizeDay(input, out string normalizedArabic, out DayOfWeek dayOfWeek));
        Assert.Equal(expectedArabic, normalizedArabic);
        Assert.Equal(expectedDayOfWeek, dayOfWeek);
        Assert.Equal(expectedIndex, TimetableDays.DayIndex(expectedArabic));
        Assert.True(TimetableDays.IsKnownDay(input));
    }

    [Fact]
    public void UnrecognizedDayFailsVisibly()
    {
        Assert.False(TimetableDays.TryNormalizeDay("not-a-day", out _, out _));
        Assert.False(TimetableDays.IsKnownDay("not-a-day"));

        TimetableSpanException ex = Assert.Throws<TimetableSpanException>(
            () => TimetableDays.NormalizeDay("not-a-day"));
        Assert.Contains("not-a-day", ex.Message);
    }

    [Theory]
    [InlineData("H1", 1, new[] { "H1" })]
    [InlineData("H1", 2, new[] { "H1", "H2" })]
    [InlineData("H1", 3, new[] { "H1", "H2", "H3" })]
    [InlineData("H1", 4, new[] { "H1", "H2", "H3", "H4" })]
    [InlineData("H2", 1, new[] { "H2" })]
    [InlineData("H2", 2, new[] { "H2", "H3" })]
    [InlineData("H2", 3, new[] { "H2", "H3", "H4" })]
    [InlineData("H3", 1, new[] { "H3" })]
    [InlineData("H3", 2, new[] { "H3", "H4" })]
    [InlineData("H4", 1, new[] { "H4" })]
    public void ValidActivitySpansDoNotClampAndComputeAccurateSlotKeys(
        string startSlot,
        int duration,
        string[] expectedSlots)
    {
        var span = TimetableSpan.Create("الاثنين", DayPeriod.Morning, startSlot, duration);
        Assert.Equal("الاثنين", span.Day);
        Assert.Equal(DayPeriod.Morning, span.Period);
        Assert.Equal(startSlot, span.StartSlot);
        Assert.Equal(duration, span.Duration);
        Assert.Equal(expectedSlots[^1], span.EndSlot);
        Assert.Equal(expectedSlots, span.SlotKeys);
    }

    [Theory]
    [InlineData("H4", 2, 5)]
    [InlineData("H3", 3, 5)]
    [InlineData("H2", 4, 5)]
    [InlineData("H4", 3, 6)]
    public void ActivitySpansExceedingH4FailVisiblyWithoutSilentClamping(
        string startSlot,
        int duration,
        int expectedOverflowPeriod)
    {
        TimetableSpanException ex = Assert.Throws<TimetableSpanException>(
            () => TimetableSpan.Create("الاثنين", DayPeriod.Morning, startSlot, duration));

        Assert.Contains("overflows half-day", ex.Message);
        Assert.Contains($"H{expectedOverflowPeriod}", ex.Message);
        Assert.Contains("Lessons cannot cross midday", ex.Message);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(-4)]
    public void NonPositiveDurationFailsVisibly(int invalidDuration)
    {
        TimetableSpanException ex = Assert.Throws<TimetableSpanException>(
            () => TimetableSpan.Create("الاثنين", DayPeriod.Morning, "H1", invalidDuration));

        Assert.Contains("greater than or equal to 1", ex.Message);
    }

    [Fact]
    public void MiddayCrossingRejectedWhenSlotKeyMismatchesPeriod()
    {
        // Legacy H5 belongs to Afternoon; passing DayPeriod.Morning must fail
        TimetableSpanException ex = Assert.Throws<TimetableSpanException>(
            () => TimetableSpan.Create("الاثنين", DayPeriod.Morning, "H5", 1));

        Assert.Contains("cross midday", ex.Message);
    }

    [Fact]
    public void SpansCorrectlyDetectOverlaps()
    {
        var spanA = TimetableSpan.Create("الاثنين", DayPeriod.Morning, "H1", 2); // H1, H2
        var spanB = TimetableSpan.Create("الاثنين", DayPeriod.Morning, "H2", 2); // H2, H3
        var spanC = TimetableSpan.Create("الاثنين", DayPeriod.Morning, "H3", 2); // H3, H4
        var spanD = TimetableSpan.Create("الاثنين", DayPeriod.Afternoon, "H1", 2); // Afternoon
        var spanE = TimetableSpan.Create("الثلاثاء", DayPeriod.Morning, "H1", 2); // Tuesday

        Assert.True(spanA.Overlaps(spanB)); // Overlap at H2
        Assert.False(spanA.Overlaps(spanC)); // H1..H2 vs H3..H4 -> no overlap
        Assert.False(spanA.Overlaps(spanD)); // Morning vs Afternoon -> no overlap
        Assert.False(spanA.Overlaps(spanE)); // Monday vs Tuesday -> no overlap
    }
}
