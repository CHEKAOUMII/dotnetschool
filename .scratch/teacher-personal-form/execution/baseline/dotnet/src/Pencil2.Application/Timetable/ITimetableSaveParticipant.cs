using Pencil2.Application.Auth;

namespace Pencil2.Application.Timetable;

/// <summary>
/// Hook for save participants (such as grade teacher reassignment in Ticket 08)
/// that execute within the same ambient transaction as the timetable save.
/// </summary>
public interface ITimetableSaveParticipant
{
    Task ExecuteAsync(TimetableSaveParticipantContext context, CancellationToken ct = default);
}

/// <summary>
/// Context passed to save participants before timetable transaction commit.
/// </summary>
public sealed record TimetableSaveParticipantContext(
    string SchoolYear,
    string CycleCode,
    TimetableDocument CandidateDocument,
    ActorContext Actor,
    int? PreviousRevision,
    int NewRevision,
    string GenerationId);
