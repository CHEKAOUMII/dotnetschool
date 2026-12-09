// Pencil2 — one shared typed parse for absence rows (audit F08).
// AbsencesValidator and AbsencesCommitter previously kept separate copies of the
// entry/range/type parsing; the committer copy lacked the 0.5-multiple and range
// checks, so a direct commit could disagree with the preview or fail inside the
// absence service. Both now parse through this type, preserving the blank-vs-zero
// distinction: a fully blank entry is skipped, a half-blank entry resolves the
// blank side from the stored row (or zero), and an explicit zero clears.
using System.Globalization;
using Pencil2.Application.Absences;
using Pencil2.Domain.Absences;

namespace Pencil2.Application.ImportCenter.Absences;

/// <summary>Typed parse of one (student, month, type) absence entry from a row's cells.</summary>
/// <param name="Type">Justified or unjustified.</param>
/// <param name="Days">Parsed days (0 when blank or unparsable).</param>
/// <param name="Hours">Parsed hours (0 when blank or unparsable).</param>
/// <param name="IsBlank">Both cells blank: the entry carries no evidence and is skipped.</param>
/// <param name="IsValidNumber">Present cells parsed as finite, non-negative numbers (days in 0.5 steps).</param>
/// <param name="IsOutOfRange">Parsed values outside days 0..31 / hours 0..300.</param>
/// <param name="DaysBlank">The days cell was blank (resolve from the stored row).</param>
/// <param name="HoursBlank">The hours cell was blank (resolve from the stored row).</param>
public sealed record AbsenceEntryParsed(
    AbsenceType Type,
    double Days,
    double Hours,
    bool IsBlank,
    bool IsValidNumber,
    bool IsOutOfRange,
    bool DaysBlank = false,
    bool HoursBlank = false)
{
    /// <summary>True when the entry may be applied: blank (skip) or a valid in-range number.</summary>
    public bool IsUsable => IsBlank || (IsValidNumber && !IsOutOfRange);

    /// <summary>Days to write: the parsed value, or the stored value when the cell was blank.</summary>
    public double ResolveDays(AbsenceDto? stored) => DaysBlank ? stored?.Days ?? 0 : Days;

    /// <summary>Hours to write: the parsed value, or the stored value when the cell was blank.</summary>
    public double ResolveHours(AbsenceDto? stored) => HoursBlank ? stored?.Hours ?? 0 : Hours;
}

/// <summary>
/// The single absence-row parse shared by preview validation and commit, so both
/// agree on blank/zero, validity and range before any write is attempted.
/// </summary>
public static class AbsenceRowParser
{
    /// <summary>
    /// Extracts the justified/unjustified entries of a row. Rows carrying an
    /// explicit absence type yield one entry; Massar rows yield both types.
    /// </summary>
    public static IReadOnlyList<AbsenceEntryParsed> ExtractEntries(
        IReadOnlyDictionary<string, string?> values)
    {
        ArgumentNullException.ThrowIfNull(values);

        if (values.TryGetValue("absence_type", out string? rawType) || values.TryGetValue("type", out rawType))
        {
            AbsenceType type = ParseAbsenceType(rawType);
            string? rawDays = Value(values, "days");
            string? rawHours = Value(values, "hours");
            return [ParseEntry(type, rawDays, rawHours)];
        }

        string? jDays = Value(values, "justified_days");
        string? jHours = Value(values, "justified_hours");
        string? uDays = Value(values, "unjustified_days");
        string? uHours = Value(values, "unjustified_hours");

        return
        [
            ParseEntry(AbsenceType.Justified, jDays, jHours),
            ParseEntry(AbsenceType.Unjustified, uDays, uHours),
        ];
    }

    /// <summary>Parses one entry, preserving blank vs explicit zero (see type remarks).</summary>
    public static AbsenceEntryParsed ParseEntry(AbsenceType type, string? rawDays, string? rawHours)
    {
        bool daysBlank = string.IsNullOrWhiteSpace(rawDays);
        bool hoursBlank = string.IsNullOrWhiteSpace(rawHours);

        if (daysBlank && hoursBlank)
        {
            return new AbsenceEntryParsed(type, 0, 0, IsBlank: true, IsValidNumber: true, IsOutOfRange: false, DaysBlank: true, HoursBlank: true);
        }

        double days = 0;
        double hours = 0;
        bool valid = true;

        if (!daysBlank)
        {
            string dText = ImportNormalizer.ToLatinDigits(rawDays).Replace(',', '.');
            if (!double.TryParse(dText, NumberStyles.Float, CultureInfo.InvariantCulture, out days)
                || !double.IsFinite(days)
                || days < 0
                || Math.Abs((days * 2) - Math.Round(days * 2)) > 1e-6)
            {
                valid = false;
            }
        }

        if (!hoursBlank)
        {
            string hText = ImportNormalizer.ToLatinDigits(rawHours).Replace(',', '.');
            if (!double.TryParse(hText, NumberStyles.Float, CultureInfo.InvariantCulture, out hours)
                || !double.IsFinite(hours)
                || hours < 0)
            {
                valid = false;
            }
        }

        if (!valid)
        {
            return new AbsenceEntryParsed(type, days, hours, IsBlank: false, IsValidNumber: false, IsOutOfRange: false, DaysBlank: daysBlank, HoursBlank: hoursBlank);
        }

        bool outOfRange = (!daysBlank && (days is < 0 or > 31)) || (!hoursBlank && (hours is < 0 or > 300));
        return new AbsenceEntryParsed(type, days, hours, IsBlank: false, IsValidNumber: true, IsOutOfRange: outOfRange, DaysBlank: daysBlank, HoursBlank: hoursBlank);
    }

    public static AbsenceType ParseAbsenceType(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return AbsenceType.Unjustified;
        }

        string normalized = text.Trim();
        if (normalized.Equals("justified", StringComparison.OrdinalIgnoreCase)
            || normalized.Equals("مبرر", StringComparison.OrdinalIgnoreCase)
            || normalized == "1")
        {
            return AbsenceType.Justified;
        }

        return AbsenceType.Unjustified;
    }

    /// <summary>Canonical (student, month, type) lookup key shared by validator and committer.</summary>
    public static string StoredKey(string code, string month, AbsenceType type) =>
        $"{code.Trim().ToUpperInvariant()}|{month.Trim()}|{(int)type}";

    /// <summary>Canonical (student, month) lookup key shared by validator and committer.</summary>
    public static string StudentMonthKey(string code, string month) =>
        $"{code.Trim().ToUpperInvariant()}|{month.Trim()}";

    /// <summary>Trimmed cell value, or null when absent/blank. Blank stays distinct from "0".</summary>
    public static string? Value(IReadOnlyDictionary<string, string?> values, string key) =>
        values.TryGetValue(key, out string? val) && !string.IsNullOrWhiteSpace(val) ? val.Trim() : null;
}
