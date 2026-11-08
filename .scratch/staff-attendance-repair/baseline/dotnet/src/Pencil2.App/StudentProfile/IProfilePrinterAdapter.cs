using System.Windows.Controls;
using System.Windows.Documents;

namespace Pencil2.App.StudentProfile;

public sealed record PrintDialogResult(
    bool Confirmed,
    string? Destination = null,
    double PrintableAreaWidth = 793.7,
    double PrintableAreaHeight = 1122.5);

/// <summary>
/// Minimal printer adapter boundary for showing the print dialog and submitting the paginated document.
/// Reused by production print button and stubbed in tests without invoking real hardware.
/// </summary>
public interface IProfilePrinterAdapter
{
    PrintDialogResult ShowPrintDialog();
    void PrintDocument(FlowDocument document, string description, PrintDialogResult dialogResult);
}

/// <summary>
/// Production WPF PrintDialog adapter submitting to Windows spooler / OS printer queue.
/// </summary>
public sealed class WpfProfilePrinterAdapter : IProfilePrinterAdapter
{
    public PrintDialogResult ShowPrintDialog()
    {
        PrintDialog dialog = new();
        bool? result = dialog.ShowDialog();
        if (result == true)
        {
            string? destination = null;
            try
            {
                destination = dialog.PrintQueue?.FullName;
            }
            catch
            {
                // Unspecified print queue name in some printer drivers
            }

            return new PrintDialogResult(
                Confirmed: true,
                Destination: destination,
                PrintableAreaWidth: dialog.PrintableAreaWidth,
                PrintableAreaHeight: dialog.PrintableAreaHeight);
        }

        return new PrintDialogResult(Confirmed: false);
    }

    public void PrintDocument(FlowDocument document, string description, PrintDialogResult dialogResult)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(dialogResult);

        PrintDialog dialog = new();
        double originalWidth = document.PageWidth;
        double originalHeight = document.PageHeight;
        try
        {
            document.PageWidth = dialogResult.PrintableAreaWidth;
            document.PageHeight = dialogResult.PrintableAreaHeight;
            dialog.PrintDocument(((IDocumentPaginatorSource)document).DocumentPaginator, description);
        }
        finally
        {
            document.PageWidth = originalWidth;
            document.PageHeight = originalHeight;
        }
    }
}
