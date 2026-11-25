using CommunityToolkit.Mvvm.ComponentModel;
using Pencil2.App.Services;
using Pencil2.Application.ImportCenter;

namespace Pencil2.App.ImportCenter;

public enum AbsenceBatchStatus
{
    Pending,
    Ready,
    Blocked,
    Duplicate,
    Committed,
    Failed,
    Skipped,
}

public sealed class AbsenceBatchItem : ObservableObject
{
    private readonly ILocalizer? _localizer;
    private AbsenceBatchStatus _status = AbsenceBatchStatus.Pending;
    private string _layout = string.Empty;
    private string _className = string.Empty;
    private string _month = string.Empty;
    private int _validCount;
    private int _rejectedCount;
    private string? _note;
    private ImportReviewReport? _review;
    private IReadOnlyList<ImportRow> _rows = Array.Empty<ImportRow>();
    private ImportStageToken? _stageToken;
    private ImportFailure? _failure;
    private ImportCommitResult? _commitResult;

    public AbsenceBatchItem(string path, DateTime modifiedTimeUtc, ILocalizer? localizer = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        Path = path;
        FileName = System.IO.Path.GetFileName(path);
        ModifiedTimeUtc = modifiedTimeUtc;
        _localizer = localizer;
    }

    public string Path { get; }
    public string FileName { get; }
    public DateTime ModifiedTimeUtc { get; }

    public string Layout
    {
        get => _layout;
        set => SetProperty(ref _layout, value);
    }

    public string ClassName
    {
        get => _className;
        set => SetProperty(ref _className, value);
    }

    public string Month
    {
        get => _month;
        set => SetProperty(ref _month, value);
    }

    public int ValidCount
    {
        get => _validCount;
        set => SetProperty(ref _validCount, value);
    }

    public int RejectedCount
    {
        get => _rejectedCount;
        set => SetProperty(ref _rejectedCount, value);
    }

    public string? Note
    {
        get => _note;
        set => SetProperty(ref _note, value);
    }

    public AbsenceBatchStatus Status
    {
        get => _status;
        set
        {
            if (SetProperty(ref _status, value))
            {
                OnPropertyChanged(nameof(StatusKey));
                OnPropertyChanged(nameof(StatusText));
                OnPropertyChanged(nameof(CanCommit));
                OnPropertyChanged(nameof(IsReady));
            }
        }
    }

    public string StatusKey => Status switch
    {
        AbsenceBatchStatus.Ready => "Import_Batch_Status_Ready",
        AbsenceBatchStatus.Blocked => "Import_Batch_Status_Blocked",
        AbsenceBatchStatus.Duplicate => "Import_Batch_Status_Duplicate",
        AbsenceBatchStatus.Committed => "Import_Batch_Status_Committed",
        AbsenceBatchStatus.Failed => "Import_Batch_Status_Failed",
        AbsenceBatchStatus.Skipped => "Import_Batch_Status_Skipped",
        _ => "Import_Batch_Status_Pending",
    };

    public string StatusText => Status switch
    {
        AbsenceBatchStatus.Ready => _localizer?.GetString("Import_Batch_Status_Ready") ?? "جاهز",
        AbsenceBatchStatus.Blocked => _localizer?.GetString("Import_Batch_Status_Blocked") ?? "مرفوض",
        AbsenceBatchStatus.Duplicate => _localizer?.GetString("Import_Batch_Status_Duplicate") ?? "مكرر",
        AbsenceBatchStatus.Committed => _localizer?.GetString("Import_Batch_Status_Committed") ?? "تم الاستيراد",
        AbsenceBatchStatus.Failed => _localizer?.GetString("Import_Batch_Status_Failed") ?? "فشل",
        AbsenceBatchStatus.Skipped => "تم التجاهل",
        _ => _localizer?.GetString("Import_Batch_Status_Pending") ?? "قيد الانتظار",
    };

    public bool CanCommit => Status == AbsenceBatchStatus.Ready && StageToken != null && Review?.CanCommit == true;
    public bool IsReady => Status == AbsenceBatchStatus.Ready;

    public ImportReviewReport? Review
    {
        get => _review;
        set => SetProperty(ref _review, value);
    }

    public IReadOnlyList<ImportRow> Rows
    {
        get => _rows;
        set => SetProperty(ref _rows, value);
    }

    public ImportStageToken? StageToken
    {
        get => _stageToken;
        set
        {
            if (SetProperty(ref _stageToken, value))
            {
                OnPropertyChanged(nameof(CanCommit));
            }
        }
    }

    public ImportFailure? Failure
    {
        get => _failure;
        set => SetProperty(ref _failure, value);
    }

    public ImportCommitResult? CommitResult
    {
        get => _commitResult;
        set => SetProperty(ref _commitResult, value);
    }
}
