using Pencil2.Infrastructure.Importer;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Importer;

public sealed class TimestampNormalizerTests
{
    [Fact]
    public void EpochMsInWindowConvertsToIsoUtc()
    {
        string? text = TimestampNormalizer.Normalize(1700000000000L, out string? rejectReason);
        Assert.Equal("2023-11-14T22:13:20.000Z", text);
        Assert.Null(rejectReason);
    }

    [Fact]
    public void EpochMsOutOfWindowRejects()
    {
        string? text = TimestampNormalizer.Normalize(0L, out string? rejectReason);
        Assert.Null(text);
        Assert.NotNull(rejectReason);
    }

    [Fact]
    public void SqliteTimestampTextNormalizesToUtc()
    {
        string? text = TimestampNormalizer.Normalize("2024-01-15 10:30:00", out string? _);
        Assert.Equal("2024-01-15T10:30:00.000Z", text);
    }

    [Fact]
    public void NullYieldsNullWithoutReject()
    {
        string? text = TimestampNormalizer.Normalize(null, out string? rejectReason);
        Assert.Null(text);
        Assert.Null(rejectReason);
    }

    [Fact]
    public void UnparseableYieldsRejectReason()
    {
        string? text = TimestampNormalizer.Normalize("not-a-date", out string? rejectReason);
        Assert.Null(text);
        Assert.NotNull(rejectReason);
    }

    [Theory]
    [InlineData("2010-05-13", "2010-05-13")]
    [InlineData("2010/5/3", "2010-05-03")]
    [InlineData("2010-05-13 08:30:00", "2010-05-13")]
    [InlineData("2010-05-13T08:30:00.000Z", "2010-05-13")]
    public void DateValuesNormalizeToCalendarDate(string raw, string expected)
    {
        string? text = TimestampNormalizer.NormalizeDate(raw, out string? rejectReason);

        Assert.Equal(expected, text);
        Assert.Null(rejectReason);
    }

    [Fact]
    public void AmbiguousOrUnparseableDateRejectsInsteadOfGuessing()
    {
        string? slash = TimestampNormalizer.NormalizeDate("13/05/2010", out string? slashReason);
        string? garbage = TimestampNormalizer.NormalizeDate("not-a-date", out string? garbageReason);

        Assert.Null(slash);
        Assert.NotNull(slashReason);
        Assert.Null(garbage);
        Assert.NotNull(garbageReason);
    }

    [Fact]
    public void NullDateYieldsNullWithoutReject()
    {
        string? text = TimestampNormalizer.NormalizeDate(null, out string? rejectReason);

        Assert.Null(text);
        Assert.Null(rejectReason);
    }
}
