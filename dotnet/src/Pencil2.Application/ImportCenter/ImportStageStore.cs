// Task 19 (N18): preview stages are held server-side, never trusted from the caller.
// The token is opaque; rows, the bound context, the file digest and the review all
// stay in this singleton until a commit claims them or they expire.
using System.Collections.Concurrent;

namespace Pencil2.Application.ImportCenter;

/// <summary>Opaque handle to a validated preview. Never carries rows or context itself.</summary>
public sealed record ImportStageToken(string Id);

/// <summary>Lifecycle of a staged preview. Only one commit may run per token.</summary>
public enum ImportStageStatus
{
    Pending,
    Committing,
    Committed,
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
    IReadOnlyDictionary<string, string?>? Metadata = null);

/// <summary>
/// Singleton stage registry. All operations are atomic; a token can be claimed by
/// exactly one commit at a time and expires 30 minutes after the preview.
/// </summary>
public sealed class ImportStageStore
{
    public static readonly TimeSpan DefaultLifetime = TimeSpan.FromMinutes(30);

    private readonly ConcurrentDictionary<string, ImportStage> _stages = new(StringComparer.Ordinal);
    private readonly TimeProvider _clock;
    private readonly TimeSpan _lifetime;
    private readonly Lock _gate = new();

    public ImportStageStore(TimeProvider? clock = null, TimeSpan? lifetime = null)
    {
        _clock = clock ?? TimeProvider.System;
        _lifetime = lifetime ?? DefaultLifetime;
    }

    public ImportStageToken Register(
        ImportKind kind,
        string fileName,
        string sourcePath,
        string? sourceSha256,
        IReadOnlyList<ImportRow> rows,
        ImportReviewReport review,
        ImportContext context,
        IReadOnlyDictionary<string, string?>? metadata = null)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(review);
        ArgumentNullException.ThrowIfNull(context);

        DateTimeOffset now = _clock.GetUtcNow();
        PurgeExpired(now);
        var token = new ImportStageToken(Guid.NewGuid().ToString("N"));
        var stage = new ImportStage(
            token, kind, fileName, sourcePath, sourceSha256, rows, review, context,
            now.Add(_lifetime), ImportStageStatus.Pending, metadata);
        if (!_stages.TryAdd(token.Id, stage))
        {
            throw new InvalidOperationException("Could not register the import stage.");
        }

        return token;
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
            if (!_stages.TryGetValue(token.Id, out ImportStage? stage))
            {
                errorCode = ImportErrorCodes.StageExpired;
                return null;
            }

            if (stage.Status == ImportStageStatus.Committed)
            {
                errorCode = ImportErrorCodes.AlreadyCommitted;
                return null;
            }

            if (stage.Status == ImportStageStatus.Committing)
            {
                errorCode = ImportErrorCodes.AlreadyCommitted;
                return null;
            }

            if (stage.ExpiresAtUtc <= _clock.GetUtcNow())
            {
                _stages.TryRemove(token.Id, out _);
                errorCode = ImportErrorCodes.StageExpired;
                return null;
            }

            ImportStage claimed = stage with { Status = ImportStageStatus.Committing };
            _stages[token.Id] = claimed;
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
            if (_stages.TryGetValue(token.Id, out ImportStage? stage)
                && stage.Status != ImportStageStatus.Committing)
            {
                _stages.TryRemove(token.Id, out _);
            }
        }
    }

    /// <summary>Marks a claimed stage as used; later commits return ALREADY_COMMITTED.</summary>
    public void Complete(ImportStageToken token)
    {
        ArgumentNullException.ThrowIfNull(token);
        lock (_gate)
        {
            if (_stages.TryGetValue(token.Id, out ImportStage? stage))
            {
                _stages[token.Id] = stage with { Status = ImportStageStatus.Committed };
            }
        }
    }

    /// <summary>Releases a claim after a failed attempt so the caller may retry.</summary>
    public void Release(ImportStageToken token)
    {
        ArgumentNullException.ThrowIfNull(token);
        lock (_gate)
        {
            if (_stages.TryGetValue(token.Id, out ImportStage? stage)
                && stage.Status == ImportStageStatus.Committing)
            {
                _stages[token.Id] = stage with { Status = ImportStageStatus.Pending };
            }
        }
    }

    private void PurgeExpired(DateTimeOffset now)
    {
        lock (_gate)
        {
            foreach (var (id, stage) in _stages)
            {
                if (stage.Status != ImportStageStatus.Committing && stage.ExpiresAtUtc <= now)
                {
                    _stages.TryRemove(id, out _);
                }
            }
        }
    }
}
