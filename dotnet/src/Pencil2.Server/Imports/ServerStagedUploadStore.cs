using System.Buffers;
using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Options;
using Pencil2.Contracts;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Monitoring;
using Pencil2.Server.Persistence;

namespace Pencil2.Server.ImportCenter;

/// <summary>Configuration options for server-side bounded staged import uploads.</summary>
public sealed class StagedUploadOptions
{
    public const string SectionName = "StagedUploads";

    public string RootDirectory { get; set; } = Path.Combine(Path.GetTempPath(), "pencil2-staged-uploads");

    public long MaxFileSizeBytes { get; set; } = 50L * 1024L * 1024L;

    public long MaxTotalBytes { get; set; } = 512L * 1024L * 1024L;

    public int DefaultTtlMinutes { get; set; } = 60;

    /// <summary>
    /// Maximum number of due staged-upload rows examined per purge batch (keyset-paginated, stable order).
    /// </summary>
    public int PurgeBatchSize { get; set; } = 100;
}

/// <summary>
/// Exception thrown when a staged upload cannot be claimed or consumed due to missing record/file,
/// expiration, prior consumption, binding mismatch, or integrity check failure.
/// </summary>
public sealed class StagedUploadAccessException : Exception
{
    public const string NotFoundErrorCode = "STAGED_UPLOAD_NOT_FOUND";
    public const string ForbiddenErrorCode = "STAGED_UPLOAD_FORBIDDEN";
    public const string ExpiredErrorCode = "STAGED_UPLOAD_EXPIRED";
    public const string ConsumedErrorCode = "STAGED_UPLOAD_CONSUMED";
    public const string IntegrityMismatchErrorCode = "STAGED_UPLOAD_INTEGRITY_MISMATCH";

    public StagedUploadAccessException()
        : base("Access to the staged upload was denied.")
    {
    }

    public StagedUploadAccessException(string message)
        : base(message)
    {
    }

    public StagedUploadAccessException(string message, Exception? innerException)
        : base(message, innerException)
    {
    }

    public StagedUploadAccessException(int statusCode, string errorCode, string message)
        : base(message)
    {
        StatusCode = statusCode;
        if (!string.IsNullOrWhiteSpace(errorCode))
        {
            ErrorCode = errorCode;
        }
    }

    public int StatusCode { get; } = StatusCodes.Status403Forbidden;

    public string ErrorCode { get; } = ForbiddenErrorCode;
}

/// <summary>
/// Exception thrown when a staged upload exceeds the per-file size limit or total staged storage quota.
/// </summary>
public sealed class StagedUploadTooLargeException : Exception
{
    public const string FileTooLargeErrorCode = "STAGED_UPLOAD_TOO_LARGE";
    public const string QuotaExceededErrorCode = "STAGED_UPLOAD_QUOTA_EXCEEDED";

    public StagedUploadTooLargeException()
        : base("The staged upload exceeds the allowed size limit.")
    {
    }

    public StagedUploadTooLargeException(string message)
        : base(message)
    {
    }

    public StagedUploadTooLargeException(string message, Exception? innerException)
        : base(message, innerException)
    {
    }

    public StagedUploadTooLargeException(string errorCode, string message)
        : base(message)
    {
        if (!string.IsNullOrWhiteSpace(errorCode))
        {
            ErrorCode = errorCode;
        }
    }

    public string ErrorCode { get; } = FileTooLargeErrorCode;
}

/// <summary>
/// Verified staged upload claim holding the opened content stream and validated metadata.
/// </summary>
public sealed class StagedUploadClaim : IDisposable, IAsyncDisposable
{
    public required string UploadId { get; init; }

    public required string OriginalFileName { get; init; }

    public required string ContentSha256 { get; init; }

    public required long SizeBytes { get; init; }

    public required string CycleCode { get; init; }

    public required string SchoolYear { get; init; }

    public required string TargetKind { get; init; }

    public required DateTimeOffset ExpiresAtUtc { get; init; }

    public required Stream Content { get; init; }

    public void Dispose()
    {
        Content.Dispose();
    }

    public ValueTask DisposeAsync()
    {
        return Content.DisposeAsync();
    }
}

/// <summary>
/// Observable summary of one staged-upload purge run. Counts only: it never carries file paths,
/// original file names, upload identifiers, or file content.
/// </summary>
public sealed record StagedUploadPurgeResult(
    int ScannedCount,
    int PurgedCount,
    int AlreadyPurgedCount,
    int MissingFileCount,
    int DeletedFileCount,
    long BytesReclaimed,
    int FileDeleteFailureCount,
    int RowDeleteFailureCount,
    int InvalidExpiryCount,
    int NotYetDueCount,
    int InvalidPathCount,
    int BatchCount);

/// <summary>
/// Server-side staged upload storage bound to actor, opaque session, and destination context (ADR-0002 Addendum).
/// </summary>
public interface IServerStagedUploadStore
{
    Task<ImportStagedUploadResponse> StageAsync(
        Stream content,
        string originalFileName,
        long actorUserId,
        string sessionTokenHash,
        string cycleCode,
        string schoolYear,
        string targetKind,
        CancellationToken ct = default);

    Task<StagedUploadClaim> OpenVerifiedClaimAsync(
        string uploadId,
        long actorUserId,
        string sessionTokenHash,
        string cycleCode,
        string schoolYear,
        string targetKind,
        CancellationToken ct = default);

    Task ConsumeAndDeleteAsync(
        string uploadId,
        long actorUserId,
        string sessionTokenHash,
        CancellationToken ct = default);

    /// <summary>
    /// Purges expired staged-upload rows (and their files) in stable, bounded batches.
    /// The durable <c>server_staged_uploads</c> table is the work source: each run re-reads due rows,
    /// so rows whose file was deleted before an interruption are completed by a later run.
    /// File deletion precedes the conditional row deletion, therefore a crash between the two
    /// never orphans a file without a row; the next run treats the missing file as cleared.
    /// </summary>
    Task<int> PurgeExpiredAsync(CancellationToken ct = default);
}

/// <summary>
/// Bounded filesystem + <see cref="ServerOperationalDbContext"/> implementation of <see cref="IServerStagedUploadStore"/>.
/// </summary>
public sealed class FileSystemStagedUploadStore(
    IDbContextFactory<ServerOperationalDbContext> dbFactory,
    TimeProvider clock,
    IOptions<StagedUploadOptions> options,
    BackgroundJobMetrics? jobMetrics = null,
    Tenancy.Resources.TenantStorageQuotaGuard? sharedQuota = null) : IServerStagedUploadStore
{
    private const int StreamBufferSize = 81920;
    private const int MaxTransactionRetries = 5;
    private const int MaxPurgeDbAttempts = 3;
    private const int MaxPurgeFileDeleteAttempts = 3;

    private readonly IDbContextFactory<ServerOperationalDbContext> _dbFactory =
        dbFactory ?? throw new ArgumentNullException(nameof(dbFactory));

    private readonly TimeProvider _clock = clock ?? throw new ArgumentNullException(nameof(clock));

    private readonly IOptions<StagedUploadOptions> _options =
        options ?? throw new ArgumentNullException(nameof(options));

    public async Task<ImportStagedUploadResponse> StageAsync(
        Stream content,
        string originalFileName,
        long actorUserId,
        string sessionTokenHash,
        string cycleCode,
        string schoolYear,
        string targetKind,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentException.ThrowIfNullOrWhiteSpace(originalFileName);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(actorUserId);
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionTokenHash);
        ArgumentException.ThrowIfNullOrWhiteSpace(cycleCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetKind);

        StagedUploadOptions currentOptions = ValidateOptions(_options.Value);
        string rootFullPath = EnsureRootDirectory(currentOptions.RootDirectory);

        string normalizedTokenHash = sessionTokenHash.Trim();
        string normalizedCycle = cycleCode.Trim();
        string normalizedSchoolYear = schoolYear.Trim();
        string normalizedTargetKind = targetKind.Trim();
        string sanitizedFileName = SanitizeDisplayFileName(originalFileName);

        // Fail fast before buffering/streaming if active staged uploads already exhaust MaxTotalBytes.
        DateTimeOffset preCheckNow = _clock.GetUtcNow();
        long existingActiveBytes = await GetActiveTotalBytesAsync(preCheckNow, ct).ConfigureAwait(false);
        if (existingActiveBytes >= currentOptions.MaxTotalBytes)
        {
            throw new StagedUploadTooLargeException(
                StagedUploadTooLargeException.QuotaExceededErrorCode,
                $"Staged upload total storage quota of {currentOptions.MaxTotalBytes} bytes has been reached.");
        }

        using var reservation = sharedQuota?.BeginUpload();
        string uploadId = Guid.NewGuid().ToString("N");
        string relativePath = $"{Guid.NewGuid():N}.stage";
        string diskFullPath = ResolveSafePath(rootFullPath, relativePath);

        long sizeBytes = 0;
        string sha256Hex;

        FileStreamOptions streamOptions = new()
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
            BufferSize = StreamBufferSize,
            Options = FileOptions.Asynchronous | FileOptions.SequentialScan,
        };
        if (!OperatingSystem.IsWindows())
        {
            streamOptions.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        try
        {
            using IncrementalHash sha256 = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            byte[] buffer = ArrayPool<byte>.Shared.Rent(StreamBufferSize);
            try
            {
                await using FileStream fileStream = new(diskFullPath, streamOptions);

                while (true)
                {
                    int bytesRead = await content.ReadAsync(buffer.AsMemory(0, StreamBufferSize), ct).ConfigureAwait(false);
                    if (bytesRead == 0)
                    {
                        break;
                    }

                    sizeBytes += bytesRead;
                    if (sizeBytes > currentOptions.MaxFileSizeBytes)
                    {
                        throw new StagedUploadTooLargeException(
                            StagedUploadTooLargeException.FileTooLargeErrorCode,
                            $"Upload exceeds the maximum allowed file size of {currentOptions.MaxFileSizeBytes} bytes.");
                    }

                    reservation?.Charge(bytesRead);
                    sha256.AppendData(buffer.AsSpan(0, bytesRead));
                    await fileStream.WriteAsync(buffer.AsMemory(0, bytesRead), ct).ConfigureAwait(false);
                }

                await fileStream.FlushAsync(ct).ConfigureAwait(false);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }

            sha256Hex = Convert.ToHexStringLower(sha256.GetHashAndReset());

            DateTimeOffset expiresAtUtc = await ExecuteWithRetryAsync(
                async (db, token) =>
                {
                    DateTimeOffset now = _clock.GetUtcNow();
                    long activeBytes = await ComputeActiveTotalBytesAsync(db, now, token).ConfigureAwait(false);
                    if (activeBytes + sizeBytes > currentOptions.MaxTotalBytes)
                    {
                        throw new StagedUploadTooLargeException(
                            StagedUploadTooLargeException.QuotaExceededErrorCode,
                            $"Staged upload would exceed the total storage quota of {currentOptions.MaxTotalBytes} bytes.");
                    }

                    DateTimeOffset expiresAt = now.AddMinutes(currentOptions.DefaultTtlMinutes);
                    ServerStagedUploadRow row = new()
                    {
                        UploadId = uploadId,
                        ActorUserId = actorUserId,
                        SessionTokenHash = normalizedTokenHash,
                        CycleCode = normalizedCycle,
                        SchoolYear = normalizedSchoolYear,
                        TargetKind = normalizedTargetKind,
                        OriginalFileName = sanitizedFileName,
                        ContentSha256 = sha256Hex,
                        SizeBytes = sizeBytes,
                        StorageRelativePath = relativePath,
                        CreatedAtUtc = FormatUtc(now),
                        ExpiresAtUtc = FormatUtc(expiresAt),
                        Consumed = false,
                    };

                    db.StagedUploads.Add(row);
                    await db.SaveChangesAsync(token).ConfigureAwait(false);
                    return expiresAt;
                },
                ct).ConfigureAwait(false);

            return new ImportStagedUploadResponse(
                uploadId,
                sanitizedFileName,
                sha256Hex,
                sizeBytes,
                normalizedCycle,
                normalizedSchoolYear,
                normalizedTargetKind,
                expiresAtUtc);
        }
        catch
        {
            TryDeleteFile(diskFullPath);
            throw;
        }
    }

    public async Task<StagedUploadClaim> OpenVerifiedClaimAsync(
        string uploadId,
        long actorUserId,
        string sessionTokenHash,
        string cycleCode,
        string schoolYear,
        string targetKind,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(uploadId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(actorUserId);
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionTokenHash);
        ArgumentException.ThrowIfNullOrWhiteSpace(cycleCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetKind);

        StagedUploadOptions currentOptions = ValidateOptions(_options.Value);
        string rootFullPath = GetNormalizedRootPath(currentOptions.RootDirectory);

        string normalizedUploadId = uploadId.Trim();
        string normalizedTokenHash = sessionTokenHash.Trim();
        string normalizedCycle = cycleCode.Trim();
        string normalizedSchoolYear = schoolYear.Trim();
        string normalizedTargetKind = targetKind.Trim();

        await using ServerOperationalDbContext db = await _dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        ServerStagedUploadRow? row = await db.StagedUploads
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.UploadId == normalizedUploadId, ct)
            .ConfigureAwait(false);

        if (row is null)
        {
            throw new StagedUploadAccessException(
                StatusCodes.Status404NotFound,
                StagedUploadAccessException.NotFoundErrorCode,
                $"Staged upload '{normalizedUploadId}' was not found.");
        }

        if (row.Consumed)
        {
            throw new StagedUploadAccessException(
                StatusCodes.Status404NotFound,
                StagedUploadAccessException.ConsumedErrorCode,
                $"Staged upload '{normalizedUploadId}' has already been consumed.");
        }

        DateTimeOffset now = _clock.GetUtcNow();
        DateTimeOffset expiresAtUtc = ParseUtc(row.ExpiresAtUtc);
        if (expiresAtUtc <= now)
        {
            throw new StagedUploadAccessException(
                StatusCodes.Status404NotFound,
                StagedUploadAccessException.ExpiredErrorCode,
                $"Staged upload '{normalizedUploadId}' has expired.");
        }

        bool actorMatches = row.ActorUserId == actorUserId;
        bool sessionMatches = FixedTimeEqualsUtf8(row.SessionTokenHash, normalizedTokenHash);
        bool cycleMatches = string.Equals(row.CycleCode, normalizedCycle, StringComparison.Ordinal);
        bool yearMatches = string.Equals(row.SchoolYear, normalizedSchoolYear, StringComparison.Ordinal);
        bool targetMatches = string.Equals(row.TargetKind, normalizedTargetKind, StringComparison.Ordinal);

        if (!actorMatches || !sessionMatches || !cycleMatches || !yearMatches || !targetMatches)
        {
            throw new StagedUploadAccessException(
                StatusCodes.Status403Forbidden,
                StagedUploadAccessException.ForbiddenErrorCode,
                $"Staged upload '{normalizedUploadId}' is not bound to the current actor, session, or destination context.");
        }

        string diskFullPath;
        try
        {
            diskFullPath = ResolveSafePath(rootFullPath, row.StorageRelativePath);
        }
        catch (InvalidOperationException ex)
        {
            throw new StagedUploadAccessException(
                StatusCodes.Status403Forbidden,
                StagedUploadAccessException.IntegrityMismatchErrorCode,
                $"Staged upload '{normalizedUploadId}' has an invalid storage path ({ex.Message}).");
        }

        if (!File.Exists(diskFullPath))
        {
            throw new StagedUploadAccessException(
                StatusCodes.Status404NotFound,
                StagedUploadAccessException.NotFoundErrorCode,
                $"Staged upload '{normalizedUploadId}' file payload is missing from storage.");
        }

        FileStream fileStream = new(
            diskFullPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            StreamBufferSize,
            FileOptions.Asynchronous | FileOptions.SequentialScan);

        try
        {
            if (fileStream.Length != row.SizeBytes)
            {
                throw new StagedUploadAccessException(
                    StatusCodes.Status403Forbidden,
                    StagedUploadAccessException.IntegrityMismatchErrorCode,
                    $"Staged upload '{normalizedUploadId}' size does not match recorded metadata.");
            }

            byte[] hashBytes = await SHA256.HashDataAsync(fileStream, ct).ConfigureAwait(false);
            string actualSha256 = Convert.ToHexStringLower(hashBytes);
            string expectedSha256 = row.ContentSha256.ToLowerInvariant();

            if (!FixedTimeEqualsUtf8(actualSha256, expectedSha256))
            {
                throw new StagedUploadAccessException(
                    StatusCodes.Status403Forbidden,
                    StagedUploadAccessException.IntegrityMismatchErrorCode,
                    $"Staged upload '{normalizedUploadId}' SHA-256 digest failed verification.");
            }

            fileStream.Position = 0;

            return new StagedUploadClaim
            {
                UploadId = row.UploadId,
                OriginalFileName = row.OriginalFileName,
                ContentSha256 = row.ContentSha256,
                SizeBytes = row.SizeBytes,
                CycleCode = row.CycleCode,
                SchoolYear = row.SchoolYear,
                TargetKind = row.TargetKind,
                ExpiresAtUtc = expiresAtUtc,
                Content = fileStream,
            };
        }
        catch
        {
            await fileStream.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public async Task ConsumeAndDeleteAsync(
        string uploadId,
        long actorUserId,
        string sessionTokenHash,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(uploadId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(actorUserId);
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionTokenHash);

        StagedUploadOptions currentOptions = ValidateOptions(_options.Value);
        string rootFullPath = GetNormalizedRootPath(currentOptions.RootDirectory);

        string normalizedUploadId = uploadId.Trim();
        string normalizedTokenHash = sessionTokenHash.Trim();

        string storageRelativePath = await ExecuteWithRetryAsync(
            async (db, token) =>
            {
                ServerStagedUploadRow? row = await db.StagedUploads
                    .FirstOrDefaultAsync(u => u.UploadId == normalizedUploadId, token)
                    .ConfigureAwait(false);

                if (row is null)
                {
                    throw new StagedUploadAccessException(
                        StatusCodes.Status404NotFound,
                        StagedUploadAccessException.NotFoundErrorCode,
                        $"Staged upload '{normalizedUploadId}' was not found.");
                }

                if (row.ActorUserId != actorUserId || !FixedTimeEqualsUtf8(row.SessionTokenHash, normalizedTokenHash))
                {
                    throw new StagedUploadAccessException(
                        StatusCodes.Status403Forbidden,
                        StagedUploadAccessException.ForbiddenErrorCode,
                        $"Staged upload '{normalizedUploadId}' cannot be consumed by the current actor or session.");
                }

                if (!row.Consumed)
                {
                    row.Consumed = true;
                    await db.SaveChangesAsync(token).ConfigureAwait(false);
                }

                return row.StorageRelativePath;
            },
            ct).ConfigureAwait(false);

        if (!string.IsNullOrWhiteSpace(storageRelativePath))
        {
            string diskFullPath = ResolveSafePath(rootFullPath, storageRelativePath);
            TryDeleteFile(diskFullPath);
        }
    }

    private sealed record PurgeCandidate(
        string UploadId,
        string ExpiresAtUtc,
        string StorageRelativePath,
        long SizeBytes);

    public async Task<int> PurgeExpiredAsync(CancellationToken ct = default)
    {
        StagedUploadPurgeResult result = await PurgeWithSummaryAsync(ct).ConfigureAwait(false);
        jobMetrics?.RecordPurgeResult(result);
        // Counts only: never log paths, original file names, upload identifiers, or content.
        Serilog.Log.Information(
            "Staged upload purge completed. Scanned={Scanned} Purged={Purged} AlreadyPurged={AlreadyPurged} " +
            "MissingFiles={MissingFiles} DeletedFiles={DeletedFiles} BytesReclaimed={BytesReclaimed} " +
            "FileDeleteFailures={FileDeleteFailures} RowDeleteFailures={RowDeleteFailures} " +
            "InvalidExpiry={InvalidExpiry} NotYetDue={NotYetDue} InvalidPaths={InvalidPaths} Batches={Batches}",
            result.ScannedCount,
            result.PurgedCount,
            result.AlreadyPurgedCount,
            result.MissingFileCount,
            result.DeletedFileCount,
            result.BytesReclaimed,
            result.FileDeleteFailureCount,
            result.RowDeleteFailureCount,
            result.InvalidExpiryCount,
            result.NotYetDueCount,
            result.InvalidPathCount,
            result.BatchCount);
        return result.PurgedCount;
    }

    public async Task<StagedUploadPurgeResult> PurgeWithSummaryAsync(CancellationToken ct = default)
    {
        StagedUploadOptions currentOptions = ValidateOptions(_options.Value);
        string rootFullPath = GetNormalizedRootPath(currentOptions.RootDirectory);

        // One cutoff for the whole run keeps batch membership stable while the run progresses.
        // ExpiresAtUtc is TEXT holding the canonical UTC round-trip ("O") format written by
        // FormatUtc (always "+00:00"), so lexicographic TEXT comparison in the database matches
        // chronological order under the PostgreSQL C collation / SQLite BINARY collation.
        // Each candidate is still re-parsed below before anything is deleted.
        DateTimeOffset now = _clock.GetUtcNow();
        string cutoff = FormatUtc(now);

        int scannedCount = 0;
        int purgedCount = 0;
        int alreadyPurgedCount = 0;
        int missingFileCount = 0;
        int deletedFileCount = 0;
        long bytesReclaimed = 0;
        int fileDeleteFailureCount = 0;
        int rowDeleteFailureCount = 0;
        int invalidExpiryCount = 0;
        int notYetDueCount = 0;
        int invalidPathCount = 0;
        int batchCount = 0;

        string? cursorExpiresAtUtc = null;
        string? cursorUploadId = null;

        while (true)
        {
            ct.ThrowIfCancellationRequested();

            List<PurgeCandidate> batch = await FetchDueBatchAsync(
                cutoff, cursorExpiresAtUtc, cursorUploadId, currentOptions.PurgeBatchSize, ct).ConfigureAwait(false);
            if (batch.Count == 0)
            {
                break;
            }

            batchCount++;

            // Advance the keyset cursor past this batch before processing it, so a failed or
            // skipped candidate never blocks the rest of the run and is retried by a later run.
            cursorExpiresAtUtc = batch[^1].ExpiresAtUtc;
            cursorUploadId = batch[^1].UploadId;

            foreach (PurgeCandidate candidate in batch)
            {
                ct.ThrowIfCancellationRequested();
                scannedCount++;

                bool clearingFile = true;
                try
                {
                    if (!DateTimeOffset.TryParseExact(
                            candidate.ExpiresAtUtc, "O",
                            CultureInfo.InvariantCulture,
                            DateTimeStyles.RoundtripKind,
                            out DateTimeOffset expiresAtUtc))
                    {
                        // Malformed expiry: never delete a file whose due state cannot be proved.
                        invalidExpiryCount++;
                        continue;
                    }

                    if (expiresAtUtc > now)
                    {
                        // Included by the TEXT filter (non-canonical offset format) but not due.
                        notYetDueCount++;
                        continue;
                    }

                    string? diskFullPath;
                    try
                    {
                        diskFullPath = ResolveSafePath(rootFullPath, candidate.StorageRelativePath);
                    }
                    catch (InvalidOperationException)
                    {
                        // An unsafe name has no payload the worker is allowed to touch.
                        diskFullPath = null;
                    }

                    bool fileExisted = false;
                    if (diskFullPath is not null)
                    {
                        bool cleared;
                        (cleared, fileExisted) = await DeleteStagedFileWithRetryAsync(diskFullPath, ct).ConfigureAwait(false);
                        if (!cleared)
                        {
                            fileDeleteFailureCount++;
                            continue;
                        }
                    }

                    // File first, then the row: if the process stops here, the row survives with a
                    // missing file and the next run completes the purge (missing file = cleared).
                    ct.ThrowIfCancellationRequested();
                    clearingFile = false;

                    int affected = await DeletePurgedRowWithRetryAsync(
                        candidate.UploadId, candidate.ExpiresAtUtc, ct).ConfigureAwait(false);
                    if (affected == 0)
                    {
                        alreadyPurgedCount++;
                        continue;
                    }

                    // Only the worker that removed the row accounts for its payload.
                    purgedCount++;
                    if (diskFullPath is null) { invalidPathCount++; }
                    else if (!fileExisted) { missingFileCount++; }
                    else
                    {
                        deletedFileCount++;
                        bytesReclaimed += candidate.SizeBytes;
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception)
                {
                    // One bad candidate must not abort the batch or the batches after it.
                    if (clearingFile)
                    {
                        fileDeleteFailureCount++;
                    }
                    else
                    {
                        rowDeleteFailureCount++;
                    }
                }
            }

            if (batch.Count < currentOptions.PurgeBatchSize)
            {
                break;
            }
        }

        return new StagedUploadPurgeResult(
            scannedCount,
            purgedCount,
            alreadyPurgedCount,
            missingFileCount,
            deletedFileCount,
            bytesReclaimed,
            fileDeleteFailureCount,
            rowDeleteFailureCount,
            invalidExpiryCount,
            notYetDueCount,
            invalidPathCount,
            batchCount);
    }

    private async Task<List<PurgeCandidate>> FetchDueBatchAsync(
        string cutoff,
        string? cursorExpiresAtUtc,
        string? cursorUploadId,
        int batchSize,
        CancellationToken ct)
    {
        return await ExecutePurgeDbAsync(async () =>
        {
            await using ServerOperationalDbContext db = await _dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

            // Relational TEXT comparison is expressed in parameterized SQL because neither the
            // SQLite nor the PostgreSQL EF provider translates ordinal string.Compare* calls in
            // LINQ. Column names follow ServerOperationalDbContext mapping; all values are bound
            // parameters. Comparison uses the column collation (PostgreSQL "C" / SQLite BINARY),
            // which matches chronological order for the canonical UTC "O" TEXT format.
            IQueryable<ServerStagedUploadRow> query;
            if (cursorExpiresAtUtc is null || cursorUploadId is null)
            {
                query = db.StagedUploads
                    .FromSqlInterpolated($"""
                        SELECT * FROM server_staged_uploads
                        WHERE expires_at_utc <= {cutoff}
                        """)
                    .AsNoTracking();
            }
            else
            {
                query = db.StagedUploads
                    .FromSqlInterpolated($"""
                        SELECT * FROM server_staged_uploads
                        WHERE expires_at_utc <= {cutoff}
                          AND (expires_at_utc > {cursorExpiresAtUtc}
                               OR (expires_at_utc = {cursorExpiresAtUtc} AND upload_id > {cursorUploadId}))
                        """)
                    .AsNoTracking();
            }

            return await query
                .OrderBy(u => u.ExpiresAtUtc)
                .ThenBy(u => u.UploadId)
                .Take(batchSize)
                .Select(u => new PurgeCandidate(u.UploadId, u.ExpiresAtUtc, u.StorageRelativePath, u.SizeBytes))
                .ToListAsync(ct)
                .ConfigureAwait(false);
        }, ct).ConfigureAwait(false);
    }

    private async Task<int> DeletePurgedRowWithRetryAsync(string uploadId, string expiresAtUtc, CancellationToken ct)
    {
        return await ExecutePurgeDbAsync(async () =>
        {
            await using ServerOperationalDbContext db = await _dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
            return await db.StagedUploads
                .Where(u => u.UploadId == uploadId && u.ExpiresAtUtc == expiresAtUtc)
                .ExecuteDeleteAsync(ct)
                .ConfigureAwait(false);
        }, ct).ConfigureAwait(false);
    }

    private static async Task<TResult> ExecutePurgeDbAsync<TResult>(
        Func<Task<TResult>> operation,
        CancellationToken ct)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                return await operation().ConfigureAwait(false);
            }
            catch (Exception ex) when (attempt < MaxPurgeDbAttempts && IsTransientPurgeDbFailure(ex))
            {
                await Task.Delay(TimeSpan.FromMilliseconds(50 * attempt), ct).ConfigureAwait(false);
            }
        }
    }

    private static bool IsTransientPurgeDbFailure(Exception ex)
    {
        if (ex is OperationCanceledException)
        {
            return false;
        }

        return IsRetryableConcurrencyFailure(ex) || DbFailureClassifier.IsTransientConnectionFailure(ex);
    }

    private static async Task<(bool Cleared, bool Existed)> DeleteStagedFileWithRetryAsync(
        string diskFullPath,
        CancellationToken ct)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                ct.ThrowIfCancellationRequested();
                // Exists also returns false for access errors. Only a missing file is a
                // successful restart; an unavailable storage directory must be retried.
                FileAttributes attributes = File.GetAttributes(diskFullPath);
                if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                {
                    // A directory where a staged file is expected is not deletable payload;
                    // keep the row so a later run can retry once the obstruction is gone.
                    return (false, true);
                }

                File.Delete(diskFullPath);
                return (true, true);
            }
            catch (FileNotFoundException)
            {
                return (true, false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt >= MaxPurgeFileDeleteAttempts)
                {
                    return (false, true);
                }

                await Task.Delay(TimeSpan.FromMilliseconds(50 * attempt), ct).ConfigureAwait(false);
            }
        }
    }

    private async Task<long> GetActiveTotalBytesAsync(DateTimeOffset now, CancellationToken ct)
    {
        await using ServerOperationalDbContext db = await _dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await ComputeActiveTotalBytesAsync(db, now, ct).ConfigureAwait(false);
    }

    private static async Task<long> ComputeActiveTotalBytesAsync(
        ServerOperationalDbContext db,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var activeRows = await db.StagedUploads
            .AsNoTracking()
            .Where(u => !u.Consumed)
            .Select(u => new { u.SizeBytes, u.ExpiresAtUtc })
            .ToListAsync(ct)
            .ConfigureAwait(false);

        long total = 0;
        foreach (var row in activeRows)
        {
            if (ParseUtc(row.ExpiresAtUtc) > now)
            {
                total += row.SizeBytes;
            }
        }

        return total;
    }

    private async Task<TResult> ExecuteWithRetryAsync<TResult>(
        Func<ServerOperationalDbContext, CancellationToken, Task<TResult>> operation,
        CancellationToken ct)
    {
        for (int attempt = 1; ; attempt++)
        {
            await using ServerOperationalDbContext db = await _dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
            IsolationLevel isolation = db.Database.IsNpgsql() ? IsolationLevel.Serializable : IsolationLevel.Unspecified;

            await using IDbContextTransaction tx = isolation == IsolationLevel.Unspecified
                ? await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false)
                : await db.Database.BeginTransactionAsync(isolation, ct).ConfigureAwait(false);

            try
            {
                TResult result = await operation(db, ct).ConfigureAwait(false);
                await tx.CommitAsync(ct).ConfigureAwait(false);
                return result;
            }
            catch (Exception ex) when (attempt < MaxTransactionRetries && IsRetryableConcurrencyFailure(ex))
            {
                try
                {
                    await tx.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception rollbackEx) when (rollbackEx is InvalidOperationException or Npgsql.NpgsqlException)
                {
                    // A failed Commit already completed the transaction; the
                    // rollback failure must not mask the retryable error.
                }

                await Task.Delay(TimeSpan.FromMilliseconds(attempt * 10), ct).ConfigureAwait(false);
            }
        }
    }

    private static bool IsRetryableConcurrencyFailure(Exception ex)
    {
        if (ex is StagedUploadTooLargeException or StagedUploadAccessException or OperationCanceledException)
        {
            return false;
        }

        if (DbFailureClassifier.IsRetryableSerializationOrDeadlock(ex))
        {
            return true;
        }

        DbFailure failure = DbFailureClassifier.ClassifyChain(ex);
        return failure is DbFailure.Busy or DbFailure.ConcurrentChange;
    }

    private static StagedUploadOptions ValidateOptions(StagedUploadOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrWhiteSpace(options.RootDirectory))
        {
            throw new InvalidOperationException("StagedUploadOptions.RootDirectory must be configured.");
        }

        if (options.MaxFileSizeBytes <= 0)
        {
            throw new InvalidOperationException("StagedUploadOptions.MaxFileSizeBytes must be positive.");
        }

        if (options.MaxTotalBytes <= 0)
        {
            throw new InvalidOperationException("StagedUploadOptions.MaxTotalBytes must be positive.");
        }

        if (options.DefaultTtlMinutes <= 0)
        {
            throw new InvalidOperationException("StagedUploadOptions.DefaultTtlMinutes must be positive.");
        }

        if (options.PurgeBatchSize is < 1 or > 1000)
        {
            throw new InvalidOperationException("StagedUploadOptions.PurgeBatchSize must be between 1 and 1000.");
        }

        return options;
    }

    private static string GetNormalizedRootPath(string rootDirectory)
    {
        string full = Path.GetFullPath(rootDirectory.Trim());
        return full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    private static string EnsureRootDirectory(string rootDirectory)
    {
        string fullRoot = GetNormalizedRootPath(rootDirectory);
        if (!Directory.Exists(fullRoot))
        {
            if (OperatingSystem.IsWindows())
            {
                Directory.CreateDirectory(fullRoot);
            }
            else
            {
                Directory.CreateDirectory(
                    fullRoot,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }

        return fullRoot;
    }

    private static string ResolveSafePath(string normalizedRootPath, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath)
            || Path.IsPathRooted(relativePath)
            || !string.Equals(Path.GetFileName(relativePath), relativePath, StringComparison.Ordinal)
            || relativePath is "." or "..")
        {
            throw new InvalidOperationException("Storage relative path must be a single safe filename component.");
        }

        string combined = Path.GetFullPath(Path.Combine(normalizedRootPath, relativePath));
        string expectedPrefix = normalizedRootPath + Path.DirectorySeparatorChar;
        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        if (!combined.StartsWith(expectedPrefix, comparison))
        {
            throw new InvalidOperationException("Resolved staged file path escapes the configured RootDirectory.");
        }

        if (File.Exists(combined))
        {
            try
            {
                if ((File.GetAttributes(combined) & FileAttributes.ReparsePoint) != 0)
                {
                    throw new InvalidOperationException("Staged upload file must not be a symbolic link or reparse point.");
                }
            }
            catch (FileNotFoundException)
            {
                // A concurrent consumer or purge worker removed the file during validation.
            }
        }

        return combined;
    }

    private static string SanitizeDisplayFileName(string originalFileName)
    {
        string fileName = Path.GetFileName(originalFileName.Trim());
        if (string.IsNullOrWhiteSpace(fileName) || fileName is "." or "..")
        {
            return "upload.bin";
        }

        return fileName;
    }

    private static bool TryDeleteFile(string diskFullPath)
    {
        try
        {
            if (File.Exists(diskFullPath))
            {
                File.Delete(diskFullPath);
            }

            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool FixedTimeEqualsUtf8(string left, string right)
    {
        byte[] leftBytes = Encoding.UTF8.GetBytes(left);
        byte[] rightBytes = Encoding.UTF8.GetBytes(right);
        return CryptographicOperations.FixedTimeEquals(leftBytes, rightBytes);
    }

    private static string FormatUtc(DateTimeOffset timestamp) =>
        timestamp.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static DateTimeOffset ParseUtc(string value) =>
        DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
}

/// <summary>
/// Periodic background worker that purges expired staged upload files and rows on startup and every 15 minutes.
/// The durable staged-upload table is the work source, so a run interrupted by shutdown is resumed
/// by the next run (at startup or on the next interval); purging is idempotent per row.
/// </summary>
public sealed class StagedUploadPurgeService(
    IServerStagedUploadStore uploadStore,
    BackgroundJobMetrics? jobMetrics = null) : BackgroundService
{
    private static readonly TimeSpan PurgeInterval = TimeSpan.FromMinutes(15);

    private const int MaxPurgeAttempts = 3;

    private static readonly TimeSpan[] TransientRetryDelays =
    [
        TimeSpan.FromSeconds(5),
        TimeSpan.FromSeconds(15),
    ];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            await RunPurgeWithRetryAsync(stoppingToken).ConfigureAwait(false);
            if (stoppingToken.IsCancellationRequested) { break; }
            jobMetrics?.RecordWaiting(PurgeInterval);

            try
            {
                await Task.Delay(PurgeInterval, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task RunPurgeWithRetryAsync(CancellationToken stoppingToken)
    {
        for (int attempt = 1; ; attempt++)
        {
            if (stoppingToken.IsCancellationRequested)
            {
                if (attempt > 1) { jobMetrics?.CancelPurgeCycle(); }
                return;
            }

            jobMetrics?.BeginPurgeAttempt(attempt);
            try
            {
                await uploadStore.PurgeExpiredAsync(stoppingToken).ConfigureAwait(false);
                jobMetrics?.CompletePurgeCycle();
                return;
            }
            catch (OperationCanceledException)
            {
                // Shutdown requested; the surrounding loop observes the token and exits.
                // Already-committed per-row deletions stay committed and the next run resumes.
                jobMetrics?.CancelPurgeCycle();
                return;
            }
            catch (Exception ex)
            {
                bool transient = IsTransientPurgeFailure(ex);
                Serilog.Log.Warning(
                    "Staged upload purge failed. Attempt={Attempt} ErrorType={ErrorType} Transient={Transient}",
                    attempt,
                    ex.GetType().Name,
                    transient);

                bool willRetry = transient && attempt < MaxPurgeAttempts;
                jobMetrics?.FailPurgeAttempt(attempt, willRetry);
                if (!willRetry)
                {
                    return;
                }

                try
                {
                    await Task.Delay(TransientRetryDelays[attempt - 1], stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    jobMetrics?.CancelPurgeCycle();
                    return;
                }
            }
        }
    }

    private static bool IsTransientPurgeFailure(Exception ex)
    {
        if (ex is TimeoutException)
        {
            return true;
        }

        return DbFailureClassifier.IsRetryableSerializationOrDeadlock(ex)
            || DbFailureClassifier.IsTransientConnectionFailure(ex)
            || DbFailureClassifier.ClassifyChain(ex) is DbFailure.Busy or DbFailure.ConcurrentChange;
    }
}
