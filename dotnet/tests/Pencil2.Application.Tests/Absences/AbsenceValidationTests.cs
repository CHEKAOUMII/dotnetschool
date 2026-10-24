using Pencil2.Application.Absences;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Common;
using Xunit;

namespace Pencil2.Application.Tests.Absences;

public sealed class AbsenceValidationTests
{
    [Fact]
    public void AbsenceValidationExceptionInheritsUserFacingException()
    {
        var ex = new AbsenceValidationException("error message", "SOME_CODE");
        Assert.True(ex is UserFacingException);
        Assert.Equal("error message", ex.Message);
        Assert.Equal("SOME_CODE", ex.Code);
    }

    [Fact]
    public void ValidateRowWithInvalidMonthThrowsAbsenceValidationExceptionWithInvalidMonthCode()
    {
        var absence = new Absence
        {
            StudentCode = "ST-1",
            SchoolYear = "2024-2025",
            Month = "2024-13",
            AbsenceType = AbsenceType.Unjustified,
        };

        var ex = Assert.Throws<AbsenceValidationException>(() => AbsenceService.ValidateRow(absence));
        Assert.Equal("INVALID_MONTH", ex.Code);
        Assert.Equal("month: صيغة الشهر غير صحيحة (رقم 1-12 أو YYYY-MM أو «سنوي»)", ex.Message);
    }
}
