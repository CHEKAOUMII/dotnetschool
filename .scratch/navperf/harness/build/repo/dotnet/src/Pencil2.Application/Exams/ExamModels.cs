// M8: exam scheduling models. Spec: main/repos/exams.js, main/ipc/exams.js,
// exams-schedule.html / exams-rooms.html / exams-tests.html / exam-papers.html.
namespace Pencil2.Application.Exams;

public enum ExamSessionKind
{
    Written,
    Oral,
    Practical
}

public sealed record ExamSession(
    int Id,
    string CycleCode,
    string Label,
    DateOnly Date,
    TimeOnly StartsAt,
    TimeOnly EndsAt,
    ExamSessionKind Kind,
    string? Subject,
    string? Level);

public sealed record ExamRoom(
    int Id,
    string Name,
    int Capacity,
    int Rows,
    int Columns,
    bool IsAvailable = true);

public sealed record RoomAssignment(
    int SessionId,
    int RoomId,
    IReadOnlyList<string> StudentCodes);

public sealed record ProctorInvitation(
    int SessionId,
    int TeacherId,
    string TeacherName,
    int? RoomId,
    DateTimeOffset SentAt,
    bool Accepted);

public sealed record ProctorLoad(string TeacherKey, int TeacherId, string TeacherName, int AssignedCount);

/// <summary>Exam schedule use-case port interface (implemented against EF repos).</summary>
public interface IExamScheduleService
{
    Task<IReadOnlyList<ExamSession>> GetSessionsAsync(
        string cycleCode, string schoolYear, CancellationToken ct = default);

    Task<ExamSession> CreateSessionAsync(
        ExamSession session, long actorUserId, CancellationToken ct = default);

    Task AssignRoomsAsync(
        int sessionId, IReadOnlyList<RoomAssignment> assignments, long actorUserId, CancellationToken ct = default);

    Task<IReadOnlyList<ProctorInvitation>> GetInvitationsAsync(int sessionId, CancellationToken ct = default);
}
