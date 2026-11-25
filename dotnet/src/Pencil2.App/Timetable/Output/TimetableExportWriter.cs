namespace Pencil2.App.Timetable.Output;

internal sealed record ExportCommitProbe(Action? BeforeCommit = null, Action? AfterCommit = null);

/// <summary>
/// Writes completed export bytes through a same-directory stage file so an interrupted
/// or failed export does not leave partial content in the destination the user selected.
/// </summary>
internal static class TimetableExportWriter
{
    private const string StagePrefix = ".timetable-export-stage-";

    internal static async Task WriteAsync(
        string path,
        byte[] bytes,
        CancellationToken cancellationToken,
        ExportCommitProbe? probe = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(bytes);
        cancellationToken.ThrowIfCancellationRequested();

        string destination = Path.GetFullPath(path);
        string directory = Path.GetDirectoryName(destination)
            ?? throw new ArgumentException("The export destination must include a directory.", nameof(path));
        bool replacing = File.Exists(destination);
        string? stage = null;
        try
        {
            string candidate = Path.Combine(directory, StagePrefix + Guid.NewGuid().ToString("N"));
            using (var output = new FileStream(candidate, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous))
            {
                stage = candidate;
                await output.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
                output.Flush(flushToDisk: true);
            }

            probe?.BeforeCommit?.Invoke();
            cancellationToken.ThrowIfCancellationRequested();

            if (replacing)
            {
                File.Replace(stage, destination, null);
            }
            else
            {
                File.Move(stage, destination, overwrite: false);
            }

            stage = null;
        }
        finally
        {
            if (stage is not null)
            {
                TryDeleteStage(stage);
            }
        }

        // Cancellation observed after this point cannot undo a committed export.
        probe?.AfterCommit?.Invoke();
    }

    private static void TryDeleteStage(string stage)
    {
        try
        {
            File.Delete(stage);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // A handled failure keeps its original exception; an orphaned stage may remain.
        }
    }
}
