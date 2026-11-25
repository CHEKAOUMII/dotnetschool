using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Pencil2.Application.SettingsMin;

namespace Pencil2.App.Common.Documents;

internal static class FlowDocumentPrintHelper
{
    internal static FontFamily ResolveDocumentFont() =>
        (FontFamily?)System.Windows.Application.Current?.TryFindResource("Pencil.FontMain")
        ?? new FontFamily(new Uri("pack://application:,,,/Pencil2.UI;component/Fonts/"), "./#IBM Plex Sans Arabic");

    internal static async Task<DocumentBrandingSnapshot?> ResolveBrandingAsync(
        PdfDocumentMetadata metadata,
        ISchoolIdentityStore? identityStore,
        CancellationToken ct = default)
    {
        if (metadata.Branding is not null || identityStore is null)
        {
            return metadata.Branding;
        }

        SchoolIdentity identity = await identityStore.GetAsync(ct).ConfigureAwait(true);
        ct.ThrowIfCancellationRequested();
        return DocumentBrandingSnapshot.FromIdentity(
            identity,
            documentSchoolYear: metadata.SchoolYear,
            showSeal: metadata.ShowSeal);
    }

    internal static bool PrintWithDialog(FlowDocument document, string jobDescription)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrWhiteSpace(jobDescription);

        PrintDialog dialog = new();
        if (dialog.ShowDialog() != true)
        {
            return false;
        }

        ApplyPrintableAreaAndPrint(
            document,
            dialog.PrintableAreaWidth,
            dialog.PrintableAreaHeight,
            paginator => dialog.PrintDocument(paginator, jobDescription));
        return true;
    }

    internal static void ApplyPrintableAreaAndPrint(
        FlowDocument document,
        double printableAreaWidth,
        double printableAreaHeight,
        Action<DocumentPaginator> printAction)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(printAction);

        document.PageWidth = printableAreaWidth;
        document.PageHeight = printableAreaHeight;
        printAction(((IDocumentPaginatorSource)document).DocumentPaginator);
    }
}
