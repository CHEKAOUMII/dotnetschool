using Pencil2.Application.Staff;
using Pencil2.Domain.Teachers;

namespace Pencil2.App.Staff;

public sealed record StaffEmployeeOption(Teacher Teacher)
{
    public string Name => Teacher.FullName;
    public string Details => string.Join(" · ", new[] { Teacher.Ppr, Group }
        .Where(value => !string.IsNullOrWhiteSpace(value)));

    public string Group => StaffClassification.IsTeachingStaff(Teacher)
        ? Pencil2.Application.Teachers.TeacherListPredicates.SubjectLabel(Teacher.SpecialtySubject, Teacher.Subject)?.Trim() ?? "هيئة التدريس"
        : "هيئة الإدارة والخدمات";
}

public sealed record StaffEmployeeGroup(string? Name, string Label)
{
    public static IReadOnlyList<StaffEmployeeGroup> From(IEnumerable<StaffEmployeeOption> employees) =>
    [
        new(null, "جميع التخصصات والفئات"),
        .. employees.Select(employee => employee.Group).Distinct().Order()
            .Select(group => new StaffEmployeeGroup(group, group)),
    ];

    public static IReadOnlyList<StaffEmployeeOption> Filter(
        IReadOnlyList<StaffEmployeeOption> employees, StaffEmployeeGroup? group) =>
        group?.Name is { } name ? employees.Where(employee => employee.Group == name).ToArray() : employees;
}
