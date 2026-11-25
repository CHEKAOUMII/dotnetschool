using System.Globalization;
using ClosedXML.Excel;
using Pencil2.Application.Grades;

namespace Pencil2.Infrastructure.Reporting;

/// <summary>
/// Exports a blank periodic grade worksheet template to Excel (.xlsx) via ClosedXML,
/// clearly labeled as a digital worksheet and preserving Massar codes as text.
/// </summary>
public sealed class ClosedXmlPeriodicGradeSheetExporter : IPeriodicGradeSheetExcelExporter
{
    private const string SheetName = "ورقة التنقيط";
    private const string StagePrefix = ".periodic-sheet-stage-";

    public async Task ExportAsync(
        PeriodicGradeSheetDocumentData sheet,
        string filePath,
        string? schoolName = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        if (sheet.IsEmptyClass)
        {
            throw new InvalidOperationException("لا يمكن تصدير ورقة تنقيط لقسم خالٍ من التلاميذ.");
        }

        ct.ThrowIfCancellationRequested();

        byte[] bytes = BuildWorkbookBytes(sheet, schoolName);
        await WriteAtomicallyAsync(filePath, bytes, ct).ConfigureAwait(false);
    }

    internal static byte[] BuildWorkbookBytes(PeriodicGradeSheetDocumentData sheet, string? schoolName = null)
    {
        ArgumentNullException.ThrowIfNull(sheet);

        using var workbook = new XLWorkbook();
        IXLWorksheet ws = workbook.Worksheets.Add(SheetName);
        ws.RightToLeft = true;
        ws.Style.Font.FontName = "Arial";
        ws.Style.Font.FontSize = 11;

        int totalColumns = 3 + sheet.Columns.Count + 1; // #, Massar, FullName, [Exams+Activity], Notes

        // Row 1: Distinct worksheet banner (prevents confusion with Massar NotesCC import template)
        ws.Range(1, 1, 1, totalColumns).Merge();
        IXLCell bannerCell = ws.Cell(1, 1);
        bannerCell.SetValue("ورقة عمل للتنقيط الدوري — قالب فارغ للعمل الرقمي (ليست ملف استيراد NotesCC)");
        bannerCell.Style.Font.Bold = true;
        bannerCell.Style.Font.FontSize = 13;
        bannerCell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        bannerCell.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        bannerCell.Style.Fill.BackgroundColor = XLColor.FromHtml("#E8EEF5");
        ws.Row(1).Height = 26;

        // Rows 2-5: Document metadata
        string institution = string.IsNullOrWhiteSpace(schoolName) ? "المؤسسة" : schoolName.Trim();
        WriteMetaPair(ws, 2, 1, "المؤسسة:", institution);
        WriteMetaPair(ws, 2, 4, "سنة الوثيقة:", sheet.SchoolYear);
        WriteMetaPair(ws, 3, 1, "السلك:", sheet.CycleLabel);
        WriteMetaPair(ws, 3, 4, "الدورة:", sheet.SemesterLabel);
        WriteMetaPair(ws, 4, 1, "القسم:", sheet.Section);
        WriteMetaPair(ws, 4, 4, "المستوى:", sheet.LevelLabel ?? "غير محدد");
        WriteMetaPair(ws, 5, 1, "المادة:", sheet.SubjectLabel ?? "عامة / تملأ يدويًا");
        WriteMetaPair(ws, 5, 4, "الأستاذ(ة):", sheet.TeacherName ?? "يملأ يدويًا");

        // Row 7: Table headers
        const int headerRow = 7;
        ws.Cell(headerRow, 1).SetValue("#");
        ws.Cell(headerRow, 2).SetValue("رمز مسار");
        ws.Cell(headerRow, 3).SetValue("الاسم الكامل");

        for (int i = 0; i < sheet.Columns.Count; i++)
        {
            ws.Cell(headerRow, 4 + i).SetValue(sheet.Columns[i].Header);
        }

        ws.Cell(headerRow, totalColumns).SetValue("ملاحظات");

        IXLRange headerRange = ws.Range(headerRow, 1, headerRow, totalColumns);
        headerRange.Style.Font.Bold = true;
        headerRange.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        headerRange.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        headerRange.Style.Fill.BackgroundColor = XLColor.FromHtml("#F3F1EC");
        headerRange.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
        headerRange.Style.Border.InsideBorder = XLBorderStyleValues.Thin;
        ws.Row(headerRow).Height = 24;

        // Rows 8+: Student roster (blank grade cells)
        const int firstDataRow = 8;
        for (int r = 0; r < sheet.Students.Count; r++)
        {
            PeriodicGradeSheetStudentRow student = sheet.Students[r];
            int excelRow = firstDataRow + r;

            IXLCell numCell = ws.Cell(excelRow, 1);
            numCell.SetValue(student.OrderNumber);
            numCell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;

            // Preserve Massar code strictly as text (never coerced to number/scientific notation)
            IXLCell codeCell = ws.Cell(excelRow, 2);
            codeCell.Style.NumberFormat.Format = "@";
            codeCell.SetValue(student.StudentCode);
            codeCell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;

            IXLCell nameCell = ws.Cell(excelRow, 3);
            nameCell.SetValue(student.FullName);
            nameCell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;

            for (int c = 4; c <= totalColumns - 1; c++)
            {
                IXLCell gradeCell = ws.Cell(excelRow, c);
                gradeCell.Style.NumberFormat.Format = "0.00";
                gradeCell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            }

            IXLRange rowRange = ws.Range(excelRow, 1, excelRow, totalColumns);
            rowRange.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
            rowRange.Style.Border.InsideBorder = XLBorderStyleValues.Thin;
            rowRange.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
            ws.Row(excelRow).Height = 22;
        }

        // Footer timestamp
        int footerRow = firstDataRow + sheet.Students.Count + 1;
        ws.Cell(footerRow, 1).SetValue(
            $"تاريخ التوليد: {sheet.GeneratedAt.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture)} — عدد التلاميذ: {sheet.Students.Count}");
        ws.Cell(footerRow, 1).Style.Font.Italic = true;

        ws.Column(1).Width = 6;
        ws.Column(2).Width = 16;
        ws.Column(3).Width = 28;
        for (int c = 4; c <= totalColumns - 1; c++)
        {
            ws.Column(c).Width = 14;
        }

        ws.Column(totalColumns).Width = 20;

        ws.PageSetup.PaperSize = XLPaperSize.A4Paper;
        ws.PageSetup.PageOrientation = totalColumns > 8
            ? XLPageOrientation.Landscape
            : XLPageOrientation.Portrait;
        ws.PageSetup.PagesWide = 1;
        ws.PageSetup.PagesTall = 0;

        using var ms = new MemoryStream();
        workbook.SaveAs(ms);
        return ms.ToArray();
    }

    private static void WriteMetaPair(IXLWorksheet ws, int row, int labelCol, string label, string value)
    {
        IXLCell lbl = ws.Cell(row, labelCol);
        lbl.SetValue(label);
        lbl.Style.Font.Bold = true;

        IXLCell val = ws.Cell(row, labelCol + 1);
        val.Style.NumberFormat.Format = "@";
        val.SetValue(value);
    }

    private static async Task WriteAtomicallyAsync(string path, byte[] bytes, CancellationToken ct)
    {
        string destination = Path.GetFullPath(path);
        string directory = Path.GetDirectoryName(destination)
            ?? throw new ArgumentException("مسار التصدير يجب أن يتضمن مجلدًا.", nameof(path));
        Directory.CreateDirectory(directory);

        bool replacing = File.Exists(destination);
        string? stage = null;
        try
        {
            string candidate = Path.Combine(directory, StagePrefix + Guid.NewGuid().ToString("N"));
            using (var output = new FileStream(
                candidate, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous))
            {
                stage = candidate;
                await output.WriteAsync(bytes, ct).ConfigureAwait(false);
                output.Flush(flushToDisk: true);
            }

            ct.ThrowIfCancellationRequested();
            if (replacing)
            {
                File.Replace(stage, destination, null);
            }
            else
            {
                File.Move(stage, destination, overwrite: false);
            }

            stage = null;
        }
        finally
        {
            if (stage is not null)
            {
                try
                {
                    File.Delete(stage);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
    }
}
