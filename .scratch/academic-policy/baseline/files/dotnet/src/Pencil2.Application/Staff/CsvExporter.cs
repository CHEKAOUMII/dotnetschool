// Shared staff/students reconstruction (§4): CSV export helper.
// Ports js/shared/csv.js (csvEscape, hardened tracking version): every cell is
// double-quoted with internal quotes doubled, and values starting with
// = + - @ tab CR get a leading apostrophe against formula injection.
// Files carry a UTF-8 BOM and LF row separators, like the legacy exporters.
using System.Text;

namespace Pencil2.Application.Staff;

public static class CsvExporter
{
    /// <summary>Escapes one cell (always double-quoted, formula-hardened).</summary>
    public static string EscapeCell(object? value)
    {
        string text = value?.ToString() ?? string.Empty;
        if (text.Length > 0 && IsFormulaLead(text[0]))
        {
            text = "'" + text;
        }

        return "\"" + text.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }

    /// <summary>Builds one comma-joined row from escaped cells.</summary>
    public static string BuildRow(IEnumerable<object?> cells)
    {
        ArgumentNullException.ThrowIfNull(cells);
        return string.Join(",", cells.Select(EscapeCell));
    }

    /// <summary>
    /// Builds a full CSV payload: BOM + header row + data rows, LF-separated.
    /// Headers are emitted verbatim (legacy-faithful: the legacy pages join raw
    /// header labels); data cells are escaped via <see cref="EscapeCell"/>.
    /// </summary>
    public static string BuildFile(
        IEnumerable<string> headers, IEnumerable<IEnumerable<object?>> rows)
    {
        ArgumentNullException.ThrowIfNull(headers);
        ArgumentNullException.ThrowIfNull(rows);
        StringBuilder builder = new();
        builder.Append('\uFEFF');
        builder.Append(string.Join(",", headers));
        foreach (IEnumerable<object?> row in rows)
        {
            builder.Append('\n');
            builder.Append(BuildRow(row));
        }

        return builder.ToString();
    }

    /// <summary>Encodes a payload from <see cref="BuildFile"/> as UTF-8 bytes.</summary>
    public static byte[] ToBytes(string csv) => Encoding.UTF8.GetBytes(csv);

    private static bool IsFormulaLead(char lead) => lead is '=' or '+' or '-' or '@' or '\t' or '\r';
}
