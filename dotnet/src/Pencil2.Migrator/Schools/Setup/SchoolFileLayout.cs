namespace Pencil2.Migrator.Schools.Setup;

/// <summary>
/// Derives per-tenant file directories from the operator storage root for
/// step 4, using exactly the runtime layout contract of
/// <c>Pencil2.Server.Tenancy.Resources.TenantFileLayout</c> (the migrator
/// cannot reference the server project): the tenant segment is always the
/// trusted tenant id in "N" format, never a login code, school code or
/// database name, so traversal and cross-tenant collision are impossible by
/// construction. Sub-directory names are part of that contract and must not
/// be renamed here without changing the server layout in step.
/// </summary>
public sealed class SchoolFileLayout
{
    /// <summary>Staged source uploads for one tenant.</summary>
    public const string StagedUploadsDirectoryName = "staged-uploads";

    /// <summary>Import preview workspaces for one tenant.</summary>
    public const string ImportPreviewsDirectoryName = "import-previews";

    /// <summary>Temporary generated outputs for one tenant.</summary>
    public const string TemporaryOutputsDirectoryName = "temp-outputs";

    /// <summary>Creates a layout rooted at the operator-controlled <paramref name="storageRoot"/>.</summary>
    public SchoolFileLayout(string storageRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(storageRoot);
        StorageRoot = NormalizeRoot(storageRoot);
    }

    /// <summary>Normalized operator storage root (full path, no trailing separator unless it is the root itself).</summary>
    public string StorageRoot { get; }

    /// <summary>Root directory of one tenant: <c>&lt;StorageRoot&gt;/&lt;TenantId "N"&gt;</c>.</summary>
    public string TenantDirectory(Guid tenantId) => Path.Combine(StorageRoot, Segment(tenantId));

    /// <summary>Staged-uploads directory of one tenant.</summary>
    public string StagedUploadsDirectory(Guid tenantId) =>
        Path.Combine(TenantDirectory(tenantId), StagedUploadsDirectoryName);

    /// <summary>Import-previews directory of one tenant.</summary>
    public string ImportPreviewsDirectory(Guid tenantId) =>
        Path.Combine(TenantDirectory(tenantId), ImportPreviewsDirectoryName);

    /// <summary>Temporary-outputs directory of one tenant.</summary>
    public string TemporaryOutputsDirectory(Guid tenantId) =>
        Path.Combine(TenantDirectory(tenantId), TemporaryOutputsDirectoryName);

    /// <summary>
    /// Creates the tenant directory and its three contract sub-directories
    /// (idempotent) and returns the created/ensured sub-directory paths.
    /// </summary>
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
            if (!HasSafeParents(directory)) { throw new IOException("Linked tenant storage is refused."); }
            Directory.CreateDirectory(directory);
        }

        return directories;
    }

    /// <summary>True when every contract directory of the tenant currently exists.</summary>
    public bool TenantDirectoriesExist(Guid tenantId) =>
        HasSafeParents(StagedUploadsDirectory(tenantId))
        && HasSafeParents(ImportPreviewsDirectory(tenantId))
        && HasSafeParents(TemporaryOutputsDirectory(tenantId))
        && Directory.Exists(StagedUploadsDirectory(tenantId))
        && Directory.Exists(ImportPreviewsDirectory(tenantId))
        && Directory.Exists(TemporaryOutputsDirectory(tenantId));

    private static bool HasSafeParents(string path)
    {
        for (DirectoryInfo? current = new(path); current is not null; current = current.Parent)
        {
            if (current.LinkTarget is not null ||
                (current.Exists && current.Attributes.HasFlag(FileAttributes.ReparsePoint)))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>True when <paramref name="path"/> is the tenant directory or lies beneath it.</summary>
    public bool IsPathUnderTenantDirectory(string path, Guid tenantId) =>
        IsPathUnder(path, TenantDirectory(tenantId));

    /// <summary>True when <paramref name="path"/> is the storage root or lies beneath it.</summary>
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
