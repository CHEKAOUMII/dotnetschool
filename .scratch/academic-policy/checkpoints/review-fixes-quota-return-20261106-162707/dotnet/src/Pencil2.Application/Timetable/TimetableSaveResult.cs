namespace Pencil2.Application.Timetable;

/// <summary>
/// Status codes returned by <see cref="ITimetableSaveService.SaveAsync"/>.
/// </summary>
public enum TimetableSaveStatus
{
    Saved,
    StaleRevision,
    ValidationFailed,
    Unauthorized,
    ClosedYear,
    ConcurrencyConflict,
    AuditFailed,
    GradeReassignmentFailed,
}

/// <summary>
/// Result of a timetable save operation, reporting committed revision/generation on success
/// or structured diagnostic reason on failure. Never offers silent force overwrite.
/// </summary>
public sealed record TimetableSaveResult
{
    public TimetableSaveStatus Status { get; init; }
    public bool Success => Status == TimetableSaveStatus.Saved;
    public int? CommittedRevision { get; init; }
    public string? CommittedGenerationId { get; init; }
    public TimetableValidationResult? ValidationResult { get; init; }
    public string? ErrorMessage { get; init; }

    public static TimetableSaveResult Saved(int revision, string generationId) =>
        new()
        {
            Status = TimetableSaveStatus.Saved,
            CommittedRevision = revision,
            CommittedGenerationId = generationId,
        };

    public static TimetableSaveResult StaleRevision(string message = "The timetable snapshot is stale or was modified by another operation.") =>
        new()
        {
            Status = TimetableSaveStatus.StaleRevision,
            ErrorMessage = message,
        };

    public static TimetableSaveResult ValidationFailed(TimetableValidationResult validationResult) =>
        new()
        {
            Status = TimetableSaveStatus.ValidationFailed,
            ValidationResult = validationResult,
            ErrorMessage = "Timetable validation failed with blocking violations.",
        };

    public static TimetableSaveResult Unauthorized(string message = "Unauthorized to modify timetable.") =>
        new()
        {
            Status = TimetableSaveStatus.Unauthorized,
            ErrorMessage = message,
        };

    public static TimetableSaveResult ClosedYear(string message = "The academic school year is closed.") =>
        new()
        {
            Status = TimetableSaveStatus.ClosedYear,
            ErrorMessage = message,
        };

    public static TimetableSaveResult ConcurrencyConflict(string message = "A concurrency conflict occurred while saving the timetable.") =>
        new()
        {
            Status = TimetableSaveStatus.ConcurrencyConflict,
            ErrorMessage = message,
        };

    public static TimetableSaveResult AuditFailed(string message = "Timetable audit recording failed.") =>
        new()
        {
            Status = TimetableSaveStatus.AuditFailed,
            ErrorMessage = message,
        };

    public static TimetableSaveResult GradeReassignmentFailed(string message = "Grade reassignment failed.") =>
        new()
        {
            Status = TimetableSaveStatus.GradeReassignmentFailed,
            ErrorMessage = message,
        };
}
