// Pencil2 — Massar NotesCC grade reader (design §1/§2). Only the NotesCC sheet is
// read; the hidden Data sheet is not student data. Marks are read numerically at
// full precision and rows keep their Excel row numbers for the rejects report.
using ClosedXML.Excel;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.ImportCenter.NotesCc;

namespace Pencil2.Infrastructure.ImportCenter.Readers;

public sealed class NotesCcReader : IKindImportReader
{
    public ImportKind Kind => ImportKind.Grades;

    public bool CanRead(string fileName) => NotesCcLayout.CanRead(fileName);

    public Task<IReadOnlyList<ImportRow>> ReadAsync(string path, CancellationToken ct = default) =>
        ReadAsync(path, ImportKind.Grades, ct);

    public async Task<IReadOnlyList<ImportRow>> ReadAsync(
        string path,
        ImportKind kind,
        CancellationToken ct = default)
    {
        if (kind != ImportKind.Grades)
        {
            throw new ArgumentException(
                $"The NotesCC reader only serves {nameof(ImportKind.Grades)}.", nameof(kind));
        }

        ImportReadResult result = await ReadWithMetadataAsync(path, ct).ConfigureAwait(false);
        return result.Rows;
    }

    public Task<ImportReadResult> ReadWithMetadataAsync(string path, CancellationToken ct = default) =>
        Task.Run(
            () =>
            {
                EnsureReadable(path);
                return ReadWorkbook(path, ct);
            },
            ct);

    private static void EnsureReadable(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        if (NotesCcLayout.CanRead(path))
        {
            return;
        }

        string name = System.IO.Path.GetFileName(path);
        throw new InvalidDataException(
            name.StartsWith("~$", StringComparison.Ordinal)
                ? "Excel lock files are ignored."
                : "The NotesCC reader accepts .xlsx files only.");
    }

    private static ImportReadResult ReadWorkbook(string path, CancellationToken ct)
    {
        try
        {
            using var workbook = new XLWorkbook(path);
            ct.ThrowIfCancellationRequested();

            IXLWorksheet sheet = NotesCcLayout.OpenVerifiedSheet(workbook);
            IReadOnlyList<NotesCcMarker> markers = NotesCcLayout.ReadMarkers(sheet);
            IReadOnlyDictionary<string, string?> metadata = NotesCcLayout.ReadMetadata(sheet, markers);
            var assessments = ResolveAssessments(markers);

            var rows = new List<ImportRow>();
            int lastRow = sheet.LastRowUsed(XLCellsUsedOptions.All)?.RowNumber() ?? 0;
            for (int row = NotesCcLayout.FirstDataRow; row <= lastRow; row++)
            {
                ct.ThrowIfCancellationRequested();

                string code = NotesCcLayout.ReadStudentCode(sheet, row);
                if (code.Length == 0)
                {
                    // Formatted rows run far past the data; five blank codes in a
                    // row mean the student block has ended.
                    if (NotesCcLayout.AreStudentCodesEmpty(
                        sheet, row + 1, NotesCcLayout.EmptyCodeLookaheadRows))
                    {
                        break;
                    }

                    continue;
                }

                if (!NotesCcLayout.IsStudentCode(code))
                {
                    continue;
                }

                rows.Add(ReadRow(sheet, row, code, assessments));
            }

            return new ImportReadResult(rows, metadata);
        }
        catch (ImportTemplateException)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (NotesCcLayout.IsWorkbookFormatException(ex))
        {
            throw new InvalidDataException("The workbook is not a valid XLSX file.", ex);
        }
    }

    private static List<(NotesCcMarker Marker, NotesCcAssessment Assessment)> ResolveAssessments(
        IReadOnlyList<NotesCcMarker> markers)
    {
        var result = new List<(NotesCcMarker Marker, NotesCcAssessment Assessment)>();
        foreach (NotesCcMarker marker in markers)
        {
            NotesCcAssessment? assessment = NotesCcAssessments.ResolveMarker(marker.Marker);
            if (assessment is null || assessment.IsIgnored)
            {
                continue;
            }

            result.Add((marker, assessment));
        }

        return result;
    }

    private static ImportRow ReadRow(
        IXLWorksheet sheet,
        int row,
        string code,
        IReadOnlyList<(NotesCcMarker Marker, NotesCcAssessment Assessment)> assessments)
    {
        var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["code"] = code,
            ["massar_id"] = NotesCcLayout.ReadMassarId(sheet.Cell(row, NotesCcLayout.MassarIdColumn)),
            ["full_name"] = NotesCcLayout.ReadFullName(sheet.Cell(row, NotesCcLayout.FullNameColumn)),
            ["birth_date"] = NotesCcLayout.ReadBirthDate(sheet.Cell(row, NotesCcLayout.BirthDateColumn)),
        };

        foreach ((NotesCcMarker marker, NotesCcAssessment assessment) in assessments)
        {
            NotesCcMarkValue mark = NotesCcLayout.ReadMark(sheet.Cell(row, marker.Column));
            values[$"mark.{assessment.Code}"] = mark.Value;
            values[$"absence.{assessment.Code}"] =
                NotesCcLayout.ReadAbsence(sheet.Cell(row, marker.Column + 1));

            if (mark.Raw is not null)
            {
                // Preserved for a cell-scoped INVALID_GRADE reject.
                values[$"mark.{assessment.Code}.raw"] = mark.Raw;
            }
        }

        return new ImportRow(row, values);
    }
}
