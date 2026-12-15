using System.Diagnostics;
using System.Text.Json;

namespace Pencil2.App.Common.Documents;

internal sealed class BrowserProfileLease
{
    private const string Product = "Pencil2.DocumentPreview/v1";
    private readonly FileStream _lease;
    private ProfileMarker _marker;
    private bool _released;

    internal static string LocalRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Pencil2", "DocumentPreview");
    internal string SessionPath { get; }
    internal string BrowserDataPath => Path.Combine(SessionPath, "browser");

    private BrowserProfileLease(string path, FileStream lease, ProfileMarker marker)
    {
        SessionPath = path;
        _lease = lease;
        _marker = marker;
    }

    internal static BrowserProfileLease Create() => CreateIn(LocalRoot);

    internal static BrowserProfileLease CreateIn(string root) => CreateIn(root, scopeHash: string.Empty);

    /// <summary>
    /// Creates a profile lease isolated under a director-licensing temp scope
    /// (<c>scoped/&lt;scopeHash&gt;/&lt;token&gt;</c>), so browser data for one
    /// school/user/access-generation never shares a readable directory tree
    /// with another. The hash is opaque (see
    /// <see cref="DirectorLicenseDocumentGate.ComputeTempScopeHash"/>).
    /// </summary>
    internal static BrowserProfileLease CreateScoped(string scopeHash) => CreateScopedIn(LocalRoot, scopeHash);

    internal static BrowserProfileLease CreateScopedIn(string root, string scopeHash)
    {
        ArgumentNullException.ThrowIfNull(root);
        ValidateScopeHash(scopeHash);
        return CreateIn(Path.Combine(root, "scoped", scopeHash), scopeHash);
    }

    private static BrowserProfileLease CreateIn(string root, string scopeHash)
    {
        ValidateRoot(root);
        Directory.CreateDirectory(root);
        string token = Guid.NewGuid().ToString("N");
        string path = Path.Combine(Path.GetFullPath(root), token);
        Directory.CreateDirectory(path);
        var lease = new FileStream(Path.Combine(path, "lease"), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        try
        {
            using var owner = Process.GetCurrentProcess();
            var marker = new ProfileMarker(1, Product, token, owner.Id, owner.StartTime.ToUniversalTime().Ticks, 0, 0, false, scopeHash);
            WriteMarker(path, marker);
            return new(path, lease, marker);
        }
        catch
        {
            lease.Dispose();
            throw;
        }
    }

    private static void ValidateScopeHash(string scopeHash)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scopeHash);
        if (scopeHash.Length != 64 || scopeHash.Any(static c => !Uri.IsHexDigit(c)))
        {
            throw new ArgumentException("Document temp scope must be a SHA-256 hex hash.", nameof(scopeHash));
        }
    }

    internal void RecordBrowser(uint pid)
    {
        using var browser = Process.GetProcessById(checked((int)pid));
        _marker = _marker with { BrowserPid = browser.Id, BrowserStarted = browser.StartTime.ToUniversalTime().Ticks };
        WriteMarker(SessionPath, _marker);
    }

    // Calling code may release only after its environment's browser group has
    // ended (or initialization has proven that no browser process was started).
    internal bool ReleaseAfterBrowserExit()
    {
        if (_released)
        {
            return true;
        }
        if (IsAlive(_marker.BrowserPid, _marker.BrowserStarted))
        {
            return false;
        }
        try
        {
            WriteMarker(SessionPath, _marker with { Inactive = true });
        }
        finally
        {
            _lease.Dispose();
            _released = true;
        }
        return true;
    }

    internal bool CleanupReleased() => _released && TryCleanup(Path.GetDirectoryName(SessionPath)!, SessionPath);

    internal static int CleanupInactive(string? root = null)
    {
        root ??= LocalRoot;
        ValidateRoot(root);
        if (!Directory.Exists(root))
        {
            return 0;
        }
        int removed = 0;
        // Each pass inspects a bounded number of immediate candidates; it never
        // discovers arbitrary filesystem paths from marker content.
        foreach (string candidate in Directory.EnumerateDirectories(root).Take(20))
        {
            if (TryCleanup(root, candidate))
            {
                removed++;
            }
        }

        // Director-licensing scoped profiles live one level deeper
        // (scoped/<hash>/<token>); scan those with the same bound per scope.
        string scopedRoot = Path.Combine(root, "scoped");
        if (Directory.Exists(scopedRoot))
        {
            foreach (string scopeDirectory in Directory.EnumerateDirectories(scopedRoot).Take(20))
            {
                foreach (string candidate in Directory.EnumerateDirectories(scopeDirectory).Take(20))
                {
                    if (TryCleanup(scopeDirectory, candidate))
                    {
                        removed++;
                    }
                }
            }
        }
        return removed;
    }

    private static bool TryCleanup(string root, string candidate)
    {
        try
        {
            if (!string.Equals(Path.GetDirectoryName(Path.GetFullPath(candidate)), Path.GetFullPath(root), StringComparison.OrdinalIgnoreCase)
                || !Guid.TryParseExact(Path.GetFileName(candidate), "N", out _))
            {
                return false;
            }
            EnsureNoReparse(candidate);
            var markerFile = new FileInfo(Path.Combine(candidate, "owner.json"));
            if (!markerFile.Exists || markerFile.Length > 4096)
            {
                return false;
            }
            var marker = JsonSerializer.Deserialize<ProfileMarker>(File.ReadAllBytes(markerFile.FullName));
            if (marker is null || marker.Schema != 1 || marker.Product != Product
                || marker.Token != Path.GetFileName(candidate)
                || IsAlive(marker.BrowserPid, marker.BrowserStarted)
                || (!marker.Inactive && (marker.BrowserPid == 0 || IsAlive(marker.OwnerPid, marker.OwnerStarted))))
            {
                return false;
            }
            using (var cleanupLease = new FileStream(Path.Combine(candidate, "lease"), FileMode.Open,
                FileAccess.ReadWrite, FileShare.None))
            {
                EnsureTreeHasNoReparse(candidate);
                string browser = Path.Combine(candidate, "browser");
                if (Directory.Exists(browser))
                {
                    Directory.Delete(browser, recursive: true);
                }
            }
            // Only files created by this ownership protocol may be removed.
            if (Directory.EnumerateFileSystemEntries(candidate).Any(entry =>
                Path.GetFileName(entry) is not ("owner.json" or "lease")))
            {
                return false;
            }
            File.Delete(Path.Combine(candidate, "owner.json"));
            File.Delete(Path.Combine(candidate, "lease"));
            Directory.Delete(candidate);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return false;
        }
    }

    private static void ValidateRoot(string root)
    {
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        string owned = Path.TrimEndingDirectorySeparator(Path.GetFullPath(LocalRoot));
        if (!full.Equals(owned, StringComparison.OrdinalIgnoreCase)
            && !full.StartsWith(owned + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Unrecognized browser-data root.");
        }
        EnsureNoReparse(full);
    }

    private static void EnsureNoReparse(string path)
    {
        for (var entry = new DirectoryInfo(path); entry is not null; entry = entry.Parent)
        {
            if (entry.Exists && (entry.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new IOException("Reparse paths are excluded from browser cleanup.");
            }
        }
    }

    private static void EnsureTreeHasNoReparse(string path)
    {
        var pending = new Stack<string>();
        pending.Push(path);
        while (pending.TryPop(out string? directory))
        {
            foreach (string entry in Directory.EnumerateFileSystemEntries(directory))
            {
                FileAttributes attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                {
                    throw new IOException("Reparse entries are excluded from browser cleanup.");
                }
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    pending.Push(entry);
                }
            }
        }
    }

    private static bool IsAlive(int pid, long started)
    {
        if (pid == 0)
        {
            return false;
        }
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited && process.StartTime.ToUniversalTime().Ticks == started;
        }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
        catch (System.ComponentModel.Win32Exception) { return true; }
    }

    private static void WriteMarker(string directory, ProfileMarker marker) =>
        File.WriteAllBytes(Path.Combine(directory, "owner.json"), JsonSerializer.SerializeToUtf8Bytes(marker));

    // ScopeHash defaults to empty so markers written before director
    // licensing opted in (unscoped profiles) still deserialize.
    private sealed record ProfileMarker(int Schema, string Product, string Token, int OwnerPid,
        long OwnerStarted, int BrowserPid, long BrowserStarted, bool Inactive, string ScopeHash = "");
}
