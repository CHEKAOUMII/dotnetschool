// M5 students-list — print: all filtered rows (A4 portrait, RTL, school-year
// meta). FlowDocument via PrintDialog. The shared IPrintService/QuestPDF path is
// NotConfigured today — it should replace this when Reporting lands (see the
// shared-file needs in the slice report).

using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Pencil2.App.Common.Documents;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Students;
using Pencil2.UI.Theming;

namespace Pencil2.App.Students;

public sealed record StudentListPrintRequest(
    IReadOnlyList<StudentDto> Rows,
    string ClassLabel,
    string SchoolYear,
    DateTime PrintedAt)
{
    public DocumentBrandingSnapshot? Branding { get; init; }
    public bool ShowSeal { get; init; }
}

public interface IStudentListPrintService
{
    Task PrintAsync(StudentListPrintRequest request, CancellationToken ct = default);
}

/// <summary>PrintDialog + FlowDocument list printing with shared institutional branding.</summary>
public sealed class FlowDocumentStudentListPrintService : IStudentListPrintService
{
    private readonly ISchoolIdentityStore? _identityStore;

    public FlowDocumentStudentListPrintService(ISchoolIdentityStore? identityStore = null)
    {
        _identityStore = identityStore;
    }

    public async Task PrintAsync(StudentListPrintRequest request, CancellationToken ct = default)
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
                ((IDocumentPaginatorSource)document).DocumentPaginator, "لائحة التلاميذ");
        }
    }

    internal static FlowDocument BuildDocument(
        StudentListPrintRequest request,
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
            PagePadding = new Thickness(48),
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

        Paragraph title = new(new Run("لائحة التلاميذ"))
        {
            FontSize = 20,
            FontWeight = FontWeights.Bold,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 0, 0, 4),
        };
        document.Blocks.Add(title);

        Paragraph subtitle = new(new Run(string.IsNullOrEmpty(request.ClassLabel) ? "كل الأقسام" : request.ClassLabel))
        {
            FontSize = 14,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 0, 0, 8),
        };
        document.Blocks.Add(subtitle);

        Paragraph meta = new(new Run(
            $"السنة الدراسية: {request.SchoolYear}   العدد: {request.Rows.Count}   التاريخ: {date}"))
        {
            FontSize = 11,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 0, 0, 12),
        };
        document.Blocks.Add(meta);

        Table table = new() { CellSpacing = 0 };
        table.Columns.Add(new TableColumn { Width = new GridLength(36) });
        table.Columns.Add(new TableColumn { Width = new GridLength(110) });
        table.Columns.Add(new TableColumn { Width = new GridLength(1, GridUnitType.Star) });
        table.Columns.Add(new TableColumn { Width = new GridLength(110) });
        table.Columns.Add(new TableColumn { Width = new GridLength(70) });
        table.Columns.Add(new TableColumn { Width = new GridLength(110) });

        TableRowGroup head = new();
        TableRow header = new() { Background = ThemeBrushes.Get("Pencil.SurfaceAlt", Colors.WhiteSmoke) };
        foreach (string text in new[] { "#", "رمز مسار", "الاسم الكامل", "القسم", "الجنس", "تاريخ الازدياد" })
        {
            header.Cells.Add(HeaderCell(text, font));
        }

        head.Rows.Add(header);
        table.RowGroups.Add(head);

        TableRowGroup body = new();
        int index = 1;
        foreach (StudentDto row in request.Rows)
        {
            TableRow tableRow = new();
            tableRow.Cells.Add(BodyCell(index.ToString(CultureInfo.InvariantCulture), font, true));
            tableRow.Cells.Add(BodyCell(string.IsNullOrEmpty(row.Code) ? "-" : row.Code, font, false));
            tableRow.Cells.Add(BodyCell(string.IsNullOrEmpty(row.FullName) ? "-" : row.FullName, font, false));
            tableRow.Cells.Add(BodyCell(string.IsNullOrEmpty(row.Section) ? "-" : row.Section, font, true));
            tableRow.Cells.Add(BodyCell(StudentGender.Label(row.Gender), font, true));
            tableRow.Cells.Add(BodyCell(string.IsNullOrEmpty(row.BirthDate) ? "-" : row.BirthDate, font, true));
            body.Rows.Add(tableRow);
            index++;
        }

        table.RowGroups.Add(body);
        document.Blocks.Add(table);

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
            Paragraph footer = new(new Run($"تاريخ الطباعة: {date}   برنامج التدبير المدرسي — {request.SchoolYear}"))
            {
                FontSize = 10,
                TextAlignment = TextAlignment.Center,
                Margin = new Thickness(0, 12, 0, 0),
            };
            document.Blocks.Add(footer);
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
        StyleCell(cell, true);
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
        StyleCell(cell, false);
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
