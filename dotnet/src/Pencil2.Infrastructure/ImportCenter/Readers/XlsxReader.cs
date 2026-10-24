// Excel XLSX reader using ClosedXML with Massar template detection.
// All cells are read as text to prevent Massar code corruption.
using System.Globalization;
using ClosedXML.Excel;
using Pencil2.Application.ImportCenter;

namespace Pencil2.Infrastructure.ImportCenter.Readers;

public sealed class XlsxReader : IImportReader
{
    public bool CanRead(string fileName)
    {
        string ext = System.IO.Path.GetExtension(fileName);
        return string.Equals(ext, ".xlsx", StringComparison.OrdinalIgnoreCase);
    }

    public Task<IReadOnlyList<ImportRow>> ReadAsync(string path, CancellationToken ct = default) =>
        ReadAsync(path, ImportKind.MassarStudents, ct);

    public Task<IReadOnlyList<ImportRow>> ReadAsync(string path, ImportKind kind, CancellationToken ct = default) =>
        Task.Run<IReadOnlyList<ImportRow>>(() => ReadCore(path, kind, ct), ct);

    private static List<ImportRow> ReadCore(string path, ImportKind kind, CancellationToken ct)
    {
        try
        {
            return ReadWorkbook(path, kind, ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (IsWorkbookFormatException(ex))
        {
            throw new InvalidDataException("The workbook is not a valid XLSX file.", ex);
        }
    }

    private static bool IsWorkbookFormatException(Exception exception) =>
        exception is ClosedXML.Excel.Exceptions.ClosedXMLException
            or DocumentFormat.OpenXml.Packaging.OpenXmlPackageException
            or FileFormatException
        // ClosedXML 0.105.1 keeps PartStructureException internal; match it by name.
        || string.Equals(
            exception.GetType().FullName,
            "ClosedXML.Excel.IO.PartStructureException",
            StringComparison.Ordinal);

    private static List<ImportRow> ReadWorkbook(string path, ImportKind kind, CancellationToken ct)
    {
        var result = new List<ImportRow>();

        using var workbook = new XLWorkbook(path);
        var template = MassarTemplateMatcher.GetTemplate(kind);

        int overallRowIndex = 1;

        foreach (var worksheet in workbook.Worksheets)
        {
            ct.ThrowIfCancellationRequested();
            if (worksheet.Visibility != XLWorksheetVisibility.Visible)
            {
                continue;
            }

            var rawRows = new List<IReadOnlyList<string?>>();
            var usedRange = worksheet.RangeUsed();
            if (usedRange is null)
            {
                continue;
            }

            int lastRow = usedRange.LastRow().RowNumber();
            int lastCol = usedRange.LastColumn().ColumnNumber();

            for (int r = 1; r <= lastRow; r++)
            {
                var rowCells = new List<string?>(lastCol);
                for (int c = 1; c <= lastCol; c++)
                {
                    var cell = worksheet.Cell(r, c);
                    string? val = null;
                    if (!cell.IsEmpty())
                    {
                        if (cell.DataType == XLDataType.DateTime)
                        {
                            val = cell.GetDateTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                        }
                        else if (cell.DataType == XLDataType.Number)
                        {
                            // If formatted as date, read as date; otherwise preserve raw number text
                            val = cell.GetFormattedString();
                        }
                        else
                        {
                            val = cell.GetString();
                        }
                    }
                    rowCells.Add(val);
                }
                rawRows.Add(rowCells);
            }

            var (headerIdx, headers) = MassarTemplateMatcher.FindHeaderRow(rawRows, template.MaxHeaderScanRows);
            if (headerIdx == -1)
            {
                continue;
            }

            var metadata = MassarTemplateMatcher.ExtractMetadata(rawRows, headerIdx, template);
            var binding = MassarTemplateMatcher.MapHeaderPositions(headers, template);

            for (int r = headerIdx + 1; r < rawRows.Count; r++)
            {
                var row = rawRows[r];
                if (!row.Any(c => !string.IsNullOrWhiteSpace(c)))
                {
                    continue;
                }

                var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
                values["__sheet"] = worksheet.Name;

                foreach (var (role, colIdx) in binding.ColumnPositions)
                {
                    if (colIdx >= 0 && colIdx < row.Count)
                    {
                        values[role] = row[colIdx];
                    }
                }

                // Fill metadata fallbacks
                if (!values.TryGetValue("section", out string? sectionVal) || string.IsNullOrWhiteSpace(sectionVal))
                {
                    values["section"] = !string.IsNullOrWhiteSpace(metadata.Section) ? metadata.Section : worksheet.Name;
                }

                if (!values.TryGetValue("level", out string? levelVal) || string.IsNullOrWhiteSpace(levelVal))
                {
                    values["level"] = !string.IsNullOrWhiteSpace(metadata.Level) ? metadata.Level : values["section"];
                }

                if (!values.TryGetValue("schoolName", out string? schoolVal) || string.IsNullOrWhiteSpace(schoolVal))
                {
                    values["schoolName"] = metadata.SchoolName;
                }

                if (!string.IsNullOrWhiteSpace(metadata.SchoolYear) && !values.ContainsKey("schoolYear"))
                {
                    values["schoolYear"] = metadata.SchoolYear;
                }

                // Map aliases for lowercase snake_case
                MapCanonicalKeys(values);

                result.Add(new ImportRow(overallRowIndex++, values));
            }
        }

        return result;
    }

    private static void MapCanonicalKeys(Dictionary<string, string?> values)
    {
        if (values.TryGetValue("code", out string? c))
        {
            values["code"] = c;
        }
        if (values.TryGetValue("firstName", out string? fn))
        {
            values["first_name"] = fn;
        }
        if (values.TryGetValue("familyName", out string? ln))
        {
            values["family_name"] = ln;
        }
        if (values.TryGetValue("fullName", out string? fullname))
        {
            values["full_name"] = fullname;
        }
        if (values.TryGetValue("birthDate", out string? bd))
        {
            values["birth_date"] = bd;
        }
        if (values.TryGetValue("birthPlace", out string? bp))
        {
            values["birth_place"] = bp;
        }
        if (values.TryGetValue("schoolName", out string? sn))
        {
            values["school_name"] = sn;
        }
    }
}
