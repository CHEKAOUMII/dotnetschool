using Pencil2.Application.Absences;
using Pencil2.Application.ImportCenter.Absences;
using Pencil2.Domain.Absences;
using Xunit;

namespace Pencil2.Application.Tests.ImportCenter;

/// <summary>
/// Pins the shared absence-row parse (F08): validator and committer must agree
/// on blank vs zero, half-blank resolution against the stored row, 0.5 day
/// steps, ranges and type labels.
/// </summary>
public sealed class AbsenceRowParserTests
{
    private static AbsenceDto Stored(double days, double hours) => new(
        Id: 1,
        StudentId: 1,
        StudentCode: "G100000001",
        FullName: null,
        Section: null,
        AbsenceDate: null,
        Month: "10",
        AbsenceType: AbsenceType.Justified,
        Hours: hours,
        Days: days,
        Reason: null,
        SchoolYear: "2025/2026",
        CycleCode: "secondary_collegial");

    [Fact]
    public void BothBlankCellsAreABlankEntry()
    {
        AbsenceEntryParsed entry = AbsenceRowParser.ParseEntry(AbsenceType.Justified, null, "  ");

        Assert.True(entry.IsBlank);
        Assert.True(entry.IsUsable);
        Assert.True(entry.DaysBlank);
        Assert.True(entry.HoursBlank);
    }

    [Fact]
    public void ExplicitZeroIsNotBlank()
    {
        AbsenceEntryParsed entry = AbsenceRowParser.ParseEntry(AbsenceType.Justified, "0", "0");

        Assert.False(entry.IsBlank);
        Assert.True(entry.IsUsable);
        Assert.Equal(0, entry.ResolveDays(Stored(2, 6)));
        Assert.Equal(0, entry.ResolveHours(Stored(2, 6)));
    }

    [Fact]
    public void HalfBlankDaysResolvesFromStoredRow()
    {
        AbsenceEntryParsed entry = AbsenceRowParser.ParseEntry(AbsenceType.Justified, null, "12");

        Assert.False(entry.IsBlank);
        Assert.Equal(2, entry.ResolveDays(Stored(2, 7)));
        Assert.Equal(12, entry.ResolveHours(Stored(2, 7)));
    }

    [Fact]
    public void HalfBlankHoursResolvesFromStoredRow()
    {
        AbsenceEntryParsed entry = AbsenceRowParser.ParseEntry(AbsenceType.Unjustified, "5", null);

        Assert.Equal(5, entry.ResolveDays(Stored(1, 4)));
        Assert.Equal(4, entry.ResolveHours(Stored(1, 4)));
    }

    [Fact]
    public void BlankSideWithoutStoredRowDefaultsToZero()
    {
        AbsenceEntryParsed entry = AbsenceRowParser.ParseEntry(AbsenceType.Justified, "3", null);

        Assert.Equal(3, entry.ResolveDays(null));
        Assert.Equal(0, entry.ResolveHours(null));
    }

    [Theory]
    [InlineData("1.3")]
    [InlineData("1.25")]
    [InlineData("-1")]
    [InlineData("abc")]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    public void InvalidDayValuesAreNotUsable(string days)
    {
        AbsenceEntryParsed entry = AbsenceRowParser.ParseEntry(AbsenceType.Justified, days, "2");

        Assert.False(entry.IsValidNumber);
        Assert.False(entry.IsUsable);
    }

    [Theory]
    [InlineData("31.5", "2")]
    [InlineData("1", "300.5")]
    [InlineData("1", "301")]
    public void OutOfRangeValuesAreValidNumbersButUnusable(string days, string hours)
    {
        AbsenceEntryParsed entry = AbsenceRowParser.ParseEntry(AbsenceType.Justified, days, hours);

        Assert.True(entry.IsValidNumber);
        Assert.True(entry.IsOutOfRange);
        Assert.False(entry.IsUsable);
    }

    [Theory]
    [InlineData("31", "300")]
    [InlineData("0.5", "0")]
    [InlineData("1,5", "2")]
    public void BoundaryAndDecimalCommaValuesAreAccepted(string days, string hours)
    {
        AbsenceEntryParsed entry = AbsenceRowParser.ParseEntry(AbsenceType.Justified, days, hours);

        Assert.True(entry.IsValidNumber);
        Assert.False(entry.IsOutOfRange);
        Assert.True(entry.IsUsable);
    }

    [Fact]
    public void ArabicIndicDigitsAreNormalizedBeforeParsing()
    {
        AbsenceEntryParsed entry = AbsenceRowParser.ParseEntry(AbsenceType.Justified, "١.٥", "٢");

        Assert.True(entry.IsValidNumber);
        Assert.Equal(1.5, entry.Days);
        Assert.Equal(2, entry.Hours);
    }

    [Theory]
    [InlineData("justified", AbsenceType.Justified)]
    [InlineData("مبرر", AbsenceType.Justified)]
    [InlineData("1", AbsenceType.Justified)]
    [InlineData("unjustified", AbsenceType.Unjustified)]
    [InlineData(null, AbsenceType.Unjustified)]
    [InlineData("", AbsenceType.Unjustified)]
    public void AbsenceTypeLabelsParseConsistently(string? text, AbsenceType expected)
    {
        Assert.Equal(expected, AbsenceRowParser.ParseAbsenceType(text));
    }

    [Fact]
    public void ExtractEntriesHonorsExplicitAbsenceTypeRow()
    {
        var values = new Dictionary<string, string?>
        {
            ["absence_type"] = "justified",
            ["days"] = "2",
            ["hours"] = "6",
        };

        AbsenceEntryParsed entry = Assert.Single(AbsenceRowParser.ExtractEntries(values));

        Assert.Equal(AbsenceType.Justified, entry.Type);
        Assert.Equal(2, entry.Days);
        Assert.Equal(6, entry.Hours);
    }

    [Fact]
    public void ExtractEntriesYieldsJustifiedThenUnjustifiedForMassarRow()
    {
        var values = new Dictionary<string, string?>
        {
            ["justified_days"] = "1",
            ["justified_hours"] = "2",
            ["unjustified_days"] = null,
            ["unjustified_hours"] = "4",
        };

        IReadOnlyList<AbsenceEntryParsed> entries = AbsenceRowParser.ExtractEntries(values);

        Assert.Equal(2, entries.Count);
        Assert.Equal(AbsenceType.Justified, entries[0].Type);
        Assert.Equal(AbsenceType.Unjustified, entries[1].Type);
        Assert.False(entries[1].IsBlank);
        Assert.True(entries[1].DaysBlank);
    }

    [Fact]
    public void StoredKeyIsCanonicalAcrossTrimAndCase()
    {
        Assert.Equal(
            AbsenceRowParser.StoredKey("g100000001", "10", AbsenceType.Justified),
            AbsenceRowParser.StoredKey(" G100000001 ", " 10 ", AbsenceType.Justified));
        Assert.NotEqual(
            AbsenceRowParser.StoredKey("G100000001", "10", AbsenceType.Justified),
            AbsenceRowParser.StoredKey("G100000001", "10", AbsenceType.Unjustified));
    }
}
