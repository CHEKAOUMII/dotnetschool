using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Mvvm;
using Pencil2.Application.Grades;
using Pencil2.Domain.Common;

namespace Pencil2.App.Grades;

public sealed class GradeTeacherCorrectionEditorViewModel : PageViewModel
{
    private EligibleTeacherOption? selectedTeacher;

    public GradeTeacherCorrectionEditorViewModel(
        ICommandErrorSink errorSink,
        GradeTeacherCorrectionSnapshot snapshot,
        IReadOnlyList<EligibleTeacherOption> availableTeachers,
        Func<Task> onConfirm,
        Action onCancel)
        : base(errorSink)
    {
        Snapshot = snapshot;
        AvailableTeachers = new ObservableCollection<EligibleTeacherOption>(availableTeachers);
        if (snapshot.TeacherId.HasValue && snapshot.TeacherId.Value > 0)
        {
            selectedTeacher = AvailableTeachers.FirstOrDefault(t => t.TeacherId == snapshot.TeacherId.Value);
        }

        ConfirmCommand = GuardedCommand(_ => onConfirm(), () => HasSelectedTeacher);
        CancelCommand = GuardedSyncCommand(onCancel);
    }

    public GradeTeacherCorrectionSnapshot Snapshot { get; }
    public ObservableCollection<EligibleTeacherOption> AvailableTeachers { get; }

    public int GradeId => Snapshot.GradeId;
    public string StudentCode => Snapshot.StudentCode;
    public string StudentName => Snapshot.StudentName;
    public string Subject => Snapshot.Subject;
    public string? Semester => Snapshot.Semester;
    public string? Section => Snapshot.Section;
    public string AssessmentText => Pencil2.Application.ImportCenter.NotesCc.NotesCcAssessments
        .ResolveCode(Snapshot.Assessment)?.HeaderAr ?? "تقييم غير محدد";

    public int? OldTeacherId => Snapshot.TeacherId;
    public string OldTeacherName => string.IsNullOrWhiteSpace(Snapshot.TeacherName) ? "غير محدد" : Snapshot.TeacherName;
    public string OldResolution => string.IsNullOrWhiteSpace(Snapshot.TeacherResolution) ? "غير محدد" : Snapshot.TeacherResolution;
    public string OldTeacherText => $"الأستاذ الحالي: {OldTeacherName} (معرف: {OldTeacherId?.ToString(CultureInfo.InvariantCulture) ?? "—"}) [{OldResolution}]";

    public EligibleTeacherOption? SelectedTeacher
    {
        get => selectedTeacher;
        set
        {
            if (SetProperty(ref selectedTeacher, value))
            {
                OnPropertyChanged(nameof(HasSelectedTeacher));
                OnPropertyChanged(nameof(SelectedTeacherDisplayName));
                ConfirmCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public bool HasSelectedTeacher => SelectedTeacher is not null && SelectedTeacher.TeacherId > 0;
    public string SelectedTeacherDisplayName => SelectedTeacher?.DisplayName ?? string.Empty;

    public string WarningNotice { get; } =
        "تنبيه: تصحيح هوية الأستاذ لهذه النقطة التاريخية لا يغير النقطة العددية أو سجل الغياب، وتبقى سجلات الإصدارات السابقة محفوظة دون تغيير. قد تتغير بيانات الأستاذ في الكشوف والوثائق اللاحقة.";

    public IAsyncRelayCommand ConfirmCommand { get; }
    public IRelayCommand CancelCommand { get; }
}
