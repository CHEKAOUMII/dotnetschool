// M7 move-logic port: slot keys, consecutive periods, internal-gap detection.
// Spec: Electron js/shared/timetable-move-logic.js (pure helpers only; the
// renderer-wired validateMoveTarget/detectConflicts entry points stay out).
// TimetableSlots (labels + merge) and TeacherKeyResolver live beside this file.
namespace Pencil2.Application.Timetable;

public static class TimetableMoveLogic
{
    /// <summary>Period keys within a single half-day (morning and afternoon each hold H1-H4).</summary>
    public static readonly IReadOnlyList<string> Periods = new List<string> { "H1", "H2", "H3", "H4" };

    /// <summary>Joins day, period type and period into a "day|periodType|period" slot key.</summary>
    public static string BuildSlotKey(string day, string periodType, string period)
    {
        return string.Concat(day, "|", periodType, "|", period);
    }

    /// <summary>
    /// Consecutive period keys starting at <paramref name="periodStart"/>, length
    /// <paramref name="count"/>, clamped at H4. Unknown starts and non-positive
    /// counts yield an empty list. <paramref name="periodType"/> is accepted for
    /// call-site compatibility but intentionally unused (mirrors the JS quirk: a
    /// single drag never crosses the morning/afternoon boundary).
    /// </summary>
    public static IReadOnlyList<string> GetConsecutivePeriods(string? periodStart, int count, string? periodType = null)
    {
        _ = periodType;

        int startIndex = -1;
        for (int i = 0; i < Periods.Count; i++)
        {
            if (string.Equals(Periods[i], periodStart, StringComparison.Ordinal))
            {
                startIndex = i;
                break;
            }
        }

        if (startIndex < 0 || count <= 0)
        {
            return Array.Empty<string>();
        }

        List<string> result = new(count);
        for (int i = 0; i < count; i++)
        {
            int index = startIndex + i;
            if (index >= Periods.Count)
            {
                break;
            }

            result.Add(Periods[index]);
        }

        return result;
    }

    /// <summary>
    /// True when a day slice has an unoccupied slot strictly between the first
    /// and last occupied slots. Empty and single-lesson days have no gap.
    /// </summary>
    public static bool HasInternalGap(IReadOnlyList<bool> occupancy)
    {
        int firstIndex = -1;
        for (int i = 0; i < occupancy.Count; i++)
        {
            if (occupancy[i])
            {
                firstIndex = i;
                break;
            }
        }

        if (firstIndex < 0)
        {
            return false;
        }

        int lastIndex = -1;
        for (int i = occupancy.Count - 1; i >= 0; i--)
        {
            if (occupancy[i])
            {
                lastIndex = i;
                break;
            }
        }

        if (lastIndex <= firstIndex)
        {
            return false;
        }

        for (int i = firstIndex + 1; i < lastIndex; i++)
        {
            if (!occupancy[i])
            {
                return true;
            }
        }

        return false;
    }
}
