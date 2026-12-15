namespace Pencil2.Server.Tenancy.Resources;

/// <summary>
/// Derives per-tenant file directories from the operator storage root. The tenant
/// segment is always the trusted tenant id in "N" format taken from the verified
/// routing destination; no client-supplied name ever reaches a path, so traversal
/// and cross-tenant collision are impossible by construction. Uploads, import
/// preview workspaces and temporary outputs are separated per tenant (spec 1.4).
/// </summary>
public sealed class TenantFileLayout
{
    private readonly TenantResourceOptions _options;

    public TenantFileLayout(TenantResourceOptions options)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _options.Validate();
        StorageRoot = NormalizeRoot(options.StorageRoot);
    }

    public string StorageRoot { get; }

    public string TenantDirectory(Guid tenantId) => Path.Combine(StorageRoot, Segment(tenantId));

    public string StagedUploadsDirectory(Guid tenantId) =>
        Path.Combine(TenantDirectory(tenantId), "staged-uploads");

    public string ImportPreviewsDirectory(Guid tenantId) =>
        Path.Combine(TenantDirectory(tenantId), "import-previews");

    public string TemporaryOutputsDirectory(Guid tenantId) =>
        Path.Combine(TenantDirectory(tenantId), "temp-outputs");

    public IReadOnlyList<string> EnsureTenantDirectories(Guid tenantId)
    {
        string[] directories =
        [
            StagedUploadsDirectory(tenantId),
            ImportPreviewsDirectory(tenantId),
            TemporaryOutputsDirectory(tenantId),
        ];
        foreach (string directory in directories)
        {
            Directory.CreateDirectory(directory);
        }

        return directories;
    }

    public bool IsPathUnderTenantDirectory(string path, Guid tenantId) =>
        IsPathUnder(path, TenantDirectory(tenantId));

    public bool IsPathUnderStorageRoot(string path) => IsPathUnder(path, StorageRoot);

    private static string Segment(Guid tenantId) =>
        tenantId == Guid.Empty
            ? throw new ArgumentException("Tenant id must not be empty.", nameof(tenantId))
            : tenantId.ToString("N");

    private static string NormalizeRoot(string root)
    {
        string full = Path.GetFullPath(root.Trim());
        string trimmed = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return trimmed.Length == 0 ? full : trimmed;
    }

    private static bool IsPathUnder(string path, string directory)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        string fullPath = Path.GetFullPath(path);
        string prefix = directory + Path.DirectorySeparatorChar;
        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        return fullPath.StartsWith(prefix, comparison)
            || string.Equals(fullPath, directory, comparison);
    }
}
