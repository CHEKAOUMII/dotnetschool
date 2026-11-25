using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Mvvm;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Lookups;

namespace Pencil2.App.Teachers;

public sealed class TeacherAssignmentCorrectionEditorViewModel : PageViewModel
{
    private int _assignmentId;
    private int _teacherId;
    private string _teacherName = string.Empty;
    private string _schoolYear = string.Empty;
    private string _sessionCycle = string.Empty;
    private string _sourceCycleCode = string.Empty;
    private string _currentLevelSection = string.Empty;
    private string _currentSubject = string.Empty;
    private string _currentConfidence = string.Empty;
    private string _currentDecisionSource = string.Empty;
    private bool _currentIsActive;
    private string _currentStateHash = string.Empty;

    private string _proposedConfidence = string.Empty;
    private string _proposedTargetCycleCode = string.Empty;

    public TeacherAssignmentCorrectionEditorViewModel(ICommandErrorSink errorSink)
        : base(errorSink)
    {
        ConfirmCommand = GuardedCommand(_ => Task.CompletedTask, () => HasChanges);
        CancelCommand = GuardedSyncCommand(() => { });
    }

    public TeacherAssignmentCorrectionEditorViewModel(
        ICommandErrorSink errorSink,
        AssignmentCorrectionSnapshot snapshot,
        Func<Task> onConfirm,
        Action onCancel)
        : this(errorSink, snapshot, snapshot?.Assignment?.CycleCode ?? string.Empty, onConfirm, onCancel, null)
    {
    }

    public TeacherAssignmentCorrectionEditorViewModel(
        ICommandErrorSink errorSink,
        AssignmentCorrectionSnapshot snapshot,
        string sessionCycle,
        Func<Task> onConfirm,
        Action onCancel,
        string? targetCycleCode = null)
        : base(errorSink)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(onConfirm);
        ArgumentNullException.ThrowIfNull(onCancel);

        ConfirmCommand = GuardedCommand(_ => onConfirm(), () => HasChanges);
        CancelCommand = GuardedSyncCommand(onCancel);
        Initialize(snapshot, sessionCycle, targetCycleCode);
    }

    public IAsyncRelayCommand ConfirmCommand { get; private set; }
    public IRelayCommand CancelCommand { get; private set; }

    public int AssignmentId
    {
        get => _assignmentId;
        private set => SetProperty(ref _assignmentId, value);
    }

    public int TeacherId
    {
        get => _teacherId;
        private set => SetProperty(ref _teacherId, value);
    }

    public string TeacherName
    {
        get => _teacherName;
        private set => SetProperty(ref _teacherName, value);
    }

    public string SchoolYear
    {
        get => _schoolYear;
        private set => SetProperty(ref _schoolYear, value);
    }

    public string SessionCycle
    {
        get => _sessionCycle;
        private set => SetProperty(ref _sessionCycle, value);
    }

    public string SourceCycleCode
    {
        get => _sourceCycleCode;
        private set => SetProperty(ref _sourceCycleCode, value);
    }

    public string CurrentLevelSection
    {
        get => _currentLevelSection;
        private set => SetProperty(ref _currentLevelSection, value);
    }

    public string CurrentSubject
    {
        get => _currentSubject;
        private set => SetProperty(ref _currentSubject, value);
    }

    public string CurrentConfidence
    {
        get => _currentConfidence;
        private set
        {
            if (SetProperty(ref _currentConfidence, value))
            {
                OnPropertyChanged(nameof(CurrentConfidenceLabel));
            }
        }
    }

    public string CurrentConfidenceLabel => ConfidenceToLabel(CurrentConfidence);

    public string CurrentDecisionSource
    {
        get => _currentDecisionSource;
        private set => SetProperty(ref _currentDecisionSource, value);
    }

    public bool CurrentIsActive
    {
        get => _currentIsActive;
        private set => SetProperty(ref _currentIsActive, value);
    }

    public string CurrentStateHash
    {
        get => _currentStateHash;
        private set => SetProperty(ref _currentStateHash, value);
    }

    public string ProposedConfidence
    {
        get => _proposedConfidence;
        set
        {
            if (SetProperty(ref _proposedConfidence, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(ProposedConfidenceLabel));
                OnPropertyChanged(nameof(ProposedIsActive));
                OnPropertyChanged(nameof(ProposedIsActiveText));
                OnPropertyChanged(nameof(HasChanges));
                ConfirmCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public string ProposedConfidenceLabel => ConfidenceToLabel(ProposedConfidence);

    public string ProposedTargetCycleCode
    {
        get => _proposedTargetCycleCode;
        set
        {
            if (SetProperty(ref _proposedTargetCycleCode, (value ?? string.Empty).Trim()))
            {
                OnPropertyChanged(nameof(IsMove));
                OnPropertyChanged(nameof(MoveWarning));
                OnPropertyChanged(nameof(HasChanges));
                ConfirmCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public bool ProposedIsActive =>
        !string.Equals(ProposedConfidence, AssignmentConfidence.Rejected, StringComparison.Ordinal);

    public string ProposedIsActiveText => ProposedIsActive ? "نشط" : "غير نشط (ملغى)";

    public bool IsMove =>
        !string.Equals(ProposedTargetCycleCode, SourceCycleCode, StringComparison.Ordinal);

    public string MoveWarning =>
        IsMove
            ? $"تنبيه نقل السلك: سيتم نقل التعيين من السلك الحالي ({SourceCycleCode}) إلى السلك المستهدف ({ProposedTargetCycleCode}). هذا الإجراء ينقل التعيين إدارياً بين الأسلاك ويترتب عليه مغادرة السلك المصدر والانضمام إلى السلك المستهدف."
            : string.Empty;

    public string ScopeNotice =>
        $"يقتصر هذا الإجراء على تعديل قرار مراجعة التعيين ونقل السلك فقط في سنة البيانات {SchoolYear}. " +
        "تبقى كافة بيانات المواد والصفوف وسجلات النقط وشهاداتها مصانة دون أي تعديل.";

    public bool HasChanges =>
        !string.Equals(ProposedConfidence, CurrentConfidence, StringComparison.Ordinal)
        || IsMove;

    public void Initialize(AssignmentCorrectionSnapshot snapshot, string sessionCycle, string? targetCycleCode = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        AssignmentId = snapshot.Assignment.Id;
        TeacherId = snapshot.Assignment.TeacherId;
        TeacherName = snapshot.TeacherName;
        SchoolYear = snapshot.Assignment.SchoolYear;
        SessionCycle = sessionCycle ?? string.Empty;
        SourceCycleCode = snapshot.Assignment.CycleCode;
        CurrentLevelSection = $"{snapshot.Assignment.LevelCode} {snapshot.Assignment.Section}".Trim();
        CurrentSubject = snapshot.Assignment.SubjectLabel ?? snapshot.Assignment.SubjectCode ?? "—";
        CurrentConfidence = snapshot.Assignment.Confidence;
        CurrentDecisionSource = snapshot.Assignment.DecisionSource;
        CurrentIsActive = snapshot.Assignment.IsActive;
        CurrentStateHash = snapshot.StateHash;

        ProposedConfidence = snapshot.Assignment.Confidence;
        ProposedTargetCycleCode = !string.IsNullOrWhiteSpace(targetCycleCode)
            ? targetCycleCode.Trim()
            : snapshot.Assignment.CycleCode;

        OnPropertyChanged(nameof(CurrentConfidenceLabel));
        OnPropertyChanged(nameof(ProposedConfidenceLabel));
        OnPropertyChanged(nameof(ProposedIsActive));
        OnPropertyChanged(nameof(ProposedIsActiveText));
        OnPropertyChanged(nameof(IsMove));
        OnPropertyChanged(nameof(MoveWarning));
        OnPropertyChanged(nameof(HasChanges));
        ConfirmCommand.NotifyCanExecuteChanged();
    }

    public void BindCommands(Func<Task> onConfirm, Action onCancel)
    {
        ArgumentNullException.ThrowIfNull(onConfirm);
        ArgumentNullException.ThrowIfNull(onCancel);
        ConfirmCommand = GuardedCommand(_ => onConfirm(), () => HasChanges);
        CancelCommand = GuardedSyncCommand(onCancel);
    }

    public AssignmentCorrectionRequest CreateRequest(string reason) =>
        new(
            AssignmentId,
            SchoolYear,
            SourceCycleCode,
            ProposedTargetCycleCode,
            CurrentStateHash,
            ProposedConfidence,
            reason);

    public AssignmentCorrectionRequest? BuildRequest(string reason = "") =>
        HasChanges ? CreateRequest(reason) : null;

    public string BuildConfirmMessage(string sessionCycle) =>
        $"تصحيح تعيين الأستاذ {TeacherName} (تعيين رقم {AssignmentId}) للسنة {SchoolYear}. " +
        $"سلك الجلسة: {sessionCycle}، السلك الحالي: {SourceCycleCode}، السلك المستهدف: {ProposedTargetCycleCode}.";

    public string BuildConfirmDetail()
    {
        string oldConf = ConfidenceToLabel(CurrentConfidence);
        string newConf = ConfidenceToLabel(ProposedConfidence);
        string moveSentence = IsMove
            ? $" نقل التعيين من السلك ({SourceCycleCode}) إلى السلك ({ProposedTargetCycleCode})."
            : string.Empty;
        string activeSentence = ProposedIsActive ? "التعيين نشط." : "التعيين ملغى/غير نشط.";

        return $"تعديل حالة التعيين: ({oldConf} ← {newConf}).{moveSentence} {activeSentence}";
    }

    public string DescribeChanges() => BuildConfirmDetail();

    public static string ConfidenceToLabel(string? confidence) => confidence switch
    {
        AssignmentConfidence.Confirmed => "مؤكد",
        AssignmentConfidence.ReviewRequired => "يحتاج مراجعة",
        AssignmentConfidence.Rejected => "مرفوض",
        _ => confidence ?? "—",
    };
}
