using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;

namespace Pencil2.Migrator.Schools.Setup;

/// <summary>
/// Step-7 backup evidence check (spec §3.2 row 7: readiness includes the
/// backups). Activation must never complete without an actual backup result
/// for the very tenant and destination being provisioned, so this verifier
/// accepts only evidence produced by the real backup tooling
/// (<c>deploy/postgresql/scripts/backup.sh</c>):
/// <list type="bullet">
/// <item>a directory holding <c>pencil2_&lt;database&gt;_&lt;UTC&gt;.dump.age</c>
/// archives with their <c>.meta.json</c> sidecars
/// (<c>pencil2.backup-target.v1</c>) and files manifests, or</item>
/// <item>one such <c>.meta.json</c> sidecar file directly.</item>
/// </list>
/// A directory/sidecar candidate counts only when its tenant id, database,
/// kind, schema version (the compiled migration head), snapshot time, size
/// and SHA-256 all match, the archive file sitting next to the sidecar
/// really hashes to the recorded digest, and the permanent-files manifest
/// hashes to its recorded digest. Isolated synthetic labs satisfy this with
/// an explicit fixture that follows the same on-disk contract; there is no
/// silent pass when the path is absent, relative, or points at unrelated
/// evidence. Details are static and value-free: no path, hash, tenant id or
/// file content from the evidence ever reaches the readiness report.
/// </summary>
public static class SchoolBackupEvidence
{
    /// <summary>Schema of the per-target sidecar written by <c>backup.sh</c>.</summary>
    public const string TargetSchema = "pencil2.backup-target.v1";

    /// <summary>Schema of the per-run monitoring evidence written by <c>backup.sh</c>.</summary>
    public const string TargetsSchema = "pencil2.backup-targets.v1";

    private const string MetaSuffix = ".meta.json";
    private const string ArchiveSuffix = ".dump.age";
    private static readonly TimeSpan FutureSkew = TimeSpan.FromMinutes(5);

    private enum CandidateOutcome
    {
        /// <summary>The evidence does not describe this tenant/destination at all.</summary>
        NoMatch,

        /// <summary>The evidence describes this tenant/destination but fails integrity.</summary>
        MatchedButInvalid,

        /// <summary>Fully matching, integrity-verified evidence.</summary>
        Pass,
    }

    /// <summary>Outcome of the backup evidence check (static detail only).</summary>
    /// <param name="Passed">True only for fully matching, verified evidence.</param>
    /// <param name="Detail">Static, value-free explanation.</param>
    public sealed record Result(bool Passed, string Detail);

    private static Result Fail(string detail) => new(Passed: false, detail);

    /// <summary>
    /// Verifies that <paramref name="evidencePath"/> holds a successful backup
    /// of <paramref name="expectedDatabaseName"/> belonging to
    /// <paramref name="tenantId"/> at <paramref name="expectedSchemaVersion"/>.
    /// </summary>
    public static async Task<Result> VerifyAsync(
        string? evidencePath,
        Guid tenantId,
        string expectedDatabaseName,
        string expectedSchemaVersion,
        DateTimeOffset nowUtc,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(evidencePath))
        {
            return Fail(
                "No backup evidence path is configured; run a backup of this tenant and point the "
                + "operator backup-evidence setting at its evidence before activation (step 7 cannot pass without it).");
        }

        if (!Path.IsPathFullyQualified(evidencePath.Trim()))
        {
            return Fail("The backup evidence path must be a fully qualified directory or file path.");
        }

        string path = evidencePath.Trim();
        try
        {
            if (Directory.Exists(path))
            {
                return await VerifyDirectoryAsync(path, tenantId, expectedDatabaseName, expectedSchemaVersion, nowUtc, ct)
                    .ConfigureAwait(false);
            }

            if (File.Exists(path))
            {
                return await VerifyFileAsync(path, tenantId, expectedDatabaseName, expectedSchemaVersion, nowUtc, ct)
                    .ConfigureAwait(false);
            }

            return Fail(
                "The configured backup evidence path does not exist; step 7 cannot pass until a trial "
                + "backup for this tenant succeeds.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
            or InvalidDataException or ArgumentException or NotSupportedException)
        {
            return Fail(string.Create(
                CultureInfo.InvariantCulture,
                $"Backup evidence could not be read ({ex.GetType().Name}); step 7 cannot pass until a trial backup for this tenant succeeds."));
        }
    }

    private static async Task<Result> VerifyDirectoryAsync(
        string directory,
        Guid tenantId,
        string expectedDatabaseName,
        string expectedSchemaVersion,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        CandidateOutcome best = CandidateOutcome.NoMatch;
        foreach (string metaPath in Directory
            .EnumerateFiles(directory, "*" + ArchiveSuffix + MetaSuffix, SearchOption.TopDirectoryOnly)
            .Order(StringComparer.Ordinal))
        {
            CandidateOutcome outcome = await VerifyMetaFileAsync(
                metaPath, tenantId, expectedDatabaseName, expectedSchemaVersion, nowUtc, ct).ConfigureAwait(false);
            if (outcome == CandidateOutcome.Pass)
            {
                return new Result(
                    Passed: true,
                    Detail: "A backup archive matching this tenant, database and schema head exists and its checksum and files manifest verified.");
            }

            if (outcome == CandidateOutcome.MatchedButInvalid)
            {
                best = outcome;
            }
        }

        return Fail(best == CandidateOutcome.MatchedButInvalid
            ? "Backup evidence for this tenant and database exists but failed integrity verification "
                + "(schema head, archive checksum, size, files manifest or snapshot time); step 7 cannot pass "
                + "until a fresh successful trial backup replaces it."
            : "No backup archive matching this tenant, database and schema head exists under the configured "
                + "backup evidence path; step 7 requires a successful trial backup of this tenant first.");
    }

    private static async Task<Result> VerifyFileAsync(
        string path,
        Guid tenantId,
        string expectedDatabaseName,
        string expectedSchemaVersion,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        if (path.EndsWith(MetaSuffix, StringComparison.OrdinalIgnoreCase))
        {
            CandidateOutcome outcome = await VerifyMetaFileAsync(
                path, tenantId, expectedDatabaseName, expectedSchemaVersion, nowUtc, ct).ConfigureAwait(false);
            return outcome == CandidateOutcome.Pass
                ? new Result(
                    Passed: true,
                    Detail: "The backup sidecar matches this tenant, database and schema head and its archive checksum and files manifest verified.")
                : Fail(
                    "The configured backup sidecar does not fully verify against this tenant, database and "
                    + "schema head; step 7 cannot pass until a fresh successful trial backup succeeds.");
        }

        // The monitoring summary omits the database name and cannot prove
        // that the archive and file manifest are still present and intact.
        return Fail("Activation requires the archive directory or its .dump.age.meta.json sidecar.");
    }

    private static async Task<CandidateOutcome> VerifyMetaFileAsync(
        string metaPath,
        Guid tenantId,
        string expectedDatabaseName,
        string expectedSchemaVersion,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        JsonDocument parsed;
        try
        {
            parsed = await ReadJsonAsync(metaPath, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            return CandidateOutcome.MatchedButInvalid;
        }

        using JsonDocument document = parsed;
        JsonElement root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object
            || !IsSchema(root, TargetSchema)
            || !TryGetGuid(root, "tenantId", out Guid evidenceTenant)
            || evidenceTenant != tenantId
            || !TryGetString(root, "database", out string? database)
            || !string.Equals(database, expectedDatabaseName.Trim(), StringComparison.Ordinal))
        {
            return CandidateOutcome.NoMatch;
        }

        // From here on the sidecar claims to describe this exact destination:
        // every integrity property must hold, otherwise activation stays blocked.
        if (!TryGetString(root, "kind", out string? kind) || kind != "school"
            || !TryGetString(root, "schemaVersion", out string? schemaVersion)
            || !string.Equals(schemaVersion, expectedSchemaVersion, StringComparison.Ordinal)
            || !TryGetString(root, "snapshotAtUtc", out string? snapshotText)
            || !IsSnapshotUsable(snapshotText, nowUtc)
            || !TryGetSha256(root, "sha256", out string? sha256)
            || !TryGetPositiveInt64(root, "sizeBytes", out long sizeBytes))
        {
            return CandidateOutcome.MatchedButInvalid;
        }

        string archivePath = metaPath[..^MetaSuffix.Length];
        if (!archivePath.EndsWith(ArchiveSuffix, StringComparison.OrdinalIgnoreCase)
            || !File.Exists(archivePath)
            || new FileInfo(archivePath).Length != sizeBytes)
        {
            return CandidateOutcome.MatchedButInvalid;
        }

        string actualSha = await HashFileAsync(archivePath, ct).ConfigureAwait(false);
        if (!string.Equals(actualSha, sha256, StringComparison.OrdinalIgnoreCase))
        {
            return CandidateOutcome.MatchedButInvalid;
        }

        if (!TryGetString(root, "filesManifest", out string? filesManifest)
            || string.IsNullOrWhiteSpace(filesManifest)
            || !string.Equals(filesManifest, Path.GetFileName(archivePath) + ".files.json", StringComparison.Ordinal)
            || !TryGetSha256(root, "filesManifestSha256", out string? filesSha256))
        {
            return CandidateOutcome.MatchedButInvalid;
        }

        string filesPath = Path.Combine(Path.GetDirectoryName(metaPath) ?? ".", filesManifest);
        if (!File.Exists(filesPath))
        {
            return CandidateOutcome.MatchedButInvalid;
        }

        string actualFilesSha = await HashFileAsync(filesPath, ct).ConfigureAwait(false);
        return string.Equals(actualFilesSha, filesSha256, StringComparison.OrdinalIgnoreCase)
            ? CandidateOutcome.Pass
            : CandidateOutcome.MatchedButInvalid;
    }

    private static bool IsSnapshotUsable(string? snapshotText, DateTimeOffset nowUtc)
    {
        return snapshotText is not null
            && DateTimeOffset.TryParse(
                snapshotText,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out DateTimeOffset snapshot)
            && snapshot <= nowUtc + FutureSkew;
    }

    private static bool IsSchema(JsonElement root, string expected) =>
        root.TryGetProperty("schema", out JsonElement schema)
        && schema.ValueKind == JsonValueKind.String
        && string.Equals(schema.GetString(), expected, StringComparison.Ordinal);

    private static bool TryGetString(JsonElement root, string name, out string? value)
    {
        value = null;
        if (!root.TryGetProperty(name, out JsonElement property) || property.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        value = property.GetString();
        return value is not null;
    }

    private static bool TryGetGuid(JsonElement root, string name, out Guid value)
    {
        value = default;
        return TryGetString(root, name, out string? text)
            && Guid.TryParse(text, out value);
    }

    private static bool TryGetSha256(JsonElement root, string name, out string? value)
    {
        value = null;
        if (!TryGetString(root, name, out string? text) || text is null || text.Length != 64)
        {
            return false;
        }

        foreach (char ch in text)
        {
            if (!Uri.IsHexDigit(ch))
            {
                return false;
            }
        }

        value = text;
        return true;
    }

    private static bool TryGetPositiveInt64(JsonElement root, string name, out long value)
    {
        value = 0;
        return root.TryGetProperty(name, out JsonElement property)
            && property.ValueKind == JsonValueKind.Number
            && property.TryGetInt64(out value)
            && value > 0;
    }

    private static async Task<JsonDocument> ReadJsonAsync(string path, CancellationToken ct)
    {
        var info = new FileInfo(path);
        if (info.Length > 16L * 1024 * 1024)
        {
            throw new InvalidDataException("Backup evidence JSON is unexpectedly large.");
        }

        string text = await File.ReadAllTextAsync(path, ct).ConfigureAwait(false);
        return JsonDocument.Parse(text);
    }

    private static async Task<string> HashFileAsync(string path, CancellationToken ct)
    {
        await using FileStream stream = new(
            path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 81920, useAsync: true);
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            hash.AppendData(buffer, 0, read);
        }

        return Convert.ToHexString(hash.GetCurrentHash()).ToLowerInvariant();
    }
}
