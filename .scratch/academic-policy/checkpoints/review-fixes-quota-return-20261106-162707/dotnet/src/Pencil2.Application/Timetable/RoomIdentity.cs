using System.Text;

namespace Pencil2.Application.Timetable;

/// <summary>
/// Explicit room identity: preserves original label and provides a conservative normalized comparison key.
/// </summary>
public sealed record RoomIdentity
{
    public static readonly RoomIdentity Unassigned = new(string.Empty, string.Empty);

    public string OriginalLabel { get; }
    public string NormalizedKey { get; }
    public bool IsEmpty => string.IsNullOrWhiteSpace(OriginalLabel);

    public RoomIdentity(string originalLabel, string? normalizedKey = null)
    {
        OriginalLabel = originalLabel ?? string.Empty;
        NormalizedKey = normalizedKey ?? NormalizeRoomKey(OriginalLabel);
    }

    public static RoomIdentity Create(string? label) =>
        new(label ?? string.Empty);

    /// <summary>
    /// Conservative normalization: trims, collapses whitespace, and converts to lower-case.
    /// Preserves digits, punctuation, and Unicode characters without lossy stripping.
    /// </summary>
    public static string NormalizeRoomKey(string? label)
    {
        if (string.IsNullOrWhiteSpace(label))
        {
            return string.Empty;
        }

        string trimmed = label.Trim().Normalize(NormalizationForm.FormKC);
        var sb = new StringBuilder(trimmed.Length);
        bool inSpace = false;

        foreach (char c in trimmed)
        {
            if (char.IsWhiteSpace(c))
            {
                if (!inSpace)
                {
                    sb.Append(' ');
                    inSpace = true;
                }
            }
            else
            {
                sb.Append(char.ToLowerInvariant(c));
                inSpace = false;
            }
        }

        return sb.ToString();
    }

    /// <summary>
    /// Checks if this room matches another room. Unassigned/empty rooms never match.
    /// </summary>
    public bool Overlaps(RoomIdentity other) => Matches(other);

    public bool Matches(RoomIdentity other)
    {
        ArgumentNullException.ThrowIfNull(other);

        if (IsEmpty || other.IsEmpty)
        {
            return false;
        }

        return string.Equals(NormalizedKey, other.NormalizedKey, StringComparison.Ordinal);
    }

    public override string ToString() =>
        IsEmpty ? "(unassigned)" : OriginalLabel;
}
