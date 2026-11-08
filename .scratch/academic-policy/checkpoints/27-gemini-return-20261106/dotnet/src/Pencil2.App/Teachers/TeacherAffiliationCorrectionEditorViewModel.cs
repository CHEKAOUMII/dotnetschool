using CommunityToolkit.Mvvm.ComponentModel;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Teachers;

namespace Pencil2.App.Teachers;

public sealed class TeacherAffiliationCorrectionEditorViewModel : ObservableObject
{
    private int _teacherId;
    private string _teacherFullName = string.Empty;
    private string _schoolYear = string.Empty;
    private string _cycleCode = string.Empty;
    private bool _exists;
    private AffiliationSource? _source;
    private bool _currentIsActive;
    private string? _currentNote;
    private string _currentStateHash = string.Empty;

    private bool _proposedShouldExist;
    private bool _proposedIsActive;
    private string? _proposedNote;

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

    public AffiliationSource? Source
    {
        get => _source;
        private set
        {
            if (SetProperty(ref _source, value))
            {
                OnPropertyChanged(nameof(IsMinistry));
                OnPropertyChanged(nameof(CanModify));
            }
        }
    }

    public bool IsMinistry => Source == AffiliationSource.Ministry;

    public bool CanModify => !IsMinistry;

    public bool CurrentIsActive
    {
        get => _currentIsActive;
        private set => SetProperty(ref _currentIsActive, value);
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

    public bool ProposedShouldExist
    {
        get => _proposedShouldExist;
        set
        {
            if (SetProperty(ref _proposedShouldExist, value))
            {
                OnPropertyChanged(nameof(HasChanges));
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
                OnPropertyChanged(nameof(HasChanges));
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
            }
        }
    }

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
        Source = snapshot.Source;
        CurrentIsActive = snapshot.IsActive;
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

        OnPropertyChanged(nameof(HasChanges));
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
            reason);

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
        return $"تعديل الانتماء اليدوي: نشط ({oldActive} ← {newActive})، ملاحظة ({oldNote} ← {newNote}).";
    }
}
