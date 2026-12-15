using System.Text;

namespace Pencil2.Contracts.Tenancy;

/// <summary>
/// Normalizes a login (routing) code to the single stored form
/// <c>^[A-Z0-9]+(-[A-Z0-9]+)*$</c> used by the tenant registry.
/// Surrounding whitespace is removed, Latin <c>a</c>-<c>z</c> become
/// <c>A</c>-<c>Z</c>, and Arabic-Indic (<c>U+0660</c>-<c>U+0669</c>) and
/// Extended Arabic-Indic/Persian (<c>U+06F0</c>-<c>U+06F9</c>) digits become
/// ASCII <c>0</c>-<c>9</c>. Segments are separated by exactly one ASCII
/// hyphen-minus (<c>U+002D</c>). Internal whitespace, alternative dashes,
/// look-alike letters and every other character are rejected. The result is
/// a routing key only; it is never used to derive a database name.
/// </summary>
public static class LoginCode
{
    /// <summary>Normalizes <paramref name="loginCode"/> or throws <see cref="ArgumentException"/>.</summary>
    public static string Normalize(string loginCode)
    {
        if (string.IsNullOrWhiteSpace(loginCode))
        {
            throw new ArgumentException("A login code is required.", nameof(loginCode));
        }

        string trimmed = loginCode.Trim();
        StringBuilder builder = new StringBuilder(trimmed.Length);
        bool previousWasHyphen = true;
        for (int index = 0; index < trimmed.Length; index++)
        {
            char current = trimmed[index];
            if (current == '-')
            {
                if (previousWasHyphen)
                {
                    throw Invalid();
                }

                builder.Append('-');
                previousWasHyphen = true;
                continue;
            }

            char mapped = MapCharacter(current);
            builder.Append(mapped);
            previousWasHyphen = false;
        }

        if (previousWasHyphen)
        {
            throw Invalid();
        }

        return builder.ToString();
    }

    private static ArgumentException Invalid() =>
        new ArgumentException(
            "The login code must contain only letters, digits and single ASCII hyphens between segments.",
            "loginCode");

    private static char MapCharacter(char current)
    {
        if (current is >= 'A' and <= 'Z' or >= '0' and <= '9')
        {
            return current;
        }

        if (current is >= 'a' and <= 'z')
        {
            return (char)(current - 'a' + 'A');
        }

        if (current is >= '\u0660' and <= '\u0669')
        {
            return (char)('0' + (current - '\u0660'));
        }

        if (current is >= '\u06F0' and <= '\u06F9')
        {
            return (char)('0' + (current - '\u06F0'));
        }

        throw Invalid();
    }
}
