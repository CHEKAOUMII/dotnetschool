using CommunityToolkit.Mvvm.ComponentModel;
using Pencil2.App.Services;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.ImportCenter.Absences;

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
    private ImportStageToken? _stageToken;
    private ImportFailure? _failure;
    private ImportCommitResult? _commitResult;
    private MassarAbsenceIdentity? _identity;
    private string? _sourceSha256;
    private string _groupKey = string.Empty;
    private string _groupYear = string.Empty;
    private string _groupCycleCode = string.Empty;
    private string _groupCycleLabel = string.Empty;
    private bool _isInActiveGroup;
    private DestinationSwitch? _switchTarget;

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
    internal AbsenceBatchItem? DuplicateOf { get; set; }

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
        AbsenceBatchStatus.Failed when Failure is { OutcomeConfirmed: false } => "Import_Attempt_Started",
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
        AbsenceBatchStatus.Failed => _localizer?.GetString(StatusKey) ?? "فشل",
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

    /// <summary>
    /// Header identity captured by the identity probe before any preview. Null
    /// when the probe is unavailable or refused this file (L4/unknown template).
    /// </summary>
    public MassarAbsenceIdentity? Identity
    {
        get => _identity;
        private set => SetProperty(ref _identity, value);
    }

    /// <summary>
    /// Workbook fingerprint captured by the probe. A staged preview is accepted
    /// only when its source fingerprint matches this value.
    /// </summary>
    public string? SourceSha256
    {
        get => _sourceSha256;
        private set => SetProperty(ref _sourceSha256, value);
    }

    /// <summary>(Data school year, cycle) group key from the probed destination.</summary>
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

    /// <summary>True when this file belongs to the group staged for the current destination.</summary>
    public bool IsInActiveGroup
    {
        get => _isInActiveGroup;
        set => SetProperty(ref _isInActiveGroup, value);
    }

    /// <summary>
    /// Destination this file belongs to when it differs from the session —
    /// either synthesized from the probed group or taken from a preview
    /// failure's <see cref="ImportFailure.Switch"/>.
    /// </summary>
    public DestinationSwitch? SwitchTarget
    {
        get => _switchTarget;
        set
        {
            if (SetProperty(ref _switchTarget, value))
            {
                OnPropertyChanged(nameof(TargetText));
                OnPropertyChanged(nameof(HasTargetGuidance));
            }
        }
    }

    /// <summary>Readable destination guidance (switch target preferred over probed group).</summary>
    public string TargetText
    {
        get
        {
            string year = SwitchTarget?.TargetSchoolYear ?? GroupYear;
            string label = SwitchTarget?.TargetCycleLabelAr ?? GroupCycleLabel;
            if (string.IsNullOrWhiteSpace(year) && string.IsNullOrWhiteSpace(label))
            {
                label = GroupCycleCode;
            }

            year = year?.Trim() ?? string.Empty;
            label = label?.Trim() ?? string.Empty;
            if (year.Length == 0)
            {
                return label;
            }

            if (label.Length == 0)
            {
                return year;
            }

            return _localizer?.GetString("Import_Switch_Target", year, label) ?? $"{year} · {label}";
        }
    }

    public bool HasTargetGuidance => TargetText.Length > 0;

    public void SetIdentity(MassarAbsenceIdentity identity, string? sourceSha256)
    {
        ArgumentNullException.ThrowIfNull(identity);
        Identity = identity;
        SourceSha256 = sourceSha256;
    }

    public void SetGroup(string groupKey, string groupYear, string groupCycleCode, string groupCycleLabel)
    {
        GroupKey = groupKey;
        GroupYear = groupYear;
        GroupCycleCode = groupCycleCode;
        GroupCycleLabel = groupCycleLabel;
        OnPropertyChanged(nameof(TargetText));
        OnPropertyChanged(nameof(HasTargetGuidance));
    }
}
