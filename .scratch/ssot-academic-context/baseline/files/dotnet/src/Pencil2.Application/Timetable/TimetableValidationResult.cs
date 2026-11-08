namespace Pencil2.Application.Timetable;

/// <summary>
/// Result of timetable validation containing violations, diagnostics, and overall validity status.
/// </summary>
public sealed record TimetableValidationResult
{
    public static readonly TimetableValidationResult Valid = new([], []);

    public IReadOnlyList<TimetableViolation> Violations { get; init; }
    public IReadOnlyList<TimetableValidationDiagnostic> Diagnostics { get; init; }

    /// <summary>
    /// True if there are NO new or worsened blocking violations.
    /// Existing baseline violations that have not worsened do not block editing or saving.
    /// </summary>
    public bool IsValid =>
        !Violations.Any(v => v.Severity == ViolationSeverity.Blocking && (!v.IsBaseline || v.IsWorsened));

    public bool HasBlockingViolations =>
        Violations.Any(v => v.Severity == ViolationSeverity.Blocking);

    public bool HasWarnings =>
        Violations.Any(v => v.Severity == ViolationSeverity.Warning);

    public bool HasIncompleteChecks =>
        Diagnostics.Any(d => d.IsIncompleteCheck);

    public IReadOnlyList<TimetableViolation> BlockingViolations =>
        Violations.Where(v => v.Severity == ViolationSeverity.Blocking).ToList();

    public IReadOnlyList<TimetableViolation> Warnings =>
        Violations.Where(v => v.Severity == ViolationSeverity.Warning).ToList();

    public IReadOnlyList<TimetableViolation> BaselineViolations =>
        Violations.Where(v => v.IsBaseline).ToList();

    public IReadOnlyList<TimetableViolation> NewOrWorsenedViolations =>
        Violations.Where(v => !v.IsBaseline || v.IsWorsened).ToList();

    public TimetableValidationResult(
        IReadOnlyList<TimetableViolation> violations,
        IReadOnlyList<TimetableValidationDiagnostic>? diagnostics = null)
    {
        Violations = violations ?? [];
        Diagnostics = diagnostics ?? [];
    }

    public override string ToString() =>
        $"ValidationResult: Valid={IsValid}, Blocking={BlockingViolations.Count}, Warnings={Warnings.Count}, Diagnostics={Diagnostics.Count}";
}
