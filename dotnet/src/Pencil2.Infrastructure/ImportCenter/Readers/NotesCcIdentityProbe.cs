// Pencil2 — reads only the NotesCC identity cells. Used by the batch view-model to
// group files by year/cycle and to find duplicates before a full parse (design §2.3).
// The returned fingerprint is hashed from the same stream the identity was parsed
// from, binding both to one verified set of workbook bytes.

using System.Security.Cryptography;

using ClosedXML.Excel;

using Pencil2.Application.ImportCenter;
using Pencil2.Application.ImportCenter.NotesCc;

namespace Pencil2.Infrastructure.ImportCenter.Readers;

public sealed class NotesCcIdentityProbe : INotesCcIdentityProbe
{
    public Task<NotesCcIdentityProbeResult> ReadIdentityAsync(string path, CancellationToken ct = default) =>
        Task.Run(() => ReadIdentityBoundAsync(path, ct), ct);

    private static async Task<NotesCcIdentityProbeResult> ReadIdentityBoundAsync(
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

        NotesCcIdentity identity = ReadIdentityCore(stream, ct);
        return new NotesCcIdentityProbeResult(identity, Convert.ToHexString(hash));
    }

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

    private static NotesCcIdentity ReadIdentityCore(Stream stream, CancellationToken ct)
    {
        try
        {
            using var workbook = new XLWorkbook(stream);
            ct.ThrowIfCancellationRequested();

            IXLWorksheet sheet = NotesCcLayout.OpenVerifiedSheet(workbook);
            return NotesCcIdentity.FromMetadata(NotesCcLayout.ReadMetadata(sheet));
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
}
