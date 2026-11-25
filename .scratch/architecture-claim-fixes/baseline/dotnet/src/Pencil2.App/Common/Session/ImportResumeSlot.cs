// One-shot hand-off from the import center to the fresh view-model the shell
// builds after a destination switch (design §7.2, R4.4). The slot is a process
// singleton; a switch that is cancelled clears it so stale files never resume.

using Pencil2.Application.ImportCenter;

namespace Pencil2.App.Common.Session;

public sealed class ImportResumeSlot
{
    private readonly object _gate = new();
    private readonly TimeProvider _clock;
    private Entry? _entry;

    public ImportResumeSlot(TimeProvider? clock = null)
    {
        _clock = clock ?? TimeProvider.System;
    }

    /// <summary>Puts the pending kind and paths. A later Put replaces the previous one.</summary>
    public void Put(ImportKind kind, IReadOnlyList<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        string[] copy = [.. paths];
        lock (_gate)
        {
            _entry = new Entry(kind, copy, _clock.GetUtcNow());
        }
    }

    /// <summary>
    /// Takes the pending hand-off once. Returns null when there is none or when it
    /// is older than <paramref name="maxAge"/>; an expired entry is discarded.
    /// </summary>
    public (ImportKind Kind, IReadOnlyList<string> Paths)? Take(TimeSpan maxAge)
    {
        lock (_gate)
        {
            Entry? entry = _entry;
            _entry = null;
            if (entry is null)
            {
                return null;
            }

            if (_clock.GetUtcNow() - entry.CreatedAt > maxAge)
            {
                return null;
            }

            return (entry.Kind, entry.Paths);
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _entry = null;
        }
    }

    private sealed record Entry(ImportKind Kind, IReadOnlyList<string> Paths, DateTimeOffset CreatedAt);
}
