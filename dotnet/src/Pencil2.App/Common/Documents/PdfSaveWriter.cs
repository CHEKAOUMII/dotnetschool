using System.IO;
using Pencil2.App.Common.Mvvm;
using Serilog;

namespace Pencil2.App.Common.Documents;

internal enum DestinationPolicy { NewTarget, ConfirmedReplacement }
internal enum SaveStatus { Committed, Cancelled, Conflict, Error }
internal enum SaveFailure
{
    None,
    DestinationConflict,
    FileInUse,
    DiskFull,
    FileAccessDenied,
    Storage,
}
internal readonly record struct SaveDestination(string Path, DestinationPolicy Policy);
internal sealed record CommitBoundaryProbe(Action? BeforeCommit = null, Action? AfterCommit = null);
internal readonly record struct SaveResult(
    SaveStatus Status,
    SaveFailure Failure,
    PendingStageCleanup? Cleanup,
    string? ErrorId = null)
{
    public bool StageCleanupFailed => Cleanup is not null;
}

internal sealed class PendingStageCleanup(string stagePath)
{
    internal string StagePath => stagePath;
    internal bool TryCleanup()
    {
        const string prefix = ".pdf-stage-";
        string name = Path.GetFileName(stagePath);
        if (!name.StartsWith(prefix, StringComparison.Ordinal)
            || !Guid.TryParseExact(name[prefix.Length..], "N", out _))
        {
            return false;
        }

        try
        {
            if ((File.GetAttributes(stagePath) & FileAttributes.ReparsePoint) != 0)
            {
                return false;
            }

            for (var parent = new DirectoryInfo(Path.GetDirectoryName(stagePath)!); parent is not null; parent = parent.Parent)
            {
                if ((parent.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    return false;
                }
            }

            File.Delete(stagePath);
            return true;
        }
        catch (FileNotFoundException) { return true; }
        catch (DirectoryNotFoundException) { return true; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }
}

internal static class PdfSaveWriter
{
    internal static SaveResult Save(RetainedPdf pdf, SaveDestination destination,
        CancellationToken cancellation, CommitBoundaryProbe? probe = null)
    {
        string? ownedStage = null;
        string? fullDestination = null;
        PendingStageCleanup? pendingCleanup = null;
        string? errorId = null;
        SaveStatus status = SaveStatus.Error;
        SaveFailure failure = SaveFailure.Storage;
        try
        {
            cancellation.ThrowIfCancellationRequested();
            fullDestination = Path.GetFullPath(destination.Path);
            string candidate = Path.Combine(Path.GetDirectoryName(fullDestination)!, ".pdf-stage-" + Guid.NewGuid().ToString("N"));
            using (var output = new FileStream(candidate, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                ownedStage = candidate;
                WriteStage(pdf, output);
            }
            probe?.BeforeCommit?.Invoke();
            cancellation.ThrowIfCancellationRequested();
            Commit(ownedStage, fullDestination, destination.Policy);
            ownedStage = null;
            status = SaveStatus.Committed;
            failure = SaveFailure.None;
        }
        catch (OperationCanceledException)
        {
            status = SaveStatus.Cancelled;
            failure = SaveFailure.None;
        }
        catch (IOException) when (destination.Policy == DestinationPolicy.NewTarget
            && fullDestination is not null && File.Exists(fullDestination))
        {
            status = SaveStatus.Conflict;
            failure = SaveFailure.DestinationConflict;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException)
        {
            status = SaveStatus.Error;
            failure = ClassifyFailure(error);
            errorId = CommandErrorSink.NewErrorId();
            Log.Error(error, "PDF save failed {ErrorId} ({SaveFailure})", errorId, failure);
        }
        finally
        {
            if (ownedStage is not null)
            {
                var cleanup = new PendingStageCleanup(ownedStage);
                if (!cleanup.TryCleanup())
                {
                    pendingCleanup = cleanup;
                }
            }
        }
        // A cancellation arriving at this test seam cannot undo a committed PDF.
        if (status == SaveStatus.Committed)
        {
            probe?.AfterCommit?.Invoke();
        }

        return new(status, failure, pendingCleanup, errorId);
    }

    internal static SaveFailure ClassifyFailure(Exception error)
    {
        for (Exception? current = error; current is not null; current = current.InnerException)
        {
            if (current is UnauthorizedAccessException)
            {
                return SaveFailure.FileAccessDenied;
            }

            if (current is IOException io)
            {
                int code = io.HResult & 0xFFFF;
                if (code is 32 or 33)
                {
                    return SaveFailure.FileInUse;
                }

                if (code is 39 or 112)
                {
                    return SaveFailure.DiskFull;
                }
            }
        }

        return SaveFailure.Storage;
    }

    private static void WriteStage(RetainedPdf pdf, FileStream output)
    {
        using var input = pdf.Open();
        input.CopyTo(output);
        output.Flush(true);
    }

    private static void Commit(string stage, string destination, DestinationPolicy policy)
    {
        switch (policy)
        {
            case DestinationPolicy.NewTarget: File.Move(stage, destination, false); break;
            case DestinationPolicy.ConfirmedReplacement: File.Replace(stage, destination, null); break;
            default: throw new ArgumentOutOfRangeException(nameof(policy));
        }
    }
}




