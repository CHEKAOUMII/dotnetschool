using System.Globalization;
using System.Windows.Data;
using System.Windows.Controls;

namespace Pencil2.App.Correspondence.Views;

public partial class CorrespondenceView : UserControl
{
    public CorrespondenceView()
    {
        InitializeComponent();
    }
}

public sealed class CorrespondenceLetterTypeConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        AbsenceCorrespondenceTypes.Label(value as string ?? string.Empty);

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
