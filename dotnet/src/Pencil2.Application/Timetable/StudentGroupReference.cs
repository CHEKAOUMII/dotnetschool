using System.Text.RegularExpressions;

namespace Pencil2.Application.Timetable;

/// <summary>
/// Explicit class and subgroup identity (e.g. "TCSF-1" whole class, or "TCSF-1" with subgroup "G1").
/// Distinguishes whole-class occupancy from subgroup occupancy:
/// G1 and G2 of the same class can run in parallel, whereas whole-class occupies all subgroups.
/// </summary>
public sealed partial record StudentGroupReference
{
    [GeneratedRegex(@"(?::|\s+)([Gg]\d+)$", RegexOptions.CultureInvariant)]
    private static partial Regex SubgroupPattern();

    public string ClassName { get; }
    public string? Subgroup { get; }
    public string OriginalLabel { get; }
    public bool IsWholeClass => string.IsNullOrWhiteSpace(Subgroup);
    public string FormattedLabel => IsWholeClass ? ClassName : $"{ClassName}:{Subgroup}";

    public StudentGroupReference(string className, string? subgroup, string? originalLabel = null)
    {
        ClassName = (className ?? string.Empty).Trim();
        Subgroup = string.IsNullOrWhiteSpace(subgroup) ? null : subgroup.Trim().ToUpperInvariant();
        OriginalLabel = string.IsNullOrWhiteSpace(originalLabel) ? FormattedLabel : originalLabel.Trim();
    }

    /// <summary>
    /// Parses a single student group string like "TCSF-1:G1" or "TCSF-1".
    /// </summary>
    public static StudentGroupReference Parse(string? rawText)
    {
        if (string.IsNullOrWhiteSpace(rawText))
        {
            return new StudentGroupReference(string.Empty, null, string.Empty);
        }

        string trimmed = rawText.Trim();
        Match match = SubgroupPattern().Match(trimmed);
        if (match.Success)
        {
            string className = trimmed[..match.Index].Trim();
            string subgroup = match.Groups[1].Value.ToUpperInvariant();
            return new StudentGroupReference(className, subgroup, trimmed);
        }

        // Check if there is another colon separator e.g. "Class:G1"
        int colon = trimmed.LastIndexOf(':');
        if (colon > 0 && colon < trimmed.Length - 1)
        {
            string candidateClass = trimmed[..colon].Trim();
            string candidateGroup = trimmed[(colon + 1)..].Trim();
            if (candidateGroup.StartsWith("G", StringComparison.OrdinalIgnoreCase))
            {
                return new StudentGroupReference(candidateClass, candidateGroup.ToUpperInvariant(), trimmed);
            }
        }

        return new StudentGroupReference(trimmed, null, trimmed);
    }

    /// <summary>
    /// Parses a student string containing one or more group labels separated by '+' or ','.
    /// (e.g. "TCSF-1:G1 + TCSF-2:G2").
    /// </summary>
    public static IReadOnlyList<StudentGroupReference> ParseAll(string? rawStudentsLabel)
    {
        if (string.IsNullOrWhiteSpace(rawStudentsLabel))
        {
            return [];
        }

        string[] parts = rawStudentsLabel.Split(['+', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
        {
            return [];
        }

        var list = new List<StudentGroupReference>(parts.Length);
        foreach (string part in parts)
        {
            if (part.Length > 0)
            {
                list.Add(Parse(part));
            }
        }

        return list;
    }

    /// <summary>
    /// Checks whether this student group resource overlaps / collides with another.
    /// Whole class overlaps with any subgroup (and whole class) of the same class name.
    /// Subgroups (e.g. G1 vs G2) of the same class do NOT overlap (can run in parallel).
    /// Different classes never overlap.
    /// </summary>
    public bool Overlaps(StudentGroupReference other)
    {
        ArgumentNullException.ThrowIfNull(other);

        if (string.IsNullOrEmpty(ClassName) || string.IsNullOrEmpty(other.ClassName))
        {
            return false;
        }

        if (!string.Equals(ClassName, other.ClassName, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // Same class: whole class occupies all subgroups
        if (IsWholeClass || other.IsWholeClass)
        {
            return true;
        }

        // Neither is whole class: overlap only if they represent the same subgroup
        return string.Equals(Subgroup, other.Subgroup, StringComparison.OrdinalIgnoreCase);
    }

    public override string ToString() => FormattedLabel;
}
