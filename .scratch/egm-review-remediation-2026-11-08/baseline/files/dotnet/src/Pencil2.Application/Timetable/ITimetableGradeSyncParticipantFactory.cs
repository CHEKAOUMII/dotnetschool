namespace Pencil2.Application.Timetable;

public interface ITimetableGradeSyncParticipantFactory
{
    ITimetableSaveParticipant Create(
        string schoolYear,
        string cycleCode,
        IReadOnlyList<TimetableGradeSyncIntent> intents);
}
