using System.Text.RegularExpressions;
using Pencil2.Application.ImportCenter;

namespace Pencil2.Application.Teachers;

/// <summary>Normalization helpers for teacher identifiers used by timetable imports.</summary>
public static partial class TeacherCode
{
    [GeneratedRegex(@"^(?<prefix>[A-Za-z]+)(?<number>[0-9]+)$", RegexOptions.CultureInvariant)]
    private static partial Regex CinPattern { get; }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace { get; }

    /// <summary>
    /// Returns an uppercase-letter/decimal CIN key in <c>PREFIX|NUMBER</c> form,
    /// or null when the input is not a letter-prefixed number.
    /// </summary>
    public static string? TryNormalizeCin(string? rawCin)
    {
        string compact = Whitespace.Replace(ImportNormalizer.ToLatinDigits(rawCin), string.Empty);
        Match match = CinPattern.Match(compact);
        if (!match.Success)
        {
            return null;
        }

        string number = match.Groups["number"].Value.TrimStart('0');
        if (number.Length == 0)
        {
            number = "0";
        }

        return $"{match.Groups["prefix"].Value.ToUpperInvariant()}|{number}";
    }
}
