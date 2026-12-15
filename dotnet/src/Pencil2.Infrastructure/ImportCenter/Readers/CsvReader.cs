// CSV/TSV reader with delimiter auto-detection and quote handling.
using System.Text;
using Pencil2.Application.ImportCenter;

namespace Pencil2.Infrastructure.ImportCenter.Readers;

public sealed class CsvReader : IImportReader
{
    private static readonly string[] LineSeparators = new[] { "\r\n", "\r", "\n" };

    static CsvReader()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public bool CanRead(string fileName)
    {
        string ext = System.IO.Path.GetExtension(fileName);
        return string.Equals(ext, ".csv", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(ext, ".tsv", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(ext, ".txt", StringComparison.OrdinalIgnoreCase);
    }

    public Task<IReadOnlyList<ImportRow>> ReadAsync(string path, CancellationToken ct = default) =>
        ReadAsync(path, ImportKind.MassarStudents, ct);

    public async Task<IReadOnlyList<ImportRow>> ReadAsync(string path, ImportKind kind, CancellationToken ct = default)
    {
        var (rawRows, sourceRows) = await ParseCsvFileAsync(path, ct).ConfigureAwait(false);
        if (rawRows.Count == 0)
        {
            return Array.Empty<ImportRow>();
        }

        var template = MassarTemplateMatcher.GetTemplate(kind);
        var (headerIdx, headers) = MassarTemplateMatcher.FindHeaderRow(rawRows, template.MaxHeaderScanRows);
        if (headerIdx == -1)
        {
            return Array.Empty<ImportRow>();
        }

        var metadata = MassarTemplateMatcher.ExtractMetadata(rawRows, headerIdx, template);
        var binding = MassarTemplateMatcher.MapHeaderPositions(headers, template);

        var result = new List<ImportRow>();
        string sheetName = System.IO.Path.GetFileNameWithoutExtension(path);
        int overallRowIndex = 1;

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

        return result;
    }

    private static async Task<(List<IReadOnlyList<string?>> Rows, List<int> SourceRows)> ParseCsvFileAsync(
        string path,
        CancellationToken ct)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

        byte[] bytes = await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
        if (bytes.Length == 0)
        {
            return (new List<IReadOnlyList<string?>>(), new List<int>());
        }

        string text = Encoding.UTF8.GetString(bytes);
        if (text.Contains('\uFFFD'))
        {
            Encoding win1256 = Encoding.GetEncoding(1256, new EncoderReplacementFallback("\uFFFD"), new DecoderReplacementFallback("\uFFFD"));
            text = win1256.GetString(bytes);
        }

        if (text.Contains('\uFFFD') || text.Contains('\0'))
        {
            throw new ImportValidationException(
                ImportErrorCodes.CsvInvalidEncoding,
                "The CSV file encoding is not recognized or contains invalid characters.");
        }

        if (text.StartsWith('\uFEFF'))
        {
            text = text[1..];
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            return (new List<IReadOnlyList<string?>>(), new List<int>());
        }

        // Delimiter detection from first non-empty line
        string[] lines = text.Split(LineSeparators, StringSplitOptions.None);
        string firstNonEmpty = lines.FirstOrDefault(l => !string.IsNullOrWhiteSpace(l)) ?? string.Empty;

        char delimiter = ',';
        if (path.EndsWith(".tsv", StringComparison.OrdinalIgnoreCase) || firstNonEmpty.Contains('\t'))
        {
            delimiter = '\t';
        }
        else if (firstNonEmpty.Contains(';') && !firstNonEmpty.Contains(','))
        {
            delimiter = ';';
        }

        var result = new List<IReadOnlyList<string?>>();
        var sourceRows = new List<int>();
        var currentRow = new List<string?>();
        var currentCell = new StringBuilder();
        bool inQuotes = false;
        int logicalRecord = 1;

        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];

            if (c == '"')
            {
                if (inQuotes && i + 1 < text.Length && text[i + 1] == '"')
                {
                    currentCell.Append('"');
                    i++; // skip escaped quote
                }
                else
                {
                    inQuotes = !inQuotes;
                }
            }
            else if (c == delimiter && !inQuotes)
            {
                currentRow.Add(currentCell.ToString().Trim());
                currentCell.Clear();
            }
            else if ((c == '\r' || c == '\n') && !inQuotes)
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                {
                    i++; // skip \n in \r\n
                }

                currentRow.Add(currentCell.ToString().Trim());
                currentCell.Clear();

                if (currentRow.Any(cell => !string.IsNullOrEmpty(cell)))
                {
                    result.Add(currentRow);
                    sourceRows.Add(logicalRecord);
                }
                currentRow = new List<string?>();
                logicalRecord++;
            }
            else
            {
                currentCell.Append(c);
            }
        }

        if (currentCell.Length > 0 || currentRow.Count > 0)
        {
            currentRow.Add(currentCell.ToString().Trim());
            if (currentRow.Any(cell => !string.IsNullOrEmpty(cell)))
            {
                result.Add(currentRow);
                sourceRows.Add(logicalRecord);
            }
        }

        return (result, sourceRows);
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
