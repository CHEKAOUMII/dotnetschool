using System.Windows.Controls;
using System.Windows.Documents;

namespace Pencil2.App.StudentProfile;

public sealed record PrintDialogResult(
    bool Confirmed,
    string? Destination = null,
    double PrintableAreaWidth = 793.7,
    double PrintableAreaHeight = 1122.5)
{
    /// <summary>
    /// The accepted native dialog, retained so submission uses the queue and
    /// ticket the user selected instead of a fresh default dialog. Fake
    /// adapters that own no native dialog leave this null.
    /// </summary>
    internal IProfilePrintDialog? AcceptedDialog { get; init; }
}

/// <summary>
/// Narrow seam over the native WPF print dialog. An accepted instance keeps
/// the selected print queue and ticket for the later spool submission.
/// </summary>
internal interface IProfilePrintDialog
{
    bool? ShowDialog();
    string? Destination { get; }
    double PrintableAreaWidth { get; }
    double PrintableAreaHeight { get; }
    void PrintDocument(DocumentPaginator paginator, string description);
}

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
    private readonly Func<IProfilePrintDialog> _createDialog;

    public WpfProfilePrinterAdapter()
        : this(static () => new WpfProfilePrintDialog())
    {
    }

    internal WpfProfilePrinterAdapter(Func<IProfilePrintDialog> createDialog)
    {
        ArgumentNullException.ThrowIfNull(createDialog);
        _createDialog = createDialog;
    }

    public PrintDialogResult ShowPrintDialog()
    {
        IProfilePrintDialog dialog = _createDialog();
        bool? result = dialog.ShowDialog();
        if (result == true)
        {
            return new PrintDialogResult(
                Confirmed: true,
                Destination: dialog.Destination,
                PrintableAreaWidth: dialog.PrintableAreaWidth,
                PrintableAreaHeight: dialog.PrintableAreaHeight)
            {
                AcceptedDialog = dialog,
            };
        }

        return new PrintDialogResult(Confirmed: false);
    }

    public void PrintDocument(FlowDocument document, string description, PrintDialogResult dialogResult)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(dialogResult);

        // Print through the dialog the user actually accepted. Creating another
        // dialog here would silently discard the selected queue and ticket and
        // send the job to the default printer instead.
        IProfilePrintDialog dialog = dialogResult.AcceptedDialog
            ?? throw new InvalidOperationException("No accepted print dialog is available for this submission.");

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

    private sealed class WpfProfilePrintDialog : IProfilePrintDialog
    {
        private readonly PrintDialog _dialog = new();

        public bool? ShowDialog() => _dialog.ShowDialog();

        public string? Destination
        {
            get
            {
                try
                {
                    return _dialog.PrintQueue?.FullName;
                }
                catch
                {
                    // Unspecified print queue name in some printer drivers
                    return null;
                }
            }
        }

        public double PrintableAreaWidth => _dialog.PrintableAreaWidth;

        public double PrintableAreaHeight => _dialog.PrintableAreaHeight;

        public void PrintDocument(DocumentPaginator paginator, string description) =>
            _dialog.PrintDocument(paginator, description);
    }
}
