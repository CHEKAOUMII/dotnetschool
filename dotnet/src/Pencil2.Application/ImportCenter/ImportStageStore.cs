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
    long ContextRevision = 0,
    Guid? TenantId = null);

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
/// <remarks>
/// When a tenant accessor is supplied (multi-school server hosting), every stage is
/// stamped with the tenant that registered it. Claims, releases, completions and
/// discards from a different tenant (or with no tenant) are refused without touching
/// the stage, per-tenant quotas apply on top of the global platform budget, and
/// pending-stage invalidation only affects the current tenant. Without an accessor
/// the store keeps its original single-school behaviour exactly.
/// </remarks>
public sealed class ImportStageStore
{
    public static readonly TimeSpan DefaultLifetime = TimeSpan.FromMinutes(30);

    private const int MaxCommittedTombstones = 4096;

    private readonly Dictionary<string, StagedEntry> _activeStages = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (DateTimeOffset ExpiresAtUtc, Guid? TenantId)> _committedTombstones = new(StringComparer.Ordinal);
    private readonly Dictionary<Guid, long> _tenantRevisions = new();
    private readonly Dictionary<Guid, TenantStageUsage> _tenantUsages = new();
    private readonly TimeProvider _clock;
    private readonly TimeSpan _lifetime;
    private readonly ImportStageBudgetOptions _budget;
    private readonly Func<Guid?>? _tenantAccessor;
    private readonly ImportStageBudgetOptions? _tenantBudget;
    private readonly Lock _gate = new();
    private long _contextRevision;
    private int _liveRows;
    private long _liveEstimatedBytes;

    private sealed record StagedEntry(ImportStage Stage, int RowCount, long EstimatedBytes);

    private sealed class TenantStageUsage
    {
        public int Stages;
        public int Rows;
        public long EstimatedBytes;
    }

    public ImportStageStore(
        TimeProvider? clock = null,
        TimeSpan? lifetime = null,
        ImportStageBudgetOptions? budget = null,
        Func<Guid?>? tenantAccessor = null,
        ImportStageBudgetOptions? tenantBudget = null)
    {
        _clock = clock ?? TimeProvider.System;
        _lifetime = lifetime ?? DefaultLifetime;
        _budget = budget ?? ImportStageBudgetOptions.Default;
        _budget.Validate();
        _tenantAccessor = tenantAccessor;
        _tenantBudget = tenantBudget;
        _tenantBudget?.Validate();
    }

    /// <summary>True when stages are bound to the tenant reported by the accessor.</summary>
    public bool HasTenantBinding => _tenantAccessor is not null;

    public long ContextRevision
    {
        get
        {
            Guid? tenantId = CurrentTenantId();
            lock (_gate)
            {
                return CurrentRevisionLocked(tenantId);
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

    /// <summary>Live usage charged to one tenant. Tombstones are token-keyed process-wide, so they report zero here.</summary>
    public ImportStageUsage GetTenantUsage(Guid tenantId)
    {
        if (tenantId == Guid.Empty)
        {
            throw new ArgumentException("Tenant id must not be empty.", nameof(tenantId));
        }

        lock (_gate)
        {
            if (!_tenantUsages.TryGetValue(tenantId, out TenantStageUsage? usage))
            {
                return default;
            }

            return new ImportStageUsage(usage.Stages, usage.Rows, usage.EstimatedBytes, 0);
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
        Guid? tenantId = CurrentTenantId();

        lock (_gate)
        {
            PurgeExpiredLocked(now);
            long revision = CurrentRevisionLocked(tenantId);
            long requestedRevision = contextRevision ?? revision;
            // A preview that outlives its destination returns an unregistered handle without charging budget.
            if (requestedRevision != revision)
            {
                token = candidateToken;
                errorCode = null;
                return true;
            }

            // Global platform cap: one tenant can never grow the shared registry past it.
            if (_activeStages.Count >= _budget.MaxLiveStages
                || rowCount > _budget.MaxTotalRows - _liveRows
                || estimatedBytes > _budget.MaxTotalEstimatedBytes - _liveEstimatedBytes)
            {
                token = null;
                errorCode = ImportErrorCodes.StageCapacityExceeded;
                return false;
            }

            TenantStageUsage? tenantUsage = null;
            if (tenantId is { } tenantKey)
            {
                ImportStageBudgetOptions tenantBudget = _tenantBudget ?? _budget;
                tenantUsage = GetOrCreateTenantUsageLocked(tenantKey);
                if (tenantUsage.Stages >= tenantBudget.MaxLiveStages
                    || rowCount > tenantBudget.MaxTotalRows - tenantUsage.Rows
                    || estimatedBytes > tenantBudget.MaxTotalEstimatedBytes - tenantUsage.EstimatedBytes)
                {
                    token = null;
                    errorCode = ImportErrorCodes.StageCapacityExceeded;
                    return false;
                }
            }

            var stage = new ImportStage(
                candidateToken, kind, fileName, sourcePath, sourceSha256, rows, review, context,
                now.Add(_lifetime), ImportStageStatus.Pending, metadata, revision, tenantId);
            _activeStages.Add(candidateToken.Id, new StagedEntry(stage, rowCount, estimatedBytes));
            _liveRows += rowCount;
            _liveEstimatedBytes += estimatedBytes;
            if (tenantUsage is not null)
            {
                tenantUsage.Stages++;
                tenantUsage.Rows += rowCount;
                tenantUsage.EstimatedBytes += estimatedBytes;
            }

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
        Guid? tenantId = CurrentTenantId();
        errorCode = null;
        lock (_gate)
        {
            DateTimeOffset now = _clock.GetUtcNow();
            if (_committedTombstones.TryGetValue(token.Id, out (DateTimeOffset ExpiresAtUtc, Guid? TenantId) tombstone))
            {
                if (tombstone.ExpiresAtUtc > now)
                {
                    // A tombstone owned by another tenant is invisible, exactly like a missing token.
                    errorCode = TenantMatchesLocked(tombstone.TenantId, tenantId)
                        ? ImportErrorCodes.AlreadyCommitted
                        : ImportErrorCodes.StageExpired;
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

            // Cross-tenant tokens are invisible and untouched: the owning tenant
            // keeps its stage exactly as registered (spec T12).
            if (!TenantMatchesLocked(entry.Stage.TenantId, tenantId))
            {
                errorCode = ImportErrorCodes.StageExpired;
                return null;
            }

            if (entry.Stage.Status == ImportStageStatus.Committing)
            {
                errorCode = ImportErrorCodes.AlreadyCommitted;
                return null;
            }

            if (entry.Stage.ContextRevision != CurrentRevisionLocked(entry.Stage.TenantId) || entry.Stage.ExpiresAtUtc <= now)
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

    /// <summary>
    /// Reads an active pending stage for the current tenant without claiming or
    /// mutating it (used during preview to run read-only destination checks).
    /// </summary>
    public ImportStage? Peek(ImportStageToken token)
    {
        ArgumentNullException.ThrowIfNull(token);
        Guid? tenantId = CurrentTenantId();
        lock (_gate)
        {
            DateTimeOffset now = _clock.GetUtcNow();
            if (!_activeStages.TryGetValue(token.Id, out StagedEntry? entry))
            {
                return null;
            }

            if (!TenantMatchesLocked(entry.Stage.TenantId, tenantId))
            {
                return null;
            }

            if (entry.Stage.ContextRevision != CurrentRevisionLocked(entry.Stage.TenantId) || entry.Stage.ExpiresAtUtc <= now)
            {
                return null;
            }

            return entry.Stage;
        }
    }

    /// <summary>Discards a stage unless a commit is in progress.</summary>
    public void Discard(ImportStageToken? token)
    {
        if (token is null)
        {
            return;
        }

        Guid? tenantId = CurrentTenantId();
        lock (_gate)
        {
            if (_activeStages.TryGetValue(token.Id, out StagedEntry? entry)
                && entry.Stage.Status != ImportStageStatus.Committing
                && TenantMatchesLocked(entry.Stage.TenantId, tenantId))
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
        Guid? tenantId = CurrentTenantId();
        int count = 0;
        lock (_gate)
        {
            if (tenantId is { } tenantKey)
            {
                _tenantRevisions[tenantKey] = CurrentRevisionLocked(tenantKey) + 1;
            }
            else
            {
                _contextRevision++;
            }

            foreach (var (id, entry) in _activeStages.ToArray())
            {
                if (entry.Stage.Status == ImportStageStatus.Pending
                    && (tenantId is null || entry.Stage.TenantId == tenantId))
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
        Guid? tenantId = CurrentTenantId();
        lock (_gate)
        {
            if (_activeStages.TryGetValue(token.Id, out StagedEntry? entry)
                && entry.Stage.Status == ImportStageStatus.Committing
                && TenantMatchesLocked(entry.Stage.TenantId, tenantId))
            {
                RemoveActiveLocked(token.Id, entry);
                DateTimeOffset now = _clock.GetUtcNow();
                DateTimeOffset tombstoneExpiresAt = entry.Stage.ExpiresAtUtc > now
                    ? entry.Stage.ExpiresAtUtc
                    : now.Add(_lifetime);
                _committedTombstones[token.Id] = (tombstoneExpiresAt, entry.Stage.TenantId);
                TrimTombstonesLocked(now);
            }
        }
    }

    /// <summary>Releases a claim after a failed attempt so the caller may retry.</summary>
    public void Release(ImportStageToken token)
    {
        ArgumentNullException.ThrowIfNull(token);
        Guid? tenantId = CurrentTenantId();
        lock (_gate)
        {
            if (_activeStages.TryGetValue(token.Id, out StagedEntry? entry)
                && entry.Stage.Status == ImportStageStatus.Committing
                && TenantMatchesLocked(entry.Stage.TenantId, tenantId))
            {
                if (entry.Stage.ContextRevision != CurrentRevisionLocked(entry.Stage.TenantId))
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
            if (entry.Stage.TenantId is { } tenantKey
                && _tenantUsages.TryGetValue(tenantKey, out TenantStageUsage? usage))
            {
                usage.Stages--;
                usage.Rows -= entry.RowCount;
                usage.EstimatedBytes -= entry.EstimatedBytes;
            }
        }
    }

    private TenantStageUsage GetOrCreateTenantUsageLocked(Guid tenantId)
    {
        if (!_tenantUsages.TryGetValue(tenantId, out TenantStageUsage? usage))
        {
            usage = new TenantStageUsage();
            _tenantUsages.Add(tenantId, usage);
        }

        return usage;
    }

    private long CurrentRevisionLocked(Guid? tenantId) =>
        tenantId is { } tenantKey
            ? (_tenantRevisions.TryGetValue(tenantKey, out long revision) ? revision : 0)
            : _contextRevision;

    /// <summary>
    /// A stage matches the caller when both carry no tenant (legacy binding) or the
    /// same tenant. A tenant-bound accessor never matches an unstamped stage, and an
    /// unstamped (legacy) caller never matches a tenant-bound stage.
    /// </summary>
    private bool TenantMatchesLocked(Guid? stageTenantId, Guid? callerTenantId)
    {
        if (_tenantAccessor is null)
        {
            return stageTenantId is null;
        }

        return stageTenantId is not null && stageTenantId == callerTenantId;
    }

    private Guid? CurrentTenantId()
    {
        if (_tenantAccessor is null)
        {
            return null;
        }

        return _tenantAccessor()
            ?? throw new InvalidOperationException(
                "Import stage tenant accessor returned no tenant; refusing unscoped import stage access.");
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
        foreach (var (id, tombstone) in _committedTombstones.ToArray())
        {
            if (tombstone.ExpiresAtUtc <= now)
            {
                _committedTombstones.Remove(id);
            }
        }

        while (_committedTombstones.Count > MaxCommittedTombstones)
        {
            string? oldestId = null;
            DateTimeOffset oldestExpiry = DateTimeOffset.MaxValue;
            foreach (var (id, tombstone) in _committedTombstones)
            {
                DateTimeOffset expiresAtUtc = tombstone.ExpiresAtUtc;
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
