using System.Globalization;
using System.Printing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Pencil2.Application.SettingsMin;
using Pencil2.Domain.Common;
using Pencil2.UI.Theming;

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
        // Tenant consistency (T15/T16): branding already attached to the request
        // must belong to the school the rows were captured under; a mismatch
        // means the preparation mixed two schools and printing must stop.
        if (metadata.Branding is { } attached
            && attached.HasTenantPin
            && metadata.School is { } pinnedSchool
            && !attached.MatchesTenantPin(pinnedSchool.TenantId, pinnedSchool.LoginCode, pinnedSchool.AccessGeneration))
        {
            throw new BusinessRuleException(DocumentTenantGuard.TenantChangedMessage, DocumentTenantGuard.TenantChangedCode);
        }

        var pilot = identityStore as Services.Pilot.PilotSchoolIdentityStore;
        var current = pilot?.CurrentSchool;
        if (pilot is not null && (metadata.Branding is not null || metadata.School is not null))
        {
            DocumentTenantGuard.RequireCurrent(metadata.School, metadata.Branding, current);
        }
        if (metadata.Branding is not null || identityStore is null)
        {
            return metadata.Branding;
        }

        SchoolIdentity identity = await identityStore.GetAsync(ct).ConfigureAwait(true);
        ct.ThrowIfCancellationRequested();
        DocumentBrandingSnapshot branding = DocumentBrandingSnapshot.FromIdentity(
            identity,
            documentSchoolYear: metadata.SchoolYear,
            showSeal: metadata.ShowSeal);
        if (pilot is not null)
        {
            DocumentTenantGuard.RequireCurrent(current, branding, pilot.CurrentSchool);
        }
        return metadata.School is { } school
            ? branding.WithTenantPin(school.TenantId, school.LoginCode, school.AccessGeneration)
            : branding;
    }

    internal static bool PrintWithDialog(
        FlowDocument document,
        string jobDescription,
        PageOrientation orientation = PageOrientation.Portrait,
        Func<DocumentPaginator, DocumentPaginator>? preparePaginator = null,
        DirectorLicenseDocumentGate? directorLicenseGate = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrWhiteSpace(jobDescription);

        // A synchronous print dialog cannot await the fresh connected check
        // (V30), so an enabled gate fails closed here; use
        // PrintWithDialogAsync, which verifies after the dialog is confirmed
        // and immediately before spooling.
        (directorLicenseGate ?? (System.Windows.Application.Current as App)?.DocumentGate)
            ?.RequireSynchronousDeliveryAllowed();

        PrintDialog dialog = new();
        if (orientation != PageOrientation.Portrait && dialog.PrintTicket is { } ticket)
        {
            ticket.PageOrientation = orientation;
        }
        if (dialog.ShowDialog() != true)
        {
            return false;
        }

        ApplyPrintableAreaAndPrint(
            document,
            dialog.PrintableAreaWidth,
            dialog.PrintableAreaHeight,
            paginator => dialog.PrintDocument(preparePaginator?.Invoke(paginator) ?? paginator, jobDescription));
        return true;
    }

    /// <summary>
    /// Print entry point for director-licensing mode (V15/V30). While the
    /// gate is enabled it requires document metadata carrying the capture
    /// pin, shows the print dialog, then performs a fresh connected
    /// verification immediately before spooling, so a cutoff or a lost
    /// registry connection during the dialog still prevents printing. While
    /// disabled (or no gate supplied) it behaves like
    /// <see cref="PrintWithDialog"/>.
    /// </summary>
    internal static async Task<bool> PrintWithDialogAsync(
        FlowDocument document,
        string jobDescription,
        PdfDocumentMetadata? metadata,
        DirectorLicenseDocumentGate? directorLicenseGate = null,
        PageOrientation orientation = PageOrientation.Portrait,
        Func<DocumentPaginator, DocumentPaginator>? preparePaginator = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrWhiteSpace(jobDescription);

        directorLicenseGate ??= (System.Windows.Application.Current as App)?.DocumentGate;
        if (directorLicenseGate is not { IsEnabled: true })
        {
            return PrintWithDialog(document, jobDescription, orientation, preparePaginator);
        }

        if (metadata is null || (metadata.School ?? metadata.Branding.ToSessionIdentity()) is null)
        {
            // No capture pin to verify against: fail closed, never spool.
            directorLicenseGate.RequireSynchronousDeliveryAllowed();
            throw new BusinessRuleException(
                DirectorLicenseDocumentGate.VerificationUnavailableMessage,
                DirectorLicenseDocumentGate.VerificationUnavailableCode);
        }

        PrintDialog dialog = new();
        if (orientation != PageOrientation.Portrait && dialog.PrintTicket is { } ticket)
        {
            ticket.PageOrientation = orientation;
        }
        if (dialog.ShowDialog() != true)
        {
            return false;
        }

        await directorLicenseGate.RequireFreshAsync(metadata, ct).ConfigureAwait(true);
        ApplyPrintableAreaAndPrint(
            document,
            dialog.PrintableAreaWidth,
            dialog.PrintableAreaHeight,
            paginator => dialog.PrintDocument(preparePaginator?.Invoke(paginator) ?? paginator, jobDescription));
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

        double previousWidth = document.PageWidth;
        double previousHeight = document.PageHeight;
        document.PageWidth = printableAreaWidth;
        document.PageHeight = printableAreaHeight;
        try
        {
            printAction(((IDocumentPaginatorSource)document).DocumentPaginator);
        }
        finally
        {
            document.PageWidth = previousWidth;
            document.PageHeight = previousHeight;
        }
    }

    internal static readonly CultureInfo ArabicCulture = CultureInfo.GetCultureInfo("ar-MA");

    internal static string FormatArabicDate(DateTimeOffset value) =>
        value.DateTime.ToString("dd/MM/yyyy", ArabicCulture);

    internal static FlowDocument CreateDocument(FontFamily font, double fontSize, double pagePadding) =>
        new()
        {
            FlowDirection = FlowDirection.RightToLeft,
            FontFamily = font,
            FontSize = fontSize,
            PagePadding = new Thickness(pagePadding),
            Foreground = ThemeBrushes.Get("Pencil.Print.Text", SystemColors.WindowTextColor),
        };

    internal static void AddLetterhead(
        FlowDocument document,
        DocumentBrandingSnapshot? branding,
        string documentSchoolYear)
    {
        if (branding is not null)
        {
            FlowDocumentBrandingBuilder.AddLetterhead(
                document,
                branding,
                document.Foreground,
                documentSchoolYear: documentSchoolYear);
        }
    }

    internal static Paragraph CenteredParagraph(string text, double fontSize, FontWeight weight, double bottomMargin) =>
        new(new Run(text))
        {
            FontSize = fontSize,
            FontWeight = weight,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 0, 0, bottomMargin),
        };

    internal static GridLength FixedWidth(double width) => new(width);

    internal static GridLength StarWidth(double width) => new(width, GridUnitType.Star);

    internal static Table CreateTable(
        IEnumerable<GridLength> widths,
        Thickness? margin = null,
        Brush? borderBrush = null,
        Thickness? borderThickness = null)
    {
        Table table = new() { CellSpacing = 0 };
        if (margin is { } tableMargin)
        {
            table.Margin = tableMargin;
        }

        if (borderBrush is not null)
        {
            table.BorderBrush = borderBrush;
        }

        if (borderThickness is { } thickness)
        {
            table.BorderThickness = thickness;
        }

        foreach (GridLength width in widths)
        {
            table.Columns.Add(new TableColumn { Width = width });
        }

        return table;
    }

    internal static Table CreateTable(int columnCount)
    {
        Table table = new() { CellSpacing = 0 };
        for (int i = 0; i < columnCount; i++)
        {
            table.Columns.Add(new TableColumn());
        }

        return table;
    }

    internal static void AddHeaderRow(Table table, Brush background, IEnumerable<TableCell> cells)
    {
        ArgumentNullException.ThrowIfNull(table);
        TableRow header = new() { Background = background };
        foreach (TableCell cell in cells)
        {
            header.Cells.Add(cell);
        }

        TableRowGroup head = new();
        head.Rows.Add(header);
        table.RowGroups.Add(head);
    }

    internal static TableCell HeaderCell(
        string text,
        FontFamily font,
        double? fontSize = null,
        Thickness? paragraphMargin = null,
        Thickness? cellPadding = null)
    {
        Paragraph paragraph = new(new Run(text))
        {
            FontFamily = font,
            FontWeight = FontWeights.Bold,
            TextAlignment = TextAlignment.Center,
            Margin = paragraphMargin ?? new Thickness(2),
        };
        if (fontSize is { } size)
        {
            paragraph.FontSize = size;
        }

        return StyledCell(paragraph, header: true, cellPadding ?? new Thickness(4, 2, 4, 2));
    }

    internal static TableCell BodyCell(
        string? text,
        FontFamily font,
        bool centered,
        double? fontSize = null,
        Thickness? paragraphMargin = null,
        Thickness? cellPadding = null)
    {
        Paragraph paragraph = new(new Run(text ?? string.Empty))
        {
            FontFamily = font,
            TextAlignment = centered ? TextAlignment.Center : TextAlignment.Right,
            Margin = paragraphMargin ?? new Thickness(2),
        };
        if (fontSize is { } size)
        {
            paragraph.FontSize = size;
        }

        return StyledCell(paragraph, header: false, cellPadding ?? new Thickness(4, 2, 4, 2));
    }

    private static TableCell StyledCell(Paragraph content, bool header, Thickness padding) =>
        new(content)
        {
            BorderBrush = ThemeBrushes.Get("Pencil.Border", Colors.LightGray),
            BorderThickness = new Thickness(header ? 1 : 0, 0, 1, 1),
            Padding = padding,
        };

    internal static void AddApprovalFooter(
        FlowDocument document,
        DocumentBrandingSnapshot? branding,
        DateTimeOffset capturedAt,
        bool showSeal,
        bool includeBrandingShowSeal = false)
    {
        if (branding is not null)
        {
            FlowDocumentBrandingBuilder.AddApprovalFooter(
                document,
                branding,
                capturedAt,
                showSeal || (includeBrandingShowSeal && branding.ShowSeal),
                document.Foreground);
        }
    }

    internal static void AddLegacyFooter(
        FlowDocument document,
        string text,
        double fontSize,
        double topMargin,
        Brush? foreground = null)
    {
        Paragraph paragraph = new(new Run(text))
        {
            FontSize = fontSize,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, topMargin, 0, 0),
        };
        if (foreground is not null)
        {
            paragraph.Foreground = foreground;
        }

        document.Blocks.Add(paragraph);
    }
}
