using System.Globalization;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using Pencil2.App.Common.Documents;
using Pencil2.Application.Grades;
using Pencil2.Application.SettingsMin;
using Pencil2.UI.Theming;

namespace Pencil2.App.Grades.Documents;

public interface IPeriodicGradeSheetPrintService
{
    Task PrintAsync(
        PeriodicGradeSheetDocumentData sheet,
        bool showSeal = false,
        CancellationToken ct = default);
}

/// <summary>
/// FlowDocument + PrintDialog printer for periodic grade worksheets with shared institutional branding.
/// </summary>
public sealed class FlowDocumentPeriodicGradeSheetPrintService : IPeriodicGradeSheetPrintService
{
    private readonly ISchoolIdentityStore? _identityStore;

    public FlowDocumentPeriodicGradeSheetPrintService(ISchoolIdentityStore? identityStore = null)
    {
        _identityStore = identityStore;
    }

    public async Task PrintAsync(
        PeriodicGradeSheetDocumentData sheet,
        bool showSeal = false,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        if (sheet.IsEmptyClass)
        {
            throw new InvalidOperationException("لا توجد بيانات تلاميذ للطباعة في القسم المحدد.");
        }

        ct.ThrowIfCancellationRequested();

        PdfDocumentMetadata metadata = PeriodicGradeSheetPdfDocument.CreateMetadata(sheet, showSeal: showSeal);
        DocumentBrandingSnapshot? branding = await FlowDocumentPrintHelper.ResolveBrandingAsync(
            metadata,
            _identityStore,
            ct).ConfigureAwait(true);

        FlowDocument document = BuildDocument(sheet, branding, showSeal);
        FlowDocumentPrintHelper.PrintWithDialog(document, metadata.Title);
    }

    internal static FlowDocument BuildDocument(
        PeriodicGradeSheetDocumentData sheet,
        DocumentBrandingSnapshot? branding = null,
        bool showSeal = false)
    {
        ArgumentNullException.ThrowIfNull(sheet);

        FontFamily font = FlowDocumentPrintHelper.ResolveDocumentFont();
        FlowDocument document = new()
        {
            FlowDirection = FlowDirection.RightToLeft,
            FontFamily = font,
            FontSize = 11.5,
            PagePadding = new Thickness(40),
            Foreground = ThemeBrushes.Get("Pencil.Print.Text", SystemColors.WindowTextColor),
        };

        if (branding is not null)
        {
            FlowDocumentBrandingBuilder.AddLetterhead(
                document,
                branding,
                document.Foreground,
                documentSchoolYear: sheet.SchoolYear);
        }

        document.Blocks.Add(new Paragraph(new Run("ورقة التنقيط الدورية"))
        {
            FontSize = 18,
            FontWeight = FontWeights.Bold,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 0, 0, 4),
        });

        string subjectDisplay = string.IsNullOrWhiteSpace(sheet.SubjectLabel)
            ? "............................"
            : sheet.SubjectLabel.Trim();
        string teacherDisplay = string.IsNullOrWhiteSpace(sheet.TeacherName)
            ? "............................"
            : sheet.TeacherName.Trim();

        document.Blocks.Add(new Paragraph(new Run(
            $"سنة الوثيقة: {sheet.SchoolYear}   |   السلك: {sheet.CycleLabel}   |   الدورة: {sheet.SemesterLabel}"))
        {
            FontSize = 11,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 0, 0, 4),
        });

        document.Blocks.Add(new Paragraph(new Run(
            $"القسم: {sheet.Section}   |   المادة: {subjectDisplay}   |   الأستاذ(ة): {teacherDisplay}   |   العدد: {sheet.Students.Count}"))
        {
            FontSize = 11,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 0, 0, 10),
        });

        bool includeNotes = sheet.Columns.Count <= 6;
        Table table = new() { CellSpacing = 0 };
        table.Columns.Add(new TableColumn { Width = new GridLength(32) });
        table.Columns.Add(new TableColumn { Width = new GridLength(105) });
        table.Columns.Add(new TableColumn { Width = new GridLength(1.8, GridUnitType.Star) });
        foreach (PeriodicGradeSheetColumn _ in sheet.Columns)
        {
            table.Columns.Add(new TableColumn { Width = new GridLength(64) });
        }

        if (includeNotes)
        {
            table.Columns.Add(new TableColumn { Width = new GridLength(84) });
        }

        TableRowGroup head = new();
        TableRow header = new() { Background = ThemeBrushes.Get("Pencil.SurfaceAlt", Colors.WhiteSmoke) };
        header.Cells.Add(HeaderCell("#", font));
        header.Cells.Add(HeaderCell("رمز مسار", font));
        header.Cells.Add(HeaderCell("الاسم الكامل", font));
        foreach (PeriodicGradeSheetColumn col in sheet.Columns)
        {
            header.Cells.Add(HeaderCell(col.Header, font));
        }

        if (includeNotes)
        {
            header.Cells.Add(HeaderCell("ملاحظات", font));
        }

        head.Rows.Add(header);
        table.RowGroups.Add(head);

        TableRowGroup body = new();
        foreach (PeriodicGradeSheetStudentRow student in sheet.Students)
        {
            TableRow row = new();
            row.Cells.Add(BodyCell(student.OrderNumber.ToString(CultureInfo.InvariantCulture), font, centered: true));
            row.Cells.Add(BodyCell(string.IsNullOrEmpty(student.StudentCode) ? "-" : student.StudentCode, font, centered: true));
            row.Cells.Add(BodyCell(string.IsNullOrEmpty(student.FullName) ? "-" : student.FullName, font, centered: false));

            foreach (PeriodicGradeSheetColumn _ in sheet.Columns)
            {
                row.Cells.Add(BodyCell(string.Empty, font, centered: true));
            }

            if (includeNotes)
            {
                row.Cells.Add(BodyCell(string.Empty, font, centered: false));
            }

            body.Rows.Add(row);
        }

        table.RowGroups.Add(body);
        document.Blocks.Add(table);

        if (sheet.IncludeGuardianSignature)
        {
            Table signTable = new() { CellSpacing = 0, Margin = new Thickness(0, 14, 0, 4) };
            signTable.Columns.Add(new TableColumn { Width = new GridLength(1, GridUnitType.Star) });
            signTable.Columns.Add(new TableColumn { Width = new GridLength(1, GridUnitType.Star) });
            TableRowGroup signGroup = new();
            TableRow signRow = new();
            signRow.Cells.Add(SignatureCell("توقيع الأستاذ(ة)", font));
            signRow.Cells.Add(SignatureCell("توقيع الحارس العام", font));
            signGroup.Rows.Add(signRow);
            signTable.RowGroups.Add(signGroup);
            document.Blocks.Add(signTable);
        }

        if (branding is not null)
        {
            FlowDocumentBrandingBuilder.AddApprovalFooter(
                document,
                branding,
                sheet.GeneratedAt,
                showSeal || branding.ShowSeal,
                document.Foreground);
        }
        else
        {
            string date = sheet.GeneratedAt.DateTime.ToString("dd/MM/yyyy", CultureInfo.GetCultureInfo("ar-MA"));
            document.Blocks.Add(new Paragraph(new Run(
                $"تاريخ الطباعة: {date}   سنة الوثيقة: {sheet.SchoolYear}"))
            {
                FontSize = 10,
                TextAlignment = TextAlignment.Center,
                Margin = new Thickness(0, 12, 0, 0),
            });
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
            Margin = new Thickness(2, 4, 2, 4),
        });
        StyleCell(cell, header: false);
        return cell;
    }

    private static TableCell SignatureCell(string title, FontFamily font)
    {
        TableCell cell = new();
        cell.Blocks.Add(new Paragraph(new Run(title))
        {
            FontFamily = font,
            FontWeight = FontWeights.Bold,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 0, 0, 20),
        });
        cell.Blocks.Add(new Paragraph(new Run("............................"))
        {
            FontFamily = font,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0),
        });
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
