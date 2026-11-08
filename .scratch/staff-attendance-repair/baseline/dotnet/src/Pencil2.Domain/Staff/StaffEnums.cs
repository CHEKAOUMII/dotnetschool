// Shared staff/students reconstruction (§4): attendance-domain enums shared by
// staff-attendance, compensation-tracking and staff-daily-report. Legacy codes
// mirror staff_attendance.js / staff-attendance.js ("absence", "late",
// "full_day", "morning", "afternoon").
namespace Pencil2.Domain.Staff;

/// <summary>Daily staff-attendance record kind (legacy <c>type</c> column).</summary>
public enum AttendanceType
{
    Absence = 0,
    Late = 1,
}

/// <summary>Legacy string codes for <see cref="AttendanceType"/>.</summary>
public static class AttendanceTypeCodes
{
    public const string Absence = "absence";
    public const string Late = "late";

    public static string Format(AttendanceType type) => type switch
    {
        AttendanceType.Absence => Absence,
        AttendanceType.Late => Late,
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown attendance type."),
    };

    public static AttendanceType? Parse(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return null;
        }

        string normalized = code.Trim();
        if (string.Equals(normalized, Absence, StringComparison.OrdinalIgnoreCase))
        {
            return AttendanceType.Absence;
        }

        if (string.Equals(normalized, Late, StringComparison.OrdinalIgnoreCase))
        {
            return AttendanceType.Late;
        }

        return null;
    }
}

/// <summary>Half-day selector for absences (legacy <c>absence_period</c>).</summary>
public enum AbsencePeriod
{
    FullDay = 0,
    Morning = 1,
    Afternoon = 2,
}

/// <summary>Legacy string codes for <see cref="AbsencePeriod"/>.</summary>
public static class AbsencePeriodCodes
{
    public const string FullDay = "full_day";
    public const string Morning = "morning";
    public const string Afternoon = "afternoon";

    public static string Format(AbsencePeriod period) => period switch
    {
        AbsencePeriod.FullDay => FullDay,
        AbsencePeriod.Morning => Morning,
        AbsencePeriod.Afternoon => Afternoon,
        _ => throw new ArgumentOutOfRangeException(nameof(period), period, "Unknown absence period."),
    };

    public static AbsencePeriod? Parse(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return null;
        }

        string normalized = code.Trim();
        if (string.Equals(normalized, FullDay, StringComparison.OrdinalIgnoreCase))
        {
            return AbsencePeriod.FullDay;
        }

        if (string.Equals(normalized, Morning, StringComparison.OrdinalIgnoreCase))
        {
            return AbsencePeriod.Morning;
        }

        if (string.Equals(normalized, Afternoon, StringComparison.OrdinalIgnoreCase))
        {
            return AbsencePeriod.Afternoon;
        }

        return null;
    }
}
