using System.Text.Json.Serialization;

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

    [JsonIgnore]
    public Exception? FailureException { get; init; }

    public static TimetableSaveResult Saved(int revision, string generationId) =>
        new()
        {
            Status = TimetableSaveStatus.Saved,
            CommittedRevision = revision,
            CommittedGenerationId = generationId,
        };

    public static TimetableSaveResult StaleRevision(string message = "تغيّرت نسخة جدول الحصص المحفوظة أثناء التعديل. أعد تحميل الجدول ثم حاول مجددًا.") =>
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
            ErrorMessage = "تعذر حفظ جدول الحصص لوجود تعارضات أو مخالفات تمنع الحفظ.",
        };

    public static TimetableSaveResult Unauthorized(string message = "ليست لديك صلاحية لحفظ جدول الحصص أو مزامنة النقط.") =>
        new()
        {
            Status = TimetableSaveStatus.Unauthorized,
            ErrorMessage = message,
        };

    public static TimetableSaveResult ClosedYear(string message = "السنة الدراسية أو الفترة مغلقة ولا تقبل التعديل.") =>
        new()
        {
            Status = TimetableSaveStatus.ClosedYear,
            ErrorMessage = message,
        };

    public static TimetableSaveResult ConcurrencyConflict(
        string message = "تم تعديل جدول الحصص أو النقط المرتبطة به في هذه الأثناء. أعد تحميل الصفحة ثم حاول مجددًا.",
        Exception? failureException = null) =>
        new()
        {
            Status = TimetableSaveStatus.ConcurrencyConflict,
            ErrorMessage = message,
            FailureException = failureException,
        };

    public static TimetableSaveResult AuditFailed(
        string message = "تعذر تسجيل أثر التدقيق لحفظ جدول الحصص. لم يتم حفظ التعديلات.",
        Exception? failureException = null) =>
        new()
        {
            Status = TimetableSaveStatus.AuditFailed,
            ErrorMessage = message,
            FailureException = failureException,
        };

    public static TimetableSaveResult GradeReassignmentFailed(
        string message = "تعذر تحديث إسناد الأساتذة في مسك النقط المرتبط بجدول الحصص.",
        Exception? failureException = null) =>
        new()
        {
            Status = TimetableSaveStatus.GradeReassignmentFailed,
            ErrorMessage = message,
            FailureException = failureException,
        };
}
