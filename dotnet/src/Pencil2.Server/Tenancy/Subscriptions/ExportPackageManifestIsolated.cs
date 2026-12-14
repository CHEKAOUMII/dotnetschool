// Isolated batch-15 component: export-package manifest with per-file
// SHA-256 fingerprints. Pure concept only — not wired to TenantRouter, any
// endpoint, storage, or delivery mechanism, and it authorizes no export by
// itself (the authorized-party check is the platform gate's job).
using System.Collections.ObjectModel;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Pencil2.Server.Tenancy.Subscriptions;

/// <summary>Canonical relative-path rules for package payload files.</summary>
internal static class ExportPackagePathIsolated
{
    public static bool IsValid(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        if (!string.Equals(path, path.Trim(), StringComparison.Ordinal)
            || path.StartsWith('/')
            || path.Contains('\\')
            || path.Contains(':'))
        {
            return false;
        }

        foreach (string segment in path.Split('/'))
        {
            if (segment.Length == 0 || segment is "." or "..")
            {
                return false;
            }
        }

        return true;
    }

    public static bool IsSha256Hex(string? value)
    {
        if (value is null || value.Length != 64)
        {
            return false;
        }

        foreach (char c in value)
        {
            bool isHex = c is >= '0' and <= '9' or >= 'a' and <= 'f' or >= 'A' and <= 'F';
            if (!isHex)
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>
/// One payload file of an export package: a canonical relative path, the
/// lowercase SHA-256 fingerprint of its content, and its size in bytes.
/// </summary>
public sealed record ExportFileEntryIsolated
{
    public ExportFileEntryIsolated(string relativePath, string sha256Hex, long sizeBytes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);
        if (!ExportPackagePathIsolated.IsValid(relativePath))
        {
            throw new ArgumentException("Export file path must be a canonical relative path without traversal.", nameof(relativePath));
        }

        if (!ExportPackagePathIsolated.IsSha256Hex(sha256Hex))
        {
            throw new ArgumentException("Export file fingerprint must be 64 hexadecimal characters.", nameof(sha256Hex));
        }

        if (sizeBytes < 0)
        {
            throw new ArgumentException("Export file size must not be negative.", nameof(sizeBytes));
        }

        RelativePath = relativePath;
        Sha256Hex = sha256Hex.ToLowerInvariant();
        SizeBytes = sizeBytes;
    }

    public string RelativePath { get; init; }

    public string Sha256Hex { get; init; }

    public long SizeBytes { get; init; }
}

/// <summary>Actual payload content presented for verification.</summary>
public sealed record ExportFileContentIsolated
{
    public ExportFileContentIsolated(string relativePath, byte[] content)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);
        ArgumentNullException.ThrowIfNull(content);
        RelativePath = relativePath;
        Content = (byte[])content.Clone();
    }

    public string RelativePath { get; init; }

    public byte[] Content { get; init; }
}

/// <summary>Outcome of manifest verification, in check order.</summary>
public enum ExportManifestVerificationStatus
{
    Valid,
    TenantTagMismatch,
    MissingFile,
    FingerprintMismatch,
    ManifestFingerprintMismatch,
    UnexpectedFile,
    InvalidManifest,
}

/// <summary>Verification result; <see cref="OffendingPath"/> names the rejected file when one applies.</summary>
public sealed record ExportManifestVerificationResultIsolated(
    ExportManifestVerificationStatus Status,
    string? OffendingPath,
    string Detail)
{
    public bool IsValid => Status == ExportManifestVerificationStatus.Valid;
}

/// <summary>
/// Manifest of one tenant's export package: the institution tag (tenant id),
/// the export operation id, and the sorted per-file fingerprints. Verification
/// revalidates every field defensively — records built with <c>with</c>
/// expressions bypass constructor checks — then rejects, in order, a foreign
/// institution tag, a tampered manifest fingerprint (when a sidecar value is
/// supplied), a missing file, changed content, and any file the manifest
/// does not list. Callers supply payload files only (the manifest and its
/// sidecar are not payload).
/// </summary>
public sealed record ExportPackageManifestIsolated
{
    public ExportPackageManifestIsolated(
        Guid tenantId,
        string exportOperationId,
        DateTimeOffset createdAtUtc,
        IReadOnlyList<ExportFileEntryIsolated> files)
    {
        if (tenantId == Guid.Empty)
        {
            throw new ArgumentException("Tenant id must not be empty.", nameof(tenantId));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(exportOperationId);
        ArgumentNullException.ThrowIfNull(files);
        if (files.Count == 0)
        {
            throw new ArgumentException("An export package manifest must list at least one file.", nameof(files));
        }

        var paths = new HashSet<string>(StringComparer.Ordinal);
        var sorted = new List<ExportFileEntryIsolated>(files.Count);
        foreach (ExportFileEntryIsolated entry in files)
        {
            ArgumentNullException.ThrowIfNull(entry);
            if (!paths.Add(entry.RelativePath))
            {
                throw new ArgumentException($"Duplicate export file path '{entry.RelativePath}'.", nameof(files));
            }

            sorted.Add(entry);
        }

        sorted.Sort(static (left, right) => string.CompareOrdinal(left.RelativePath, right.RelativePath));
        TenantId = tenantId;
        ExportOperationId = exportOperationId.Trim();
        CreatedAtUtc = createdAtUtc.ToUniversalTime();
        Files = new ReadOnlyCollection<ExportFileEntryIsolated>(sorted.ToArray());
    }

    public Guid TenantId { get; init; }

    public string ExportOperationId { get; init; }

    public DateTimeOffset CreatedAtUtc { get; init; }

    public IReadOnlyList<ExportFileEntryIsolated> Files { get; init; }

    /// <summary>SHA-256 of <paramref name="content"/> as lowercase hex.</summary>
    public static string ComputeSha256Hex(ReadOnlySpan<byte> content) =>
        Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant();

    /// <summary>
    /// Fingerprint of the manifest itself (tenant tag, operation id, and the
    /// sorted file fingerprints), for storing outside the package as a
    /// sidecar so edits to the manifest entries are detectable too.
    /// </summary>
    public static string ComputeManifestFingerprint(ExportPackageManifestIsolated manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        var builder = new StringBuilder();
        builder.Append("tenant:").Append(manifest.TenantId.ToString("D", CultureInfo.InvariantCulture)).Append('\n');
        builder.Append("operation:").Append(manifest.ExportOperationId).Append('\n');
        foreach (ExportFileEntryIsolated entry in manifest.Files.OrderBy(static e => e.RelativePath, StringComparer.Ordinal))
        {
            builder.Append("file:")
                .Append(entry.RelativePath)
                .Append(':')
                .Append(entry.Sha256Hex.ToLowerInvariant())
                .Append(':')
                .Append(entry.SizeBytes.ToString(CultureInfo.InvariantCulture))
                .Append('\n');
        }

        return ComputeSha256Hex(Encoding.UTF8.GetBytes(builder.ToString()));
    }

    /// <summary>
    /// Verifies the presented payload files against this manifest for the
    /// expected institution. See the type summary for the check order.
    /// </summary>
    public ExportManifestVerificationResultIsolated Verify(
        Guid expectedTenantId,
        IReadOnlyList<ExportFileContentIsolated> actualFiles,
        string? expectedManifestFingerprintHex = null)
    {
        ArgumentNullException.ThrowIfNull(actualFiles);

        if (expectedTenantId == Guid.Empty)
        {
            return Fail(ExportManifestVerificationStatus.InvalidManifest, offendingPath: null, "Expected tenant id is empty.");
        }

        ExportManifestVerificationResultIsolated? invalid = ValidateManifestShape();
        if (invalid is not null)
        {
            return invalid;
        }

        if (TenantId != expectedTenantId)
        {
            return Fail(
                ExportManifestVerificationStatus.TenantTagMismatch,
                offendingPath: null,
                "Package belongs to a different institution than the expected tenant.");
        }

        if (expectedManifestFingerprintHex is not null)
        {
            if (!ExportPackagePathIsolated.IsSha256Hex(expectedManifestFingerprintHex))
            {
                return Fail(ExportManifestVerificationStatus.InvalidManifest, offendingPath: null, "Expected manifest fingerprint is not 64 hexadecimal characters.");
            }

            if (!string.Equals(ComputeManifestFingerprint(this), expectedManifestFingerprintHex, StringComparison.OrdinalIgnoreCase))
            {
                return Fail(
                    ExportManifestVerificationStatus.ManifestFingerprintMismatch,
                    offendingPath: null,
                    "Manifest entries do not match the sidecar fingerprint.");
            }
        }

        var actualByPath = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (ExportFileContentIsolated actual in actualFiles)
        {
            if (actual is null)
            {
                return Fail(ExportManifestVerificationStatus.InvalidManifest, offendingPath: null, "Actual file list contains a null entry.");
            }

            if (!ExportPackagePathIsolated.IsValid(actual.RelativePath) || actual.Content is null)
            {
                return Fail(ExportManifestVerificationStatus.InvalidManifest, actual.RelativePath, "Actual file entry is malformed.");
            }

            if (!actualByPath.TryAdd(actual.RelativePath, actual.Content))
            {
                return Fail(ExportManifestVerificationStatus.InvalidManifest, actual.RelativePath, "Actual file list contains a duplicate path.");
            }
        }

        foreach (ExportFileEntryIsolated entry in Files)
        {
            if (!actualByPath.TryGetValue(entry.RelativePath, out byte[]? content))
            {
                return Fail(ExportManifestVerificationStatus.MissingFile, entry.RelativePath, "A manifest file is missing from the package.");
            }

            string actualHash = ComputeSha256Hex(content);
            if (content.Length != entry.SizeBytes
                || !string.Equals(actualHash, entry.Sha256Hex, StringComparison.OrdinalIgnoreCase))
            {
                return Fail(ExportManifestVerificationStatus.FingerprintMismatch, entry.RelativePath, "File content does not match its manifest fingerprint.");
            }
        }

        foreach (string actualPath in actualByPath.Keys.OrderBy(static path => path, StringComparer.Ordinal))
        {
            if (!Files.Any(entry => string.Equals(entry.RelativePath, actualPath, StringComparison.Ordinal)))
            {
                return Fail(ExportManifestVerificationStatus.UnexpectedFile, actualPath, "Package contains a file the manifest does not list.");
            }
        }

        return new ExportManifestVerificationResultIsolated(
            ExportManifestVerificationStatus.Valid,
            OffendingPath: null,
            Detail: "Package fingerprints match the manifest for the expected tenant.");
    }

    private ExportManifestVerificationResultIsolated? ValidateManifestShape()
    {
        if (TenantId == Guid.Empty)
        {
            return Fail(ExportManifestVerificationStatus.InvalidManifest, offendingPath: null, "Manifest tenant id is empty.");
        }

        if (string.IsNullOrWhiteSpace(ExportOperationId))
        {
            return Fail(ExportManifestVerificationStatus.InvalidManifest, offendingPath: null, "Manifest export operation id is blank.");
        }

        if (Files is null || Files.Count == 0)
        {
            return Fail(ExportManifestVerificationStatus.InvalidManifest, offendingPath: null, "Manifest lists no files.");
        }

        var paths = new HashSet<string>(StringComparer.Ordinal);
        foreach (ExportFileEntryIsolated entry in Files)
        {
            if (entry is null
                || !ExportPackagePathIsolated.IsValid(entry.RelativePath)
                || !ExportPackagePathIsolated.IsSha256Hex(entry.Sha256Hex)
                || entry.SizeBytes < 0)
            {
                return Fail(ExportManifestVerificationStatus.InvalidManifest, entry?.RelativePath, "A manifest file entry is malformed.");
            }

            if (!paths.Add(entry.RelativePath))
            {
                return Fail(ExportManifestVerificationStatus.InvalidManifest, entry.RelativePath, "Manifest lists a duplicate path.");
            }
        }

        return null;
    }

    private static ExportManifestVerificationResultIsolated Fail(
        ExportManifestVerificationStatus status,
        string? offendingPath,
        string detail) => new(status, offendingPath, detail);
}
