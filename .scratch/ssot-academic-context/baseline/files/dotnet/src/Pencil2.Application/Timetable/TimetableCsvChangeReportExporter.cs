using System.Globalization;
using System.Text;

namespace Pencil2.Application.Timetable;

public sealed record TimetableCsvExportOptions(
    bool EmitBom = true,
    string Delimiter = ",",
    bool UseArabicHeaders = false,
    string SchoolYear = "",
    string CycleCode = "",
    string Actor = "");

/// <summary>
/// Exports pending and session-committed changes from an ITimetableWorkspace to RFC 4180 CSV.
/// Sanitizes against spreadsheet formula injection (=, +, -, @, \t, \r).
/// Employs canonical resource display labels instead of internal keys or database IDs.
/// Pure projection: export failure or cancellation never mutates the workspace.
/// </summary>
public static class TimetableCsvChangeReportExporter
{
    private static readonly char[] FormulaTriggers = ['=', '+', '-', '@', '\t', '\r'];

    private static readonly string[] EnglishHeaders =
    [
        "Timestamp",
        "State",
        "Operation",
        "Resource",
        "Day",
        "Period",
        "Slot",
        "Subject",
        "Details",
        "OperationId", "SchoolYear", "CycleCode", "Actor",
    ];

    private static readonly string[] ArabicHeaders =
    [
        "التاريخ والوقت",
        "الحالة",
        "العملية",
        "المورد",
        "اليوم",
        "الفترة",
        "الحصة",
        "المادة",
        "التفاصيل",
        "معرف العملية", "السنة الدراسية", "السلك", "المستخدم",
    ];

    public static string Export(
        ITimetableWorkspace workspace,
        TimetableCsvExportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        options ??= new TimetableCsvExportOptions();

        IReadOnlyList<TimetableWorkspaceChangeReport> reports = workspace.GetChangeReport();
        return Export(reports, workspace.DraftDocument, options with { SchoolYear = workspace.SchoolYear, CycleCode = workspace.CycleCode });
    }

    public static string Export(
        IReadOnlyList<TimetableWorkspaceChangeReport> reports,
        TimetableDocument? document = null,
        TimetableCsvExportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(reports);
        options ??= new TimetableCsvExportOptions();

        var sb = new StringBuilder();
        string delimiter = options.Delimiter;

        // 1. Headers
        string[] headers = options.UseArabicHeaders ? ArabicHeaders : EnglishHeaders;
        sb.AppendLine(string.Join(delimiter, headers.Select(h => EscapeCsvCell(h, delimiter))));

        // 2. Rows
        foreach (TimetableWorkspaceChangeReport report in reports)
        {
            string timestamp = report.Timestamp.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            string state = report.State == TimetableChangeState.Pending ? "Pending" : "Committed";
            string operation = FormatOperationKind(report.OperationKind);
            string resource = FormatCanonicalResource(report.ResourceLabel, document, report);
            string day = report.Day ?? string.Empty;
            string period = report.Period?.ToString() ?? string.Empty;
            string slot = FormatSlotSummary(report);
            string subject = FormatSubject(report);
            string details = report.Description ?? string.Empty;

            string[] row =
            [
                timestamp,
                state,
                operation,
                resource,
                day,
                period,
                slot,
                subject,
                details,
                report.OperationId, options.SchoolYear, options.CycleCode, options.Actor,
            ];

            sb.AppendLine(string.Join(delimiter, row.Select(c => EscapeCsvCell(c, delimiter))));
        }

        return sb.ToString();
    }

    public static byte[] ExportBytes(
        ITimetableWorkspace workspace,
        TimetableCsvExportOptions? options = null)
    {
        options ??= new TimetableCsvExportOptions();
        string csv = Export(workspace, options);
        return EncodeCsv(csv, options.EmitBom);
    }

    public static byte[] ExportBytes(
        IReadOnlyList<TimetableWorkspaceChangeReport> reports,
        TimetableDocument? document = null,
        TimetableCsvExportOptions? options = null)
    {
        options ??= new TimetableCsvExportOptions();
        string csv = Export(reports, document, options);
        return EncodeCsv(csv, options.EmitBom);
    }

    private static byte[] EncodeCsv(string csv, bool emitBom)
    {
        byte[] content = Encoding.UTF8.GetBytes(csv);
        return emitBom ? Encoding.UTF8.GetPreamble().Concat(content).ToArray() : content;
    }

    public static async Task ExportAsync(
        ITimetableWorkspace workspace,
        Stream destinationStream,
        TimetableCsvExportOptions? options = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(destinationStream);
        ct.ThrowIfCancellationRequested();

        byte[] bytes = ExportBytes(workspace, options);
        await destinationStream.WriteAsync(bytes, ct).ConfigureAwait(false);
        await destinationStream.FlushAsync(ct).ConfigureAwait(false);
    }

    public static async Task ExportToFileAsync(
        ITimetableWorkspace workspace,
        string filePath,
        TimetableCsvExportOptions? options = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ct.ThrowIfCancellationRequested();

        byte[] bytes = ExportBytes(workspace, options);
        string? directory = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        await File.WriteAllBytesAsync(filePath, bytes, ct).ConfigureAwait(false);
    }

    public static string EscapeCsvCell(string? value, string delimiter = ",")
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        // 1. Spreadsheet formula injection sanitization:
        // Prefix with ' if cell starts with =, +, -, @, \t, or \r
        string sanitized = value;
        if (StartsWithFormulaTrigger(sanitized))
        {
            sanitized = "'" + sanitized;
        }

        // 2. RFC 4180 CSV quoting:
        // Quote if cell contains delimiter, quote, newline, or carriage return
        bool needsQuotes = sanitized.Contains(delimiter, StringComparison.Ordinal)
            || sanitized.Contains('\"', StringComparison.Ordinal)
            || sanitized.Contains('\n', StringComparison.Ordinal)
            || sanitized.Contains('\r', StringComparison.Ordinal)
            || sanitized.StartsWith(' ')
            || sanitized.EndsWith(' ');

        if (needsQuotes)
        {
            sanitized = "\"" + sanitized.Replace("\"", "\"\"") + "\"";
        }

        return sanitized;
    }

    public static bool StartsWithFormulaTrigger(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return false;
        }

        char firstChar = value[0];
        foreach (char trigger in FormulaTriggers)
        {
            if (firstChar == trigger)
            {
                return true;
            }
        }

        return false;
    }

    private static string FormatOperationKind(TimetableOperationKind kind) =>
        kind switch
        {
            TimetableOperationKind.AddLesson => "Add",
            TimetableOperationKind.EditLesson => "Edit",
            TimetableOperationKind.DeleteLesson => "Delete",
            TimetableOperationKind.MoveLesson => "Move",
            TimetableOperationKind.ClearLessons => "Clear",
            TimetableOperationKind.RedistributionBatch => "Redistribution",
            _ => kind.ToString(),
        };

    private static TimetableActivity? GetFirstActivity(TimetableWorkspaceChangeReport report)
    {
        if (report.AfterActivities.Count > 0)
        {
            return report.AfterActivities[0];
        }

        if (report.BeforeActivities.Count > 0)
        {
            return report.BeforeActivities[0];
        }

        return null;
    }

    private static string FormatCanonicalResource(
        string? rawResource,
        TimetableDocument? document,
        TimetableWorkspaceChangeReport report)
    {
        string label = (rawResource ?? string.Empty).Trim();

        if (document is not null && document.Teachers.Any(t => string.Equals(t.Key, label, StringComparison.OrdinalIgnoreCase)))
        {
            return document.ResolveTeacher(label).GetSafeDisplayName();
        }

        // 1. If it's a storage key like dbteacher:123 or tafwij:xyz
        if (TeacherIdentity.IsStorageKey(label))
        {
            if (document is not null)
            {
                TeacherIdentity identity = document.ResolveTeacher(label);
                return identity.GetSafeDisplayName();
            }

            // Fallback cleaning if no document context
            if (label.StartsWith("tafwij:", StringComparison.OrdinalIgnoreCase))
            {
                return label[7..].Replace('_', ' ').Trim();
            }

            if (label.StartsWith("dbteacher:", StringComparison.OrdinalIgnoreCase))
            {
                return $"أستاذ {label[10..]}";
            }
        }

        // 2. Check activities on report for canonical teacher display name if label is empty
        if (string.IsNullOrWhiteSpace(label))
        {
            TimetableActivity? act = GetFirstActivity(report);
            if (act is not null)
            {
                if (act.Teacher is not null)
                {
                    return act.Teacher.GetSafeDisplayName();
                }

                if (document is not null)
                {
                    return document.ResolveTeacher(act.TeacherKey).GetSafeDisplayName();
                }

                return act.TeacherKey;
            }
        }

        return label;
    }

    private static string FormatSlotSummary(TimetableWorkspaceChangeReport report)
    {
        if (!string.IsNullOrWhiteSpace(report.SlotSummary))
        {
            return report.SlotSummary;
        }

        TimetableActivity? act = GetFirstActivity(report);
        if (act is not null)
        {
            return string.Join(", ", act.Span.SlotKeys);
        }

        return string.Empty;
    }

    private static string FormatSubject(TimetableWorkspaceChangeReport report)
    {
        TimetableActivity? act = GetFirstActivity(report);
        if (act is not null)
        {
            return !string.IsNullOrWhiteSpace(act.Subject.SubjectName)
                ? act.Subject.SubjectName
                : act.Subject.SourceName;
        }

        return string.Empty;
    }
}
