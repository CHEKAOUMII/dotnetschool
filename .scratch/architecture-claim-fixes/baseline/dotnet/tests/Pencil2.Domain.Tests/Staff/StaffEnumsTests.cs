using Pencil2.Domain.Staff;
using Xunit;

namespace Pencil2.Domain.Tests.Staff;

public sealed class StaffEnumsTests
{
    [Theory]
    [InlineData(AttendanceType.Absence, "absence")]
    [InlineData(AttendanceType.Late, "late")]
    public void AttendanceTypeRoundTripsLegacyCodes(AttendanceType type, string code)
    {
        Assert.Equal(code, AttendanceTypeCodes.Format(type));
        Assert.Equal(type, AttendanceTypeCodes.Parse(code));
    }

    [Theory]
    [InlineData(AbsencePeriod.FullDay, "full_day")]
    [InlineData(AbsencePeriod.Morning, "morning")]
    [InlineData(AbsencePeriod.Afternoon, "afternoon")]
    public void AbsencePeriodRoundTripsLegacyCodes(AbsencePeriod period, string code)
    {
        Assert.Equal(code, AbsencePeriodCodes.Format(period));
        Assert.Equal(period, AbsencePeriodCodes.Parse(code));
    }

    [Fact]
    public void ParseIsNullSafeAndTrims()
    {
        Assert.Null(AttendanceTypeCodes.Parse(null));
        Assert.Null(AttendanceTypeCodes.Parse("  "));
        Assert.Null(AbsencePeriodCodes.Parse("unknown"));
        Assert.Equal(AbsencePeriod.Morning, AbsencePeriodCodes.Parse("  MORNING "));
    }
}
