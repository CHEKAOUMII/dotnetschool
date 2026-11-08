// Pencil2 — Massar Absence reader (IKindImportReader for ImportKind.Absences).
// Reads the four Massar absence export layouts (L1, L2, L3, L4):
// - L1: Monthly entry template export_abs_mois_<M>.xlsx
// - L2: Class monthly summary day grid export_abs_classe_<GUID>_mois_<M>.xlsx
// - L3: Class yearly summary export_abs_classe_<GUID>_mois_.xlsx
// - L4: Establishment summary (rejects with AbsenceSummaryNotImportable)
using System.Globalization;
using ClosedXML.Excel;
using Pencil2.Application.ImportCenter;

namespace Pencil2.Infrastructure.ImportCenter.Readers;

public sealed class MassarAbsenceReader : IKindImportReader
{
    public ImportKind Kind => ImportKind.Absences;

    public bool CanRead(string fileName) => MassarAbsenceLayout.CanRead(fileName);

    public Task<IReadOnlyList<ImportRow>> ReadAsync(string path, CancellationToken ct = default) =>
        ReadAsync(path, ImportKind.Absences, ct);

    public async Task<IReadOnlyList<ImportRow>> ReadAsync(
        string path,
        ImportKind kind,
        CancellationToken ct = default)
    {
        if (kind != ImportKind.Absences)
        {
            throw new ArgumentException(
                $"The Massar absence reader only serves {nameof(ImportKind.Absences)}.", nameof(kind));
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

        if (MassarAbsenceLayout.CanRead(path))
        {
            return;
        }

        string name = Path.GetFileName(path);
        throw new InvalidDataException(
            name.StartsWith("~$", StringComparison.Ordinal)
                ? "Excel lock files are ignored."
                : "The Massar absence reader accepts .xlsx files only.");
    }

    private static ImportReadResult ReadWorkbook(string path, CancellationToken ct)
    {
        try
        {
            using var workbook = new XLWorkbook(path);
            ct.ThrowIfCancellationRequested();

            IXLWorksheet sheet = MassarAbsenceLayout.FindDataSheet(workbook)
                ?? throw new ImportTemplateException("ملف غير معروف أو لا يطابق نماذج مسار للغياب.");

            MassarAbsenceLayoutKind layout = MassarAbsenceLayout.DetectLayout(sheet, path);

            return layout switch
            {
                MassarAbsenceLayoutKind.L1 => ReadL1(sheet, path, ct),
                MassarAbsenceLayoutKind.L2 => ReadL2(sheet, path, ct),
                MassarAbsenceLayoutKind.L3 => ReadL3(sheet, path, ct),
                MassarAbsenceLayoutKind.L4 => throw new ImportReadException(
                    ImportErrorCodes.AbsenceSummaryNotImportable,
                    "هذا ملخص على مستوى الأقسام ولا يحتوي على التلاميذ. صدّر ملف القسم من مسار"),
                _ => throw new ImportTemplateException("ملف غير معروف أو لا يطابق نماذج مسار للغياب."),
            };
        }
        catch (ImportReadException)
        {
            throw;
        }
        catch (ImportTemplateException)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (MassarAbsenceLayout.IsWorkbookFormatException(ex))
        {
            throw new InvalidDataException("The workbook is not a valid XLSX file.", ex);
        }
    }

    private static ImportReadResult ReadL1(IXLWorksheet sheet, string path, CancellationToken ct)
    {
        string schoolCode = ImportNormalizer.Text(sheet.Cell("C2").GetString());
        string classGuid = ImportNormalizer.Text(sheet.Cell("E2").GetString());
        string month = ImportNormalizer.ToLatinDigits(sheet.Cell("F2").GetString()).Trim();
        string nefstat = ImportNormalizer.Text(sheet.Cell("H2").GetString());
        string session = ImportNormalizer.Text(sheet.Cell("I2").GetString());

        string schoolName = ImportNormalizer.Text(sheet.Cell("D5").GetString());
        string schoolYear = ImportNormalizer.Text(sheet.Cell("G5").GetString());
        string level = ImportNormalizer.Text(sheet.Cell("D6").GetString());
        string section = ImportNormalizer.Text(sheet.Cell("G6").GetString());

        var metadata = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            [MassarAbsenceLayout.MetadataKeys.Layout] = MassarAbsenceLayout.LayoutL1,
            [MassarAbsenceLayout.MetadataKeys.Month] = month,
            [MassarAbsenceLayout.MetadataKeys.ClassGuid] = classGuid,
            [MassarAbsenceLayout.MetadataKeys.Nefstat] = nefstat.Length > 0 ? nefstat : null,
            [MassarAbsenceLayout.MetadataKeys.Session] = session.Length > 0 ? session : null,
            [MassarAbsenceLayout.MetadataKeys.SchoolCode] = schoolCode.Length > 0 ? schoolCode : null,
            [MassarAbsenceLayout.MetadataKeys.SchoolName] = schoolName,
            [MassarAbsenceLayout.MetadataKeys.SchoolYear] = schoolYear,
            [MassarAbsenceLayout.MetadataKeys.Level] = level,
            [MassarAbsenceLayout.MetadataKeys.Section] = section,
        };

        var rows = new List<ImportRow>();
        int lastRow = sheet.LastRowUsed()?.RowNumber() ?? 0;

        for (int r = 11; r <= lastRow; r++)
        {
            ct.ThrowIfCancellationRequested();

            string rawCode = sheet.Cell(r, 3).GetString(); // Col C
            string code = ImportNormalizer.NormalizeStudentCode(rawCode);

            if (code.Length == 0)
            {
                if (MassarAbsenceLayout.AreCodesEmpty(sheet, 3, r + 1, MassarAbsenceLayout.EmptyCodeLookaheadRows))
                {
                    break;
                }

                continue;
            }

            string? massarId = MassarAbsenceLayout.ReadMassarId(sheet.Cell(r, 1)); // Col A
            string? fullName = MassarAbsenceLayout.CombineNames(
                sheet.Cell(r, 4).GetString(), // Col D
                sheet.Cell(r, 5).GetString()); // Col E

            string? justifiedDays = MassarAbsenceLayout.ReadRawValue(sheet.Cell(r, 6)); // Col F
            string? justifiedHours = MassarAbsenceLayout.ReadRawValue(sheet.Cell(r, 7)); // Col G
            string? unjustifiedDays = MassarAbsenceLayout.ReadRawValue(sheet.Cell(r, 8)); // Col H
            string? unjustifiedHours = MassarAbsenceLayout.ReadRawValue(sheet.Cell(r, 9)); // Col I

            var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
            {
                [MassarAbsenceLayout.RowKeys.Code] = code,
                [MassarAbsenceLayout.RowKeys.MassarId] = massarId,
                [MassarAbsenceLayout.RowKeys.FullName] = fullName,
                [MassarAbsenceLayout.RowKeys.Level] = level,
                [MassarAbsenceLayout.RowKeys.Section] = section,
                [MassarAbsenceLayout.RowKeys.Month] = month,
                [MassarAbsenceLayout.RowKeys.JustifiedDays] = justifiedDays,
                [MassarAbsenceLayout.RowKeys.JustifiedHours] = justifiedHours,
                [MassarAbsenceLayout.RowKeys.UnjustifiedDays] = unjustifiedDays,
                [MassarAbsenceLayout.RowKeys.UnjustifiedHours] = unjustifiedHours,
            };

            rows.Add(new ImportRow(r, values));
        }

        return new ImportReadResult(rows, metadata);
    }

    private static ImportReadResult ReadL2(IXLWorksheet sheet, string path, CancellationToken ct)
    {
        string? fileMonth = MassarAbsenceLayout.ExtractMonthFromFileName(path);
        string? cellMonth = MassarAbsenceLayout.ParseArabicMonth(sheet.Cell("C7").GetString())?.ToString(CultureInfo.InvariantCulture);

        if (fileMonth != null && cellMonth != null && !string.Equals(fileMonth, cellMonth, StringComparison.Ordinal))
        {
            throw new ImportTemplateException(
                $"Month in filename ({fileMonth}) does not match month in cell C7 ({cellMonth}).");
        }

        string month = fileMonth ?? cellMonth
            ?? throw new ImportTemplateException("لا يمكن تحديد الشهر في ملف ملخص الغياب الشهري (L2).");

        string? classGuid = MassarAbsenceLayout.ExtractGuidFromFileName(path);
        string schoolName = ImportNormalizer.Text(sheet.Cell("C5").GetString());
        string schoolYear = ImportNormalizer.Text(sheet.Cell("H5").GetString());
        string level = ImportNormalizer.Text(sheet.Cell("C6").GetString());
        string section = ImportNormalizer.Text(sheet.Cell("H6").GetString());

        var metadata = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            [MassarAbsenceLayout.MetadataKeys.Layout] = MassarAbsenceLayout.LayoutL2,
            [MassarAbsenceLayout.MetadataKeys.Month] = month,
            [MassarAbsenceLayout.MetadataKeys.ClassGuid] = classGuid,
            [MassarAbsenceLayout.MetadataKeys.Nefstat] = null,
            [MassarAbsenceLayout.MetadataKeys.Session] = null,
            [MassarAbsenceLayout.MetadataKeys.SchoolCode] = null,
            [MassarAbsenceLayout.MetadataKeys.SchoolName] = schoolName,
            [MassarAbsenceLayout.MetadataKeys.SchoolYear] = schoolYear,
            [MassarAbsenceLayout.MetadataKeys.Level] = level,
            [MassarAbsenceLayout.MetadataKeys.Section] = section,
        };

        var (unjDaysCol, justDaysCol, unjHoursCol, justHoursCol) =
            MassarAbsenceLayout.ResolveL2TotalColumns(sheet);

        var rows = new List<ImportRow>();
        int lastRow = sheet.LastRowUsed()?.RowNumber() ?? 0;

        for (int r = 12; r <= lastRow; r++)
        {
            ct.ThrowIfCancellationRequested();

            string rawCode = sheet.Cell(r, 2).GetString(); // Col B
            string code = ImportNormalizer.NormalizeStudentCode(rawCode);

            if (code.Length == 0)
            {
                if (MassarAbsenceLayout.AreCodesEmpty(sheet, 2, r + 1, MassarAbsenceLayout.EmptyCodeLookaheadRows))
                {
                    break;
                }

                continue;
            }

            string? fullName = MassarAbsenceLayout.CombineNames(
                sheet.Cell(r, 3).GetString(), // Col C
                sheet.Cell(r, 4).GetString()); // Col D

            string? unjustifiedDays = MassarAbsenceLayout.ReadRawValue(sheet.Cell(r, unjDaysCol));
            string? justifiedDays = MassarAbsenceLayout.ReadRawValue(sheet.Cell(r, justDaysCol));
            string? unjustifiedHours = MassarAbsenceLayout.ReadRawValue(sheet.Cell(r, unjHoursCol));
            string? justifiedHours = MassarAbsenceLayout.ReadRawValue(sheet.Cell(r, justHoursCol));

            var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
            {
                [MassarAbsenceLayout.RowKeys.Code] = code,
                [MassarAbsenceLayout.RowKeys.MassarId] = null,
                [MassarAbsenceLayout.RowKeys.FullName] = fullName,
                [MassarAbsenceLayout.RowKeys.Level] = level,
                [MassarAbsenceLayout.RowKeys.Section] = section,
                [MassarAbsenceLayout.RowKeys.Month] = month,
                [MassarAbsenceLayout.RowKeys.JustifiedDays] = justifiedDays,
                [MassarAbsenceLayout.RowKeys.JustifiedHours] = justifiedHours,
                [MassarAbsenceLayout.RowKeys.UnjustifiedDays] = unjustifiedDays,
                [MassarAbsenceLayout.RowKeys.UnjustifiedHours] = unjustifiedHours,
            };

            rows.Add(new ImportRow(r, values));
        }

        return new ImportReadResult(rows, metadata);
    }

    private static ImportReadResult ReadL3(IXLWorksheet sheet, string path, CancellationToken ct)
    {
        string? classGuid = MassarAbsenceLayout.ExtractGuidFromFileName(path);
        string schoolName = ImportNormalizer.Text(sheet.Cell("D6").GetString());
        string schoolYear = ImportNormalizer.Text(sheet.Cell("G6").GetString());
        string level = ImportNormalizer.Text(sheet.Cell("D8").GetString());
        string section = ImportNormalizer.Text(sheet.Cell("G8").GetString());

        var metadata = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            [MassarAbsenceLayout.MetadataKeys.Layout] = MassarAbsenceLayout.LayoutL3,
            [MassarAbsenceLayout.MetadataKeys.Month] = null,
            [MassarAbsenceLayout.MetadataKeys.ClassGuid] = classGuid,
            [MassarAbsenceLayout.MetadataKeys.Nefstat] = null,
            [MassarAbsenceLayout.MetadataKeys.Session] = null,
            [MassarAbsenceLayout.MetadataKeys.SchoolCode] = null,
            [MassarAbsenceLayout.MetadataKeys.SchoolName] = schoolName,
            [MassarAbsenceLayout.MetadataKeys.SchoolYear] = schoolYear,
            [MassarAbsenceLayout.MetadataKeys.Level] = level,
            [MassarAbsenceLayout.MetadataKeys.Section] = section,
        };

        IReadOnlyList<MassarAbsenceLayout.MonthBlock> blocks =
            MassarAbsenceLayout.FindMonthBlocks(sheet);

        int? totalsCol = MassarAbsenceLayout.FindL3TotalsColumn(sheet);

        var rows = new List<ImportRow>();
        int lastRow = sheet.LastRowUsed()?.RowNumber() ?? 0;

        for (int r = 15; r <= lastRow; r++)
        {
            ct.ThrowIfCancellationRequested();

            string rawCode = sheet.Cell(r, 4).GetString(); // Col D
            string code = ImportNormalizer.NormalizeStudentCode(rawCode);

            if (code.Length == 0)
            {
                if (MassarAbsenceLayout.AreCodesEmpty(sheet, 4, r + 1, MassarAbsenceLayout.EmptyCodeLookaheadRows))
                {
                    break;
                }

                continue;
            }

            string? fullName = MassarAbsenceLayout.CombineNames(
                sheet.Cell(r, 5).GetString(), // Col E
                sheet.Cell(r, 6).GetString()); // Col F

            // Self-check: the month blocks must sum to AU..AX totals when present
            if (totalsCol.HasValue)
            {
                int totCol = totalsCol.Value;
                string? rawTotJd = MassarAbsenceLayout.ReadRawValue(sheet.Cell(r, totCol));
                string? rawTotJh = MassarAbsenceLayout.ReadRawValue(sheet.Cell(r, totCol + 1));
                string? rawTotUd = MassarAbsenceLayout.ReadRawValue(sheet.Cell(r, totCol + 2));
                string? rawTotUh = MassarAbsenceLayout.ReadRawValue(sheet.Cell(r, totCol + 3));

                if (rawTotJd != null || rawTotJh != null || rawTotUd != null || rawTotUh != null)
                {
                    double sumJd = 0;
                    double sumJh = 0;
                    double sumUd = 0;
                    double sumUh = 0;

                    foreach (MassarAbsenceLayout.MonthBlock block in blocks)
                    {
                        sumJd += ParseDoubleValue(MassarAbsenceLayout.ReadRawValue(sheet.Cell(r, block.JustifiedDaysCol)));
                        sumJh += ParseDoubleValue(MassarAbsenceLayout.ReadRawValue(sheet.Cell(r, block.JustifiedHoursCol)));
                        sumUd += ParseDoubleValue(MassarAbsenceLayout.ReadRawValue(sheet.Cell(r, block.UnjustifiedDaysCol)));
                        sumUh += ParseDoubleValue(MassarAbsenceLayout.ReadRawValue(sheet.Cell(r, block.UnjustifiedHoursCol)));
                    }

                    double expTotJd = ParseDoubleValue(rawTotJd);
                    double expTotJh = ParseDoubleValue(rawTotJh);
                    double expTotUd = ParseDoubleValue(rawTotUd);
                    double expTotUh = ParseDoubleValue(rawTotUh);

                    if (Math.Abs(sumJd - expTotJd) > 0.001 ||
                        Math.Abs(sumJh - expTotJh) > 0.001 ||
                        Math.Abs(sumUd - expTotUd) > 0.001 ||
                        Math.Abs(sumUh - expTotUh) > 0.001)
                    {
                        throw new ImportTemplateException(
                            $"L3 self-check failed at row {r}: sum of month blocks ({sumJd}d, {sumJh}h, {sumUd}d, {sumUh}h) does not match totals in AU..AX ({expTotJd}d, {expTotJh}h, {expTotUd}d, {expTotUh}h).");
                    }
                }
            }

            // Emit one ImportRow per month block
            foreach (MassarAbsenceLayout.MonthBlock block in blocks)
            {
                string? justifiedDays = MassarAbsenceLayout.ReadRawValue(sheet.Cell(r, block.JustifiedDaysCol));
                string? justifiedHours = MassarAbsenceLayout.ReadRawValue(sheet.Cell(r, block.JustifiedHoursCol));
                string? unjustifiedDays = MassarAbsenceLayout.ReadRawValue(sheet.Cell(r, block.UnjustifiedDaysCol));
                string? unjustifiedHours = MassarAbsenceLayout.ReadRawValue(sheet.Cell(r, block.UnjustifiedHoursCol));

                var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
                {
                    [MassarAbsenceLayout.RowKeys.Code] = code,
                    [MassarAbsenceLayout.RowKeys.MassarId] = null,
                    [MassarAbsenceLayout.RowKeys.FullName] = fullName,
                    [MassarAbsenceLayout.RowKeys.Level] = level,
                    [MassarAbsenceLayout.RowKeys.Section] = section,
                    [MassarAbsenceLayout.RowKeys.Month] = block.Month.ToString(CultureInfo.InvariantCulture),
                    [MassarAbsenceLayout.RowKeys.JustifiedDays] = justifiedDays,
                    [MassarAbsenceLayout.RowKeys.JustifiedHours] = justifiedHours,
                    [MassarAbsenceLayout.RowKeys.UnjustifiedDays] = unjustifiedDays,
                    [MassarAbsenceLayout.RowKeys.UnjustifiedHours] = unjustifiedHours,
                };

                rows.Add(new ImportRow(r, values));
            }
        }

        return new ImportReadResult(rows, metadata);
    }

    private static double ParseDoubleValue(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return 0;
        }

        string normalized = ImportNormalizer.ToLatinDigits(text).Replace(',', '.').Trim();
        return double.TryParse(normalized, NumberStyles.Float, CultureInfo.InvariantCulture, out double val) ? val : 0;
    }
}
