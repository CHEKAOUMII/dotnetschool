using System.Globalization;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Teachers;

namespace Pencil2.App.Staff;

public sealed record StaffMinutesRosterRow(int Number, Teacher Teacher, string Group);

internal static class StaffMinutesRoster
{
    public const string UnspecifiedSubject = "مادة غير محددة";
    private static readonly StringComparer ArabicOrder = StringComparer.Create(CultureInfo.GetCultureInfo("ar-MA"), false);

    public static string Subject(Teacher teacher) =>
        TeacherListPredicates.SubjectLabel(teacher.SpecialtySubject, teacher.Subject)?.Trim() ?? UnspecifiedSubject;

    public static IReadOnlyList<StaffEmployeeGroup> SubjectOptions(IEnumerable<Teacher> teachers) =>
        teachers.Select(Subject).Distinct(StringComparer.Ordinal).Order(ArabicOrder)
            .Select(subject => new StaffEmployeeGroup(subject, subject)).ToArray();

    public static IReadOnlyList<StaffMinutesRosterRow> BuildAdministration(IEnumerable<Teacher> teachers) =>
        teachers.OrderBy(teacher => teacher.FullName, ArabicOrder).ThenBy(teacher => teacher.Id)
            .Select((teacher, index) => new StaffMinutesRosterRow(index + 1, teacher, "هيئة الإدارة والخدمات")).ToArray();

    public static IReadOnlyList<StaffMinutesRosterRow> BuildTeaching(IEnumerable<Teacher> teachers, string? subject)
    {
        if (subject is null)
        {
            return [];
        }

        return teachers.Where(teacher => Subject(teacher) == subject)
            .OrderBy(teacher => teacher.FullName, ArabicOrder).ThenBy(teacher => teacher.Id)
            .Select((teacher, index) => new StaffMinutesRosterRow(index + 1, teacher, subject)).ToArray();
    }
}
