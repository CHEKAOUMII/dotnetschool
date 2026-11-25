namespace Pencil2.Application.Timetable;

/// <summary>
/// Explicit timetable activity span: day, half-day period, start slot (H1..H4), and duration.
/// Enforces that activities never cross midday, jump days, or overflow past H4.
/// </summary>
public sealed record TimetableSpan
{
    public string Day { get; }
    public DayOfWeek DayOfWeek { get; }
    public DayPeriod Period { get; }
    public string StartSlot { get; }
    public int StartPeriodIndex { get; }
    public int Duration { get; }
    public int EndPeriodIndex => StartPeriodIndex + Duration - 1;
    public string EndSlot => $"H{EndPeriodIndex}";
    public IReadOnlyList<string> SlotKeys { get; }

    public TimetableSpan(
        string day,
        DayPeriod period,
        string startSlot,
        int duration)
    {
        if (duration <= 0)
        {
            throw new TimetableSpanException(
                $"Activity duration must be greater than or equal to 1 period, but received {duration}.");
        }

        string normalizedDay = TimetableDays.NormalizeDay(day);
        NormalizedSlot normalizedSlot = TimetableSlotNormalizer.Normalize(startSlot, period);

        if (normalizedSlot.Period != period)
        {
            throw new TimetableSpanException(
                $"Start slot '{startSlot}' belongs to period '{normalizedSlot.Period}', but span specifies '{period}'. Spans cannot cross midday boundaries.");
        }

        int startIndex = normalizedSlot.PeriodIndex;
        int endIndex = startIndex + duration - 1;

        if (endIndex > 4)
        {
            throw new TimetableSpanException(
                $"Activity span overflows half-day: starts at {normalizedSlot.SlotKey} with duration {duration} period(s), ending at period H{endIndex}. Lessons cannot cross midday or exceed 4 periods per half-day.");
        }

        Day = normalizedDay;
        DayOfWeek = TimetableDays.ToDayOfWeek(normalizedDay);
        Period = period;
        StartSlot = normalizedSlot.SlotKey;
        StartPeriodIndex = startIndex;
        Duration = duration;

        var slots = new List<string>(duration);
        for (int i = 0; i < duration; i++)
        {
            slots.Add($"H{startIndex + i}");
        }
        SlotKeys = slots;
    }

    private TimetableSpan(
        string day,
        DayOfWeek dayOfWeek,
        DayPeriod period,
        string startSlot,
        int startPeriodIndex,
        int duration,
        IReadOnlyList<string> slotKeys)
    {
        Day = day;
        DayOfWeek = dayOfWeek;
        Period = period;
        StartSlot = startSlot;
        StartPeriodIndex = startPeriodIndex;
        Duration = duration;
        SlotKeys = slotKeys;
    }

    public static TimetableSpan Create(
        string day,
        DayPeriod period,
        string startSlot,
        int duration = 1) =>
        new(day, period, startSlot, duration);

    /// <summary>
    /// Attempts to create a valid <see cref="TimetableSpan"/>.
    /// Returns false with an error message instead of throwing if validation fails.
    /// </summary>
    public static bool TryCreate(
        string? day,
        DayPeriod period,
        string? startSlot,
        int duration,
        out TimetableSpan? span,
        out string? errorMessage)
    {
        if (duration <= 0)
        {
            span = null;
            errorMessage = $"Activity duration must be greater than or equal to 1 period, but received {duration}.";
            return false;
        }

        if (!TimetableDays.TryNormalizeDay(day, out string normalizedDay, out DayOfWeek dayOfWeek))
        {
            span = null;
            errorMessage = $"Unrecognized day '{day}'.";
            return false;
        }

        if (!TimetableSlotNormalizer.TryNormalize(startSlot, period, out NormalizedSlot normalizedSlot, out string? slotError))
        {
            span = null;
            errorMessage = slotError;
            return false;
        }

        if (normalizedSlot.Period != period)
        {
            span = null;
            errorMessage = $"Start slot '{startSlot}' belongs to period '{normalizedSlot.Period}', but span specifies '{period}'. Spans cannot cross midday boundaries.";
            return false;
        }

        int startIndex = normalizedSlot.PeriodIndex;
        int endIndex = startIndex + duration - 1;

        if (endIndex > 4)
        {
            span = null;
            errorMessage = $"Activity span overflows half-day: starts at {normalizedSlot.SlotKey} with duration {duration} period(s), ending at period H{endIndex}. Lessons cannot cross midday or exceed 4 periods per half-day.";
            return false;
        }

        var slots = new List<string>(duration);
        for (int i = 0; i < duration; i++)
        {
            slots.Add($"H{startIndex + i}");
        }

        span = new TimetableSpan(normalizedDay, dayOfWeek, period, normalizedSlot.SlotKey, startIndex, duration, slots);
        errorMessage = null;
        return true;
    }

    /// <summary>
    /// Creates an unchecked span for testing or representing invalid / overflow candidate states.
    /// </summary>
    public static TimetableSpan CreateUnchecked(
        string day,
        DayPeriod period,
        string startSlot,
        int duration)
    {
        string normDay = TimetableDays.TryNormalizeDay(day, out string d, out DayOfWeek dow) ? d : (day ?? string.Empty);
        int startIndex = 1;
        string normSlot = startSlot ?? "H1";
        if (normSlot.Length >= 2 && char.IsAsciiDigit(normSlot[1]))
        {
            startIndex = normSlot[1] - '0';
        }

        int count = duration > 0 ? duration : 1;
        var slots = new List<string>(count);
        for (int i = 0; i < count; i++)
        {
            slots.Add($"H{startIndex + i}");
        }

        return new TimetableSpan(normDay, dow, period, normSlot, startIndex, duration, slots);
    }

    public bool ContainsSlot(DayPeriod period, string slotKey)
    {
        if (Period != period)
        {
            return false;
        }

        if (!TimetableSlotNormalizer.TryNormalize(slotKey, period, out NormalizedSlot norm, out _))
        {
            return false;
        }

        return norm.PeriodIndex >= StartPeriodIndex && norm.PeriodIndex <= EndPeriodIndex;
    }

    public bool Overlaps(TimetableSpan other)
    {
        ArgumentNullException.ThrowIfNull(other);

        if (!string.Equals(Day, other.Day, StringComparison.Ordinal)
            || Period != other.Period)
        {
            return false;
        }

        return StartPeriodIndex <= other.EndPeriodIndex && other.StartPeriodIndex <= EndPeriodIndex;
    }

    public override string ToString() =>
        $"{Day} {Period} {StartSlot} ({Duration}h -> {EndSlot})";
}
