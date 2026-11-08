using System.Globalization;

namespace Pencil2.Infrastructure.ImportCenter.Readers.Fet;

public enum FetDayPeriod
{
    Morning,
    Afternoon
}

public sealed record FetDay(
    string Name,
    int Index,
    DayOfWeek RealDay,
    FetDayPeriod? Period);

public static class FetDayMap
{
    private static readonly Dictionary<string, DayOfWeek> DayNames =
        new Dictionary<string, DayOfWeek>(StringComparer.OrdinalIgnoreCase)
        {
            ["monday"] = DayOfWeek.Monday,
            ["tuesday"] = DayOfWeek.Tuesday,
            ["wednesday"] = DayOfWeek.Wednesday,
            ["thursday"] = DayOfWeek.Thursday,
            ["friday"] = DayOfWeek.Friday,
            ["saturday"] = DayOfWeek.Saturday,
            ["sunday"] = DayOfWeek.Sunday,
            ["lundi"] = DayOfWeek.Monday,
            ["mardi"] = DayOfWeek.Tuesday,
            ["mercredi"] = DayOfWeek.Wednesday,
            ["jeudi"] = DayOfWeek.Thursday,
            ["vendredi"] = DayOfWeek.Friday,
            ["samedi"] = DayOfWeek.Saturday,
            ["dimanche"] = DayOfWeek.Sunday,
            ["الاثنين"] = DayOfWeek.Monday,
            ["الإثنين"] = DayOfWeek.Monday,
            ["الثلاثاء"] = DayOfWeek.Tuesday,
            ["الأربعاء"] = DayOfWeek.Wednesday,
            ["الاربعاء"] = DayOfWeek.Wednesday,
            ["الخميس"] = DayOfWeek.Thursday,
            ["الجمعة"] = DayOfWeek.Friday,
            ["السبت"] = DayOfWeek.Saturday,
            ["الأحد"] = DayOfWeek.Sunday,
            ["الاحد"] = DayOfWeek.Sunday
        };

    public static IReadOnlyList<FetDay> MapDays(
        string mode,
        IReadOnlyList<string> dayNames,
        IReadOnlyList<string> realDayNames,
        int hoursPerDay)
    {
        ArgumentNullException.ThrowIfNull(dayNames);
        ArgumentNullException.ThrowIfNull(realDayNames);
        if (hoursPerDay <= 0)
        {
            throw UnsupportedMode("The FET document does not contain any hours.");
        }

        return IsMorningsAfternoons(mode)
            ? MapHalfDays(dayNames, realDayNames, hoursPerDay)
            : MapFullDays(dayNames, hoursPerDay);
    }

    public static bool HasPeriodSuffix(string dayName)
    {
        ArgumentNullException.ThrowIfNull(dayName);
        return dayName.EndsWith("_m", StringComparison.OrdinalIgnoreCase) ||
            dayName.EndsWith("_s", StringComparison.OrdinalIgnoreCase);
    }

    public static (string BaseName, FetDayPeriod Period) SplitPeriodSuffix(string dayName)
    {
        ArgumentNullException.ThrowIfNull(dayName);

        if (dayName.EndsWith("_m", StringComparison.OrdinalIgnoreCase))
        {
            return (dayName[..^2].Trim(), FetDayPeriod.Morning);
        }

        if (dayName.EndsWith("_s", StringComparison.OrdinalIgnoreCase))
        {
            return (dayName[..^2].Trim(), FetDayPeriod.Afternoon);
        }

        throw UnsupportedMode($"The FET day '{dayName}' has no period suffix.");
    }

    public static FetDayPeriod GetPeriod(FetDay day, string mode, int hourIndex)
    {
        ArgumentNullException.ThrowIfNull(day);

        if (IsMorningsAfternoons(mode))
        {
            return day.Period
                ?? throw UnsupportedMode($"The FET day '{day.Name}' has no morning/afternoon mapping.");
        }

        if (hourIndex is < 1 or > 8)
        {
            throw HourOutOfRange(hourIndex);
        }

        return hourIndex <= 4 ? FetDayPeriod.Morning : FetDayPeriod.Afternoon;
    }

    public static string GetSlotKey(string mode, int hourIndex) =>
        IsMorningsAfternoons(mode)
            ? GetHalfDaySlotKey(hourIndex)
            : GetFullDaySlotKey(hourIndex);

    public static int LastHourOfHalfDay(string mode, int hourIndex, int hoursPerDay)
    {
        if (IsMorningsAfternoons(mode))
        {
            if (hourIndex < 1 || hourIndex > hoursPerDay)
            {
                throw HourOutOfRange(hourIndex);
            }

            return hoursPerDay;
        }

        if (hourIndex is < 1 or > 8)
        {
            throw HourOutOfRange(hourIndex);
        }

        return hourIndex <= 4 ? 4 : 8;
    }

    private static bool IsMorningsAfternoons(string mode) =>
        string.Equals(mode, "Mornings_Afternoons", StringComparison.OrdinalIgnoreCase);

    private static List<FetDay> MapHalfDays(
        IReadOnlyList<string> dayNames,
        IReadOnlyList<string> realDayNames,
        int hoursPerDay)
    {
        if (hoursPerDay > 4)
        {
            throw UnsupportedMode("Mornings_Afternoons mode supports at most four hours per half-day.");
        }

        if (dayNames.Count > 0 && dayNames.All(HasPeriodSuffix))
        {
            return MapSuffixedDays(dayNames);
        }

        if (dayNames.Any(HasPeriodSuffix))
        {
            throw UnsupportedMode("The FET day list mixes suffixed and unsuffixed names.");
        }

        return MapPairedDays(dayNames, realDayNames);
    }

    private static List<FetDay> MapSuffixedDays(IReadOnlyList<string> dayNames)
    {
        var days = new List<FetDay>(dayNames.Count);
        for (int index = 0; index < dayNames.Count; index++)
        {
            (string baseName, FetDayPeriod period) = SplitPeriodSuffix(dayNames[index]);
            days.Add(new FetDay(dayNames[index], index, ResolveDay(baseName), period));
        }

        return days;
    }

    private static List<FetDay> MapPairedDays(
        IReadOnlyList<string> dayNames,
        IReadOnlyList<string> realDayNames)
    {
        if (realDayNames.Count == 0 || dayNames.Count != realDayNames.Count * 2)
        {
            throw UnsupportedMode(
                "Mornings_Afternoons mode without suffixes requires two entries per real day.");
        }

        var days = new List<FetDay>(dayNames.Count);
        for (int index = 0; index < dayNames.Count; index++)
        {
            FetDayPeriod period = index % 2 == 0 ? FetDayPeriod.Morning : FetDayPeriod.Afternoon;
            days.Add(new FetDay(dayNames[index], index, ResolveDay(realDayNames[index / 2]), period));
        }

        return days;
    }

    private static List<FetDay> MapFullDays(
        IReadOnlyList<string> dayNames,
        int hoursPerDay)
    {
        if (hoursPerDay != 8)
        {
            throw UnsupportedMode(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"A full-day FET schedule must contain eight hours, not {hoursPerDay}."));
        }

        var days = new List<FetDay>(dayNames.Count);
        for (int index = 0; index < dayNames.Count; index++)
        {
            if (HasPeriodSuffix(dayNames[index]))
            {
                throw UnsupportedMode("A full-day FET schedule cannot use period suffixes.");
            }

            days.Add(new FetDay(dayNames[index], index, ResolveDay(dayNames[index]), null));
        }

        return days;
    }

    private static string GetHalfDaySlotKey(int hourIndex)
    {
        if (hourIndex is < 1 or > 4)
        {
            throw HourOutOfRange(hourIndex);
        }

        return string.Create(CultureInfo.InvariantCulture, $"H{hourIndex}");
    }

    private static string GetFullDaySlotKey(int hourIndex)
    {
        if (hourIndex is < 1 or > 8)
        {
            throw HourOutOfRange(hourIndex);
        }

        return string.Create(CultureInfo.InvariantCulture, $"H{hourIndex}");
    }

    private static DayOfWeek ResolveDay(string name)
    {
        string normalized = name.Trim();
        if (DayNames.TryGetValue(normalized, out DayOfWeek day))
        {
            return day;
        }

        throw new FetDocumentParseException(
            "FET_DAY_UNKNOWN",
            $"The FET day name '{name}' is not recognized.");
    }

    private static FetDocumentParseException UnsupportedMode(string detail) =>
        new("FET_UNSUPPORTED_MODE", detail);

    private static FetDocumentParseException HourOutOfRange(int hourIndex) =>
        new(
            "FET_HOUR_OUT_OF_RANGE",
            string.Create(CultureInfo.InvariantCulture, $"FET hour index {hourIndex} is out of range."));
}
