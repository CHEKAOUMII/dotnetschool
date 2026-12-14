// Wave-10 safe export delivery (feature 15): EXPERIMENT-ONLY local folder
// writer for SubscriptionLedgerExportService packages. This is the local
// stage of the export path only — it sends nothing over any network, sends
// no mail and uploads nothing. The production delivery destination and the
// final separation-of-duties scope for full export remain open human
// decisions (wave-9 remaining); nothing here decides them.
//
// Safety contract:
// * Disabled and unconfigured by default. Construction alone changes
//   nothing; DeliverAsync/ReadAndVerifyAsync require an explicitly enabled
//   writer whose operator-set destination root is an absolute path inside
//   an equally explicit allowed root. There is no fallback folder: an
//   unconfigured destination is rejected, never silently redirected.
// * Authorization reuses the existing full-export gate
//   (PlatformSchoolIdentityGateIsolated.CanAuthorizeFullExport) plus a
//   mandatory, sensitive-marker-free delivery reason. Every public entry
//   point checks the gate BEFORE touching the filesystem, so a Directeur
//   of another tenant, another school role, or a reason-less call cannot
//   deliver, read or prune any tenant's packages (cross-tenant read/delete
//   is rejected, not merely hidden).
// * Per-tenant layout is derived only from the trusted tenant id:
//   <destination>/<tenant-guid-D>/<package-directory>/. Callers never
//   supply a path segment for the tenant; package directory names are
//   generated here from the manifest timestamp, the validated export
//   operation token and the manifest fingerprint prefix, and are
//   re-validated as single safe segments on read.
// * Path traversal is rejected at every layer: roots must be absolute and
//   the destination must be inside the allowed root; existing destination
//   chain segments below the allowed root must not be reparse points;
//   package file paths must satisfy the isolated canonical rules and are
//   resolved segment-by-segment inside their package directory.
// * Publish is atomic on the destination volume: files are written (and
//   flushed to disk) into a ".staging-<guid>" directory inside the tenant
//   folder, the staged package is read back and fully verified, and only
//   then is the staging directory moved into place. A partial package is
//   therefore never visible under its final name; failures clean up the
//   staging directory. An already-existing final directory is rejected —
//   delivery never overwrites.
// * Integrity is anchored in the manifest: each persisted package holds
//   the payload files, the canonical export-manifest.json and a sidecar
//   export-manifest.sha256 containing the SHA-256 of the manifest bytes.
//   Reads recompute both the manifest-file hash and every per-file
//   SHA-256 (via ExportPackageManifestIsolated.Verify) and reject
//   unexpected extra files, so a single-byte edit to a payload file, to
//   the manifest, or to the sidecar fails closed. Residual limit, stated
//   plainly: an attacker who can rewrite the whole package directory
//   consistently (payload + manifest + sidecar) is NOT detected by this
//   local experiment; anchoring the fingerprint outside the package is a
//   coordinator/operations decision.
// * Retention is explicit and opt-in: ApplyRetentionAsync deletes nothing
//   unless the caller passes an enabled policy carrying at least one
//   explicit bound (max packages per tenant and/or max age). It enumerates
//   only the target tenant's directory inside the destination root,
//   fully re-verifies each candidate before deleting it (an invalid
//   package is skipped and preserved, never pruned), and deletes only
//   directories that are direct children of that tenant directory.
// * All denials throw SubscriptionExportDeliveryDeniedException carrying
//   only a stable reason code — never a path, tenant, actor or content
//   value — mirroring SubscriptionLedgerExportDeniedException.
using System.Globalization;
using System.Text;

namespace Pencil2.Server.Tenancy.Subscriptions;

/// <summary>
/// Operator configuration for the local experimental delivery writer.
/// Both roots are absent by default and <see cref="Enabled"/> is false:
/// with these defaults every delivery/read/prune attempt fails closed and
/// no directory is created. The coordinator owns any future registration
/// from server configuration (no key is read here).
/// </summary>
public sealed record SubscriptionExportDeliveryOptions(
    bool Enabled = false,
    string? AllowedRootPath = null,
    string? LocalDestinationRootPath = null);

/// <summary>
/// Explicit retention bounds for <see cref="SubscriptionLocalExportDeliveryWriter.ApplyRetentionAsync"/>.
/// Disabled by default; when enabled the caller must supply at least one
/// bound — this type invents no retention period and no package count.
/// </summary>
public sealed record SubscriptionExportRetentionPolicy(
    bool Enabled = false,
    int? MaxPackagesPerTenant = null,
    TimeSpan? MaxAge = null);

/// <summary>Outcome of one successful local delivery.</summary>
public sealed record SubscriptionExportDeliveryResult(
    Guid TenantId,
    string PackageDirectoryName,
    string ManifestSha256Hex,
    string ManifestFingerprintHex,
    int FileCount,
    DateTimeOffset DeliveredAtUtc);

/// <summary>One package read back from local delivery and verified.</summary>
public sealed record SubscriptionExportDeliveryReadResult(
    SubscriptionLedgerExportPackage Package,
    string PackageDirectoryName,
    string ManifestSha256Hex);

/// <summary>Outcome of one retention pass. Applied only when explicitly enabled.</summary>
public sealed record SubscriptionExportRetentionResult(
    Guid TenantId,
    bool Enabled,
    string ReasonCode,
    int CandidatePackages,
    int DeletedPackages,
    int SkippedInvalidPackages,
    int KeptPackages);

/// <summary>
/// Thrown when a local export delivery, read or retention pass must fail
/// closed. Carries only a stable reason code — never path, tenant, actor
/// or content detail.
/// </summary>
public sealed class SubscriptionExportDeliveryDeniedException : InvalidOperationException
{
    public SubscriptionExportDeliveryDeniedException(string reasonCode)
        : base($"Subscription export delivery denied ({reasonCode}).")
    {
        ReasonCode = reasonCode;
    }

    public string ReasonCode { get; }
}

/// <summary>
/// Experiment-only local-folder delivery writer for verified subscription
/// ledger export packages. See the file header for the safety contract.
/// Not registered anywhere by default; wiring production configuration is
/// coordinator work and the production destination remains undecided.
/// </summary>
public sealed class SubscriptionLocalExportDeliveryWriter
{
    /// <summary>Canonical manifest file name inside each package directory.</summary>
    public const string ManifestFileName = "export-manifest.json";

    /// <summary>Sidecar file (SHA-256 of the manifest bytes) inside each package directory.</summary>
    public const string ManifestSidecarFileName = "export-manifest.sha256";

    /// <summary>Stable denial codes carried by <see cref="SubscriptionExportDeliveryDeniedException"/>.</summary>
    public const string DisabledCode = "ExportDeliveryDisabled";
    public const string NotConfiguredCode = "ExportDestinationNotConfigured";
    public const string OutsideAllowedRootCode = "ExportDestinationOutsideAllowedRoot";
    public const string DestinationPathInvalidCode = "ExportDestinationPathInvalid";
    public const string NotAuthorizedCode = "ExportNotAuthorized";
    public const string ReasonRequiredCode = "DeliveryReasonRequired";
    public const string ReasonInvalidCode = "DeliveryReasonInvalid";
    public const string SensitiveContentCode = "SensitiveContentRejected";
    public const string TenantMismatchCode = "PackageTenantMismatch";
    public const string IntegrityFailedCode = "PackageIntegrityFailed";
    public const string ManifestFingerprintMismatchCode = "ManifestFingerprintMismatch";
    public const string InvalidManifestCode = "InvalidManifest";
    public const string PackageNotFoundCode = "PackageNotFound";
    public const string PackageAlreadyExistsCode = "PackageAlreadyExists";
    public const string InvalidOperationIdCode = "InvalidExportOperationId";
    public const string InvalidPackageSelectorCode = "InvalidPackageSelector";
    public const string UnexpectedPackageFileCode = "UnexpectedPackageFile";
    public const string RetentionAppliedCode = "RetentionApplied";
    public const string RetentionDisabledCode = "RetentionDisabled";
    public const string DeliveryWriteFailedCode = "DeliveryWriteFailed";

    private const int MaxReasonLength = 500;
    private const int MaxExportOperationIdLength = 64;
    private const int MaxPackageDirectoryNameLength = 160;

    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private readonly SubscriptionExportDeliveryOptions _options;
    private readonly TimeProvider _clock;

    public SubscriptionLocalExportDeliveryWriter(
        SubscriptionExportDeliveryOptions options,
        TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        _clock = clock ?? TimeProvider.System;
    }

    /// <summary>
    /// Delivers one already-verified package into the configured local
    /// destination (atomically, per the file header). Requires an
    /// authorized actor and an explicit reason; rejects tampered packages,
    /// unsafe operation ids, unconfigured/outside-root destinations and
    /// pre-existing package directories before writing anything.
    /// </summary>
    public async Task<SubscriptionExportDeliveryResult> DeliverAsync(
        ActorIdentityIsolated actor,
        SubscriptionLedgerExportPackage package,
        string reason,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(package);
        _ = RequireDeliveryReason(reason);
        RequireAuthorized(actor, package.TenantId);

        if (package.Manifest is null
            || package.Manifest.TenantId != package.TenantId
            || !string.Equals(package.Manifest.ExportOperationId, package.ExportOperationId, StringComparison.Ordinal))
        {
            throw Denied(TenantMismatchCode);
        }

        string expectedFingerprint = ExportPackageManifestIsolated.ComputeManifestFingerprint(package.Manifest);
        if (!string.Equals(expectedFingerprint, package.ManifestFingerprintHex, StringComparison.OrdinalIgnoreCase)
            || !package.Verify().IsValid)
        {
            throw Denied(IntegrityFailedCode);
        }

        if (!IsSafeExportOperationId(package.ExportOperationId))
        {
            throw Denied(InvalidOperationIdCode);
        }

        // Payload names are package-internal; the two reserved delivery
        // files must never collide with a payload entry.
        if (package.Files.Any(file => file is not null
                && (string.Equals(file.RelativePath, ManifestFileName, StringComparison.Ordinal)
                    || string.Equals(file.RelativePath, ManifestSidecarFileName, StringComparison.Ordinal))))
        {
            throw Denied(IntegrityFailedCode);
        }

        (string allowedRoot, string destinationRoot) = ResolveConfiguredRoots();
        string tenantDirectory = Path.Combine(destinationRoot, TenantDirectoryName(package.TenantId));
        EnsureInside(allowedRoot, tenantDirectory);
        string packageDirectoryName = BuildPackageDirectoryName(package, expectedFingerprint.ToLowerInvariant());
        string finalDirectory = Path.Combine(tenantDirectory, packageDirectoryName);
        if (Directory.Exists(finalDirectory))
        {
            throw Denied(PackageAlreadyExistsCode);
        }

        DateTimeOffset deliveredAt = _clock.GetUtcNow().ToUniversalTime();
        string? stagingDirectory = null;
        try
        {
            EnsureNoReparsePointWithin(allowedRoot, tenantDirectory);
            Directory.CreateDirectory(tenantDirectory);
            EnsureNoReparsePointWithin(allowedRoot, tenantDirectory);

            stagingDirectory = Path.Combine(tenantDirectory, ".staging-" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture));
            Directory.CreateDirectory(stagingDirectory);

            foreach (ExportFileContentIsolated file in package.Files)
            {
                if (file is null || !ExportPackagePathIsolated.IsValid(file.RelativePath) || file.Content is null)
                {
                    throw Denied(IntegrityFailedCode);
                }

                string target = CombineRelative(stagingDirectory!, file.RelativePath);
                EnsureInside(stagingDirectory!, target);
                string? parent = Path.GetDirectoryName(target);
                if (parent is not null)
                {
                    Directory.CreateDirectory(parent);
                }

                await WriteAllBytesFlushedAsync(target, file.Content, ct).ConfigureAwait(false);
            }

            byte[] manifestBytes = Encoding.UTF8.GetBytes(package.Manifest.ToCanonicalJson());
            string manifestSha256 = ExportPackageManifestIsolated.ComputeSha256Hex(manifestBytes);
            await WriteAllBytesFlushedAsync(
                Path.Combine(stagingDirectory, ManifestFileName), manifestBytes, ct).ConfigureAwait(false);
            await WriteAllBytesFlushedAsync(
                Path.Combine(stagingDirectory, ManifestSidecarFileName),
                Encoding.UTF8.GetBytes(manifestSha256 + "\n"),
                ct).ConfigureAwait(false);

            // Verify the staged copy before it becomes visible under its
            // final name: what lands here is exactly what reads accept.
            _ = await ReadAndVerifyCoreAsync(package.TenantId, stagingDirectory, ct).ConfigureAwait(false);

            ct.ThrowIfCancellationRequested();
            if (Directory.Exists(finalDirectory))
            {
                throw Denied(PackageAlreadyExistsCode);
            }

            Directory.Move(stagingDirectory, finalDirectory);
            stagingDirectory = null;
            return new SubscriptionExportDeliveryResult(
                package.TenantId,
                packageDirectoryName,
                manifestSha256,
                expectedFingerprint.ToLowerInvariant(),
                package.Files.Count,
                deliveredAt);
        }
        catch (IOException) when (Directory.Exists(finalDirectory))
        {
            // Lost a concurrent publish race for this exact package name:
            // the winner's package stays, ours is cleaned up below.
            throw Denied(PackageAlreadyExistsCode);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw Denied(DeliveryWriteFailedCode);
        }
        finally
        {
            if (stagingDirectory is not null)
            {
                TryDeleteStagingDirectory(tenantDirectory, stagingDirectory);
            }
        }
    }

    /// <summary>
    /// Reads one delivered package back and verifies it fully (manifest
    /// file hash, canonical form, per-file SHA-256, exact file set, tenant
    /// tag) before returning it. Cross-tenant reads are rejected by the
    /// same full-export gate as delivery.
    /// </summary>
    public async Task<SubscriptionExportDeliveryReadResult> ReadAndVerifyAsync(
        ActorIdentityIsolated actor,
        Guid tenantId,
        string packageDirectoryName,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        RequireAuthorized(actor, tenantId);
        if (!IsSafePackageDirectoryName(packageDirectoryName))
        {
            throw Denied(InvalidPackageSelectorCode);
        }

        (string allowedRoot, string destinationRoot) = ResolveConfiguredRoots();
        string tenantDirectory = Path.Combine(destinationRoot, TenantDirectoryName(tenantId));
        EnsureInside(allowedRoot, tenantDirectory);
        string packageDirectory = Path.Combine(tenantDirectory, packageDirectoryName);
        if (!string.Equals(Path.GetDirectoryName(packageDirectory), tenantDirectory, PathComparison))
        {
            throw Denied(InvalidPackageSelectorCode);
        }

        EnsureNoReparsePointWithin(allowedRoot, packageDirectory);
        if (!Directory.Exists(packageDirectory))
        {
            throw Denied(PackageNotFoundCode);
        }

        return await ReadAndVerifyCoreAsync(tenantId, packageDirectory, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Lists this tenant's delivered package directory names (already
    /// generated, safe single segments only), sorted ordinally. Names of
    /// staging directories and of anything else are never listed.
    /// </summary>
    public Task<IReadOnlyList<string>> ListPackageDirectoryNamesAsync(
        ActorIdentityIsolated actor,
        Guid tenantId,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        RequireAuthorized(actor, tenantId);
        (string allowedRoot, string destinationRoot) = ResolveConfiguredRoots();
        string tenantDirectory = Path.Combine(destinationRoot, TenantDirectoryName(tenantId));
        EnsureInside(allowedRoot, tenantDirectory);
        ct.ThrowIfCancellationRequested();
        if (!Directory.Exists(tenantDirectory))
        {
            return Task.FromResult<IReadOnlyList<string>>([]);
        }

        EnsureNoReparsePointWithin(allowedRoot, tenantDirectory);
        string[] names = Directory.EnumerateDirectories(tenantDirectory)
            .Select(Path.GetFileName)
            .Where(name => name is not null && IsSafePackageDirectoryName(name))
            .Select(name => name!)
            .OrderBy(static name => name, StringComparer.Ordinal)
            .ToArray();
        return Task.FromResult<IReadOnlyList<string>>(names);
    }

    /// <summary>
    /// Applies the caller's explicit retention bounds to this tenant's
    /// packages only. A disabled policy is a no-op result (nothing is
    /// enumerated or deleted); an enabled policy must carry at least one
    /// bound. Every candidate is fully re-verified before deletion and
    /// invalid packages are skipped and preserved. Max age is measured
    /// from the verified manifest creation time against the injected
    /// clock; the newest MaxPackagesPerTenant (by manifest time, then
    /// name) are kept. The two bounds union: a package failing either is
    /// a deletion candidate.
    /// </summary>
    public async Task<SubscriptionExportRetentionResult> ApplyRetentionAsync(
        ActorIdentityIsolated actor,
        Guid tenantId,
        string reason,
        SubscriptionExportRetentionPolicy policy,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(policy);
        _ = RequireDeliveryReason(reason);
        RequireAuthorized(actor, tenantId);

        if (!policy.Enabled)
        {
            return new SubscriptionExportRetentionResult(
                tenantId, false, RetentionDisabledCode, 0, 0, 0, 0);
        }

        if (policy.MaxPackagesPerTenant is null && policy.MaxAge is null)
        {
            throw new ArgumentException(
                "An enabled retention policy must carry at least one explicit bound (max packages or max age).",
                nameof(policy));
        }

        if (policy.MaxPackagesPerTenant is < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(policy), policy.MaxPackagesPerTenant, "Max packages per tenant must be at least 1 when supplied.");
        }

        if (policy.MaxAge.HasValue && policy.MaxAge.Value <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(policy), policy.MaxAge, "Max age must be positive when supplied.");
        }

        (string allowedRoot, string destinationRoot) = ResolveConfiguredRoots();
        string tenantDirectory = Path.Combine(destinationRoot, TenantDirectoryName(tenantId));
        EnsureInside(allowedRoot, tenantDirectory);
        ct.ThrowIfCancellationRequested();
        if (!Directory.Exists(tenantDirectory))
        {
            return new SubscriptionExportRetentionResult(
                tenantId, true, RetentionAppliedCode, 0, 0, 0, 0);
        }

        EnsureNoReparsePointWithin(allowedRoot, tenantDirectory);
        var candidates = new List<RetentionCandidate>();
        int skippedInvalid = 0;
        foreach (string directory in Directory.EnumerateDirectories(tenantDirectory).OrderBy(static d => d, StringComparer.Ordinal))
        {
            string? name = Path.GetFileName(directory);
            if (name is null || !IsSafePackageDirectoryName(name))
            {
                continue;
            }

            ct.ThrowIfCancellationRequested();
            SubscriptionExportDeliveryReadResult read;
            try
            {
                read = await ReadAndVerifyCoreAsync(tenantId, directory, ct).ConfigureAwait(false);
            }
            catch (SubscriptionExportDeliveryDeniedException)
            {
                // Never prune what we cannot verify: preserve it as
                // evidence and count it, instead of deleting blind.
                skippedInvalid++;
                continue;
            }

            candidates.Add(new RetentionCandidate(name, directory, read.Package.Manifest.CreatedAtUtc));
        }

        List<RetentionCandidate> newestFirst = candidates
            .OrderByDescending(static c => c.CreatedAtUtc)
            .ThenByDescending(static c => c.DirectoryName, StringComparer.Ordinal)
            .ToList();

        var deleteNames = new HashSet<string>(StringComparer.Ordinal);
        if (policy.MaxAge is { } maxAge)
        {
            DateTimeOffset cutoff = _clock.GetUtcNow().ToUniversalTime() - maxAge;
            foreach (RetentionCandidate candidate in newestFirst)
            {
                if (candidate.CreatedAtUtc < cutoff)
                {
                    deleteNames.Add(candidate.DirectoryName);
                }
            }
        }

        if (policy.MaxPackagesPerTenant is { } maxPackages)
        {
            foreach (RetentionCandidate candidate in newestFirst.Skip(maxPackages))
            {
                deleteNames.Add(candidate.DirectoryName);
            }
        }

        int deleted = 0;
        foreach (RetentionCandidate candidate in newestFirst)
        {
            if (!deleteNames.Contains(candidate.DirectoryName))
            {
                continue;
            }

            ct.ThrowIfCancellationRequested();
            string fullPath = candidate.FullPath;
            if (!string.Equals(Path.GetDirectoryName(fullPath), tenantDirectory, PathComparison))
            {
                skippedInvalid++;
                continue;
            }

            EnsureInside(allowedRoot, fullPath);
            EnsureNoReparsePointWithin(allowedRoot, fullPath);
            try
            {
                Directory.Delete(fullPath, recursive: true);
                deleted++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw Denied(DeliveryWriteFailedCode);
            }
        }

        return new SubscriptionExportRetentionResult(
            tenantId,
            true,
            RetentionAppliedCode,
            candidates.Count,
            deleted,
            skippedInvalid,
            candidates.Count - deleted);
    }

    /// <summary>
    /// The tenant folder segment for a trusted tenant id. Derived only
    /// from the Guid; never from caller-supplied text.
    /// </summary>
    public static string TenantDirectoryName(Guid tenantId) =>
        tenantId.ToString("D", CultureInfo.InvariantCulture);

    /// <summary>
    /// True when an export operation id may be used as a single safe path
    /// segment: bounded length, letters/digits/dot/underscore/hyphen only,
    /// no traversal segment, no leading dot (which would make a hidden
    /// entry) and no trailing dot.
    /// </summary>
    public static bool IsSafeExportOperationId(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Length > MaxExportOperationIdLength
            || !string.Equals(value, value.Trim(), StringComparison.Ordinal)
            || value.StartsWith('.')
            || value.EndsWith('.')
            || value.Contains("..", StringComparison.Ordinal))
        {
            return false;
        }

        foreach (char c in value)
        {
            bool safe = c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '.' or '_' or '-';
            if (!safe)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// True when a package directory name is one safe segment (no
    /// separators, no traversal, no hidden leading dot). Generated names
    /// satisfy this; caller-supplied selectors must too.
    /// </summary>
    public static bool IsSafePackageDirectoryName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Length > MaxPackageDirectoryNameLength
            || value.StartsWith('.')
            || value.Contains('/')
            || value.Contains('\\')
            || value.Contains(':'))
        {
            return false;
        }

        foreach (char c in value)
        {
            if (char.IsControl(c))
            {
                return false;
            }
        }

        return !value.Contains("..", StringComparison.Ordinal);
    }

    private sealed record RetentionCandidate(string DirectoryName, string FullPath, DateTimeOffset CreatedAtUtc);

    private static SubscriptionExportDeliveryDeniedException Denied(string reasonCode) =>
        new(reasonCode);

    private static void RequireAuthorized(ActorIdentityIsolated actor, Guid tenantId)
    {
        if (tenantId == Guid.Empty
            || !PlatformSchoolIdentityGateIsolated.CanAuthorizeFullExport(actor, tenantId))
        {
            throw Denied(NotAuthorizedCode);
        }
    }

    private static string RequireDeliveryReason(string? reason)
    {
        if (string.IsNullOrWhiteSpace(reason))
        {
            throw Denied(ReasonRequiredCode);
        }

        string trimmed = reason.Trim();
        if (trimmed.Length > MaxReasonLength || trimmed.Any(char.IsControl))
        {
            throw Denied(ReasonInvalidCode);
        }

        if (SubscriptionSensitiveContentScan.AnyForbidden(trimmed))
        {
            throw Denied(SensitiveContentCode);
        }

        return trimmed;
    }

    private (string AllowedRoot, string DestinationRoot) ResolveConfiguredRoots()
    {
        if (!_options.Enabled)
        {
            throw Denied(DisabledCode);
        }

        if (string.IsNullOrWhiteSpace(_options.AllowedRootPath)
            || string.IsNullOrWhiteSpace(_options.LocalDestinationRootPath))
        {
            throw Denied(NotConfiguredCode);
        }

        string allowedRaw = _options.AllowedRootPath.Trim();
        string destinationRaw = _options.LocalDestinationRootPath.Trim();
        if (!Path.IsPathFullyQualified(allowedRaw) || !Path.IsPathFullyQualified(destinationRaw))
        {
            throw Denied(DestinationPathInvalidCode);
        }

        string allowedRoot;
        string destinationRoot;
        try
        {
            allowedRoot = Path.GetFullPath(allowedRaw);
            destinationRoot = Path.GetFullPath(destinationRaw);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw Denied(DestinationPathInvalidCode);
        }

        if (!IsInsideRoot(allowedRoot, destinationRoot))
        {
            throw Denied(OutsideAllowedRootCode);
        }

        EnsureNoReparsePointWithin(allowedRoot, destinationRoot);
        return (allowedRoot, destinationRoot);
    }

    private static string BuildPackageDirectoryName(
        SubscriptionLedgerExportPackage package,
        string manifestFingerprintHexLower)
    {
        string timestamp = package.Manifest.CreatedAtUtc
            .ToUniversalTime()
            .ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture);
        string name = string.Concat(
            timestamp,
            "-",
            package.ExportOperationId,
            "-",
            manifestFingerprintHexLower[..12]);
        if (!IsSafePackageDirectoryName(name) || name.Length > MaxPackageDirectoryNameLength)
        {
            throw Denied(InvalidOperationIdCode);
        }

        return name;
    }

    private static async Task<SubscriptionExportDeliveryReadResult> ReadAndVerifyCoreAsync(
        Guid expectedTenantId,
        string packageDirectory,
        CancellationToken ct)
    {
        string manifestPath = Path.Combine(packageDirectory, ManifestFileName);
        string sidecarPath = Path.Combine(packageDirectory, ManifestSidecarFileName);
        byte[] manifestBytes;
        string sidecarText;
        try
        {
            manifestBytes = await File.ReadAllBytesAsync(manifestPath, ct).ConfigureAwait(false);
            sidecarText = await File.ReadAllTextAsync(sidecarPath, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw Denied($"{IntegrityFailedCode}:MissingManifest");
        }

        string sidecarToken = sidecarText.Trim();
        if (!ExportPackagePathIsolated.IsSha256Hex(sidecarToken)
            || sidecarToken.Any(char.IsWhiteSpace))
        {
            throw Denied(ManifestFingerprintMismatchCode);
        }

        string actualManifestSha256 = ExportPackageManifestIsolated.ComputeSha256Hex(manifestBytes);
        if (!string.Equals(actualManifestSha256, sidecarToken, StringComparison.OrdinalIgnoreCase))
        {
            throw Denied(ManifestFingerprintMismatchCode);
        }

        ExportPackageManifestIsolated manifest;
        try
        {
            manifest = ExportPackageManifestIsolated.ParseCanonicalJson(manifestBytes);
        }
        catch (FormatException)
        {
            throw Denied(InvalidManifestCode);
        }

        if (manifest.TenantId != expectedTenantId)
        {
            throw Denied(TenantMismatchCode);
        }

        // Exact file-set check first: the manifest lists the payload; the
        // package directory must contain precisely those files plus the
        // manifest and its sidecar — nothing extra, nothing missing, and
        // no directory that is not a payload parent.
        var expectedFiles = new HashSet<string>(StringComparer.Ordinal)
        {
            ManifestFileName,
            ManifestSidecarFileName,
        };
        var expectedDirectories = new HashSet<string>(StringComparer.Ordinal);
        foreach (ExportFileEntryIsolated entry in manifest.Files)
        {
            expectedFiles.Add(entry.RelativePath);
            string? parent = Path.GetDirectoryName(entry.RelativePath.Replace('/', Path.DirectorySeparatorChar));
            while (!string.IsNullOrEmpty(parent))
            {
                expectedDirectories.Add(parent.Replace('\\', '/'));
                parent = Path.GetDirectoryName(parent);
            }
        }

        var actualFiles = new HashSet<string>(StringComparer.Ordinal);
        foreach (string file in Directory.EnumerateFiles(packageDirectory, "*", SearchOption.AllDirectories))
        {
            if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
            {
                throw Denied(InvalidPackageSelectorCode);
            }

            actualFiles.Add(RelativeWithForwardSlashes(packageDirectory, file));
        }

        foreach (string actual in actualFiles)
        {
            if (!expectedFiles.Contains(actual))
            {
                throw Denied(UnexpectedPackageFileCode);
            }
        }

        foreach (string directory in Directory.EnumerateDirectories(packageDirectory, "*", SearchOption.AllDirectories))
        {
            if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
            {
                throw Denied(InvalidPackageSelectorCode);
            }

            if (!expectedDirectories.Contains(RelativeWithForwardSlashes(packageDirectory, directory)))
            {
                throw Denied(UnexpectedPackageFileCode);
            }
        }

        foreach (ExportFileEntryIsolated entry in manifest.Files)
        {
            if (!actualFiles.Contains(entry.RelativePath))
            {
                throw Denied($"{IntegrityFailedCode}:MissingFile");
            }
        }

        var contents = new List<ExportFileContentIsolated>(manifest.Files.Count);
        foreach (ExportFileEntryIsolated entry in manifest.Files)
        {
            string target = CombineRelative(packageDirectory, entry.RelativePath);
            EnsureInside(packageDirectory, target);
            byte[] bytes;
            try
            {
                bytes = await File.ReadAllBytesAsync(target, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw Denied($"{IntegrityFailedCode}:MissingFile");
            }

            contents.Add(new ExportFileContentIsolated(entry.RelativePath, bytes));
        }

        string manifestFingerprint = ExportPackageManifestIsolated.ComputeManifestFingerprint(manifest);
        ExportManifestVerificationResultIsolated verification =
            manifest.Verify(expectedTenantId, contents, manifestFingerprint);
        if (!verification.IsValid)
        {
            throw Denied($"{IntegrityFailedCode}:{verification.Status}");
        }

        var package = new SubscriptionLedgerExportPackage(
            manifest.TenantId,
            manifest.ExportOperationId,
            manifest.CreatedAtUtc,
            contents,
            manifest,
            manifestFingerprint);
        string directoryName = Path.GetFileName(packageDirectory) ?? string.Empty;
        return new SubscriptionExportDeliveryReadResult(package, directoryName, actualManifestSha256);
    }

    private static async Task WriteAllBytesFlushedAsync(string path, byte[] content, CancellationToken ct)
    {
        await using var stream = new FileStream(
            path,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 81920,
            useAsync: true);
        await stream.WriteAsync(content, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
        stream.Flush(flushToDisk: true);
    }

    private static string CombineRelative(string root, string relativePath)
    {
        string combined = root;
        foreach (string segment in relativePath.Split('/'))
        {
            combined = Path.Combine(combined, segment);
        }

        return Path.GetFullPath(combined);
    }

    private static string RelativeWithForwardSlashes(string root, string fullPath) =>
        Path.GetRelativePath(root, fullPath).Replace('\\', '/');

    private static void EnsureInside(string root, string candidate)
    {
        if (!IsInsideRoot(root, Path.GetFullPath(candidate)))
        {
            throw Denied(DestinationPathInvalidCode);
        }
    }

    private static bool IsInsideRoot(string root, string candidate)
    {
        string normalizedRoot = Path.GetFullPath(root);
        string normalizedCandidate = Path.GetFullPath(candidate);
        if (string.Equals(normalizedRoot, normalizedCandidate, PathComparison))
        {
            return true;
        }

        string rootWithSeparator = normalizedRoot.EndsWith(Path.DirectorySeparatorChar)
            ? normalizedRoot
            : normalizedRoot + Path.DirectorySeparatorChar;
        return normalizedCandidate.StartsWith(rootWithSeparator, PathComparison);
    }

    private static void EnsureNoReparsePointWithin(string root, string candidate)
    {
        string current = Path.GetFullPath(root);
        CheckNotReparsePoint(current);
        string relative = Path.GetRelativePath(current, Path.GetFullPath(candidate));
        if (relative == ".")
        {
            return;
        }

        foreach (string segment in relative.Split(
                     [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                     StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment == "..")
            {
                throw Denied(DestinationPathInvalidCode);
            }

            current = Path.Combine(current, segment);
            CheckNotReparsePoint(current);
        }
    }

    private static void CheckNotReparsePoint(string path)
    {
        if ((Directory.Exists(path) || File.Exists(path))
            && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
        {
            throw Denied(DestinationPathInvalidCode);
        }
    }

    private static void TryDeleteStagingDirectory(string tenantDirectory, string stagingDirectory)
    {
        try
        {
            string? name = Path.GetFileName(stagingDirectory);
            if (name is null
                || !name.StartsWith(".staging-", StringComparison.Ordinal)
                || !string.Equals(Path.GetDirectoryName(stagingDirectory), tenantDirectory, PathComparison)
                || !Directory.Exists(stagingDirectory))
            {
                return;
            }

            Directory.Delete(stagingDirectory, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort staging cleanup: a leftover ".staging-*" folder is
            // never listed or read as a package, so failing to remove it
            // must not mask the original error.
        }
    }
}
