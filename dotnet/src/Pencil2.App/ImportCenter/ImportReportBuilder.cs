using System.Globalization;
using System.Text;
using Pencil2.App.Services;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.ImportCenter.NotesCc;

namespace Pencil2.App.ImportCenter;

/// <summary>Effective report data for a preview or a committed import.</summary>
public sealed record ImportReportData(
    string FileName,
    int TotalRows,
    int ValidRows,
    int? CommittedRows,
    int? SkippedRows,
    IReadOnlyList<RowReject> Rejects,
    IReadOnlyList<RowReject> Warnings)
{
    public bool HasRejects => Rejects.Count > 0;

    /// <summary>CSV export: effective rejects followed by the retained preview warnings.</summary>
    public string ToCsv(Func<string, string> localize)
    {
        ArgumentNullException.ThrowIfNull(localize);
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(
            ",",
            CsvField(localize("Import_Report_Header_Row")),
            CsvField(localize("Import_Report_Header_Assessment")),
            CsvField(localize("Import_Report_Header_Code")),
            CsvField(localize("Import_Report_Header_Detail"))));
        foreach (RowReject reject in Rejects.Concat(Warnings))
        {
            sb.AppendLine(string.Join(
                ",",
                reject.RowNumber.ToString(CultureInfo.InvariantCulture),
                CsvField(AssessmentLabel(reject)),
                CsvField(reject.Code),
                CsvField(reject.Detail)));
        }

        return sb.ToString();
    }

    /// <summary>
    /// Clipboard summary. Counts come from this effective data: committed and
    /// skipped rows appear only after a commit, and the rejected count is the
    /// authoritative (post-commit) count rather than the preview count.
    /// </summary>
    public string ToClipboardText(IReadOnlyList<string> exclusionMessages)
    {
        ArgumentNullException.ThrowIfNull(exclusionMessages);
        var sb = new StringBuilder();
        sb.AppendLine(CultureInfo.InvariantCulture, $"ملف الاستيراد: {FileName}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"إجمالي الصفوف: {TotalRows}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"الصفوف الصالحة: {ValidRows}");
        if (CommittedRows is { } committed)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"الصفوف المحفوظة: {committed}");
            sb.AppendLine(CultureInfo.InvariantCulture, $"الصفوف المتخطاة: {SkippedRows ?? 0}");
        }

        sb.AppendLine(CultureInfo.InvariantCulture, $"الصفوف المرفوضة: {Rejects.Count}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"التنبيهات: {Warnings.Count}");
        if (exclusionMessages.Count > 0)
        {
            sb.AppendLine();
            foreach (string message in exclusionMessages)
            {
                sb.AppendLine(message);
            }
        }

        sb.AppendLine();
        sb.AppendLine("الأخطاء والصفوف المرفوضة:");
        foreach (RowReject reject in Rejects)
        {
            string assessment = AssessmentLabel(reject);
            string tag = assessment.Length > 0 ? $" [{assessment}]" : string.Empty;
            sb.AppendLine(CultureInfo.InvariantCulture, $"الصف {reject.RowNumber}{tag}: [{reject.Code}] {reject.Detail}");
        }

        sb.AppendLine();
        sb.AppendLine("التنبيهات:");
        foreach (RowReject warning in Warnings)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"[{warning.Code}] {warning.Detail}");
        }

        return sb.ToString();
    }

    /// <summary>
    /// Excel row numbers are already carried by <see cref="RowReject.RowNumber"/>;
    /// the assessment column names the cell's assessment for grade rejects.
    /// </summary>
    private static string AssessmentLabel(RowReject reject)
    {
        string field = (reject.Field ?? string.Empty).Trim();
        if (field.Length == 0)
        {
            return string.Empty;
        }

        return NotesCcAssessments.ResolveCode(field)?.HeaderAr ?? field;
    }

    private static string CsvField(string? value) =>
        $"\"{(value ?? string.Empty).Replace("\"", "\"\"")}\"";
}

/// <summary>Builds <see cref="ImportReportData"/> from preview and commit outcome.</summary>
public static class ImportReportBuilder
{
    public static string CompletionMessage(ImportCommitResult outcome, ILocalizer localizer) => outcome switch
    {
        { IsNoOp: true } => localizer.GetString("Import_Result_Unchanged"),
        { Kind: ImportKind.MassarStudents, SaveState: ImportSaveState.FullySaved, SkippedRows: 0 } result =>
            localizer.GetString("Import_Result_Students", result.CommittedRows),
        { SaveState: ImportSaveState.FullySaved } result => result.SkippedRows > 0
            ? localizer.GetString("Import_Result_Skipped", result.CommittedRows, result.SkippedRows)
            : localizer.GetString("Import_Result_Saved", result.CommittedRows),
        { SaveState: ImportSaveState.PartiallySaved } result =>
            localizer.GetString("Import_Result_Partial", result.CommittedRows),
        _ => localizer.GetString("Import_Result_None"),
    };

    /// <summary>
    /// Returns null when neither a preview nor a commit result exists. When a
    /// commit result exists its counts and rejects are authoritative; preview
    /// warnings are retained as-is.
    /// </summary>
    public static ImportReportData? From(ImportReviewReport? review, ImportCommitResult? result)
    {
        if (review is null && result is null)
        {
            return null;
        }

        return new ImportReportData(
            FileName: result?.FileName ?? review!.FileName,
            TotalRows: review?.TotalRows ?? 0,
            ValidRows: review?.ValidRows ?? 0,
            CommittedRows: result?.CommittedRows,
            SkippedRows: result?.SkippedRows,
            Rejects: result?.Rejects ?? review!.Rejects,
            Warnings: review?.Warnings ?? Array.Empty<RowReject>());
    }
}
