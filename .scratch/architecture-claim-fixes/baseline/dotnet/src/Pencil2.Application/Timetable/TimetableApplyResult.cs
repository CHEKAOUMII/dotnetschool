namespace Pencil2.Application.Timetable;

/// <summary>
/// Result of applying a change set to the workspace.
/// </summary>
public sealed record TimetableApplyResult
{
    public bool Success { get; init; }
    public TimetableOperation? Operation { get; init; }
    public TimetableValidationResult ValidationResult { get; init; } = TimetableValidationResult.Valid;
    public string? ErrorMessage { get; init; }

    public static TimetableApplyResult Applied(
        TimetableOperation operation,
        TimetableValidationResult validationResult) =>
        new()
        {
            Success = true,
            Operation = operation,
            ValidationResult = validationResult,
        };

    public static TimetableApplyResult Rejected(
        TimetableValidationResult validationResult,
        string errorMessage = "Change set introduces new or worsened blocking violations.") =>
        new()
        {
            Success = false,
            ValidationResult = validationResult,
            ErrorMessage = errorMessage,
        };

    public static implicit operator bool(TimetableApplyResult result) => result?.Success == true;
}
