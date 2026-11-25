using Pencil2.Application.Auth;
using Pencil2.Application.Grades;

namespace Pencil2.Application.Timetable;

public sealed class GradeReassignmentParticipantFactory(
    IGradeStore gradeStore,
    IAcademicWriteGuard writeGuard) : ITimetableGradeSyncParticipantFactory
{
    public ITimetableSaveParticipant Create(
        string schoolYear,
        string cycleCode,
        IReadOnlyList<TimetableGradeSyncIntent> intents) =>
        new GradeReassignmentSaveParticipant(gradeStore, writeGuard, schoolYear, cycleCode, intents);
}
