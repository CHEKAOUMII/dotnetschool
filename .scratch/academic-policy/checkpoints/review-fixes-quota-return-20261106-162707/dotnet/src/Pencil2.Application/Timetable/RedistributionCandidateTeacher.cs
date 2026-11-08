namespace Pencil2.Application.Timetable;

/// <summary>
/// A candidate teacher available for lesson reassignment in the redistribution workflow.
/// Carries database identity, timetable teacher key, specialty subject, and a warning flag
/// when the teacher's specialty differs from the lesson subject.
/// </summary>
public sealed record RedistributionCandidateTeacher(
    int? TeacherId,
    string TeacherKey,
    string DisplayName,
    string? SpecialtySubject,
    bool IsAlternativeSpecialty,
    string? Warning = null)
{
    public string FormattedOption => IsAlternativeSpecialty && !string.IsNullOrWhiteSpace(Warning)
        ? $"{DisplayName} ({Warning})"
        : DisplayName;

    public override string ToString() => FormattedOption;
}
