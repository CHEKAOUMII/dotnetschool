using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Mvvm;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Teachers;

namespace Pencil2.App.Teachers;

public sealed class TeacherAffiliationCorrectionEditorViewModel : PageViewModel
{
    private int _teacherId;
    private string _teacherFullName = string.Empty;
    private string _schoolYear = string.Empty;
    private string _cycleCode = string.Empty;
    private bool _exists;
    private int? _id;
    private AffiliationSource? _source;
    private bool _currentIsActive;
    private string? _currentReason;
    private string? _currentNote;
    private string _currentStateHash = string.Empty;

    private bool _proposedShouldExist;
    private bool _proposedIsActive;
    private string? _proposedNote;

    public TeacherAffiliationCorrectionEditorViewModel(ICommandErrorSink errorSink)
        : base(errorSink)
    {
        ConfirmCommand = GuardedCommand(_ => Task.CompletedTask, () => HasChanges);
        CancelCommand = GuardedSyncCommand(() => { });
    }

    public TeacherAffiliationCorrectionEditorViewModel(
        ICommandErrorSink errorSink,
        AffiliationCorrectionSnapshot snapshot,
        Func<Task> onConfirm,
        Action onCancel,
        bool isRemoval = false)
        : base(errorSink)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(onConfirm);
        ArgumentNullException.ThrowIfNull(onCancel);

        ConfirmCommand = GuardedCommand(_ => onConfirm(), () => HasChanges);
        CancelCommand = GuardedSyncCommand(onCancel);
        Initialize(snapshot, isRemoval);
    }

    public IAsyncRelayCommand ConfirmCommand { get; private set; }
    public IRelayCommand CancelCommand { get; private set; }

    public int TeacherId
    {
        get => _teacherId;
        private set => SetProperty(ref _teacherId, value);
    }

    public string TeacherFullName
    {
        get => _teacherFullName;
        private set => SetProperty(ref _teacherFullName, value);
    }

    public string SchoolYear
    {
        get => _schoolYear;
        private set => SetProperty(ref _schoolYear, value);
    }

    public string CycleCode
    {
        get => _cycleCode;
        private set => SetProperty(ref _cycleCode, value);
    }

    public bool Exists
    {
        get => _exists;
        private set => SetProperty(ref _exists, value);
    }

    public int? Id
    {
        get => _id;
        private set => SetProperty(ref _id, value);
    }

    public AffiliationSource? Source
    {
        get => _source;
        private set
        {
            if (SetProperty(ref _source, value))
            {
                OnPropertyChanged(nameof(IsMinistry));
                OnPropertyChanged(nameof(CanModify));
                OnPropertyChanged(nameof(SourceLabel));
            }
        }
    }

    public string SourceLabel => Source switch
    {
        AffiliationSource.Ministry => "وزاري (رسمي)",
        AffiliationSource.Manual => "يدوي (إداري)",
        _ => "غير مسجل",
    };

    public bool IsMinistry => Source == AffiliationSource.Ministry;

    public bool CanModify => !IsMinistry;

    public bool CurrentIsActive
    {
        get => _currentIsActive;
        private set => SetProperty(ref _currentIsActive, value);
    }

    public string? CurrentReason
    {
        get => _currentReason;
        private set => SetProperty(ref _currentReason, value);
    }

    public string? CurrentNote
    {
        get => _currentNote;
        private set => SetProperty(ref _currentNote, value);
    }

    public string CurrentStateHash
    {
        get => _currentStateHash;
        private set => SetProperty(ref _currentStateHash, value);
    }

    public string OldStatusText => Exists
        ? (CurrentIsActive ? "نشط" : "غير نشط")
        : "غير مسجل (انتماء غير مدرج)";

    public string OldNoteText => string.IsNullOrWhiteSpace(CurrentNote) ? "—" : CurrentNote;

    public string OldReasonText => string.IsNullOrWhiteSpace(CurrentReason) ? "—" : CurrentReason;

    public bool ProposedShouldExist
    {
        get => _proposedShouldExist;
        set
        {
            if (SetProperty(ref _proposedShouldExist, value))
            {
                OnPropertyChanged(nameof(ProposedStatusText));
                OnPropertyChanged(nameof(HasChanges));
                ConfirmCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public bool ProposedIsActive
    {
        get => _proposedIsActive;
        set
        {
            if (SetProperty(ref _proposedIsActive, value))
            {
                OnPropertyChanged(nameof(ProposedStatusText));
                OnPropertyChanged(nameof(HasChanges));
                ConfirmCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public string? ProposedNote
    {
        get => _proposedNote;
        set
        {
            if (SetProperty(ref _proposedNote, value))
            {
                OnPropertyChanged(nameof(HasChanges));
                ConfirmCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public string ProposedStatusText
    {
        get
        {
            if (!ProposedShouldExist)
            {
                return "حذف الانتماء اليدوي كلياً";
            }
            return ProposedIsActive ? "نشط" : "غير نشط";
        }
    }

    public string ScopeNotice =>
        $"يقتصر هذا التعديل الاستثنائي على هذا الانتماء فقط في سنة البيانات {SchoolYear}. " +
        "لا يتم حذف سجل الأستاذ أو تعديل بياناته الأساسية، وتبقى السجلات الوزارية مصانة دون مساس.";

    public string MinistryWarning { get; } =
        "هذا الانتماء ذو مصدر وزاري رسمي ولا يمكن تعديله أو حذفه استثنائياً.";

    public bool HasChanges
    {
        get
        {
            if (IsMinistry)
            {
                return false;
            }

            if (!Exists)
            {
                return ProposedShouldExist;
            }

            if (!ProposedShouldExist)
            {
                return true;
            }

            return ProposedIsActive != CurrentIsActive
                || !string.Equals(ProposedNote, CurrentNote, StringComparison.Ordinal);
        }
    }

    public void Initialize(AffiliationCorrectionSnapshot snapshot, bool isRemoval = false)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        TeacherId = snapshot.TeacherId;
        TeacherFullName = snapshot.TeacherFullName;
        SchoolYear = snapshot.SchoolYear;
        CycleCode = snapshot.CycleCode;
        Exists = snapshot.Exists;
        Id = snapshot.Id;
        Source = snapshot.Source;
        CurrentIsActive = snapshot.IsActive;
        CurrentReason = snapshot.Reason;
        CurrentNote = snapshot.Note;
        CurrentStateHash = snapshot.StateHash;

        if (isRemoval)
        {
            ProposedShouldExist = false;
            ProposedIsActive = snapshot.IsActive;
            ProposedNote = snapshot.Note;
        }
        else if (!snapshot.Exists)
        {
            ProposedShouldExist = true;
            ProposedIsActive = true;
            ProposedNote = null;
        }
        else
        {
            ProposedShouldExist = true;
            ProposedIsActive = snapshot.IsActive;
            ProposedNote = snapshot.Note;
        }

        OnPropertyChanged(nameof(OldStatusText));
        OnPropertyChanged(nameof(OldNoteText));
        OnPropertyChanged(nameof(OldReasonText));
        OnPropertyChanged(nameof(ProposedStatusText));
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

    public AffiliationCorrectionRequest CreateRequest(string reason) =>
        new(
            TeacherId,
            SchoolYear,
            CycleCode,
            CurrentStateHash,
            ProposedShouldExist,
            ProposedNote,
            ProposedIsActive,
            reason,
            Id);

    public AffiliationCorrectionRequest? BuildRequest(string reason = "") =>
        HasChanges ? CreateRequest(reason) : null;

    public string BuildConfirmMessage() =>
        $"تصحيح انتماء الأستاذ {TeacherFullName} (رقم {TeacherId}) للسنة {SchoolYear}، السلك {CycleCode}.";

    public string BuildConfirmDetail()
    {
        if (!Exists && ProposedShouldExist)
        {
            return $"إضافة انتماء يدوي جديد: نشط = {(ProposedIsActive ? "نعم" : "لا")}، ملاحظة = {ProposedNote ?? "—"}.";
        }

        if (Exists && !ProposedShouldExist)
        {
            return $"حذف الانتماء اليدوي الحالي للسلك {CycleCode}.";
        }

        string oldActive = CurrentIsActive ? "نعم" : "لا";
        string newActive = ProposedIsActive ? "نعم" : "لا";
        string oldNote = string.IsNullOrWhiteSpace(CurrentNote) ? "—" : CurrentNote;
        string newNote = string.IsNullOrWhiteSpace(ProposedNote) ? "—" : ProposedNote;
        return $"تعديل الانتماء اليدوي: نشط ({oldActive} ← {newActive})، ملاحظة ({oldNote} ← {newNote}). سبب الانتماء اليدوي الأصلي ({OldReasonText}) غير قابل للتعديل.";
    }

    public string DescribeChanges() => BuildConfirmDetail();
}
