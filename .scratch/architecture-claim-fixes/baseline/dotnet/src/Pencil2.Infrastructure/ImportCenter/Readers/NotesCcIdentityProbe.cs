// Pencil2 — reads only the NotesCC identity cells. Used by the batch view-model to
// group files by year/cycle and to find duplicates before a full parse (design §2.3).
using ClosedXML.Excel;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.ImportCenter.NotesCc;

namespace Pencil2.Infrastructure.ImportCenter.Readers;

public sealed class NotesCcIdentityProbe : INotesCcIdentityProbe
{
    public Task<NotesCcIdentity> ReadIdentityAsync(string path, CancellationToken ct = default) =>
        Task.Run(
            () =>
            {
                EnsureReadable(path);
                return ReadIdentityCore(path, ct);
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

    private static NotesCcIdentity ReadIdentityCore(string path, CancellationToken ct)
    {
        try
        {
            using var workbook = new XLWorkbook(path);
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
