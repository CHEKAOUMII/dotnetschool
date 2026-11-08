// Pencil2 — offline academic-rules package format (ticket 10).
// Bounds and identities for the supported offline JSON package. The package is a
// data carrier only: algorithms live in code (see RulePackageFormat.SupportedAlgorithm),
// never in executable expressions.
namespace Pencil2.Application.StageRules.Packages;

/// <summary>Fixed format identities and bounds for rule packages.</summary>
public static class RulePackageFormat
{
    /// <summary>Only schema version supported by this build.</summary>
    public const int SupportedSchemaVersion = 1;

    /// <summary>
    /// Fixed supported algorithm identity: the current entered-only / weighted-subject /
    /// equal-semester / Round2 behavior implemented by Pencil2.Application.Grades
    /// (entered marks only, exam/activity split from the active rule set, term average
    /// = weighted general average, general = mean of both terms, GradeValues.Round2
    /// floor(x*100 + 0.5)/100 rounding, missing rules fail closed). Not an executable
    /// expression and not extensible by a package: a genuinely different algorithm
    /// requires a new build and a new algorithm identity.
    /// </summary>
    public const string SupportedAlgorithm = "pencil2.stage-rules/current-v1";

    /// <summary>Wildcard sentinel for level/stream rule keys (matches the catalogs).</summary>
    public const string Wildcard = "*";

    /// <summary>Hard bound on the package text size (1,000,000 characters).</summary>
    public const int MaxInputChars = 1_000_000;

    /// <summary>JsonDocument parse depth bound; the schema is shallow (max 4 levels).</summary>
    public const int MaxDepth = 16;

    /// <summary>Hard bound on rows per section (coefficients / examCounts / weights).</summary>
    public const int MaxRowsPerSection = 500;

    /// <summary>Hard bound on bands per list; the supported scale needs at most a handful.</summary>
    public const int MaxBandsPerList = 20;

    /// <summary>Bound on short text values (codes, keys, memo references, labels).</summary>
    public const int MaxTextLength = 200;

    /// <summary>Bound on long text values (source notes).</summary>
    public const int MaxNoteLength = 500;

    /// <summary>Upper bound on the number of diagnostics reported per parse.</summary>
    public const int MaxDiagnostics = 100;
}
