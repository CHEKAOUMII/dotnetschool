using ClosedXML.Excel;
using Pencil2.Application.Students;
using Pencil2.Domain.Profile;
using Pencil2.Domain.Students;

namespace Pencil2.Infrastructure.Reporting;

public sealed class ClosedXmlAgeRiskExporter : IAgeRiskExcelExporter
{
    public async Task ExportAsync(AgeRiskExportRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.OutputPath);
        ct.ThrowIfCancellationRequested();
        byte[] bytes = BuildWorkbookBytes(request);
        string destination = Path.GetFullPath(request.OutputPath);
        string directory = Path.GetDirectoryName(destination)
            ?? throw new ArgumentException("مسار التصدير غير صالح.", nameof(request));
        Directory.CreateDirectory(directory);
        string stage = Path.Combine(directory, $".age-risk-export-{Guid.NewGuid():N}.xlsx");
        try
        {
            await File.WriteAllBytesAsync(stage, bytes, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            File.Move(stage, destination, overwrite: true);
        }
        finally
        {
            if (File.Exists(stage))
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

    internal static byte[] BuildWorkbookBytes(AgeRiskExportRequest request)
    {
        using var workbook = new XLWorkbook();
        workbook.RightToLeft = true;

        IXLWorksheet summary = workbook.Worksheets.Add("ملخص المستويات");
        summary.RightToLeft = true;
        WriteHeader(summary, request);
        string riskHeader = $"خطر (فارق ≥ +{request.Policy.RiskGapYears} أو تكرار ≥ {request.Policy.RepetitionRiskCount})";
        string criticalHeader = $"حرج (فارق ≥ +{request.Policy.CriticalGapYears} أو تكرار ≥ {request.Policy.RepetitionCriticalCount} "
            + $"أو بالمستوى ≥ {request.Policy.CurrentLevelCriticalRepetitions})";
        string compulsoryHeader = request.Policy.CompulsorySchoolingMaxAge
            == LevelAgePolicy.DefaultCompulsorySchoolingMaxAge
                ? $"معرضون للخطر ضمن السن الإلزامي (≤ {request.Policy.CompulsorySchoolingMaxAge})"
                : $"معرضون للخطر ضمن الحد المبلّغ المضبوط (≤ {request.Policy.CompulsorySchoolingMaxAge})";
        string[] headers =
        [
            "المستوى",
            "عدد المتمدرسين",
            "تاريخ ازدياد صالح",
            "تاريخ ناقص/غير صالح",
            "العمر المعياري",
            "متوسط السن",
            riskHeader,
            criticalHeader,
            compulsoryHeader,
            "نسبة الخطر %",
        ];
        WriteHeaders(summary, 5, headers);

        int row = 6;
        foreach (IGrouping<string, AgeRiskStudent> group in request.Rows
            .Where(item => item.Student.Status == StudentStatus.Active
                && item.Evaluation.CanonicalLevelKey is not null)
            .GroupBy(item => item.Evaluation.CanonicalLevelKey!, StringComparer.OrdinalIgnoreCase)
            .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase))
        {
            LevelAgeSummary level = StudentAgeRiskEvaluator.Summarize(
                group.Key, request.Policy, group.Select(item => item.Evaluation));
            summary.Cell(row, 1).Value = group.Key;
            summary.Cell(row, 2).Value = level.ActiveCount;
            summary.Cell(row, 3).Value = level.ValidAgeCount;
            summary.Cell(row, 4).Value = level.InvalidOrMissingBirthDateCount;
            summary.Cell(row, 5).Value = level.ExpectedAge;
            summary.Cell(row, 6).Value = level.AverageAge;
            summary.Cell(row, 7).Value = level.RiskCount;
            summary.Cell(row, 8).Value = level.CriticalCount;
            summary.Cell(row, 9).Value = level.AtRiskWithinCompulsoryAgeCount;
            summary.Cell(row, 10).Value = level.RiskRatePercent;
            row++;
        }

        IXLWorksheet list = workbook.Worksheets.Add("لائحة التلاميذ");
        list.RightToLeft = true;
        WriteHeader(list, request);
        WriteHeaders(list, 5,
        [
            "رمز مسار", "الاسم الكامل", "الجنس", "المستوى", "القسم", "تاريخ الازدياد",
            $"السن في 31/12/{SchoolYearStart(request.SchoolYear)}", "العمر المعياري",
            "الفارق العمري", $"وضعية الحد المبلّغ ({request.Policy.CompulsorySchoolingMaxAge})",
            "تكرار المستوى الحالي", "إجمالي التكرار", "درجة الخطر", "سبب التصنيف",
        ]);

        row = 6;
        foreach (AgeRiskStudent item in request.Rows)
        {
            StudentAgeEvaluation evaluation = item.Evaluation;
            list.Cell(row, 1).Value = item.Student.Code;
            list.Cell(row, 1).Style.NumberFormat.Format = "@";
            list.Cell(row, 2).Value = SanitizeFormula(item.Student.FullName);
            list.Cell(row, 3).Value = SanitizeFormula(item.Student.Gender ?? "—");
            list.Cell(row, 4).Value = evaluation.CanonicalLevelKey ?? "غير معروف";
            list.Cell(row, 5).Value = SanitizeFormula(item.Student.Section ?? "—");
            if (item.Student.BirthDate is { } birthDate)
            {
                list.Cell(row, 6).Value = birthDate.ToDateTime(TimeOnly.MinValue);
                list.Cell(row, 6).Style.DateFormat.Format = "dd/mm/yyyy";
            }
            else
            {
                list.Cell(row, 6).Value = "—";
            }
            list.Cell(row, 7).Value = evaluation.Age;
            list.Cell(row, 8).Value = evaluation.ExpectedAge;
            list.Cell(row, 9).Value = evaluation.AgeGap;
            list.Cell(row, 10).Value = CompulsoryLabel(evaluation.CompulsoryStatus, request.Policy);
            if (evaluation.HistoryAvailable)
            {
                list.Cell(row, 11).Value = evaluation.CurrentLevelRepetitions;
                list.Cell(row, 12).Value = evaluation.TotalObservedRepetitions;
            }
            else
            {
                list.Cell(row, 11).Value = AgeRiskReportText.RepetitionUnavailable;
                list.Cell(row, 12).Value = AgeRiskReportText.RepetitionUnavailable;
            }
            list.Cell(row, 13).Value = evaluation.FinalRiskLevel.HasValue
                ? RiskLevelLabels.Label(evaluation.FinalRiskLevel.Value)
                : "غير متاح";
            list.Cell(row, 14).Value = SanitizeFormula(evaluation.ReasonText);
            row++;
        }

        summary.Columns().AdjustToContents();
        list.Columns().AdjustToContents();
        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    private static void WriteHeader(IXLWorksheet sheet, AgeRiskExportRequest request)
    {
        sheet.Cell(1, 1).Value = "متوسط السن ومؤشرات تجاوز السن / التكرار";
        sheet.Cell(1, 1).Style.Font.Bold = true;
        sheet.Cell(2, 1).Value = $"سنة الوثيقة: {request.SchoolYear}";
        sheet.Cell(2, 3).Value = $"السلك: {request.CycleLabel}";
        sheet.Cell(3, 1).Value = $"الفلاتر: {FilterText(request.AppliedFilters)}";
        sheet.Cell(3, 4).Value = AgeRiskReportText.DescribeThresholds(request.Policy);
    }

    private static void WriteHeaders(IXLWorksheet sheet, int row, string[] headers)
    {
        for (int column = 0; column < headers.Length; column++)
        {
            IXLCell cell = sheet.Cell(row, column + 1);
            cell.Value = headers[column];
            cell.Style.Font.Bold = true;
            cell.Style.Fill.BackgroundColor = XLColor.AliceBlue;
            cell.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
        }
    }

    private static string FilterText(IReadOnlyDictionary<string, string> filters) =>
        filters.Count == 0
            ? "الكل"
            : string.Join("؛ ", filters.Select(pair => $"{pair.Key}: {pair.Value}"));

    private static string SchoolYearStart(string schoolYear) =>
        schoolYear.Split('/', 2)[0];

    private static string CompulsoryLabel(CompulsorySchoolingStatus status, LevelAgePolicy policy)
    {
        bool configured = policy.CompulsorySchoolingMaxAge
            != LevelAgePolicy.DefaultCompulsorySchoolingMaxAge;
        return
        status switch
        {
            CompulsorySchoolingStatus.WithinCompulsoryAge =>
                configured
                    ? $"ضمن الحد المبلّغ المضبوط (≤ {policy.CompulsorySchoolingMaxAge})"
                    : $"ضمن السن الإلزامي للتمدرس (≤ {policy.CompulsorySchoolingMaxAge})",
            CompulsorySchoolingStatus.PastCompulsoryAge =>
                configured
                    ? $"فوق الحد المبلّغ المضبوط (> {policy.CompulsorySchoolingMaxAge})"
                    : $"فوق سن التمدرس الإلزامي (> {policy.CompulsorySchoolingMaxAge})",
            _ => "غير معروف",
        };
    }

    private static string SanitizeFormula(string value) =>
        value.StartsWith('=') || value.StartsWith('+') || value.StartsWith('-') || value.StartsWith('@')
            ? "'" + value
            : value;
}
