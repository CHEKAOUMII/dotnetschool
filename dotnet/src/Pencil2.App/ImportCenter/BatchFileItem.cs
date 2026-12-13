// One file in a Grades batch (design §8). The item owns its preview stage so
// "اعتماد الكل" can commit each file in its own transaction and report a result
// per file without losing the other files' reviews.
using CommunityToolkit.Mvvm.ComponentModel;
using Pencil2.App.Services;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.ImportCenter.NotesCc;

namespace Pencil2.App.ImportCenter;

public enum BatchFileStatus
{
    Pending,
    Ready,
    Blocked,
    Duplicate,
    Committed,
    Failed,
}

public sealed class BatchFileItem : ObservableObject
{
    private readonly ILocalizer? _localizer;

    private NotesCcIdentity? _identity;
    private BatchFileStatus _status = BatchFileStatus.Pending;
    private string _groupKey = string.Empty;
    private string _groupYear = string.Empty;
    private string _groupCycleCode = string.Empty;
    private string _groupCycleLabel = string.Empty;
    private string _destination = string.Empty;
    private string? _duplicateOfPath;
    private string? _detail;
    private string? _errorMessage;
    private string _resultText = string.Empty;
    private ImportReviewReport? _review;
    private ImportStageToken? _token;
    private ImportFailure? _previewFailure;
    private ImportCommitResult? _result;
    private ImportFailure? _commitFailure;

    public BatchFileItem(string path, long sequence, ILocalizer? localizer = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        Path = path;
        FileName = System.IO.Path.GetFileName(path);
        Sequence = sequence;
        Timestamp = ImportBatchPlanner.ResolveTimestamp(path);
        _localizer = localizer;
    }

    public string Path { get; }
    public string FileName { get; }
    public long Sequence { get; }
    public DateTime Timestamp { get; }

    public NotesCcIdentity? Identity
    {
        get => _identity;
        private set => SetProperty(ref _identity, value);
    }

    /// <summary>
    /// The workbook fingerprint captured by the identity probe. A preview is accepted
    /// only when its source fingerprint matches this value.
    /// </summary>
    public string? SourceSha256
    {
        get => _sourceSha256;
        private set => SetProperty(ref _sourceSha256, value);
    }

    private string? _sourceSha256;

    public BatchFileStatus Status
    {
        get => _status;
        private set
        {
            if (SetProperty(ref _status, value))
            {
                OnPropertyChanged(nameof(StatusKey));
                OnPropertyChanged(nameof(StatusText));
                OnPropertyChanged(nameof(CanCommit));
                OnPropertyChanged(nameof(IsReady));
                OnPropertyChanged(nameof(Note));
            }
        }
    }

    public string StatusKey => Status switch
    {
        BatchFileStatus.Ready => "Import_Batch_Status_Ready",
        BatchFileStatus.Blocked => "Import_Batch_Status_Blocked",
        BatchFileStatus.Duplicate => "Import_Batch_Status_Duplicate",
        BatchFileStatus.Committed => "Import_Batch_Status_Committed",
        BatchFileStatus.Failed when CommitFailure is { OutcomeConfirmed: false } => "Import_Attempt_Started",
        BatchFileStatus.Failed => "Import_Batch_Status_Failed",
        _ => "Import_Batch_Status_Pending",
    };

    public string StatusText => _localizer?.GetString(StatusKey) ?? Status.ToString();

    public bool IsReady => Status == BatchFileStatus.Ready;

    public string GroupKey
    {
        get => _groupKey;
        private set => SetProperty(ref _groupKey, value);
    }

    public string GroupYear
    {
        get => _groupYear;
        private set => SetProperty(ref _groupYear, value);
    }

    public string GroupCycleCode
    {
        get => _groupCycleCode;
        private set => SetProperty(ref _groupCycleCode, value);
    }

    public string GroupCycleLabel
    {
        get => _groupCycleLabel;
        private set => SetProperty(ref _groupCycleLabel, value);
    }

    public string Destination
    {
        get => _destination;
        set => SetProperty(ref _destination, value);
    }

    public string? DuplicateOfPath
    {
        get => _duplicateOfPath;
        private set
        {
            if (SetProperty(ref _duplicateOfPath, value))
            {
                OnPropertyChanged(nameof(DuplicateOfFileName));
            }
        }
    }

    public string DuplicateOfFileName =>
        DuplicateOfPath is null ? string.Empty : System.IO.Path.GetFileName(DuplicateOfPath);

    public string? Detail
    {
        get => _detail;
        private set
        {
            if (SetProperty(ref _detail, value))
            {
                OnPropertyChanged(nameof(Note));
            }
        }
    }

    public string? ErrorMessage
    {
        get => _errorMessage;
        private set
        {
            if (SetProperty(ref _errorMessage, value))
            {
                OnPropertyChanged(nameof(Note));
            }
        }
    }

    public string ResultText
    {
        get => _resultText;
        private set
        {
            if (SetProperty(ref _resultText, value))
            {
                OnPropertyChanged(nameof(Note));
            }
        }
    }

    public ImportReviewReport? Review
    {
        get => _review;
        private set
        {
            if (SetProperty(ref _review, value))
            {
                NotifyCounts();
            }
        }
    }

    public ImportStageToken? Token
    {
        get => _token;
        private set
        {
            if (SetProperty(ref _token, value))
            {
                OnPropertyChanged(nameof(CanCommit));
            }
        }
    }

    public ImportFailure? PreviewFailure
    {
        get => _previewFailure;
        private set => SetProperty(ref _previewFailure, value);
    }

    public ImportCommitResult? Result
    {
        get => _result;
        private set
        {
            if (SetProperty(ref _result, value))
            {
                NotifyCounts();
            }
        }
    }

    public ImportFailure? CommitFailure
    {
        get => _commitFailure;
        private set => SetProperty(ref _commitFailure, value);
    }

    public int NewCount => Review?.Diff?.New ?? 0;
    public int ChangedCount => Review?.Diff?.Changed ?? 0;
    public int UnchangedCount => Review?.Diff?.Unchanged ?? 0;
    public int KeptCount => Review?.Diff?.Kept ?? 0;
    public int RejectedCount => Review?.Diff?.RejectedCells ?? 0;
    /// <summary>
    /// Actual rejected rows: the commit result's rejects once committed
    /// (including persistence-time rejects), otherwise the preview rejects.
    /// </summary>
    public int RejectRows => Result?.Rejects.Count ?? Review?.Rejects.Count ?? 0;

    public bool CanCommit =>
        Status == BatchFileStatus.Ready && Review?.CanCommit == true && Token is not null;

    /// <summary>The one-line reason shown in the file list (duplicate/blocked/result).</summary>
    public string Note => Status switch
    {
        BatchFileStatus.Duplicate => Detail ?? string.Empty,
        BatchFileStatus.Blocked or BatchFileStatus.Failed => ErrorMessage ?? string.Empty,
        BatchFileStatus.Committed => ResultText,
        _ => string.Empty,
    };

    public void SetIdentity(NotesCcIdentity identity, string? sourceSha256)
    {
        ArgumentNullException.ThrowIfNull(identity);
        Identity = identity;
        SourceSha256 = sourceSha256;
    }

    /// <summary>
    /// Clears an obsolete routing decision and preview after the stage is discarded.
    /// </summary>
    public void ResetToPending()
    {
        DuplicateOfPath = null;
        Review = null;
        Token = null;
        PreviewFailure = null;
        Detail = null;
        ErrorMessage = null;
        Status = BatchFileStatus.Pending;
    }

    public void SetGroup(
        string groupKey,
        string groupYear,
        string groupCycleCode,
        string groupCycleLabel,
        string destination)
    {
        GroupKey = groupKey;
        GroupYear = groupYear;
        GroupCycleCode = groupCycleCode;
        GroupCycleLabel = groupCycleLabel;
        Destination = destination;
    }

    public void ApplyProbeFailure(string code, string message)
    {
        Review = null;
        Token = null;
        PreviewFailure = null;
        ErrorMessage = message;
        Detail = code;
        Status = BatchFileStatus.Failed;
    }

    public void MarkBlocked(string code, string message)
    {
        Token = null;
        Review = null;
        ErrorMessage = message;
        Detail = code;
        Status = BatchFileStatus.Blocked;
    }

    public void MarkDuplicate(BatchFileItem newest, string? detail)
    {
        ArgumentNullException.ThrowIfNull(newest);
        DuplicateOfPath = newest.Path;
        Detail = detail;
        Review = null;
        Token = null;
        Status = BatchFileStatus.Duplicate;
    }

    public void ApplyPreview(
        ImportReviewReport review,
        ImportStageToken? token)
    {
        ArgumentNullException.ThrowIfNull(review);

        Review = review;
        Token = token;
        PreviewFailure = null;
        ErrorMessage = null;
        Detail = null;
        Status = review.CanCommit ? BatchFileStatus.Ready : BatchFileStatus.Blocked;
        if (!review.CanCommit)
        {
            ErrorMessage = review.Rejects.Count > 0 && review.Rejects[0].Code.Length > 0
                ? review.Rejects[0].Code
                : _localizer?.GetString("Import_ReviewBlocked") ?? "Import_ReviewBlocked";
        }
    }

    public void ApplyPreviewFailure(ImportFailure failure, string message)
    {
        ArgumentNullException.ThrowIfNull(failure);

        Review = null;
        Token = null;
        PreviewFailure = failure;
        ErrorMessage = message;
        Detail = failure.Code;
        Status = BatchFileStatus.Blocked;
    }

    public void ApplyCommitResult(ImportCommitResult result, string message)
    {
        ArgumentNullException.ThrowIfNull(result);

        Result = result;
        CommitFailure = null;
        ResultText = message;
        ErrorMessage = null;
        Token = null;
        Status = BatchFileStatus.Committed;
    }

    public void ApplyCommitFailure(ImportFailure? failure, string message)
    {
        Result = null;
        CommitFailure = failure;
        ResultText = message;
        ErrorMessage = message;
        Status = BatchFileStatus.Failed;
    }

    public void ClearStageToken() => Token = null;

    private void NotifyCounts()
    {
        OnPropertyChanged(nameof(NewCount));
        OnPropertyChanged(nameof(ChangedCount));
        OnPropertyChanged(nameof(UnchangedCount));
        OnPropertyChanged(nameof(KeptCount));
        OnPropertyChanged(nameof(RejectedCount));
        OnPropertyChanged(nameof(RejectRows));
        OnPropertyChanged(nameof(CanCommit));
    }
}
