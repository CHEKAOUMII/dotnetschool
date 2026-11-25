using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Mvvm;
using Pencil2.Application.Students;

namespace Pencil2.App.Students;

public sealed class StudentFileCorrectionEditorViewModel : PageViewModel
{
    private readonly Func<Task> _onConfirm;
    private readonly Action _onCancel;
    private bool _proposedIsPresent;

    public StudentFileCorrectionEditorViewModel(
        ICommandErrorSink errorSink,
        StudentFileCorrectionSnapshot snapshot,
        Func<Task> onConfirm,
        Action onCancel)
        : base(errorSink)
    {
        Snapshot = snapshot ?? throw new ArgumentNullException(nameof(snapshot));
        _onConfirm = onConfirm ?? throw new ArgumentNullException(nameof(onConfirm));
        _onCancel = onCancel ?? throw new ArgumentNullException(nameof(onCancel));

        _proposedIsPresent = snapshot.Exists ? !snapshot.IsPresent.GetValueOrDefault() : true;

        ConfirmCommand = GuardedCommand(_ => _onConfirm());
        CancelCommand = GuardedSyncCommand(_onCancel);
    }

    public StudentFileCorrectionSnapshot Snapshot { get; }
    public int StudentId => Snapshot.StudentId;
    public string StudentCode => Snapshot.StudentCode;
    public string StudentName => Snapshot.StudentName;
    public string SchoolYear => Snapshot.SchoolYear;
    public string CycleCode => Snapshot.CycleCode;
    public string DocKey => Snapshot.DocKey;
    public bool Exists => Snapshot.Exists;

    public bool ProposedIsPresent
    {
        get => _proposedIsPresent;
        set
        {
            if (SetProperty(ref _proposedIsPresent, value))
            {
                OnPropertyChanged(nameof(ProposedStatusText));
                OnPropertyChanged(nameof(ProposedIsAbsent));
            }
        }
    }

    public bool ProposedIsAbsent
    {
        get => !_proposedIsPresent;
        set
        {
            if (value)
            {
                ProposedIsPresent = false;
            }
        }
    }

    public string OldStatusText => Snapshot.Exists
        ? (Snapshot.IsPresent.GetValueOrDefault() ? "مسلمة (حاضرة)" : "غير مسلمة (غائبة)")
        : "غير مسجلة (غير مدرجة)";

    public string ExistingStatusText => Snapshot.Exists
        ? "وثيقة مسجلة سابقاً (تعديل استثنائي لحالة الوثيقة)"
        : "وثيقة غير مسجلة سابقاً (إضافة خلية جديدة مدروسة)";

    public string ProposedStatusText => ProposedIsPresent ? "مسلمة (حاضرة)" : "غير مسلمة (غائبة)";

    public ICommand ConfirmCommand { get; }
    public ICommand CancelCommand { get; }

    public string DescribeChanges()
    {
        if (Snapshot.Exists && Snapshot.IsPresent == ProposedIsPresent)
        {
            return "لا توجد تغييرات مدخلة.";
        }

        return Snapshot.Exists
            ? $"• حالة الوثيقة [{DocKey}]: من [{OldStatusText}] إلى [{ProposedStatusText}]"
            : $"• إضافة وثيقة جديدة [{DocKey}] بحالة [{ProposedStatusText}]";
    }
}
