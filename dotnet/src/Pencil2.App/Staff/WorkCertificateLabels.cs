using System.Globalization;
using System.Windows.Data;
using Pencil2.Domain.Staff;

namespace Pencil2.App.Staff;

internal static class WorkCertificateLabels
{
    public static string Label(this WorkCertificateLanguage language) =>
        language == WorkCertificateLanguage.French ? "الفرنسية" : "العربية";
}

public sealed class WorkCertificateLanguageLabelConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is WorkCertificateLanguage language ? language.Label() : string.Empty;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}
