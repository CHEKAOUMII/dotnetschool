namespace Pencil2.Application.Timetable;

public readonly record struct NormalizedSlot(
    DayPeriod Period,
    string SlotKey,
    int PeriodIndex)
{
    public override string ToString() => $"{Period} {SlotKey}";
}

/// <summary>
/// Normalizes half-day timetable slots (Morning H1..H4, Afternoon H1..H4).
/// Converts legacy global keys h1..h8 / H1..H8 where h5..h8 map to Afternoon H1..H4,
/// and warns/fails visibly on invalid slot keys.
/// </summary>
public static class TimetableSlotNormalizer
{
    public static readonly IReadOnlyList<string> ValidSlots = ["H1", "H2", "H3", "H4"];

    public static bool TryNormalize(
        string? slotKey,
        DayPeriod? periodContext,
        out NormalizedSlot normalized,
        out string? errorMessage)
    {
        if (string.IsNullOrWhiteSpace(slotKey))
        {
            normalized = default;
            errorMessage = "Slot key cannot be empty or whitespace.";
            return false;
        }

        string trimmed = slotKey.Trim();
        if (trimmed.Length != 2
            || (trimmed[0] is not 'h' and not 'H')
            || !char.IsAsciiDigit(trimmed[1]))
        {
            normalized = default;
            errorMessage = $"Invalid slot key '{slotKey}'. Supported slot keys are H1..H4 (or legacy global H1..H8).";
            return false;
        }

        int number = trimmed[1] - '0';
        if (number is < 1 or > 8)
        {
            normalized = default;
            errorMessage = $"Slot key '{slotKey}' number {number} is out of range. Supported numbers are 1..4 (or 1..8 for legacy global slots).";
            return false;
        }

        if (number <= 4)
        {
            DayPeriod period = periodContext ?? DayPeriod.Morning;
            string key = $"H{number}";
            normalized = new NormalizedSlot(period, key, number);
            errorMessage = null;
            return true;
        }

        // Global legacy afternoon hours: 5..8 map to Afternoon H1..H4
        int afternoonIndex = number - 4;
        string afternoonKey = $"H{afternoonIndex}";
        normalized = new NormalizedSlot(DayPeriod.Afternoon, afternoonKey, afternoonIndex);
        errorMessage = null;
        return true;
    }

    public static NormalizedSlot Normalize(string? slotKey, DayPeriod? periodContext = null)
    {
        if (TryNormalize(slotKey, periodContext, out NormalizedSlot normalized, out string? error))
        {
            return normalized;
        }

        throw new TimetableSlotException(error!);
    }

    /// <summary>
    /// Checks whether a given string is a valid slot key ("H1".."H4", case-insensitive).
    /// </summary>
    public static bool IsHalfDaySlotKey(string? slotKey)
    {
        if (string.IsNullOrWhiteSpace(slotKey) || slotKey.Length != 2)
        {
            return false;
        }

        char h = slotKey[0];
        char d = slotKey[1];
        return (h is 'h' or 'H') && (d is >= '1' and <= '4');
    }
}
