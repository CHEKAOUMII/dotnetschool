using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Pencil2.App.Common.Documents;
using Pencil2.Application.SettingsMin;
using Pencil2.UI.Theming;

namespace Pencil2.App.Staff;

/// <summary>Shared FlowDocument construction and PrintDialog helpers for staff report print services.</summary>
internal static class StaffReportPrintHelper
{
    internal static readonly CultureInfo ArabicCulture = CultureInfo.GetCultureInfo("ar-MA");

    internal static async Task<DocumentBrandingSnapshot?> ResolveBrandingAsync(
        DocumentBrandingSnapshot? existing,
        ISchoolIdentityStore? identityStore,
        string schoolYear,
        bool showSeal,
        CancellationToken ct)
    {
        if (existing is not null || identityStore is null)
        {
            return existing;
        }

        SchoolIdentity identity = await identityStore.GetAsync(ct).ConfigureAwait(true);
        return DocumentBrandingSnapshot.FromIdentity(identity, documentSchoolYear: schoolYear, showSeal: showSeal);
    }

    internal static void ShowPrintDialog(FlowDocument document, string jobTitle)
    {
        PrintDialog dialog = new();
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        document.PageWidth = dialog.PrintableAreaWidth;
        document.PageHeight = dialog.PrintableAreaHeight;
        dialog.PrintDocument(((IDocumentPaginatorSource)document).DocumentPaginator, jobTitle);
    }

    internal static FontFamily ResolveArabicFont() =>
        (FontFamily?)System.Windows.Application.Current?.TryFindResource("Pencil.FontMain")
        ?? new FontFamily(new Uri("pack://application:,,,/Pencil2.UI;component/Fonts/"), "./#IBM Plex Sans Arabic");

    internal static FlowDocument CreateDocument(
        FontFamily font,
        double pagePadding,
        DocumentBrandingSnapshot? branding,
        string schoolYear,
        string title,
        string subtitle,
        double subtitleSize,
        double subtitleBottomMargin,
        string summaryLine)
    {
        FlowDocument document = new()
        {
            FlowDirection = FlowDirection.RightToLeft,
            FontFamily = font,
            FontSize = 12,
            PagePadding = new Thickness(pagePadding),
            Foreground = ThemeBrushes.Get("Pencil.Print.Text", SystemColors.WindowTextColor),
        };

        if (branding is not null)
        {
            FlowDocumentBrandingBuilder.AddLetterhead(
                document, branding, document.Foreground, documentSchoolYear: schoolYear);
        }

        document.Blocks.Add(CenteredParagraph(title, 20, FontWeights.Bold, 4));
        document.Blocks.Add(CenteredParagraph(subtitle, subtitleSize, FontWeights.Normal, subtitleBottomMargin));
        document.Blocks.Add(CenteredParagraph(summaryLine, 11, FontWeights.Normal, 12));
        return document;
    }

    internal static Paragraph CenteredParagraph(string text, double fontSize, FontWeight weight, double bottomMargin) =>
        new(new Run(text))
        {
            FontSize = fontSize,
            FontWeight = weight,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 0, 0, bottomMargin),
        };

    internal static Paragraph SectionHeading(string text, FontFamily font) =>
        new(new Run(text))
        {
            FontFamily = font,
            FontSize = 14,
            FontWeight = FontWeights.Bold,
            Margin = new Thickness(0, 12, 0, 4),
        };

    internal static Paragraph BodyParagraph(string text, FontFamily font, double fontSize = 11, double bottomMargin = 4) =>
        new(new Run(text))
        {
            FontFamily = font,
            FontSize = fontSize,
            Margin = new Thickness(0, 0, 0, bottomMargin),
        };

    internal static Table CreateTable(
        FontFamily font,
        IReadOnlyList<GridLength> widths,
        IReadOnlyList<string> headers,
        double? fontSize,
        Thickness cellPadding,
        Thickness? tableMargin = null)
    {
        Table table = new() { CellSpacing = 0 };
        if (tableMargin is { } margin)
        {
            table.Margin = margin;
        }

        foreach (GridLength width in widths)
        {
            table.Columns.Add(new TableColumn { Width = width });
        }

        TableRow header = new() { Background = ThemeBrushes.Get("Pencil.SurfaceAlt", Colors.WhiteSmoke) };
        foreach (string text in headers)
        {
            Paragraph p = new(new Run(text))
            {
                FontFamily = font,
                FontWeight = FontWeights.Bold,
                TextAlignment = TextAlignment.Center,
                Margin = new Thickness(2),
            };
            if (fontSize is { } size)
            {
                p.FontSize = size;
            }

            header.Cells.Add(StyledCell(p, header: true, cellPadding));
        }

        TableRowGroup head = new();
        head.Rows.Add(header);
        table.RowGroups.Add(head);
        return table;
    }

    internal static TableRow CreateRow(
        FontFamily font,
        double? fontSize,
        Thickness cellPadding,
        params (string? Text, bool Centered)[] cells)
    {
        TableRow row = new();
        foreach ((string? text, bool centered) in cells)
        {
            Paragraph p = new(new Run(string.IsNullOrWhiteSpace(text) ? "—" : text))
            {
                FontFamily = font,
                TextAlignment = centered ? TextAlignment.Center : TextAlignment.Right,
                Margin = new Thickness(2),
            };
            if (fontSize is { } size)
            {
                p.FontSize = size;
            }

            row.Cells.Add(StyledCell(p, header: false, cellPadding));
        }

        return row;
    }

    internal static Table CreateSignatureTable(FontFamily font, double topMargin, params string[] labels)
    {
        Table table = new() { CellSpacing = 0, Margin = new Thickness(0, topMargin, 0, 0) };
        TableRow row = new();
        Brush border = ThemeBrushes.Get("Pencil.Border", Colors.LightGray);
        foreach (string label in labels)
        {
            table.Columns.Add(new TableColumn { Width = new GridLength(1, GridUnitType.Star) });
            row.Cells.Add(new TableCell(new Paragraph(new Run(label))
            {
                FontFamily = font,
                FontSize = 12,
                FontWeight = FontWeights.Bold,
                TextAlignment = TextAlignment.Center,
                Margin = new Thickness(24, 8, 24, 8),
            })
            {
                BorderBrush = border,
                BorderThickness = new Thickness(0, 1, 0, 0),
            });
        }

        TableRowGroup group = new();
        group.Rows.Add(row);
        table.RowGroups.Add(group);
        return table;
    }

    internal static void AddFooter(
        FlowDocument document,
        DocumentBrandingSnapshot? branding,
        DateTime printedAt,
        bool showSeal,
        string legacyFooterText,
        double legacyFontSize = 9,
        double legacyTopMargin = 16,
        bool mutedLegacy = true)
    {
        if (branding is not null)
        {
            FlowDocumentBrandingBuilder.AddApprovalFooter(
                document, branding, new DateTimeOffset(printedAt), showSeal || branding.ShowSeal, document.Foreground);
            return;
        }

        Paragraph p = new(new Run(legacyFooterText))
        {
            FontSize = legacyFontSize,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, legacyTopMargin, 0, 0),
        };
        if (mutedLegacy)
        {
            p.Foreground = ThemeBrushes.Get("Pencil.TextMuted", Colors.DimGray);
        }

        document.Blocks.Add(p);
    }

    private static TableCell StyledCell(Paragraph content, bool header, Thickness padding) =>
        new(content)
        {
            BorderBrush = ThemeBrushes.Get("Pencil.Border", Colors.LightGray),
            BorderThickness = new Thickness(header ? 1 : 0, 0, 1, 1),
            Padding = padding,
        };
}
