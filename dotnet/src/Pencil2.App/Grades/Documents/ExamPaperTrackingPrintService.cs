using System.Globalization;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using Pencil2.App.Common.Documents;
using Pencil2.Application.SettingsMin;
using Pencil2.UI.Theming;

namespace Pencil2.App.Grades.Documents;

public interface IExamPaperTrackingPrintService
{
    Task PrintAsync(ExamPaperTrackingDocumentSnapshot snapshot, CancellationToken ct = default);
}

public sealed class FlowDocumentExamPaperTrackingPrintService : IExamPaperTrackingPrintService
{
    private readonly ISchoolIdentityStore? _identityStore;

    public FlowDocumentExamPaperTrackingPrintService(ISchoolIdentityStore? identityStore = null)
    {
        _identityStore = identityStore;
    }

    public async Task PrintAsync(ExamPaperTrackingDocumentSnapshot snapshot, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ct.ThrowIfCancellationRequested();

        DocumentBrandingSnapshot? branding = await FlowDocumentPrintHelper.ResolveBrandingAsync(
            snapshot.ToPdfMetadata(),
            _identityStore,
            ct).ConfigureAwait(true);

        FlowDocument document = BuildDocument(snapshot with { Branding = branding });
        FlowDocumentPrintHelper.PrintWithDialog(document, snapshot.DocumentTitle);
    }

    internal static FlowDocument BuildDocument(ExamPaperTrackingDocumentSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        DocumentBrandingSnapshot? effectiveBranding = snapshot.Branding;
        CultureInfo arabic = CultureInfo.GetCultureInfo("ar-MA");
        string date = snapshot.CapturedAt.DateTime.ToString("dd/MM/yyyy", arabic);
        FontFamily font = FlowDocumentPrintHelper.ResolveDocumentFont();

        FlowDocument document = new()
        {
            FlowDirection = FlowDirection.RightToLeft,
            FontFamily = font,
            FontSize = 11,
            PagePadding = new Thickness(36),
            Foreground = ThemeBrushes.Get("Pencil.Print.Text", SystemColors.WindowTextColor),
        };

        if (effectiveBranding is not null)
        {
            FlowDocumentBrandingBuilder.AddLetterhead(
                document,
                effectiveBranding,
                document.Foreground,
                documentSchoolYear: snapshot.DocumentSchoolYear);
        }

        document.Blocks.Add(new Paragraph(new Run(snapshot.DocumentTitle))
        {
            FontSize = 18,
            FontWeight = FontWeights.Bold,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 0, 0, 4),
        });

        document.Blocks.Add(new Paragraph(new Run(
            $"سنة الوثيقة: {snapshot.DocumentSchoolYear}   |   السلك: {snapshot.CycleLabel}   |   {snapshot.SemesterLabel}   |   التاريخ: {date}"))
        {
            FontSize = 11,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 0, 0, 4),
        });

        document.Blocks.Add(new Paragraph(new Run(
            $"نطاق التصفية: {snapshot.FilterContext}"))
        {
            FontSize = 10,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 0, 0, 6),
        });

        document.Blocks.Add(new Paragraph(new Run(
            $"المتوقع: {snapshot.Kpis.ExpectedCount}   |   المتوصل به: {snapshot.Kpis.ReceivedCount}   |   في الانتظار: {snapshot.Kpis.PendingCount}   |   الصفوف: {snapshot.Rows.Length}"))
        {
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 0, 0, 10),
        });

        Table table = new() { CellSpacing = 0 };
        table.Columns.Add(new TableColumn { Width = new GridLength(28) });
        table.Columns.Add(new TableColumn { Width = new GridLength(1.6, GridUnitType.Star) });
        table.Columns.Add(new TableColumn { Width = new GridLength(1.2, GridUnitType.Star) });
        table.Columns.Add(new TableColumn { Width = new GridLength(76) });
        table.Columns.Add(new TableColumn { Width = new GridLength(86) });
        for (int i = 0; i < snapshot.MaxExamColumns; i++)
        {
            table.Columns.Add(new TableColumn { Width = new GridLength(64) });
        }
        table.Columns.Add(new TableColumn { Width = new GridLength(1.2, GridUnitType.Star) });

        TableRowGroup head = new();
        TableRow header = new() { Background = ThemeBrushes.Get("Pencil.SurfaceAlt", Colors.WhiteSmoke) };
        header.Cells.Add(HeaderCell("#", font));
        header.Cells.Add(HeaderCell("الأستاذ", font));
        header.Cells.Add(HeaderCell("المادة", font));
        header.Cells.Add(HeaderCell("القسم", font));
        header.Cells.Add(HeaderCell("المستوى", font));
        for (int i = 1; i <= snapshot.MaxExamColumns; i++)
        {
            header.Cells.Add(HeaderCell($"ف{i}", font));
        }
        header.Cells.Add(HeaderCell("ملاحظات", font));
        head.Rows.Add(header);
        table.RowGroups.Add(head);

        TableRowGroup body = new();
        for (int i = 0; i < snapshot.Rows.Length; i++)
        {
            ExamPaperTrackingReportRow row = snapshot.Rows[i];
            TableRow tr = new();
            tr.Cells.Add(BodyCell((i + 1).ToString(CultureInfo.InvariantCulture), font, centered: true));
            tr.Cells.Add(BodyCell(row.TeacherName, font, centered: false));
            tr.Cells.Add(BodyCell(row.SubjectLabel, font, centered: false));
            tr.Cells.Add(BodyCell(row.Section, font, centered: true));
            tr.Cells.Add(BodyCell(row.LevelLabel, font, centered: true));
            for (int c = 0; c < snapshot.MaxExamColumns; c++)
            {
                string status = c < row.ExamStatuses.Length ? row.ExamStatuses[c] : "-";
                tr.Cells.Add(BodyCell(status, font, centered: true));
            }
            tr.Cells.Add(BodyCell(string.IsNullOrWhiteSpace(row.Note) ? "—" : row.Note, font, centered: false));
            body.Rows.Add(tr);
        }
        table.RowGroups.Add(body);
        document.Blocks.Add(table);

        if (effectiveBranding is not null)
        {
            FlowDocumentBrandingBuilder.AddApprovalFooter(
                document,
                effectiveBranding,
                snapshot.CapturedAt,
                snapshot.ShowSeal || effectiveBranding.ShowSeal,
                document.Foreground);
        }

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
        TableCell cell = new(new Paragraph(new Run(text))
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
