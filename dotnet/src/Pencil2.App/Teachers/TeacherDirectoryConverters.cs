using System.Globalization;
using System.Windows.Data;
using Pencil2.Application.Teachers;

namespace Pencil2.App.Teachers;

/// <summary>
/// Displays the teaching subject for teaching staff or the administrative
/// role title for administrative staff in the unified staff directory table.
/// </summary>
public sealed class TeacherRoleOrSubjectConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not TeacherListItem item)
        {
            return "—";
        }

        var (preferred, fallback) = item.IsTeachingRole
            ? (item.SubjectLabel, item.FunctionTitle)
            : (item.FunctionTitle, item.SubjectLabel);
        return !string.IsNullOrWhiteSpace(preferred) ? preferred
            : !string.IsNullOrWhiteSpace(fallback) ? fallback : "—";
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}
