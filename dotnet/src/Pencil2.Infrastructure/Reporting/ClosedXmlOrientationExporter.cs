using System.Globalization;
using ClosedXML.Excel;
using Pencil2.Application.Profile;
using Pencil2.Domain.Profile;

namespace Pencil2.Infrastructure.Reporting;

/// <summary>
/// ClosedXML exporter for Orientation Decision lists and statistics.
/// Uses atomic same-directory staged write and keeps Massar codes strictly as text.
/// </summary>
public sealed class ClosedXmlOrientationExporter : IOrientationExcelExporter
{
    private const string StagePrefix = ".orientation-export-stage-";

    public async Task ExportAsync(OrientationExportRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.OutputPath);
        ct.ThrowIfCancellationRequested();

        byte[] bytes = BuildWorkbookBytes(request);
        await WriteAtomicAsync(request.OutputPath, bytes, ct).ConfigureAwait(false);
    }

    internal static byte[] BuildWorkbookBytes(OrientationExportRequest request)
    {
        using var workbook = new XLWorkbook();
        workbook.RightToLeft = true;

        IXLWorksheet listSheet = workbook.Worksheets.Add("قرارات التوجيه");
        listSheet.RightToLeft = true;
        WriteListSheet(listSheet, request);

        IXLWorksheet statsSheet = workbook.Worksheets.Add("الإحصائيات");
        statsSheet.RightToLeft = true;
        WriteStatsSheet(statsSheet, request);

        using var ms = new MemoryStream();
        workbook.SaveAs(ms);
        return ms.ToArray();
    }

    private static void WriteListSheet(IXLWorksheet sheet, OrientationExportRequest request)
    {
        CultureInfo arabic = CultureInfo.GetCultureInfo("ar-MA");
        sheet.Cell(1, 1).Value = "لوائح قرارات التوجيه";
        sheet.Cell(1, 1).Style.Font.Bold = true;
        sheet.Cell(1, 1).Style.Font.FontSize = 14;

        sheet.Cell(2, 1).Value = $"سنة الوثيقة: {request.SchoolYear}";
        sheet.Cell(2, 3).Value = $"السلك: {request.CycleLabel}";
        sheet.Cell(2, 5).Value = $"التجميع: {GroupModeLabel(request.GroupMode)}";
        sheet.Cell(2, 7).Value = $"تاريخ التصدير: {request.ExportedAtUtc.ToString("yyyy-MM-dd", arabic)}";

        string[] headers =
        [
            "#",
            "رمز مسار",
            "الاسم الكامل",
            "القسم",
            "المسلك الأصلي",
            "الرغبة 1",
            "مؤسسة الرغبة 1",
            "الرغبة 2",
            "مؤسسة الرغبة 2",
            "المسلك النهائي",
            "مؤسسة الاستقبال",
            "الحالة",
            "سبب الاختلاف",
            "منتقل",
        ];

        int rowIdx = 4;
        IEnumerable<IGrouping<string, OrientationCaseDto>> groups = GroupRows(request.Rows, request.GroupMode, request.StreamLabels);
        int index = 1;

        foreach (IGrouping<string, OrientationCaseDto> group in groups)
        {
            if (request.GroupMode != OrientationExportGroupMode.FilteredList)
            {
                IXLRange groupHeader = sheet.Range(rowIdx, 1, rowIdx, headers.Length);
                groupHeader.Merge();
                sheet.Cell(rowIdx, 1).Value = $"{group.Key} ({group.Count()})";
                groupHeader.Style.Font.Bold = true;
                groupHeader.Style.Fill.BackgroundColor = XLColor.LightGray;
                rowIdx++;
            }

            for (int col = 1; col <= headers.Length; col++)
            {
                IXLCell cell = sheet.Cell(rowIdx, col);
                cell.Value = headers[col - 1];
                cell.Style.Font.Bold = true;
                cell.Style.Fill.BackgroundColor = XLColor.AliceBlue;
                cell.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
            }

            rowIdx++;

            foreach (OrientationCaseDto item in group)
            {
                sheet.Cell(rowIdx, 1).Value = index++;

                // Preserve Massar code strictly as text (no numeric coercion).
                IXLCell codeCell = sheet.Cell(rowIdx, 2);
                codeCell.Value = item.StudentCode;
                codeCell.Style.NumberFormat.Format = "@";

                sheet.Cell(rowIdx, 3).Value = SanitizeFormula(item.FullName);
                sheet.Cell(rowIdx, 4).Value = SanitizeFormula(item.Section ?? "—");
                sheet.Cell(rowIdx, 5).Value = SanitizeFormula(ResolveStreamLabel(item.OriginStream, request.StreamLabels) ?? "—");
                sheet.Cell(rowIdx, 6).Value = SanitizeFormula(ResolveStreamLabel(item.Choice1, request.StreamLabels) ?? "—");
                sheet.Cell(rowIdx, 7).Value = SanitizeFormula(item.Choice1Institution ?? "—");
                sheet.Cell(rowIdx, 8).Value = SanitizeFormula(ResolveStreamLabel(item.Choice2, request.StreamLabels) ?? "—");
                sheet.Cell(rowIdx, 9).Value = SanitizeFormula(item.Choice2Institution ?? "—");
                sheet.Cell(rowIdx, 10).Value = SanitizeFormula(ResolveStreamLabel(item.AssignedStream, request.StreamLabels) ?? "—");
                sheet.Cell(rowIdx, 11).Value = SanitizeFormula(item.ReceivingInstitution ?? "—");
                sheet.Cell(rowIdx, 12).Value = OrientationDecisionStatusCodes.ToArabicLabel(item.DecisionStatus);
                sheet.Cell(rowIdx, 13).Value = SanitizeFormula(item.DeviationReason ?? "—");
                sheet.Cell(rowIdx, 14).Value = item.IsTransferred ? "نعم" : "لا";

                for (int col = 1; col <= headers.Length; col++)
                {
                    sheet.Cell(rowIdx, col).Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
                }

                rowIdx++;
            }

            rowIdx++;
        }

        sheet.Columns().AdjustToContents();
    }

    private static void WriteStatsSheet(IXLWorksheet sheet, OrientationExportRequest request)
    {
        sheet.Cell(1, 1).Value = "إحصائيات التوجيه";
        sheet.Cell(1, 1).Style.Font.Bold = true;
        sheet.Cell(1, 1).Style.Font.FontSize = 14;

        sheet.Cell(2, 1).Value = $"سنة الوثيقة: {request.SchoolYear}";
        sheet.Cell(2, 2).Value = $"السلك: {request.CycleLabel}";

        int r = 4;
        sheet.Cell(r, 1).Value = "المؤشر";
        sheet.Cell(r, 2).Value = "العدد";
        sheet.Range(r, 1, r, 2).Style.Font.Bold = true;
        r++;

        (string Label, int Count)[] kpis =
        [
            ("إجمالي التلاميذ", request.Summary.TotalStudents),
            ("بدون طلب", request.Summary.NoRequestCount),
            ("طلب قيد المراجعة", request.Summary.UnderReviewCount),
            ("قرار معتمد", request.Summary.ApprovedCount),
            ("المنتقلون (مؤسسة استقبال أخرى)", request.Summary.TransferredCount),
            ("قرارات مختلفة عن الرغبة الأولى", request.Summary.DeviatedCount),
        ];

        foreach ((string label, int count) in kpis)
        {
            sheet.Cell(r, 1).Value = label;
            sheet.Cell(r, 2).Value = count;
            r++;
        }

        r += 2;
        sheet.Cell(r, 1).Value = "التوزيع حسب المسلك النهائي";
        sheet.Cell(r, 2).Value = "العدد";
        sheet.Range(r, 1, r, 2).Style.Font.Bold = true;
        r++;

        foreach (OrientationStreamStat stat in request.Summary.StreamStats)
        {
            sheet.Cell(r, 1).Value = SanitizeFormula(stat.StreamLabel);
            sheet.Cell(r, 2).Value = stat.Count;
            r++;
        }

        r += 2;
        sheet.Cell(r, 1).Value = "التوزيع حسب مؤسسة الاستقبال";
        sheet.Cell(r, 2).Value = "العدد";
        sheet.Cell(r, 3).Value = "خارجية";
        sheet.Range(r, 1, r, 3).Style.Font.Bold = true;
        r++;

        foreach (OrientationInstitutionStat stat in request.Summary.InstitutionStats)
        {
            sheet.Cell(r, 1).Value = SanitizeFormula(stat.InstitutionName);
            sheet.Cell(r, 2).Value = stat.Count;
            sheet.Cell(r, 3).Value = stat.IsExternal ? "نعم" : "لا";
            r++;
        }

        sheet.Columns().AdjustToContents();
    }

    private static IEnumerable<IGrouping<string, OrientationCaseDto>> GroupRows(
        IReadOnlyList<OrientationCaseDto> rows,
        OrientationExportGroupMode mode,
        IReadOnlyDictionary<string, string> streamLabels) => mode switch
    {
        OrientationExportGroupMode.ByClass => rows.GroupBy(r => string.IsNullOrWhiteSpace(r.Section) ? "بدون قسم" : r.Section!),
        OrientationExportGroupMode.ByStream => rows.GroupBy(r => ResolveStreamLabel(r.AssignedStream, streamLabels) ?? "غير محدد"),
        OrientationExportGroupMode.ByReceivingInstitution => rows.GroupBy(r => string.IsNullOrWhiteSpace(r.ReceivingInstitution) ? "غير محددة" : r.ReceivingInstitution!),
        _ => rows.GroupBy(_ => "الكل"),
    };

    private static string? ResolveStreamLabel(string? code, IReadOnlyDictionary<string, string> labels)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return null;
        }

        return labels.TryGetValue(code.Trim(), out string? label) ? $"{label} ({code.Trim()})" : code.Trim();
    }

    private static string GroupModeLabel(OrientationExportGroupMode mode) => mode switch
    {
        OrientationExportGroupMode.ByClass => "حسب الأقسام",
        OrientationExportGroupMode.ByStream => "حسب الشعب والمسالك",
        OrientationExportGroupMode.ByReceivingInstitution => "حسب مؤسسات الاستقبال",
        _ => "القائمة المصفاة",
    };

    private static string SanitizeFormula(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        return value[0] is '=' or '+' or '-' or '@' or '\t' or '\r'
            ? "'" + value
            : value;
    }

    private static async Task WriteAtomicAsync(string path, byte[] bytes, CancellationToken ct)
    {
        string destination = Path.GetFullPath(path);
        string directory = Path.GetDirectoryName(destination)
            ?? throw new ArgumentException("Export destination must include a directory.", nameof(path));
        Directory.CreateDirectory(directory);
        bool replacing = File.Exists(destination);
        string? stage = null;

        try
        {
            string candidate = Path.Combine(directory, StagePrefix + Guid.NewGuid().ToString("N"));
            await using (var output = new FileStream(candidate, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous))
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
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }
    }
}
