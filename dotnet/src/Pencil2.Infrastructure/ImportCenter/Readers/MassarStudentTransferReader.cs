using System.Globalization;
using System.Text;
using ExcelDataReader;
using ExcelDataReader.Exceptions;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.Levels;

namespace Pencil2.Infrastructure.ImportCenter.Readers;

public sealed class MassarStudentTransferReader(ImportKind transferKind) : IKindImportReader
{
    static MassarStudentTransferReader() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public ImportKind Kind => transferKind;

    public bool CanRead(string fileName) => Path.GetExtension(fileName).ToLowerInvariant() is ".xlsx" or ".xls";

    public async Task<IReadOnlyList<ImportRow>> ReadAsync(string path, ImportKind kind, CancellationToken ct = default) =>
        (await ReadWithMetadataAsync(path, ct).ConfigureAwait(false)).Rows;

    public Task<ImportReadResult> ReadWithMetadataAsync(string path, CancellationToken ct = default) =>
        Task.Run(() => ReadWorkbook(path, ct), ct);

    private ImportReadResult ReadWorkbook(string path, CancellationToken ct)
    {
        var rows = new List<ImportRow>();
        var metadata = new Dictionary<string, string?>();
        bool found = false;
        string? workbookCycle = null;
        bool arrival = transferKind == ImportKind.StudentArrivals;
        try
        {
            using var stream = File.OpenRead(path);
            using var sheet = ExcelReaderFactory.CreateReader(stream);
            do
            {
                ct.ThrowIfCancellationRequested();
                if (sheet.VisibleState is null or "" or "visible")
                {
                    var (sheetFound, sheetCycle) = ReadSheet(sheet, arrival, rows, metadata, ct);
                    if (sheetFound)
                    {
                        found = true;
                        if (sheetCycle is not null)
                        {
                            if (workbookCycle is not null
                                && !string.Equals(workbookCycle, sheetCycle, StringComparison.Ordinal))
                            {
                                throw new ImportTemplateException(
                                    "يتضمن المصنف أوراق تحويلات من سلكين تعليميين مختلفين.");
                            }
                            workbookCycle = sheetCycle;
                        }
                    }
                }
            } while (sheet.NextResult());
        }
        catch (Exception exception) when (exception is ExcelReaderException or InvalidDataException or System.Xml.XmlException)
        {
            throw new ImportTemplateException("تعذرت قراءة مصنف تحويلات مسار.");
        }

        if (workbookCycle is not null)
        {
            metadata[StudentTransferImport.WorkbookCycleMetadataKey] = workbookCycle;
        }

        return found
            ? new ImportReadResult(rows, metadata)
            : throw new ImportTemplateException(arrival ? "اختر لائحة التحويلات (الوافدون) من مسار." : "اختر لائحة التحويلات (المغادرون) من مسار.");
    }

    private static (bool Found, string? CycleCode) ReadSheet(
        IExcelDataReader sheet, bool arrival, List<ImportRow> result, Dictionary<string, string?> metadata, CancellationToken ct)
    {
        bool expectedName = string.Equals(sheet.Name, arrival ? "ListEleveRecus" : "ListElevePartant", StringComparison.OrdinalIgnoreCase);
        bool foundTitle = false;
        var headers = new Dictionary<string, int>();
        var local = new Dictionary<string, string?>();
        int row = 0;
        while (sheet.Read() && ++row <= 40)
        {
            ct.ThrowIfCancellationRequested();
            string[] cells = Enumerable.Range(0, sheet.FieldCount).Select(index => Text(sheet, index)).ToArray();
            string[] keys = cells.Select(Key).ToArray();
            if (keys.Any(key => key.Contains("لايحهالتحويلات", StringComparison.Ordinal)
                || key.Contains("لائحهالتحويلات", StringComparison.Ordinal)))
            {
                if (keys.Any(key => key.Contains(arrival ? "المغادر" : "الوافد", StringComparison.Ordinal)))
                {
                    throw new ImportTemplateException("اتجاه التحويل في الملف مختلف عن الصفحة المختارة.");
                }
                foundTitle = keys.Any(key => key.Contains(arrival ? "الوافد" : "المغادر", StringComparison.Ordinal));
            }
            for (int i = 0; i < cells.Length; i++)
            {
                string? field = keys[i] switch
                {
                    "السنهالدراسيه" => "schoolYear",
                    "المستوي" => "level",
                    "المؤسسه" or "الموسسه" => "school_name",
                    _ => null,
                };
                if (field is not null)
                {
                    string? value = MetadataValueAfter(cells, keys, i);
                    // A later headed row may repeat a label; never let a blank
                    // repetition erase a value already read from this sheet.
                    if (value is not null || !local.ContainsKey(field))
                    {
                        local[field] = value;
                    }
                }
            }

            headers.Clear();
            for (int i = 0; i < keys.Length; i++)
            {
                string? field = keys[i] switch
                {
                    "رقمالتلميذ" or "رمزمسار" or "codemassar" => "code",
                    "النسب" => "family",
                    "الاسم" => "given",
                    "تاريخالتحويل" => "date",
                    "نوعالتحويل" => "type",
                    "المؤسسهالاصليه" or "الموسسهالاصليه" => "origin",
                    "مؤسسهالاستقبال" or "موسسهالاستقبال" => "receiving",
                    "مالاقليميهالاصليه" when arrival => "directorate",
                    "مالاقليميهالاستقبال" when !arrival => "directorate",
                    "الاكاديميهالاصليه" when arrival => "academy",
                    "اكاديميهالاستقبال" when !arrival => "academy",
                    _ => null,
                };
                if (field is not null)
                {
                    headers.TryAdd(field, i);
                }
            }
            if (headers.Count == 9 && (expectedName || foundTitle))
            {
                break;
            }
        }
        if (headers.Count != 9 || !(expectedName || foundTitle))
        {
            return (false, null);
        }

        if (ImportNormalizer.NormalizeSchoolYear(local.GetValueOrDefault("schoolYear")) is not { } year)
        {
            throw new ImportTemplateException("السنة الدراسية غائبة أو غير صالحة في ترويسة ملف التحويلات.");
        }
        string? level = local.GetValueOrDefault("level");
        string? schoolName = local.GetValueOrDefault("school_name");

        EducationCycleEvidence sheetEvidence = ImportPreflight.ResolveMassarCycleEvidence(null, level);
        if (sheetEvidence.IsConflict)
        {
            throw new ImportTemplateException(
                $"تعارض أدلة السلك التعليمي لمستوى التحويل «{level}» في الورقة «{sheet.Name}».");
        }

        // Workbook-level consistency covers only the destination clues the
        // sheets must share (school year, institution). The level stays
        // per-row evidence: several sheets of different levels within one
        // education cycle are one workbook, while proven cycles must agree
        // (enforced by the caller).
        MergeWorkbookMetadata(metadata, "schoolYear", year);
        if (!string.IsNullOrWhiteSpace(schoolName))
        {
            MergeWorkbookMetadata(metadata, "school_name", schoolName);
        }

        var provenance = new SheetMetadata(schoolName ?? "", level ?? "", "", year);
        while (sheet.Read())
        {
            ct.ThrowIfCancellationRequested();
            row++;
            var values = headers.ToDictionary(pair => pair.Key, pair => (string?)Text(sheet, pair.Value));
            if (values.Values.Any(value => !string.IsNullOrWhiteSpace(value)))
            {
                values["level"] = level;
                values["__sheet"] = sheet.Name;
                ReaderProvenance.AddMassarStudentValues(values, row, provenance, (false, false));
                result.Add(new ImportRow(result.Count + 1, values));
            }
        }
        return (true, sheetEvidence.CycleCode);
    }

    private static void MergeWorkbookMetadata(
        Dictionary<string, string?> metadata, string key, string value)
    {
        if (metadata.TryGetValue(key, out string? current)
            && !string.Equals(current, value, StringComparison.Ordinal))
        {
            throw new ImportTemplateException("يتضمن المصنف أوراق تحويلات بوجهات مختلفة.");
        }
        metadata[key] = value;
    }

    // The value cell sits after its label (Massar merges leave blank cells in
    // between), but scanning must stop at the next metadata label: a blank
    // level must not swallow the "school year" header that follows it.
    private static string? MetadataValueAfter(string[] cells, string[] keys, int labelIndex)
    {
        for (int i = labelIndex + 1; i < cells.Length; i++)
        {
            if (cells[i].Length == 0)
            {
                continue;
            }
            return IsMetadataLabel(keys[i]) ? null : cells[i];
        }
        return null;
    }

    private static bool IsMetadataLabel(string key) =>
        key is "السنهالدراسيه" or "المستوي" or "المؤسسه" or "الموسسه"
            or "الاكاديميه" or "الاكاديميهالجهويه" or "المديريهالاقليميه" or "الجماعه" or "الاقليم";

    private static string Key(string value) => new(ImportNormalizer.FoldArabic(value).ToLowerInvariant()
        .Where(char.IsLetterOrDigit).ToArray());

    private static string Text(IExcelDataReader sheet, int index) => sheet.GetValue(index) switch
    {
        DateTime date => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        object value => Convert.ToString(value, CultureInfo.InvariantCulture)?.Trim() ?? "",
        _ => "",
    };
}
