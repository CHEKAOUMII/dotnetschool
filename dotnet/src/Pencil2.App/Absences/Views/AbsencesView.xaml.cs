using System.Globalization;
using System.Windows.Controls;
using System.Windows.Data;
using Pencil2.Domain.Absences;

namespace Pencil2.App.Absences.Views;

public partial class AbsencesView : UserControl
{
    public AbsencesView()
    {
        InitializeComponent();
    }
}

public sealed class AbsenceTypeToArabicConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is AbsenceType type
            ? type == AbsenceType.Justified ? "مبرر" : "غير مبرر"
            : string.Empty;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
