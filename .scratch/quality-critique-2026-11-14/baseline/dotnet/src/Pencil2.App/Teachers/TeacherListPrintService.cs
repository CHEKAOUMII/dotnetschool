// M6 staff section: teachers-list print (rebuild plan §6.1: grouped by specialty,
// surplus marks, signature column; D-P FlowDocument). Prints every filtered teacher
// (not just the current page), matching the legacy full-list print.

using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Pencil2.App.Common.Documents;
using Pencil2.Application.SettingsMin;
using Pencil2.UI.Theming;

namespace Pencil2.App.Teachers;

public sealed record TeacherPrintRow(
    string FullName,
    string? Ppr,
    string? Subject,
    string? Cadre,
    string? Grade,
    string? Phone,
    bool IsSurplus);

public sealed record TeacherPrintRequest(
    IReadOnlyList<TeacherPrintRow> Rows,
    string SchoolYear,
    string FilterLabel,
    DateTime PrintedAt)
{
    public DocumentBrandingSnapshot? Branding { get; init; }
    public bool ShowSeal { get; init; }
}

public interface ITeacherListPrintService
{
    Task PrintAsync(TeacherPrintRequest request, CancellationToken ct = default);
}

public sealed class FlowDocumentTeacherListPrintService : ITeacherListPrintService
{
    private readonly ISchoolIdentityStore? _identityStore;

    public FlowDocumentTeacherListPrintService(ISchoolIdentityStore? identityStore = null)
    {
        _identityStore = identityStore;
    }

    public async Task PrintAsync(TeacherPrintRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();

        DocumentBrandingSnapshot? branding = request.Branding;
        if (branding is null && _identityStore is not null)
        {
            SchoolIdentity identity = await _identityStore.GetAsync(ct).ConfigureAwait(true);
            branding = DocumentBrandingSnapshot.FromIdentity(
                identity,
                documentSchoolYear: request.SchoolYear,
                showSeal: request.ShowSeal);
        }

        FlowDocument document = BuildDocument(request, branding);
        PrintDialog dialog = new();
        if (dialog.ShowDialog() == true)
        {
            document.PageWidth = dialog.PrintableAreaWidth;
            document.PageHeight = dialog.PrintableAreaHeight;
            dialog.PrintDocument(
                ((IDocumentPaginatorSource)document).DocumentPaginator, "قائمة الأساتذة");
        }
    }

    internal static FlowDocument BuildDocument(
        TeacherPrintRequest request,
        DocumentBrandingSnapshot? branding = null)
    {
        DocumentBrandingSnapshot? effectiveBranding = branding ?? request.Branding;
        CultureInfo arabic = CultureInfo.GetCultureInfo("ar-MA");
        string date = request.PrintedAt.ToString("dd/MM/yyyy", arabic);
        FontFamily font = (FontFamily?)System.Windows.Application.Current?.TryFindResource("Pencil.FontMain")
            ?? new FontFamily(new Uri("pack://application:,,,/Pencil2.UI;component/Fonts/"), "./#IBM Plex Sans Arabic");

        FlowDocument document = new()
        {
            FlowDirection = FlowDirection.RightToLeft,
            FontFamily = font,
            FontSize = 12,
            PagePadding = new Thickness(42),
            Foreground = ThemeBrushes.Get("Pencil.Print.Text", SystemColors.WindowTextColor),
        };

        if (effectiveBranding is not null)
        {
            FlowDocumentBrandingBuilder.AddLetterhead(
                document,
                effectiveBranding,
                document.Foreground,
                documentSchoolYear: request.SchoolYear);
        }

        document.Blocks.Add(new Paragraph(new Run("قائمة الأساتذة"))
        {
            FontSize = 20,
            FontWeight = FontWeights.Bold,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 0, 0, 4),
        });
        document.Blocks.Add(new Paragraph(new Run(request.FilterLabel))
        {
            FontSize = 13,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 0, 0, 4),
        });
        document.Blocks.Add(new Paragraph(new Run(
            $"السنة الدراسية: {request.SchoolYear}   العدد: {request.Rows.Count}   التاريخ: {date}"))
        {
            FontSize = 10.5,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 0, 0, 10),
        });

        foreach (IGrouping<string, TeacherPrintRow> group in request.Rows
            .GroupBy(row => string.IsNullOrWhiteSpace(row.Subject) ? "غير محدد" : row.Subject!.Trim())
            .OrderBy(group => group.Key, StringComparer.Create(arabic, ignoreCase: false)))
        {
            document.Blocks.Add(new Paragraph(new Run($"المادة: {group.Key}  ({group.Count()})"))
            {
                FontFamily = font,
                FontSize = 12.5,
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 10, 0, 4),
            });

            Table table = new() { CellSpacing = 0 };
            table.Columns.Add(new TableColumn { Width = new GridLength(32) });
            table.Columns.Add(new TableColumn { Width = new GridLength(70) });
            table.Columns.Add(new TableColumn { Width = new GridLength(1.6, GridUnitType.Star) });
            table.Columns.Add(new TableColumn { Width = new GridLength(90) });
            table.Columns.Add(new TableColumn { Width = new GridLength(80) });
            table.Columns.Add(new TableColumn { Width = new GridLength(100) });
            table.Columns.Add(new TableColumn { Width = new GridLength(55) });
            table.Columns.Add(new TableColumn { Width = new GridLength(90) });

            TableRowGroup headerGroup = new();
            TableRow header = new() { Background = ThemeBrushes.Get("Pencil.SurfaceAlt", Colors.WhiteSmoke) };
            foreach (string text in new[]
                     { "#", "ر.ت", "الاسم الكامل", "الإطار", "الدرجة", "الهاتف", "فائض", "التوقيع" })
            {
                TableCell cell = new(new Paragraph(new Run(text))
                {
                    FontFamily = font,
                    FontWeight = FontWeights.Bold,
                    FontSize = 9.5,
                    TextAlignment = TextAlignment.Center,
                    Margin = new Thickness(2),
                });
                StyleCell(cell, header: true);
                header.Cells.Add(cell);
            }

            headerGroup.Rows.Add(header);
            table.RowGroups.Add(headerGroup);

            TableRowGroup body = new();
            int index = 1;
            foreach (TeacherPrintRow row in group.OrderBy(item => item.FullName, StringComparer.Create(arabic, false)))
            {
                TableRow tableRow = new();
                tableRow.Cells.Add(BodyCell(index.ToString(CultureInfo.InvariantCulture), font, true));
                tableRow.Cells.Add(BodyCell(row.Ppr ?? "—", font, true));
                tableRow.Cells.Add(BodyCell(row.FullName, font, false));
                tableRow.Cells.Add(BodyCell(row.Cadre ?? "—", font, true));
                tableRow.Cells.Add(BodyCell(row.Grade ?? "—", font, true));
                tableRow.Cells.Add(BodyCell(row.Phone ?? "—", font, true));
                tableRow.Cells.Add(BodyCell(row.IsSurplus ? "فائض" : "", font, true));
                tableRow.Cells.Add(BodyCell("", font, true));
                body.Rows.Add(tableRow);
                index++;
            }

            table.RowGroups.Add(body);
            document.Blocks.Add(table);
        }

        if (effectiveBranding is not null)
        {
            FlowDocumentBrandingBuilder.AddApprovalFooter(
                document,
                effectiveBranding,
                new DateTimeOffset(request.PrintedAt),
                request.ShowSeal || effectiveBranding.ShowSeal,
                document.Foreground);
        }
        else
        {
            document.Blocks.Add(new Paragraph(new Run(
                $"تاريخ الطباعة: {date}   برنامج التدبير المدرسي — {request.SchoolYear}"))
            {
                FontSize = 9,
                TextAlignment = TextAlignment.Center,
                Margin = new Thickness(0, 16, 0, 0),
                Foreground = ThemeBrushes.Get("Pencil.TextMuted", Colors.DimGray),
            });
        }

        return document;
    }

    private static TableCell BodyCell(string? text, FontFamily font, bool centered)
    {
        TableCell cell = new(new Paragraph(new Run(text ?? string.Empty))
        {
            FontFamily = font,
            FontSize = 9.5,
            TextAlignment = centered ? TextAlignment.Center : TextAlignment.Right,
            Margin = new Thickness(2),
        });
        StyleCell(cell, header: false);
        return cell;
    }

    private static void StyleCell(TableCell cell, bool header)
    {
        cell.BorderBrush = ThemeBrushes.Get("Pencil.Border", Colors.LightGray);
        cell.BorderThickness = new Thickness(header ? 1 : 0, 0, 1, 1);
        cell.Padding = new Thickness(3, 2, 3, 2);
    }
}
