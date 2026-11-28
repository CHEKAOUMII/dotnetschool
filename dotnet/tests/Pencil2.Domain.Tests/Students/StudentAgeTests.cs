using System;
using System.Globalization;
using Pencil2.Domain.Students;
using Xunit;

namespace Pencil2.Domain.Tests.Students;

public sealed class StudentAgeTests
{
    [Theory]
    // Leap day birthday: 2012-02-29
    // Non-leap year 2026: on Feb 28 age is 13, on March 1 age is 14
    [InlineData("2012-02-29", "2026-02-28", 13)]
    [InlineData("2012-02-29", "2026-03-01", 14)]
    // Leap year 2024: on Feb 28 age is 11, on Feb 29 age is 12, on March 1 age is 12
    [InlineData("2012-02-29", "2024-02-28", 11)]
    [InlineData("2012-02-29", "2024-02-29", 12)]
    [InlineData("2012-02-29", "2024-03-01", 12)]
    // Standard birthday: 2010-06-15
    [InlineData("2010-06-15", "2024-06-14", 13)]
    [InlineData("2010-06-15", "2024-06-15", 14)]
    [InlineData("2010-06-15", "2024-06-16", 14)]
    // Same year or future
    [InlineData("2024-01-01", "2024-06-01", 0)]
    [InlineData("2025-01-01", "2024-01-01", 0)]
    public void AgeAtCalculatesAccurateYearsIncludingLeapYears(string birthDateStr, string onStr, int expectedAge)
    {
        DateOnly birthDate = DateOnly.Parse(birthDateStr, CultureInfo.InvariantCulture);
        DateOnly on = DateOnly.Parse(onStr, CultureInfo.InvariantCulture);

        int actualAge = StudentAge.AgeAt(birthDate, on);

        Assert.Equal(expectedAge, actualAge);
    }

    [Fact]
    public void SchoolYearUsesStableEndOfStartYearReferenceDate()
    {
        Assert.True(StudentAge.TryParseStartYear("2024/2025", out int year));
        Assert.Equal(2024, year);
        Assert.Equal(new DateOnly(2024, 12, 31), StudentAge.ReferenceDateForSchoolYear("2024/2025"));
        Assert.False(StudentAge.TryParseStartYear("2024", out _));
    }
}
