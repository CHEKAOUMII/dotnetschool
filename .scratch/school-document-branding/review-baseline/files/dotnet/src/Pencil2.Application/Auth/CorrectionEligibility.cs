using Pencil2.Domain.Calendar;

namespace Pencil2.Application.Auth;

public static class CorrectionEligibility
{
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
