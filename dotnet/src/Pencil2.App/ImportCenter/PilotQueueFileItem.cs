// One selected file in the pilot (PostgreSQL server) import queue.
// Files are previewed and committed strictly one at a time through the
// server gateway; this item only carries the local queue state for display.
using CommunityToolkit.Mvvm.ComponentModel;

namespace Pencil2.App.ImportCenter;

public enum PilotQueueFileStatus
{
    Pending,
    Previewing,
    AwaitingReview,
    Blocked,
    Failed,
    Committed,
    Skipped,
    Cancelled,
    Duplicate,
    Uncertain,
}

internal enum PilotQueuePreviewResult
{
    Ready,
    Blocked,
    Failed,
    StaleOrCancelled,
}

internal enum PilotQueueCommitResult
{
    Committed,
    DefinitiveFailure,
    Uncertain,
    NotStartedOrStale,
}

public sealed class PilotQueueFileItem : ObservableObject
{
    private PilotQueueFileStatus _status = PilotQueueFileStatus.Pending;
    private string? _note;
    private bool _isActive;

    public PilotQueueFileItem(string path, int index)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        Path = path;
        FileName = System.IO.Path.GetFileName(path);
        Index = index;
    }

    public string Path { get; }
    public string FileName { get; }
    public int Index { get; }

    public PilotQueueFileStatus Status
    {
        get => _status;
        set
        {
            if (SetProperty(ref _status, value))
            {
                OnPropertyChanged(nameof(StatusText));
            }
        }
    }

    public string StatusText => Status switch
    {
        PilotQueueFileStatus.Pending => "في الانتظار",
        PilotQueueFileStatus.Previewing => "تُعاين الآن على الخادم",
        PilotQueueFileStatus.AwaitingReview => "بانتظار المراجعة والاعتماد",
        PilotQueueFileStatus.Blocked => "محجوب",
        PilotQueueFileStatus.Failed => "فشل الاعتماد",
        PilotQueueFileStatus.Committed => "تم الاعتماد",
        PilotQueueFileStatus.Skipped => "تم التخطي",
        PilotQueueFileStatus.Cancelled => "أُلغي",
        PilotQueueFileStatus.Duplicate => "مكرر",
        PilotQueueFileStatus.Uncertain => "نتيجة غير مؤكدة",
        _ => Status.ToString(),
    };

    public string? Note
    {
        get => _note;
        set => SetProperty(ref _note, value);
    }

    /// <summary>Server source fingerprint of the staged preview, when the server reported one.</summary>
    public string? SourceSha256 { get; internal set; }

    public bool IsActive
    {
        get => _isActive;
        set => SetProperty(ref _isActive, value);
    }
}
