using System.IO;

namespace Pencil2.Infrastructure.Reporting;

internal static class AtomicFileStaging
{
    public static void WriteAtomic(string path, Action<string> writeTemp, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(writeTemp);

        string fullPath = Path.GetFullPath(path);
        string? directory = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrEmpty(directory))
        {
            throw new ArgumentException("Target directory is required.", nameof(path));
        }

        string? stagingPath = Path.Combine(directory, $".{Guid.NewGuid():N}.tmp");
        try
        {
            writeTemp(stagingPath);
            ct.ThrowIfCancellationRequested();
            File.Move(stagingPath, fullPath, overwrite: true);
            stagingPath = null;
        }
        finally
        {
            if (stagingPath is not null && File.Exists(stagingPath))
            {
                try
                {
                    File.Delete(stagingPath);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Do not mask the primary failure during temp-file cleanup.
                }
            }
        }
    }
}
