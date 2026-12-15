// Excel 97-2003 XLS reader using ExcelDataReader.
// Registers System.Text.CodePagesEncodingProvider and reads all values as text.
using System.Globalization;
using ExcelDataReader;
using Pencil2.Application.ImportCenter;

namespace Pencil2.Infrastructure.ImportCenter.Readers;

public sealed class XlsReader : IImportReader
{
    static XlsReader()
    {
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
    }

    public bool CanRead(string fileName)
    {
        string ext = System.IO.Path.GetExtension(fileName);
        return string.Equals(ext, ".xls", StringComparison.OrdinalIgnoreCase);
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
        catch (ExcelDataReader.Exceptions.ExcelReaderException ex)
        {
            throw new InvalidDataException("The workbook is not a valid XLS file.", ex);
        }
    }

    private static List<ImportRow> ReadWorkbook(string path, ImportKind kind, CancellationToken ct)
    {
        var result = new List<ImportRow>();
        var template = MassarTemplateMatcher.GetTemplate(kind);
        int overallRowIndex = 1;

        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = ExcelReaderFactory.CreateReader(stream);

        do
        {
            ct.ThrowIfCancellationRequested();
            if (kind == ImportKind.MassarStudents &&
                !string.IsNullOrEmpty(reader.VisibleState) &&
                !string.Equals(reader.VisibleState, "visible", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string sheetName = reader.Name ?? "Sheet";
            var rawRows = new List<IReadOnlyList<string?>>();
            var sourceRows = new List<int>();
            int sourceRow = 0;

            while (reader.Read())
            {
                sourceRow++;
                var rowCells = new List<string?>(reader.FieldCount);
                for (int i = 0; i < reader.FieldCount; i++)
                {
                    object? val = reader.GetValue(i);
                    if (val is null)
                    {
                        rowCells.Add(null);
                    }
                    else if (val is DateTime dt)
                    {
                        rowCells.Add(dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        rowCells.Add(val.ToString());
                    }
                }
                rawRows.Add(rowCells);
                sourceRows.Add(sourceRow);
            }

            if (rawRows.Count == 0)
            {
                continue;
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
                values["__sheet"] = sheetName;

                foreach (var (role, colIdx) in binding.ColumnPositions)
                {
                    if (colIdx >= 0 && colIdx < row.Count)
                    {
                        values[role] = row[colIdx];
                    }
                }

                var fallbacks = ReaderProvenance.ApplyPlacementFallbacks(values, metadata, sheetName, kind);

                if (!values.TryGetValue("schoolName", out string? schoolVal) || string.IsNullOrWhiteSpace(schoolVal))
                {
                    values["schoolName"] = metadata.SchoolName;
                }

                if (!string.IsNullOrWhiteSpace(metadata.SchoolYear) && !values.ContainsKey("schoolYear"))
                {
                    values["schoolYear"] = metadata.SchoolYear;
                }

                if (!string.IsNullOrWhiteSpace(metadata.SchoolCode))
                {
                    values["__sheet_school_code"] = metadata.SchoolCode.Trim();
                }

                MapCanonicalKeys(values);
                if (kind == ImportKind.MassarStudents)
                {
                    ReaderProvenance.AddMassarStudentValues(values, sourceRows[r], metadata, fallbacks);
                }

                result.Add(new ImportRow(overallRowIndex++, values));
            }
        } while (reader.NextResult());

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
