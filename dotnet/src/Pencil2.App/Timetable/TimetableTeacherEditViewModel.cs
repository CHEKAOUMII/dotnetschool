using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Services;
using Pencil2.Application.Timetable;

namespace Pencil2.App.Timetable;

public sealed record SubjectOption(
    string? SubjectCode,
    string SubjectName,
    string SourceName,
    bool IsResolved)
{
    public string DisplayText => IsResolved
        ? $"{SubjectName} ({SubjectCode})"
        : $"{SubjectName} [غير معرّف]";

    public override string ToString() => DisplayText;
}

/// <summary>
/// ViewModel for adding, editing, and deleting a timetable lesson for a teacher.
/// Enforces subject mapping preservation, subgroup selection, validated room entry,
/// and half-day duration constraints.
/// </summary>
public sealed class TimetableTeacherEditViewModel : ObservableObject
{
    private readonly ITimetableWorkspace _workspace;
    private readonly TimetableActivity? _existingActivity;
    private readonly ICommandErrorSink? _errorSink;
    private readonly IMessageService? _messages;
    private readonly Func<bool>? _confirmDelete;

    private string _selectedDay;
    private DayPeriod _selectedPeriod;
    private string _selectedStartSlot;
    private int _duration = 1;

    private SubjectOption? _selectedSubject;
    private string _customSubjectName = string.Empty;

    private string _selectedClass = string.Empty;
    private string _selectedSubgroup = string.Empty;
    private string _customStudentsLabel = string.Empty;

    private string _selectedRoom = string.Empty;
    private bool _isNewRoom;
    private string _newRoomLabel = string.Empty;
    private bool _isDeleteInProgress;
    private bool _isClosed;
    private CancellationTokenSource? _deleteConfirmCts;

    public string TeacherKey { get; }
    public string TeacherDisplayName { get; }
    public TeacherIdentity? Teacher { get; }

    public bool IsNew => _existingActivity is null;
    public bool CanDelete => !IsNew;
    public string DialogTitle => IsNew ? "إضافة حصة جديدة" : "تعديل الحصة";

    public ObservableCollection<string> AvailableDays { get; } = new(TimetableDays.StandardDays);
    public ObservableCollection<DayPeriod> AvailablePeriods { get; } = new([DayPeriod.Morning, DayPeriod.Afternoon]);
    public ObservableCollection<string> AvailableSlots { get; } = new(["H1", "H2", "H3", "H4"]);
    public ObservableCollection<int> AvailableDurations { get; } = new([1, 2, 3, 4]);

    public ObservableCollection<SubjectOption> AvailableSubjects { get; } = new();
    public ObservableCollection<string> AvailableClasses { get; } = new();
    public ObservableCollection<string> AvailableSubgroups { get; } = new(["القسم بأكمله", "G1", "G2"]);
    public ObservableCollection<string> AvailableRooms { get; } = new();
    public ObservableCollection<string> ValidationErrors { get; } = new();

    public event Action<bool>? RequestClose;

    public IRelayCommand SaveCommand { get; }
    public IAsyncRelayCommand DeleteCommand { get; }
    public IRelayCommand CancelCommand { get; }

    public TimetableTeacherEditViewModel(
        ITimetableWorkspace workspace,
        string teacherKey,
        TeacherIdentity? teacher = null,
        TimetableActivity? existingActivity = null,
        IReadOnlyList<SubjectIdentity>? referenceSubjects = null,
        IReadOnlyList<string>? referenceClasses = null,
        IReadOnlyList<string>? referenceRooms = null,
        string? initialDay = null,
        DayPeriod? initialPeriod = null,
        string? initialSlot = null,
        ICommandErrorSink? errorSink = null,
        IMessageService? messages = null,
        Func<bool>? confirmDelete = null)
    {
        _workspace = workspace ?? throw new ArgumentNullException(nameof(workspace));
        TeacherKey = (teacherKey ?? string.Empty).Trim();
        Teacher = teacher ?? (existingActivity?.Teacher);
        TeacherDisplayName = Teacher?.GetSafeDisplayName() ?? (string.IsNullOrWhiteSpace(TeacherKey) ? "الأستاذ" : TeacherKey);
        _existingActivity = existingActivity;
        _errorSink = errorSink;
        _messages = messages;
        _confirmDelete = confirmDelete;

        SaveCommand = PageViewModel.CreateGuardedSyncCommand(_errorSink, Save, CanExecuteSave);
        DeleteCommand = PageViewModel.CreateGuardedAsyncCommand(_errorSink, DeleteAsync, CanExecuteDelete);
        CancelCommand = PageViewModel.CreateGuardedSyncCommand(_errorSink, Cancel);

        // Populate Subjects
        var knownSubjects = new List<SubjectOption>();
        if (referenceSubjects is not null)
        {
            foreach (SubjectIdentity s in referenceSubjects)
            {
                knownSubjects.Add(new SubjectOption(s.SubjectCode, s.SubjectName, s.SourceName, s.IsResolved));
            }
        }
        else
        {
            // Extract from draft document
            var docSubjects = _workspace.DraftDocument.Activities
                .Select(a => a.Subject)
                .Where(s => s is not null)
                .DistinctBy(s => s.SubjectCode ?? s.SubjectName)
                .ToList();

            foreach (SubjectIdentity s in docSubjects)
            {
                knownSubjects.Add(new SubjectOption(s.SubjectCode, s.SubjectName, s.SourceName, s.IsResolved));
            }
        }

        foreach (SubjectOption opt in knownSubjects.OrderBy(s => s.SubjectName, StringComparer.OrdinalIgnoreCase))
        {
            AvailableSubjects.Add(opt);
        }

        // Populate Classes
        var classes = referenceClasses ?? _workspace.GetKnownClasses();
        foreach (string c in classes)
        {
            AvailableClasses.Add(c);
        }

        // Populate Rooms
        var rooms = referenceRooms ?? _workspace.GetKnownRooms();
        foreach (string r in rooms)
        {
            AvailableRooms.Add(r);
        }

        // Initialize state
        if (_existingActivity is not null)
        {
            _selectedDay = _existingActivity.Span.Day;
            _selectedPeriod = _existingActivity.Span.Period;
            _selectedStartSlot = _existingActivity.Span.StartSlot;
            _duration = _existingActivity.Span.Duration;

            // Subject
            SubjectOption? match = AvailableSubjects.FirstOrDefault(s =>
                (s.SubjectCode is not null && string.Equals(s.SubjectCode, _existingActivity.Subject.SubjectCode, StringComparison.OrdinalIgnoreCase))
                || string.Equals(s.SubjectName, _existingActivity.Subject.SubjectName, StringComparison.OrdinalIgnoreCase));

            if (match is not null)
            {
                _selectedSubject = match;
            }
            else
            {
                var customOpt = new SubjectOption(
                    _existingActivity.Subject.SubjectCode,
                    _existingActivity.Subject.SubjectName,
                    _existingActivity.Subject.SourceName,
                    _existingActivity.Subject.IsResolved);
                AvailableSubjects.Insert(0, customOpt);
                _selectedSubject = customOpt;
            }

            // Students
            _customStudentsLabel = _existingActivity.StudentsLabel;
            if (_existingActivity.StudentGroups.Count == 1)
            {
                var group = _existingActivity.StudentGroups[0];
                _selectedClass = group.ClassName;
                _selectedSubgroup = string.IsNullOrWhiteSpace(group.Subgroup) ? "القسم بأكمله" : group.Subgroup;
            }
            else if (_existingActivity.Classes.Count > 0)
            {
                _selectedClass = _existingActivity.Classes[0];
                _selectedSubgroup = string.Empty;
            }

            // Room
            string roomLabel = _existingActivity.Room.OriginalLabel;
            if (AvailableRooms.Contains(roomLabel))
            {
                _selectedRoom = roomLabel;
                _isNewRoom = false;
            }
            else if (!string.IsNullOrWhiteSpace(roomLabel))
            {
                _selectedRoom = roomLabel;
                AvailableRooms.Insert(0, roomLabel);
                _isNewRoom = false;
            }
            else
            {
                _selectedRoom = string.Empty;
                _isNewRoom = false;
            }
        }
        else
        {
            _selectedDay = !string.IsNullOrWhiteSpace(initialDay) && TimetableDays.IsKnownDay(initialDay)
                ? TimetableDays.NormalizeDay(initialDay)
                : AvailableDays[0];
            _selectedPeriod = initialPeriod ?? DayPeriod.Morning;
            _selectedStartSlot = !string.IsNullOrWhiteSpace(initialSlot) ? initialSlot : "H1";
            _duration = 1;

            if (AvailableSubjects.Count > 0)
            {
                _selectedSubject = AvailableSubjects[0];
            }

            if (AvailableClasses.Count > 0)
            {
                _selectedClass = AvailableClasses[0];
                _selectedSubgroup = "القسم بأكمله";
                UpdateStudentsLabelFromSelection();
            }

            if (AvailableRooms.Count > 0)
            {
                _selectedRoom = AvailableRooms[0];
            }
        }




    }

    public string SelectedDay
    {
        get => _selectedDay;
        set => SetProperty(ref _selectedDay, value);
    }

    public DayPeriod SelectedPeriod
    {
        get => _selectedPeriod;
        set => SetProperty(ref _selectedPeriod, value);
    }

    public string SelectedStartSlot
    {
        get => _selectedStartSlot;
        set => SetProperty(ref _selectedStartSlot, value);
    }

    public int Duration
    {
        get => _duration;
        set => SetProperty(ref _duration, value);
    }

    public SubjectOption? SelectedSubject
    {
        get => _selectedSubject;
        set => SetProperty(ref _selectedSubject, value);
    }

    public string CustomSubjectName
    {
        get => _customSubjectName;
        set => SetProperty(ref _customSubjectName, value);
    }

    public string SelectedClass
    {
        get => _selectedClass;
        set
        {
            if (SetProperty(ref _selectedClass, value))
            {
                UpdateStudentsLabelFromSelection();
            }
        }
    }

    public string SelectedSubgroup
    {
        get => _selectedSubgroup;
        set
        {
            if (SetProperty(ref _selectedSubgroup, value))
            {
                UpdateStudentsLabelFromSelection();
            }
        }
    }

    public string CustomStudentsLabel
    {
        get => _customStudentsLabel;
        set => SetProperty(ref _customStudentsLabel, value);
    }

    public string SelectedRoom
    {
        get => _selectedRoom;
        set => SetProperty(ref _selectedRoom, value);
    }

    public bool IsNewRoom
    {
        get => _isNewRoom;
        set => SetProperty(ref _isNewRoom, value);
    }

    public string NewRoomLabel
    {
        get => _newRoomLabel;
        set => SetProperty(ref _newRoomLabel, value);
    }

    public string EffectiveRoomLabel
    {
        get
        {
            if (IsNewRoom)
            {
                return (NewRoomLabel ?? string.Empty).Trim();
            }
            return (SelectedRoom ?? string.Empty).Trim();
        }
    }

    public bool HasValidationErrors => ValidationErrors.Count > 0;





    private void UpdateStudentsLabelFromSelection()
    {
        if (string.IsNullOrWhiteSpace(SelectedClass))
        {
            return;
        }

        string className = SelectedClass.Trim();
        if (string.IsNullOrWhiteSpace(SelectedSubgroup) || SelectedSubgroup == "القسم بأكمله")
        {
            CustomStudentsLabel = className;
        }
        else
        {
            CustomStudentsLabel = $"{className}:{SelectedSubgroup.Trim()}";
        }
    }

    private bool CanExecuteSave() => !_isClosed && !_isDeleteInProgress;

    private bool CanExecuteDelete() => CanDelete && !_isClosed && !_isDeleteInProgress;

    private void Save()
    {
        if (!CanExecuteSave())
        {
            return;
        }

        ValidationErrors.Clear();

        // 1. Validate Subject
        SubjectIdentity subject;
        if (SelectedSubject is not null && string.IsNullOrWhiteSpace(CustomSubjectName))
        {
            subject = new SubjectIdentity(
                SelectedSubject.SubjectCode,
                SelectedSubject.SubjectName,
                SelectedSubject.SourceName,
                SelectedSubject.IsResolved ? "catalog" : "unmatched");
        }
        else if (!string.IsNullOrWhiteSpace(CustomSubjectName))
        {
            string name = CustomSubjectName.Trim();
            subject = new SubjectIdentity(null, name, name, "unmatched");
        }
        else
        {
            ValidationErrors.Add("يجب اختيار مادة أو إدخال تسمية مادة.");
            OnPropertyChanged(nameof(HasValidationErrors));
            return;
        }

        // 2. Validate Students Label
        string students = (CustomStudentsLabel ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(students))
        {
            ValidationErrors.Add("يجب تحديد القسم أو الفوج.");
            OnPropertyChanged(nameof(HasValidationErrors));
            return;
        }

        // 3. Validate Room
        string roomLabel = EffectiveRoomLabel;
        RoomIdentity room = string.IsNullOrWhiteSpace(roomLabel)
            ? RoomIdentity.Unassigned
            : RoomIdentity.Create(roomLabel);

        // 4. Validate TimetableSpan
        if (!TimetableSpan.TryCreate(SelectedDay, SelectedPeriod, SelectedStartSlot, Duration, out TimetableSpan? span, out string? spanError))
        {
            ValidationErrors.Add(spanError ?? "بيانات توقيت الحصة غير صالحة.");
            OnPropertyChanged(nameof(HasValidationErrors));
            return;
        }

        // 5. Apply Add or Edit
        TimetableApplyResult result;
        if (IsNew)
        {
            var activity = new TimetableActivity(
                id: Guid.NewGuid().ToString("N"),
                teacherKey: TeacherKey,
                subject: subject,
                studentsLabel: students,
                room: room,
                span: span!,
                teacher: Teacher);

            result = _workspace.AddLesson(activity);
        }
        else
        {
            var updatedActivity = new TimetableActivity(
                id: _existingActivity!.Id,
                teacherKey: TeacherKey,
                subject: subject,
                studentsLabel: students,
                room: room,
                span: span!,
                teacher: Teacher,
                studentGroups: string.Equals(students, _existingActivity.StudentsLabel, StringComparison.Ordinal)
                    ? _existingActivity.StudentGroups
                    : StudentGroupReference.ParseAll(students),
                sourceMetadata: _existingActivity.SourceMetadata,
                extensionData: _existingActivity.ExtensionData,
                legacyLessonExtensionData: _existingActivity.LegacyLessonExtensionData);

            result = _workspace.EditLesson(_existingActivity, updatedActivity);
        }

        if (result.Success)
        {
            _isClosed = true;
            NotifyActionCommandsCanExecuteChanged();
            RequestClose?.Invoke(true);
        }
        else
        {
            foreach (TimetableViolation v in result.ValidationResult.Violations)
            {
                if (v.Severity == ViolationSeverity.Blocking)
                {
                    ValidationErrors.Add(v.Message);
                }
            }

            if (ValidationErrors.Count == 0 && !string.IsNullOrWhiteSpace(result.ErrorMessage))
            {
                ValidationErrors.Add(result.ErrorMessage);
            }

            OnPropertyChanged(nameof(HasValidationErrors));
        }
    }

    private async Task DeleteAsync(CancellationToken _)
    {
        if (_existingActivity is null || _isClosed || _isDeleteInProgress)
        {
            return;
        }

        _isDeleteInProgress = true;
        CancellationTokenSource? confirmCts = null;
        NotifyActionCommandsCanExecuteChanged();
        try
        {
            if (_confirmDelete is not null)
            {
                if (!_confirmDelete())
                {
                    return;
                }
            }
            else if (_messages is not null)
            {
                // A repeated command invocation must not cancel the open editor's confirmation.
                confirmCts = new CancellationTokenSource();
                _deleteConfirmCts = confirmCts;
                CancellationToken confirmToken = confirmCts.Token;

                ConfirmRequest request = new(
                    Title: "حذف الحصة",
                    Message: "هل تريد حذف هذه الحصة من جدول الحصص؟",
                    Type: ConfirmType.Danger,
                    ConfirmText: "حذف الحصة",
                    CancelText: "إلغاء");
                ConfirmResult confirmation = await _messages.ConfirmAsync(request, confirmToken).ConfigureAwait(true);
                if (!confirmation.Confirmed || confirmToken.IsCancellationRequested || _isClosed)
                {
                    return;
                }
            }

            if (_isClosed)
            {
                return;
            }

            TimetableApplyResult result = _workspace.DeleteLesson(_existingActivity);
            if (result.Success)
            {
                _isClosed = true;
                RequestClose?.Invoke(true);
            }
            else
            {
                ValidationErrors.Clear();
                ValidationErrors.Add(result.ErrorMessage ?? "فشل حذف الحصة.");
                OnPropertyChanged(nameof(HasValidationErrors));
            }
        }
        finally
        {
            _deleteConfirmCts = null;
            confirmCts?.Dispose();
            _isDeleteInProgress = false;
            NotifyActionCommandsCanExecuteChanged();
        }
    }

    private void Cancel()
    {
        if (_isClosed)
        {
            return;
        }

        _isClosed = true;
        CancelPendingDeleteConfirmation();
        NotifyActionCommandsCanExecuteChanged();
        RequestClose?.Invoke(false);
    }

    internal void OnDialogClosed()
    {
        bool wasClosed = _isClosed;
        _isClosed = true;
        CancelPendingDeleteConfirmation();
        if (!wasClosed)
        {
            NotifyActionCommandsCanExecuteChanged();
        }
    }

    private void CancelPendingDeleteConfirmation()
    {
        CancellationTokenSource? cts = _deleteConfirmCts;
        _deleteConfirmCts = null;
        cts?.Cancel();
    }

    private void NotifyActionCommandsCanExecuteChanged()
    {
        SaveCommand.NotifyCanExecuteChanged();
        DeleteCommand.NotifyCanExecuteChanged();
    }
}
