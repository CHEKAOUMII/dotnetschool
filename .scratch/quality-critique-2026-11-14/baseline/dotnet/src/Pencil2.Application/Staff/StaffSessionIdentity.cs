using System.Globalization;
using Pencil2.Application.Timetable;
using Pencil2.Domain.Teachers;

namespace Pencil2.Application.Staff;

public static class StaffSessionIdentity
{
    // Compensation stores one slot column, so afternoon H1 must be persisted as h5.
    public static string SlotKey(StaffLesson lesson) => GlobalSlotKey(lesson.SlotKey, lesson.Period);

    public static string SlotKey(CompensationSession session)
    {
        string? start = session.PeriodTime?.Split('-')[0].Trim();
        DayPeriod period = TimeOnly.TryParseExact(start, "HH:mm", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out TimeOnly time) && time.Hour >= 13
            ? DayPeriod.Afternoon
            : DayPeriod.Morning;
        return GlobalSlotKey(session.PeriodSlot, period);
    }

    private static string GlobalSlotKey(string slot, DayPeriod period)
    {
        if (!TimetableSlotNormalizer.TryNormalize(slot, period, out NormalizedSlot normalized, out _))
        {
            return slot.Trim().ToLowerInvariant();
        }

        int index = normalized.PeriodIndex + (normalized.Period == DayPeriod.Afternoon ? 4 : 0);
        return string.Create(CultureInfo.InvariantCulture, $"h{index}");
    }
}
