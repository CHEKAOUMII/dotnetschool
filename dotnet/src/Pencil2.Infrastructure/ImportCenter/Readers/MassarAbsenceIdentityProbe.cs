// Pencil2 — reads only the Massar absence header identity (audit F09). Used by
// the absence batch view-model to group files by (data year, cycle) and to find
// duplicates before a full parse, mirroring the NotesCC identity probe. The
// returned fingerprint is hashed from the same stream the identity was parsed
// from, binding both to one verified set of workbook bytes so a later preview
// hash can be compared (probe -> preview correspondence). L4 establishment
// summaries remain refused by the shared layout detection.
using System.Security.Cryptography;

using ClosedXML.Excel;

using Pencil2.Application.ImportCenter;
using Pencil2.Application.ImportCenter.Absences;

namespace Pencil2.Infrastructure.ImportCenter.Readers;

public sealed class MassarAbsenceIdentityProbe : IMassarAbsenceIdentityProbe
{
    public Task<MassarAbsenceIdentityProbeResult> ReadIdentityAsync(string path, CancellationToken ct = default) =>
        Task.Run(() => ReadIdentityBoundAsync(path, ct), ct);

    private static async Task<MassarAbsenceIdentityProbeResult> ReadIdentityBoundAsync(
        string path,
        CancellationToken ct)
    {
        EnsureReadable(path);

        await using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
            bufferSize: 81_920, FileOptions.Asynchronous | FileOptions.SequentialScan);

        // Deny in-place writes while the fingerprint and identity are read.
        byte[] hash = await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false);
        stream.Position = 0;

        MassarAbsenceIdentity identity = ReadIdentityCore(path, stream, ct);
        return new MassarAbsenceIdentityProbeResult(identity, Convert.ToHexString(hash));
    }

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

    private static MassarAbsenceIdentity ReadIdentityCore(string path, Stream stream, CancellationToken ct)
    {
        try
        {
            using var workbook = new XLWorkbook(stream);
            ct.ThrowIfCancellationRequested();

            IXLWorksheet sheet = MassarAbsenceLayout.FindDataSheet(workbook)
                ?? throw new ImportTemplateException("ملف غير معروف أو لا يطابق نماذج مسار للغياب.");

            // Header-only read shared with the full reader; layout detection
            // refuses L4 summaries (AbsenceSummaryNotImportable) and unknown
            // templates before any identity is produced.
            IReadOnlyDictionary<string, string?> metadata =
                MassarAbsenceLayout.ReadHeaderMetadata(sheet, path);
            return MassarAbsenceIdentity.FromMetadata(metadata);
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
}
