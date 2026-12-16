using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Npgsql;
using NpgsqlTypes;

namespace Pencil2.Server.DirectorLicensing;

/// <summary>
/// Trusted archive-sealing integrity verifier for the lifecycle worker (A1).
/// Checks school database identity/schema/session closure and permanent tenant
/// files (if a storage root is configured) to build a deterministic, resumable
/// <c>manifest_ref</c> without reading or exposing school content.
/// </summary>
internal sealed class DirectorLifecycleSealVerifier : IDirectorArchiveSealVerifier
{
    private static readonly HashSet<string> TransientDirectoryNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "staged-uploads",
        "import-previews",
        "temp-outputs",
    };

    private readonly Func<Guid, CancellationToken, Task<NpgsqlDataSource?>> _resolveSchoolSource;
    private readonly string? _storageRoot;

    internal DirectorLifecycleSealVerifier(
        Func<Guid, CancellationToken, Task<NpgsqlDataSource?>> resolveSchoolSource,
        string? storageRoot = null)
    {
        _resolveSchoolSource = resolveSchoolSource ?? throw new ArgumentNullException(nameof(resolveSchoolSource));
        _storageRoot = string.IsNullOrWhiteSpace(storageRoot) ? null : Path.GetFullPath(storageRoot.Trim());
    }

    public async Task<DirectorArchiveSealVerificationResult> VerifyAndBuildManifestAsync(
        DirectorArchiveSnapshot archive,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(archive);
        ct.ThrowIfCancellationRequested();

        if (archive.PurgeAtUtc.ToUniversalTime() != DirectorArchiveRules.ComputePurgeAt(archive.CutoffUtc))
        {
            return new DirectorArchiveSealVerificationResult(
                IsReady: true,
                IntegrityVerified: false,
                ManifestRef: null,
                FailureReasonCode: DirectorArchiveReasonCodes.ManifestOrGenerationMismatch);
        }

        NpgsqlDataSource? schoolSource = await _resolveSchoolSource(archive.TenantId, ct).ConfigureAwait(false);
        if (schoolSource is null)
        {
            return new DirectorArchiveSealVerificationResult(
                IsReady: false,
                IntegrityVerified: false,
                ManifestRef: null,
                FailureReasonCode: "SchoolSourceUnavailable");
        }

        string migrationId;
        long userCount;
        long activeSessionCount;
        try
        {
            await using NpgsqlConnection connection = await schoolSource.OpenConnectionAsync(ct).ConfigureAwait(false);
            await using (var schemaCheck = new NpgsqlCommand(
                """
                SELECT to_regclass('public.users') IS NOT NULL,
                       to_regclass('public.settings') IS NOT NULL,
                       to_regclass('public.server_sessions') IS NOT NULL,
                       to_regclass('public."__EFMigrationsHistory"') IS NOT NULL
                """, connection))
            {
                await using NpgsqlDataReader reader = await schemaCheck.ExecuteReaderAsync(ct).ConfigureAwait(false);
                await reader.ReadAsync(ct).ConfigureAwait(false);
                bool hasUsers = reader.GetBoolean(0);
                bool hasSettings = reader.GetBoolean(1);
                bool hasSessions = reader.GetBoolean(2);
                bool hasMigrations = reader.GetBoolean(3);
                if (!hasUsers || !hasSettings || !hasSessions || !hasMigrations)
                {
                    return new DirectorArchiveSealVerificationResult(
                        IsReady: true,
                        IntegrityVerified: false,
                        ManifestRef: null,
                        FailureReasonCode: DirectorArchiveReasonCodes.IntegrityCheckFailed);
                }
            }

            await using (var migCmd = new NpgsqlCommand(
                """
                SELECT COALESCE((SELECT "MigrationId" FROM public."__EFMigrationsHistory" ORDER BY "MigrationId" DESC LIMIT 1), '')
                """, connection))
            {
                migrationId = Convert.ToString(await migCmd.ExecuteScalarAsync(ct).ConfigureAwait(false), CultureInfo.InvariantCulture) ?? string.Empty;
            }

            await using (var usersCmd = new NpgsqlCommand("SELECT count(*) FROM public.users", connection))
            {
                userCount = Convert.ToInt64(await usersCmd.ExecuteScalarAsync(ct).ConfigureAwait(false), CultureInfo.InvariantCulture);
            }

            await using (var sessCmd = new NpgsqlCommand(
                "SELECT count(*) FROM public.server_sessions WHERE tenant_id IS NULL OR tenant_id = @tenant_id",
                connection))
            {
                sessCmd.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = archive.TenantId });
                activeSessionCount = Convert.ToInt64(await sessCmd.ExecuteScalarAsync(ct).ConfigureAwait(false), CultureInfo.InvariantCulture);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (NpgsqlException)
        {
            // Transient database connectivity failure: keep in Archiving so the next run resumes.
            return new DirectorArchiveSealVerificationResult(
                IsReady: false,
                IntegrityVerified: false,
                ManifestRef: null,
                FailureReasonCode: "SchoolSourceUnavailable");
        }

        if (activeSessionCount > 0)
        {
            return new DirectorArchiveSealVerificationResult(
                IsReady: true,
                IntegrityVerified: false,
                ManifestRef: null,
                FailureReasonCode: DirectorArchiveReasonCodes.IntegrityCheckFailed);
        }

        if (!TryComputeStorageDigest(archive.TenantId, out string filesDigest, out int fileCount))
        {
            return new DirectorArchiveSealVerificationResult(
                IsReady: true,
                IntegrityVerified: false,
                ManifestRef: null,
                FailureReasonCode: DirectorArchiveReasonCodes.IntegrityCheckFailed);
        }

        string material = string.Create(
            CultureInfo.InvariantCulture,
            $"seal-v1|{archive.Id:D}|{archive.TenantId:D}|{archive.Generation}|{archive.CutoffUtc.ToUniversalTime():O}|{migrationId}|{userCount}|{fileCount}|{filesDigest}");
        string hashHex = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(material)));
        string manifestRef = string.Create(
            CultureInfo.InvariantCulture,
            $"seal-v1:{archive.TenantId:N}:g{archive.Generation}:{hashHex}");

        return new DirectorArchiveSealVerificationResult(
            IsReady: true,
            IntegrityVerified: true,
            ManifestRef: manifestRef,
            FailureReasonCode: null);
    }

    private bool TryComputeStorageDigest(Guid tenantId, out string digestHex, out int fileCount)
    {
        digestHex = "no-storage";
        fileCount = 0;
        if (_storageRoot is null)
        {
            return true;
        }

        string tenantDir = Path.Combine(_storageRoot, tenantId.ToString("N"));
        if (!Directory.Exists(tenantDir))
        {
            digestHex = "empty-storage";
            return true;
        }

        try
        {
            var records = new List<string>();
            var pendingDirs = new Stack<string>();
            pendingDirs.Push(tenantDir);

            while (pendingDirs.Count > 0)
            {
                string currentDir = pendingDirs.Pop();
                var dirInfo = new DirectoryInfo(currentDir);
                if (dirInfo.Attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    return false;
                }

                foreach (DirectoryInfo subDir in dirInfo.EnumerateDirectories())
                {
                    if (TransientDirectoryNames.Contains(subDir.Name))
                    {
                        continue;
                    }

                    if (subDir.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    {
                        return false;
                    }

                    pendingDirs.Push(subDir.FullName);
                }

                foreach (FileInfo file in dirInfo.EnumerateFiles())
                {
                    if (file.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    {
                        return false;
                    }

                    string relative = Path.GetRelativePath(tenantDir, file.FullName).Replace('\\', '/');
                    using FileStream stream = file.OpenRead();
                    string fileSha = Convert.ToHexStringLower(SHA256.HashData(stream));
                    records.Add(string.Create(CultureInfo.InvariantCulture, $"{relative}|{file.Length}|{fileSha}"));
                }
            }

            records.Sort(StringComparer.Ordinal);
            fileCount = records.Count;
            digestHex = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', records))));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
