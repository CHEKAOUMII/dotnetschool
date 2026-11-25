// Pencil2 — M3/M4 stage rules + grades (package rules-grades-core).
namespace Pencil2.Domain.Grading;

/// <summary>Origin of a rule row: ministry-official seed vs admin override.</summary>
public enum RuleSource
{
    Official,
    Custom,
}

public static class RuleSourceExtensions
{
    /// <summary>Display source label used by resolution results ('rule' | 'admin_override').</summary>
    public static string ToResultLabel(this RuleSource source) =>
        source == RuleSource.Custom ? "admin_override" : "rule";

    public static RuleSource Parse(string? value) =>
        string.Equals(value?.Trim(), "custom", StringComparison.OrdinalIgnoreCase)
            ? RuleSource.Custom
            : RuleSource.Official;
}
