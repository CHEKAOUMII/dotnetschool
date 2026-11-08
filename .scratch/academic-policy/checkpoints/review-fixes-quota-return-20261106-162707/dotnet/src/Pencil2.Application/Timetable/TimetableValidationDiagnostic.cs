namespace Pencil2.Application.Timetable;

/// <summary>
/// Structured diagnostic notice emitted during timetable validation.
/// Used for incomplete availability checks, unreadable schedules, and reference warnings.
/// </summary>
public sealed record TimetableValidationDiagnostic
{
    public string Code { get; init; }
    public string Message { get; init; }
    public bool IsIncompleteCheck { get; init; }
    public string? CycleCode { get; init; }
    public string? TeacherKey { get; init; }
    public string? Room { get; init; }

    public TimetableValidationDiagnostic(
        string code,
        string message,
        bool isIncompleteCheck = false,
        string? cycleCode = null,
        string? teacherKey = null,
        string? room = null)
    {
        Code = code ?? "DIAGNOSTIC";
        Message = message ?? string.Empty;
        IsIncompleteCheck = isIncompleteCheck;
        CycleCode = cycleCode;
        TeacherKey = teacherKey;
        Room = room;
    }

    public static TimetableValidationDiagnostic IncompleteCheck(
        string code,
        string message,
        string? cycleCode = null,
        string? teacherKey = null,
        string? room = null) =>
        new(code, message, isIncompleteCheck: true, cycleCode, teacherKey, room);

    public static TimetableValidationDiagnostic Notice(
        string code,
        string message,
        string? cycleCode = null) =>
        new(code, message, isIncompleteCheck: false, cycleCode);

    public override string ToString() =>
        $"[{(IsIncompleteCheck ? "INCOMPLETE" : "NOTICE")}] {Code}: {Message}";
}
