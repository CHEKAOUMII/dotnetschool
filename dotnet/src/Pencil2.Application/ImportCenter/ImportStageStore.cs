// Task 19 (N18): preview stages are held server-side, never trusted from the caller.
// The token is opaque; rows, the bound context, the file digest and the review all
// stay in this singleton until a commit claims them or they expire.
namespace Pencil2.Application.ImportCenter;

/// <summary>Opaque handle to a validated preview. Never carries rows or context itself.</summary>
public sealed record ImportStageToken(string Id);

/// <summary>Lifecycle of a staged preview. Only one commit may run per token.</summary>
public enum ImportStageStatus
{
    Pending,
    Committing,
}

/// <summary>Server-side state for one previewed file.</summary>
public sealed record ImportStage(
    ImportStageToken Token,
    ImportKind Kind,
    string FileName,
    string SourcePath,
    string? SourceSha256,
    IReadOnlyList<ImportRow> Rows,
    ImportReviewReport Review,
    ImportContext Context,
    DateTimeOffset ExpiresAtUtc,
    ImportStageStatus Status,
    IReadOnlyDictionary<string, string?>? Metadata = null,
    long ContextRevision = 0);

public sealed record ImportStageBudgetOptions(
    int MaxLiveStages = 600,
    int MaxTotalRows = 250_000,
    long MaxTotalEstimatedBytes = 128L * 1024 * 1024)
{
    public static ImportStageBudgetOptions Default { get; } = new();

    internal void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxLiveStages);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxTotalRows);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxTotalEstimatedBytes);
    }
}

public readonly record struct ImportStageUsage(
    int LiveStages,
    int LiveRows,
    long LiveEstimatedBytes,
    int CommittedTombstones);

/// <summary>
/// Singleton stage registry. All operations are atomic; a token can be claimed by
/// exactly one commit at a time, with bounded live payloads and lightweight
/// completion tombstones.
/// </summary>
public sealed class ImportStageStore
{
    public static readonly TimeSpan DefaultLifetime = TimeSpan.FromMinutes(30);

    private const int MaxCommittedTombstones = 4096;

    private readonly Dictionary<string, StagedEntry> _activeStages = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> _committedTombstones = new(StringComparer.Ordinal);
    private readonly TimeProvider _clock;
    private readonly TimeSpan _lifetime;
    private readonly ImportStageBudgetOptions _budget;
    private readonly Lock _gate = new();
    private long _contextRevision;
    private int _liveRows;
    private long _liveEstimatedBytes;

    private sealed record StagedEntry(ImportStage Stage, int RowCount, long EstimatedBytes);

    public ImportStageStore(
        TimeProvider? clock = null,
        TimeSpan? lifetime = null,
        ImportStageBudgetOptions? budget = null)
    {
        _clock = clock ?? TimeProvider.System;
        _lifetime = lifetime ?? DefaultLifetime;
        _budget = budget ?? ImportStageBudgetOptions.Default;
        _budget.Validate();
    }

    public long ContextRevision
    {
        get
        {
            lock (_gate)
            {
                return _contextRevision;
            }
        }
    }

    public ImportStageUsage GetUsage()
    {
        lock (_gate)
        {
            return new ImportStageUsage(
                _activeStages.Count,
                _liveRows,
                _liveEstimatedBytes,
                _committedTombstones.Count);
        }
    }

    public ImportStageToken Register(
        ImportKind kind,
        string fileName,
        string sourcePath,
        string? sourceSha256,
        IReadOnlyList<ImportRow> rows,
        ImportReviewReport review,
        ImportContext context,
        IReadOnlyDictionary<string, string?>? metadata = null,
        long? contextRevision = null)
    {
        if (!TryRegister(
            kind,
            fileName,
            sourcePath,
            sourceSha256,
            rows,
            review,
            context,
            out ImportStageToken? token,
            out string? errorCode,
            metadata,
            contextRevision))
        {
            throw new InvalidOperationException(errorCode ?? ImportErrorCodes.StageCapacityExceeded);
        }

        return token!;
    }

    public bool TryRegister(
        ImportKind kind,
        string fileName,
        string sourcePath,
        string? sourceSha256,
        IReadOnlyList<ImportRow> rows,
        ImportReviewReport review,
        ImportContext context,
        out ImportStageToken? token,
        out string? errorCode,
        IReadOnlyDictionary<string, string?>? metadata = null,
        long? contextRevision = null)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(review);
        ArgumentNullException.ThrowIfNull(context);

        int rowCount = rows.Count;
        long estimatedBytes = EstimateStageBytes(fileName, sourcePath, sourceSha256, rows, review, metadata);
        DateTimeOffset now = _clock.GetUtcNow();
        var candidateToken = new ImportStageToken(Guid.NewGuid().ToString("N"));

        lock (_gate)
        {
            PurgeExpiredLocked(now);
            long revision = contextRevision ?? _contextRevision;
            // A preview that outlives its destination returns an unregistered handle without charging budget.
            if (revision != _contextRevision)
            {
                token = candidateToken;
                errorCode = null;
                return true;
            }

            if (_activeStages.Count >= _budget.MaxLiveStages
                || rowCount > _budget.MaxTotalRows - _liveRows
                || estimatedBytes > _budget.MaxTotalEstimatedBytes - _liveEstimatedBytes)
            {
                token = null;
                errorCode = ImportErrorCodes.StageCapacityExceeded;
                return false;
            }

            var stage = new ImportStage(
                candidateToken, kind, fileName, sourcePath, sourceSha256, rows, review, context,
                now.Add(_lifetime), ImportStageStatus.Pending, metadata, revision);
            _activeStages.Add(candidateToken.Id, new StagedEntry(stage, rowCount, estimatedBytes));
            _liveRows += rowCount;
            _liveEstimatedBytes += estimatedBytes;
            token = candidateToken;
            errorCode = null;
            return true;
        }
    }

    /// <summary>
    /// Atomically moves a pending stage to <see cref="ImportStageStatus.Committing"/>.
    /// Returns the error code when the token is unknown, expired, already used or busy.
    /// </summary>
    public ImportStage? Claim(ImportStageToken token, out string? errorCode)
    {
        ArgumentNullException.ThrowIfNull(token);
        errorCode = null;
        lock (_gate)
        {
            DateTimeOffset now = _clock.GetUtcNow();
            if (_committedTombstones.TryGetValue(token.Id, out DateTimeOffset tombstoneExpiry))
            {
                if (tombstoneExpiry > now)
                {
                    errorCode = ImportErrorCodes.AlreadyCommitted;
                    return null;
                }

                _committedTombstones.Remove(token.Id);
                errorCode = ImportErrorCodes.StageExpired;
                return null;
            }

            if (!_activeStages.TryGetValue(token.Id, out StagedEntry? entry))
            {
                errorCode = ImportErrorCodes.StageExpired;
                return null;
            }

            if (entry.Stage.Status == ImportStageStatus.Committing)
            {
                errorCode = ImportErrorCodes.AlreadyCommitted;
                return null;
            }

            if (entry.Stage.ContextRevision != _contextRevision || entry.Stage.ExpiresAtUtc <= now)
            {
                RemoveActiveLocked(token.Id, entry);
                errorCode = ImportErrorCodes.StageExpired;
                return null;
            }

            ImportStage claimed = entry.Stage with { Status = ImportStageStatus.Committing };
            _activeStages[token.Id] = entry with { Stage = claimed };
            return claimed;
        }
    }

    /// <summary>Discards a stage unless a commit is in progress.</summary>
    public void Discard(ImportStageToken? token)
    {
        if (token is null)
        {
            return;
        }

        lock (_gate)
        {
            if (_activeStages.TryGetValue(token.Id, out StagedEntry? entry)
                && entry.Stage.Status != ImportStageStatus.Committing)
            {
                RemoveActiveLocked(token.Id, entry);
            }
        }
    }

    /// <summary>
    /// Invalidates pending stages and previews still reading the old destination.
    /// Claimed commits may finish, but a failed old-context claim cannot become retryable.
    /// </summary>
    public int InvalidatePending()
    {
        int count = 0;
        lock (_gate)
        {
            _contextRevision++;
            foreach (var (id, entry) in _activeStages.ToArray())
            {
                if (entry.Stage.Status == ImportStageStatus.Pending)
                {
                    RemoveActiveLocked(id, entry);
                    count++;
                }
            }
        }

        return count;
    }

    /// <summary>Marks a claimed stage as used; later commits return ALREADY_COMMITTED.</summary>
    public void Complete(ImportStageToken token)
    {
        ArgumentNullException.ThrowIfNull(token);
        lock (_gate)
        {
            if (_activeStages.TryGetValue(token.Id, out StagedEntry? entry)
                && entry.Stage.Status == ImportStageStatus.Committing)
            {
                RemoveActiveLocked(token.Id, entry);
                DateTimeOffset now = _clock.GetUtcNow();
                DateTimeOffset tombstoneExpiresAt = entry.Stage.ExpiresAtUtc > now
                    ? entry.Stage.ExpiresAtUtc
                    : now.Add(_lifetime);
                _committedTombstones[token.Id] = tombstoneExpiresAt;
                TrimTombstonesLocked(now);
            }
        }
    }

    /// <summary>Releases a claim after a failed attempt so the caller may retry.</summary>
    public void Release(ImportStageToken token)
    {
        ArgumentNullException.ThrowIfNull(token);
        lock (_gate)
        {
            if (_activeStages.TryGetValue(token.Id, out StagedEntry? entry)
                && entry.Stage.Status == ImportStageStatus.Committing)
            {
                if (entry.Stage.ContextRevision != _contextRevision)
                {
                    RemoveActiveLocked(token.Id, entry);
                }
                else
                {
                    _activeStages[token.Id] =
                        entry with { Stage = entry.Stage with { Status = ImportStageStatus.Pending } };
                }
            }
        }
    }

    private void RemoveActiveLocked(string id, StagedEntry entry)
    {
        if (_activeStages.Remove(id))
        {
            _liveRows -= entry.RowCount;
            _liveEstimatedBytes -= entry.EstimatedBytes;
        }
    }

    private void PurgeExpiredLocked(DateTimeOffset now)
    {
        foreach (var (id, entry) in _activeStages.ToArray())
        {
            if (entry.Stage.Status != ImportStageStatus.Committing
                && entry.Stage.ExpiresAtUtc <= now)
            {
                RemoveActiveLocked(id, entry);
            }
        }

        TrimTombstonesLocked(now);
    }

    private void TrimTombstonesLocked(DateTimeOffset now)
    {
        foreach (var (id, expiresAtUtc) in _committedTombstones.ToArray())
        {
            if (expiresAtUtc <= now)
            {
                _committedTombstones.Remove(id);
            }
        }

        while (_committedTombstones.Count > MaxCommittedTombstones)
        {
            string? oldestId = null;
            DateTimeOffset oldestExpiry = DateTimeOffset.MaxValue;
            foreach (var (id, expiresAtUtc) in _committedTombstones)
            {
                if (oldestId is null
                    || expiresAtUtc < oldestExpiry
                    || (expiresAtUtc == oldestExpiry
                        && string.CompareOrdinal(id, oldestId) < 0))
                {
                    oldestId = id;
                    oldestExpiry = expiresAtUtc;
                }
            }

            if (oldestId is null)
            {
                return;
            }

            _committedTombstones.Remove(oldestId);
        }
    }

    private static long EstimateStageBytes(
        string fileName,
        string sourcePath,
        string? sourceSha256,
        IReadOnlyList<ImportRow> rows,
        ImportReviewReport review,
        IReadOnlyDictionary<string, string?>? metadata)
    {
        long bytes = 256L
            + ((long)fileName.Length + sourcePath.Length + (sourceSha256?.Length ?? 0)) * 2L;

        for (int i = 0; i < rows.Count; i++)
        {
            bytes += 64L;
            foreach (var (key, value) in rows[i].Values)
            {
                bytes += 32L + ((long)key.Length + (value?.Length ?? 0)) * 2L;
            }
        }

        if (metadata is not null)
        {
            foreach (var (key, value) in metadata)
            {
                bytes += 32L + ((long)key.Length + (value?.Length ?? 0)) * 2L;
            }
        }

        bytes += EstimateRejectsBytes(review.Rejects);
        bytes += EstimateRejectsBytes(review.Warnings);
        return bytes;
    }

    private static long EstimateRejectsBytes(IReadOnlyList<RowReject> items)
    {
        long bytes = 0;
        for (int i = 0; i < items.Count; i++)
        {
            RowReject item = items[i];
            bytes += 64L
                + ((long)item.Code.Length + (item.Detail?.Length ?? 0) + (item.Field?.Length ?? 0)) * 2L;
        }

        return bytes;
    }
}
