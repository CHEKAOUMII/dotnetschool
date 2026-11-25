using System.Text.Json;
using Serilog;

namespace Pencil2.App.Common.Documents;

internal static class StagingCleanupJournal
{
    private const string Product = "Pencil2.PdfStage/v1";
    private static string Root => Path.Combine(BrowserProfileLease.LocalRoot, "staging");

    internal static void Remember(PendingStageCleanup cleanup)
    {
        try
        {
            ValidateRoot();
            Directory.CreateDirectory(Root);
            string token = Path.GetFileName(cleanup.StagePath)[".pdf-stage-".Length..];
            if (!Guid.TryParseExact(token, "N", out _))
            {
                return;
            }
            string recordPath = Path.Combine(Root, token + ".json");
            using var record = new FileStream(recordPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            JsonSerializer.Serialize(record, new CleanupRecord(Product, cleanup.StagePath));
            record.Flush(true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Log.Warning("PDF staging cleanup record could not be persisted: {FailureType}", error.GetType().Name);
        }
    }

    internal static void RetryPending()
    {
        try
        {
            ValidateRoot();
            if (!Directory.Exists(Root))
            {
                return;
            }
            foreach (string path in Directory.EnumerateFiles(Root, "*.json").Take(20))
            {
                RetryRecord(path);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Log.Warning("PDF staging cleanup deferred: {FailureType}", error.GetType().Name);
        }
    }

    private static void RetryRecord(string path)
    {
        try
        {
            var file = new FileInfo(path);
            if (file.Length > 16384 || (file.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                return;
            }
            var record = JsonSerializer.Deserialize<CleanupRecord>(File.ReadAllBytes(path));
            string token = Path.GetFileNameWithoutExtension(path);
            if (record?.Product != Product || !Guid.TryParseExact(token, "N", out _)
                || Path.GetFileName(record.StagePath) != ".pdf-stage-" + token)
            {
                return;
            }
            if (new PendingStageCleanup(record.StagePath).TryCleanup())
            {
                File.Delete(path);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            Log.Warning("PDF staging cleanup record deferred: {FailureType}", error.GetType().Name);
        }
    }

    private static void ValidateRoot()
    {
        for (var parent = new DirectoryInfo(Root); parent is not null; parent = parent.Parent)
        {
            if (parent.Exists && (parent.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new IOException("Reparse path excluded from cleanup journal.");
            }
        }
    }

    private sealed record CleanupRecord(string Product, string StagePath);
}
