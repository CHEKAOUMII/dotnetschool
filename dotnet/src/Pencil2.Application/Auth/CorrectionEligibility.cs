using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;

namespace Pencil2.Application.Auth;

public static class CorrectionEligibility
{
    public static ActorContext RequireHistoricalCorrectionActor(
        ActorContext actor,
        AcademicWriteIntent intent,
        TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(intent);
        ArgumentNullException.ThrowIfNull(clock);
        string validatedYear = SchoolYearCalendar.ValidateSchoolYear(intent.SchoolYear);
        if (string.CompareOrdinal(validatedYear, SchoolYearCalendar.FromTimeProvider(clock)) >= 0)
        {
            throw new BusinessRuleException(
                "التصحيح مخصص للسنوات السابقة فقط.",
                AcademicWriteGuardErrorCodes.NonCurrentYear);
        }

        AccessPolicy.Require(actor, Capability.YearReopen);
        AccessPolicy.Require(actor, intent.Capability);
        AccessPolicy.RequireCycle(actor);
        return actor;
    }

    public static bool IsHistoricalSchoolYear(string? schoolYear, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        if (string.IsNullOrWhiteSpace(schoolYear))
        {
            return false;
        }

        try
        {
            string normalized = SchoolYearCalendar.ValidateSchoolYear(schoolYear);
            return string.CompareOrdinal(normalized, SchoolYearCalendar.FromTimeProvider(clock)) < 0;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    public static bool CanCorrectHistoricalYear(
        ActorContext? actor,
        AcademicWriteIntent intent,
        TimeProvider clock)
    {
        if (actor is null || intent is null || !IsHistoricalSchoolYear(intent.SchoolYear, clock))
        {
            return false;
        }

        return AccessPolicy.IsAllowed(actor, Capability.YearReopen)
            && AccessPolicy.IsAllowed(actor, intent.Capability);
    }
}
