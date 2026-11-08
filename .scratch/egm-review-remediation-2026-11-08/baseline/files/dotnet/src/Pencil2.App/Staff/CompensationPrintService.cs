// M6 staff section: compensation list printing (rebuild plan §5.1 D-P: FlowDocument,
// no QuestPDF). Columns mirror the legacy print: date, section, teacher, subject,
// period, status. Print is enabled only when the page has at least one merged row.

using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Pencil2.UI.Theming;

namespace Pencil2.App.Staff;

public sealed record CompensationPrintRow(
    string Date,
    string Section,
    string TeacherName,
    string Subject,
    string Period,
    bool Done);

public sealed record CompensationPrintRequest(
    IReadOnlyList<CompensationPrintRow> Rows,
    string FilterLabel,
    string SchoolYear,
    DateTime PrintedAt);

public interface ICompensationPrintService
{
    Task PrintAsync(CompensationPrintRequest request, CancellationToken ct = default);
}

/// <summary>PrintDialog + FlowDocument list printing (same path as the students list).</summary>
public sealed class FlowDocumentCompensationPrintService : ICompensationPrintService
{
    public Task PrintAsync(CompensationPrintRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();
        FlowDocument document = BuildDocument(request);
        PrintDialog dialog = new();
        if (dialog.ShowDialog() == true)
        {
            document.PageWidth = dialog.PrintableAreaWidth;
            document.PageHeight = dialog.PrintableAreaHeight;
            dialog.PrintDocument(
                ((IDocumentPaginatorSource)document).DocumentPaginator, "الحصص التعويضية");
        }

        return Task.CompletedTask;
    }

    internal static FlowDocument BuildDocument(CompensationPrintRequest request)
    {
        CultureInfo arabic = CultureInfo.GetCultureInfo("ar-MA");
        string date = request.PrintedAt.ToString("dd/MM/yyyy", arabic);
        FontFamily font = (FontFamily?)System.Windows.Application.Current?.TryFindResource("Pencil.FontMain")
            ?? new FontFamily(new Uri("pack://application:,,,/Pencil2.UI;component/Fonts/"), "./#IBM Plex Sans Arabic");

        FlowDocument document = new()
        {
            FlowDirection = FlowDirection.RightToLeft,
            FontFamily = font,
            FontSize = 12,
            PagePadding = new Thickness(48),
        };

        document.Blocks.Add(new Paragraph(new Run("الحصص التعويضية"))
        {
            FontSize = 20,
            FontWeight = FontWeights.Bold,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 0, 0, 4),
        });
        document.Blocks.Add(new Paragraph(new Run(request.FilterLabel))
        {
            FontSize = 14,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 0, 0, 8),
        });
        document.Blocks.Add(new Paragraph(new Run(
            $"السنة الدراسية: {request.SchoolYear}   العدد: {request.Rows.Count}   التاريخ: {date}"))
        {
            FontSize = 11,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 0, 0, 12),
        });

        Table table = new() { CellSpacing = 0 };
        table.Columns.Add(new TableColumn { Width = new GridLength(100) });
        table.Columns.Add(new TableColumn { Width = new GridLength(90) });
        table.Columns.Add(new TableColumn { Width = new GridLength(1, GridUnitType.Star) });
        table.Columns.Add(new TableColumn { Width = new GridLength(140) });
        table.Columns.Add(new TableColumn { Width = new GridLength(130) });
        table.Columns.Add(new TableColumn { Width = new GridLength(90) });

        TableRowGroup head = new();
        TableRow header = new() { Background = ThemeBrushes.Get("Pencil.SurfaceAlt", Colors.WhiteSmoke) };
        foreach (string text in new[] { "التاريخ", "القسم", "الأستاذ(ة)", "المادة", "الحصة", "الحالة" })
        {
            header.Cells.Add(HeaderCell(text, font));
        }

        head.Rows.Add(header);
        table.RowGroups.Add(head);

        TableRowGroup body = new();
        foreach (CompensationPrintRow row in request.Rows)
        {
            TableRow tableRow = new();
            tableRow.Cells.Add(BodyCell(row.Date, font, true));
            tableRow.Cells.Add(BodyCell(row.Section, font, true));
            tableRow.Cells.Add(BodyCell(row.TeacherName, font, false));
            tableRow.Cells.Add(BodyCell(row.Subject, font, false));
            tableRow.Cells.Add(BodyCell(row.Period, font, true));
            tableRow.Cells.Add(BodyCell(row.Done ? "مكتمل" : "قيد الانتظار", font, true));
            body.Rows.Add(tableRow);
        }

        table.RowGroups.Add(body);
        document.Blocks.Add(table);

        document.Blocks.Add(new Paragraph(new Run(
            $"تاريخ الطباعة: {date}   برنامج التدبير المدرسي — {request.SchoolYear}"))
        {
            FontSize = 10,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 12, 0, 0),
        });

        return document;
    }

    private static TableCell HeaderCell(string text, FontFamily font)
    {
        TableCell cell = new(new Paragraph(new Run(text))
        {
            FontFamily = font,
            FontWeight = FontWeights.Bold,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(2),
        });
        StyleCell(cell, header: true);
        return cell;
    }

    private static TableCell BodyCell(string text, FontFamily font, bool centered)
    {
        TableCell cell = new(new Paragraph(new Run(string.IsNullOrWhiteSpace(text) ? "—" : text))
        {
            FontFamily = font,
            TextAlignment = centered ? TextAlignment.Center : TextAlignment.Right,
            Margin = new Thickness(2),
        });
        StyleCell(cell, header: false);
        return cell;
    }

    private static void StyleCell(TableCell cell, bool header)
    {
        Brush border = ThemeBrushes.Get("Pencil.Border", Colors.LightGray);
        cell.BorderBrush = border;
        cell.BorderThickness = new Thickness(header ? 1 : 0, 0, 1, 1);
        cell.Padding = new Thickness(4, 2, 4, 2);
    }
}
