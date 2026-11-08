using Pencil2.Domain.Absences;
using Xunit;

namespace Pencil2.Domain.Tests.Absences;

public sealed class AbsenceDomainTests
{
    [Fact]
    public void BuildLadderReturnsEmptyWhenRungsAreEmpty()
    {
        IReadOnlyList<AnalyticsBand> bands = AbsenceAnalytics.BuildLadder(
            rungs: [],
            values: [5.0, 10.0, 15.0]);

        Assert.Empty(bands);
    }

    [Fact]
    public void BuildLadderAppliesDescendingOrderAndScaleMaxQuirk()
    {
        (string Key, double Min, string Label)[] unsortedRungs =
        [
            ("mid", 10.0, "10-15"),
            ("high", 15.0, "15-20"),
            ("low", 5.0, "5-10"),
        ];

        double[] values = [6.0, 12.0, 17.0, 19.0];

        IReadOnlyList<AnalyticsBand> bands = AbsenceAnalytics.BuildLadder(unsortedRungs, values, scaleMax: 20.0);

        Assert.Equal(3, bands.Count);

        // First band: Min 15.0, Max 20.0 (scaleMax), values: 17.0, 19.0 (2 items, 50%)
        AnalyticsBand highBand = bands[0];
        Assert.Equal("high", highBand.Key);
        Assert.Equal(15.0, highBand.Min);
        Assert.Equal(20.0, highBand.Max);
        Assert.Equal(2, highBand.Count);
        Assert.Equal(50.0, highBand.Ratio);

        // Second band: Min 10.0, Max = previousMin - 0.01 = 14.99, values: 12.0 (1 item, 25%)
        AnalyticsBand midBand = bands[1];
        Assert.Equal("mid", midBand.Key);
        Assert.Equal(10.0, midBand.Min);
        Assert.Equal(14.99, midBand.Max);
        Assert.Equal(1, midBand.Count);
        Assert.Equal(25.0, midBand.Ratio);

        // Third band: Min 5.0, Max = previousMin - 0.01 = 9.99, values: 6.0 (1 item, 25%)
        AnalyticsBand lowBand = bands[2];
        Assert.Equal("low", lowBand.Key);
        Assert.Equal(5.0, lowBand.Min);
        Assert.Equal(9.99, lowBand.Max);
        Assert.Equal(1, lowBand.Count);
        Assert.Equal(25.0, lowBand.Ratio);
    }

    [Fact]
    public void DisplayMaxLabelFormatsScaleMaxAndSubtractedLabels()
    {
        var topBand = new AnalyticsBand("top", "Top", 16.0, 20.0, 2, 50.0);
        var middleBand = new AnalyticsBand("mid", "Mid", 12.0, 15.99, 1, 25.0);

        string topLabel = AbsenceAnalytics.DisplayMaxLabel(topBand, scaleMax: 20.0);
        string middleLabel = AbsenceAnalytics.DisplayMaxLabel(middleBand, scaleMax: 20.0);

        Assert.Equal("20", topLabel);
        // (15.99 - 0.01) formatted to F2
        Assert.Equal("15.98", middleLabel);
    }

    [Fact]
    public void BucketRatiosUsesHalfOpenIntervals()
    {
        double[] sampleRatios = [0.0, 4.99, 5.0, 9.99, 10.0, 14.99, 15.0, 24.99, 25.0, 49.99, 50.0, 75.0];

        IReadOnlyList<AnalyticsBand> buckets = AbsenceAnalytics.BucketRatios(sampleRatios);

        Assert.Equal(6, buckets.Count);
        Assert.Equal(2, buckets[0].Count); // 0.0, 4.99 in [0, 5)
        Assert.Equal(2, buckets[1].Count); // 5.0, 9.99 in [5, 10)
        Assert.Equal(2, buckets[2].Count); // 10.0, 14.99 in [10, 15)
        Assert.Equal(2, buckets[3].Count); // 15.0, 24.99 in [15, 25)
        Assert.Equal(2, buckets[4].Count); // 25.0, 49.99 in [25, 50)
        Assert.Equal(2, buckets[5].Count); // 50.0, 75.0 in [50, infinity)
    }

    [Fact]
    public void BucketRatiosWithEmptyCollectionReturnsZeroCountsAndRatios()
    {
        IReadOnlyList<AnalyticsBand> buckets = AbsenceAnalytics.BucketRatios([]);

        Assert.Equal(6, buckets.Count);
        foreach (AnalyticsBand bucket in buckets)
        {
            Assert.Equal(0, bucket.Count);
            Assert.Equal(0.0, bucket.Ratio);
        }
    }

    [Theory]
    [InlineData(0.0, 100.0, 100.0)]
    [InlineData(25.0, 100.0, 75.0)]
    [InlineData(100.0, 100.0, 0.0)]
    [InlineData(150.0, 100.0, 0.0)]
    [InlineData(0.0, 0.0, 100.0)]
    [InlineData(5.0, 0.0, 0.0)]
    public void AttendanceRateComputesPercentageWithGuards(double absentHours, double expectedHours, double expectedRate)
    {
        double rate = AbsenceAnalytics.AttendanceRate(absentHours, expectedHours);
        Assert.Equal(expectedRate, rate);
    }

    [Theory]
    [InlineData(100, 30, 70)]
    [InlineData(50, 50, 0)]
    [InlineData(20, 30, 0)]
    [InlineData(0, 0, 0)]
    [InlineData(-5, 10, 0)]
    public void ZeroAbsenceCountGuardsNegativeValues(int studentPool, int absentCount, int expectedZeroAbsenceCount)
    {
        int actual = AbsenceAnalytics.ZeroAbsenceCount(studentPool, absentCount);
        Assert.Equal(expectedZeroAbsenceCount, actual);
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("   ", true)]
    [InlineData("1", true)]
    [InlineData("12", true)]
    [InlineData("0", false)]
    [InlineData("13", false)]
    [InlineData("-1", false)]
    [InlineData("2026-01", true)]
    [InlineData("2026-12", true)]
    [InlineData("2026-00", false)]
    [InlineData("2026-13", false)]
    [InlineData("2026/05", false)]
    [InlineData("سنوي", true)]
    [InlineData("annuel", true)]
    [InlineData("annual", true)]
    [InlineData("ANNUEL", true)]
    [InlineData("  سنوي  ", true)]
    [InlineData("invalid", false)]
    public void AbsenceMonthIsValidAcceptsExpectedFormats(string? input, bool expectedValid)
    {
        bool actual = AbsenceMonth.IsValid(input);
        Assert.Equal(expectedValid, actual);
    }

    [Theory]
    [InlineData("2026-13")]
    [InlineData("0")]
    [InlineData("invalid")]
    public void AbsenceMonthValidateThrowsOnInvalidFormat(string invalidMonth)
    {
        Assert.Throws<ArgumentException>(() => AbsenceMonth.Validate(invalidMonth));
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData("", "")]
    [InlineData("   ", "")]
    [InlineData("سنوي", AbsenceMonth.AnnualCanonical)]
    [InlineData("annuel", AbsenceMonth.AnnualCanonical)]
    [InlineData("annual", AbsenceMonth.AnnualCanonical)]
    [InlineData("ANNUEL", AbsenceMonth.AnnualCanonical)]
    [InlineData("2026-01", "1")]
    [InlineData("2026-09", "9")]
    [InlineData("2026-12", "12")]
    [InlineData("2024-13", "2024-13")]
    [InlineData("5", "5")]
    [InlineData(" 08 ", "8")]
    [InlineData("other-text", "other-text")]
    public void AbsenceMonthCanonicalizeCollapsesToExpectedStandard(string? input, string expected)
    {
        string actual = AbsenceMonth.Canonicalize(input);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void ExpandThrowsWhenEndIsBeforeStart()
    {
        DateOnly start = new(2026, 10, 15);
        DateOnly end = new(2026, 10, 14);

        Assert.Throws<ArgumentException>(() => AbsenceRanges.Expand(start, end));
    }

    [Fact]
    public void ExpandSingleDayExcludesSunday()
    {
        // 2026-10-11 is Sunday
        DateOnly sunday = new(2026, 10, 11);
        IReadOnlyList<ExpandedAbsenceDay> sundayResult = AbsenceRanges.Expand(sunday, sunday);
        Assert.Empty(sundayResult);

        // 2026-10-12 is Monday
        DateOnly monday = new(2026, 10, 12);
        IReadOnlyList<ExpandedAbsenceDay> mondayResult = AbsenceRanges.Expand(monday, monday);
        ExpandedAbsenceDay single = Assert.Single(mondayResult);
        Assert.Equal(monday, single.Date);
        Assert.Equal("2026-10", single.MonthKey);
    }

    [Fact]
    public void ExpandExcludesExplicitHolidaysAndSundays()
    {
        DateOnly start = new(2026, 10, 12); // Monday
        DateOnly end = new(2026, 10, 18);   // Sunday
        HashSet<DateOnly> holidays = [new DateOnly(2026, 10, 14)]; // Wednesday holiday

        IReadOnlyList<ExpandedAbsenceDay> days = AbsenceRanges.Expand(start, end, holidays);

        // Expected days: 12 (Mon), 13 (Tue), 15 (Thu), 16 (Fri), 17 (Sat). 14 (Holiday) and 18 (Sun) skipped.
        Assert.Equal(5, days.Count);
        Assert.Equal(new DateOnly(2026, 10, 12), days[0].Date);
        Assert.Equal(new DateOnly(2026, 10, 13), days[1].Date);
        Assert.Equal(new DateOnly(2026, 10, 15), days[2].Date);
        Assert.Equal(new DateOnly(2026, 10, 16), days[3].Date);
        Assert.Equal(new DateOnly(2026, 10, 17), days[4].Date);
    }

    [Fact]
    public void ExpandCrossesMonthBoundarySplittingMonthKeys()
    {
        DateOnly start = new(2026, 10, 30); // Friday
        DateOnly end = new(2026, 11, 3);    // Tuesday

        IReadOnlyList<ExpandedAbsenceDay> days = AbsenceRanges.Expand(start, end);

        // 2026-10-30 (Fri) -> "2026-10"
        // 2026-10-31 (Sat) -> "2026-10"
        // 2026-11-01 (Sun) -> skipped
        // 2026-11-02 (Mon) -> "2026-11"
        // 2026-11-03 (Tue) -> "2026-11"
        Assert.Equal(4, days.Count);
        Assert.Equal("2026-10", days[0].MonthKey);
        Assert.Equal("2026-10", days[1].MonthKey);
        Assert.Equal("2026-11", days[2].MonthKey);
        Assert.Equal("2026-11", days[3].MonthKey);
    }

    [Fact]
    public void MergeOverlapsMergesOverlappingAndAdjacentRanges()
    {
        (DateOnly Start, DateOnly End)[] ranges =
        [
            (new DateOnly(2026, 10, 10), new DateOnly(2026, 10, 15)),
            (new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 5)),
            (new DateOnly(2026, 10, 6), new DateOnly(2026, 10, 8)), // Adjacent to 1..5
            (new DateOnly(2026, 10, 12), new DateOnly(2026, 10, 18)), // Overlaps 10..15
        ];

        IReadOnlyList<(DateOnly Start, DateOnly End)> merged = AbsenceRanges.MergeOverlaps(ranges);

        Assert.Equal(2, merged.Count);
        Assert.Equal(new DateOnly(2026, 10, 1), merged[0].Start);
        Assert.Equal(new DateOnly(2026, 10, 8), merged[0].End);
        Assert.Equal(new DateOnly(2026, 10, 10), merged[1].Start);
        Assert.Equal(new DateOnly(2026, 10, 18), merged[1].End);
    }

    [Fact]
    public void MergeOverlapsThrowsWhenAnyRangeHasEndBeforeStart()
    {
        (DateOnly Start, DateOnly End)[] invalidRanges =
        [
            (new DateOnly(2026, 10, 5), new DateOnly(2026, 10, 1)),
        ];

        Assert.Throws<ArgumentException>(() => AbsenceRanges.MergeOverlaps(invalidRanges));
    }

    [Fact]
    public void GroupByMonthPreservesChronologicalOrder()
    {
        ExpandedAbsenceDay[] days =
        [
            new(new DateOnly(2026, 11, 2), "2026-11"),
            new(new DateOnly(2026, 10, 30), "2026-10"),
            new(new DateOnly(2026, 10, 31), "2026-10"),
            new(new DateOnly(2026, 11, 3), "2026-11"),
        ];

        IReadOnlyDictionary<string, IReadOnlyList<DateOnly>> grouped = AbsenceRanges.GroupByMonth(days);

        Assert.Equal(2, grouped.Count);
        Assert.True(grouped.ContainsKey("2026-10"));
        Assert.True(grouped.ContainsKey("2026-11"));

        IReadOnlyList<DateOnly> oct = grouped["2026-10"];
        Assert.Equal(2, oct.Count);
        Assert.Equal(new DateOnly(2026, 10, 30), oct[0]);
        Assert.Equal(new DateOnly(2026, 10, 31), oct[1]);

        IReadOnlyList<DateOnly> nov = grouped["2026-11"];
        Assert.Equal(2, nov.Count);
        Assert.Equal(new DateOnly(2026, 11, 2), nov[0]);
        Assert.Equal(new DateOnly(2026, 11, 3), nov[1]);
    }

    [Theory]
    [InlineData("justified", AbsenceType.Justified)]
    [InlineData("JUSTIFIED", AbsenceType.Justified)]
    [InlineData("  justified  ", AbsenceType.Justified)]
    [InlineData("unjustified", AbsenceType.Unjustified)]
    [InlineData("UNJUSTIFIED", AbsenceType.Unjustified)]
    [InlineData(null, AbsenceType.Unjustified)]
    [InlineData("other", AbsenceType.Unjustified)]
    public void AbsenceTypeTextRoundTripsJustifiedAndUnjustified(string? text, AbsenceType expectedType)
    {
        AbsenceType parsed = AbsenceTypeText.Parse(text);
        Assert.Equal(expectedType, parsed);

        string serialized = AbsenceTypeText.ToText(expectedType);
        Assert.Equal(expectedType == AbsenceType.Justified ? AbsenceTypeText.Justified : AbsenceTypeText.Unjustified, serialized);
    }

    [Fact]
    public void MonthlyAbsenceWriteDefaultConstructorInitializesExpectedState()
    {
        var write = new MonthlyAbsenceWrite();

        Assert.Equal(string.Empty, write.StudentCode);
        Assert.Equal(string.Empty, write.Month);
        Assert.Equal(AbsenceType.Unjustified, write.AbsenceType);
        Assert.Equal(0.0, write.Days);
        Assert.Equal(0.0, write.Hours);
        Assert.False(write.IsCleared);
    }

    [Fact]
    public void MonthlyAbsenceImportResultInitializesCounts()
    {
        var result = new MonthlyAbsenceImportResult(Applied: 10, Cleared: 2, Skipped: 3);

        Assert.Equal(10, result.Applied);
        Assert.Equal(2, result.Cleared);
        Assert.Equal(3, result.Skipped);
    }
}
