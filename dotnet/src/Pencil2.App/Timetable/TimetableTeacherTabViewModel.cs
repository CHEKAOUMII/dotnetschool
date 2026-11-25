using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Services;
using Pencil2.App.Timetable.Views;
using Pencil2.Application.Timetable;
using Pencil2.UI.Controls;

namespace Pencil2.App.Timetable;

/// <summary>
/// ViewModel managing the Teacher Tab timetable grid, safe moves, multi-cell selection,
/// working Clear, stable teacher binding, and edit mode lifecycle.
/// </summary>
public sealed class TimetableTeacherTabViewModel : ObservableObject, IDisposable
{
    private static readonly IReadOnlyList<DayPeriod> HalfDays = [DayPeriod.Morning, DayPeriod.Afternoon];
    private static readonly IReadOnlyList<string> HalfDaySlots = ["H1", "H2", "H3", "H4"];

    private readonly TimetableUiDispatcher _uiDispatcher = new();
    private readonly ITimetableWorkspace _workspace;
    private readonly ICommandErrorSink? _errorSink;
    private readonly IMessageService? _messages;
    private bool _isEditMode;
    private readonly HashSet<string> _selectedActivityIds = new(StringComparer.Ordinal);

    private string? _selectedSubjectFilter;
    private TeacherIdentity? _selectedTeacher;

    private bool _isMoving;
    private TimetableActivity? _movingActivity;
    private TimetableMovePreviewResult? _movePreview;
    private string? _moveStatusMessage;
    private string? _dragRejectionMessage;
    private string? _releasedDragRejection;
    private bool _isDragging;
    private static readonly TimetableMovePreviewResult _notEmptyTargetPreview =
        TimetableMovePreviewResult.Blocked("اختر خانة فارغة لنقل الحصة إليها.");
    private readonly Dictionary<string, TimetableMovePreviewResult> _moveTargets = new(StringComparer.Ordinal);

    public ITimetableWorkspace Workspace => _workspace;
    public bool CanWrite { get; }

    public ObservableCollection<string> AvailableSubjectsFilter { get; } = new();
    public ObservableCollection<TeacherIdentity> AvailableTeachers { get; } = new();
    public ObservableCollection<TimetableGridCellViewModel> GridCells { get; } = new();
    public ObservableCollection<TimetableGridCellViewModel> SelectedCells { get; } = new();
    public IReadOnlySet<string> SelectedActivityIds => _selectedActivityIds;

    public Func<TimetableTeacherEditViewModel, bool>? DialogOpener { get; set; }

    public bool IsEditMode
    {
        get => _isEditMode;
        set
        {
            if (value && !CanWrite)
            {
                return;
            }
            if (SetProperty(ref _isEditMode, value))
            {
                if (!value && _isMoving)
                {
                    CancelMove();
                }
                NotifyEditingCommandsCanExecute();
            }
        }
    }

    public string? SelectedSubjectFilter
    {
        get => _selectedSubjectFilter;
        set
        {
            if (SetProperty(ref _selectedSubjectFilter, value))
            {
                FilterTeachers();
            }
        }
    }

    public TeacherIdentity? SelectedTeacher
    {
        get => _selectedTeacher;
        set
        {
            if (SetProperty(ref _selectedTeacher, value))
            {
                if (_isMoving)
                {
                    CancelMove();
                }
                ClearSelection();
                RefreshGrid();
                OnPropertyChanged(nameof(SelectedTeacherDisplayName));
                OnPropertyChanged(nameof(SelectedTeacherKey));
                NotifyEditingCommandsCanExecute();
            }
        }
    }

    public string SelectedTeacherKey => _selectedTeacher?.TeacherKey ?? string.Empty;
    public string SelectedTeacherDisplayName => _selectedTeacher?.GetSafeDisplayName() ?? "لم يتم اختيار أستاذ";

    public bool IsMoving
    {
        get => _isMoving;
        private set
        {
            if (SetProperty(ref _isMoving, value))
            {
                OnPropertyChanged(nameof(ShowMoveBanner));
                OnPropertyChanged(nameof(CanConfirmMove));
                NotifyEditingCommandsCanExecute();
            }
        }
    }

    public TimetableActivity? MovingActivity
    {
        get => _movingActivity;
        private set => SetProperty(ref _movingActivity, value);
    }

    public TimetableMovePreviewResult? MovePreview
    {
        get => _movePreview;
        private set
        {
            if (SetProperty(ref _movePreview, value))
            {
                OnPropertyChanged(nameof(CanConfirmMove));
                NotifyEditingCommandsCanExecute();
            }
        }
    }

    public string? MoveStatusMessage
    {
        get => _moveStatusMessage;
        private set => SetProperty(ref _moveStatusMessage, value);
    }

    public bool CanEdit => CanWrite && IsEditMode && !_workspace.IsSaving;
    public string? DragRejectionMessage
    {
        get => _dragRejectionMessage;
        private set
        {
            if (SetProperty(ref _dragRejectionMessage, value))
            {
                OnPropertyChanged(nameof(HasDragRejection));
            }
        }
    }
    public bool HasDragRejection => !string.IsNullOrWhiteSpace(DragRejectionMessage);
    public bool IsDragging
    {
        get => _isDragging;
        private set
        {
            if (SetProperty(ref _isDragging, value))
            {
                OnPropertyChanged(nameof(ShowMoveBanner));
            }
        }
    }
    public bool ShowMoveBanner => IsMoving && !IsDragging;
    public bool CanConfirmMove => CanEdit && IsMoving && _movePreview?.IsAllowed == true;
    public bool HasSelectedCells => SelectedCells.Count > 0;
    public bool CanClearSelectedLessons => CanEdit && _selectedActivityIds.Count > 0;
    public bool CanStartMove => CanEdit && !IsMoving && _selectedActivityIds.Count == 1;

    public int TotalLessonsCount => _selectedTeacher is null ? 0 : _workspace.GetTeacherLessons(SelectedTeacherKey).Count;
    public int TotalHoursCount => _selectedTeacher is null ? 0 : _workspace.GetTeacherLessons(SelectedTeacherKey).Sum(a => a.Span.Duration);

    private bool CanToggleEditMode => CanWrite && !_workspace.IsSaving;
    private bool CanAddLesson => CanEdit && _selectedTeacher is not null;

    public IRelayCommand ToggleEditModeCommand { get; }
    public IRelayCommand StartMoveCommand { get; }
    public IRelayCommand ConfirmMoveCommand { get; }
    public IRelayCommand OpenAddLessonCommand { get; }
    public IRelayCommand ClearSelectedLessonsCommand { get; }
    public IRelayCommand CancelMoveCommand { get; }

    private void ToggleEditMode() => IsEditMode = !IsEditMode;

    private void StartMove()
    {
        TimetableActivity? selected = _workspace.DraftDocument.Activities
            .FirstOrDefault(a => _selectedActivityIds.Contains(a.Id));
        if (selected is null)
        {
            ClearSelection();
            return;
        }

        StartMove(selected);
    }

    private void ConfirmMove()
    {
        if (MovePreview?.TargetSpan is { } target)
        {
            ConfirmMove(target.Day, target.Period, target.StartSlot);
        }
    }

    private void OpenAddLesson() => OpenAddLessonDialog(null);

    public TimetableTeacherTabViewModel(
        ITimetableWorkspace workspace,
        bool canWrite,
        ICommandErrorSink? errorSink = null,
        IMessageService? messages = null)
    {
        _workspace = workspace ?? throw new ArgumentNullException(nameof(workspace));
        CanWrite = canWrite;
        _errorSink = errorSink;
        _messages = messages;

        ToggleEditModeCommand = PageViewModel.CreateGuardedSyncCommand(_errorSink, ToggleEditMode, () => CanToggleEditMode);
        StartMoveCommand = PageViewModel.CreateGuardedSyncCommand(_errorSink, StartMove, () => CanStartMove);
        ConfirmMoveCommand = PageViewModel.CreateGuardedSyncCommand(_errorSink, ConfirmMove, () => CanConfirmMove);
        OpenAddLessonCommand = PageViewModel.CreateGuardedSyncCommand(_errorSink, OpenAddLesson, () => CanAddLesson);
        ClearSelectedLessonsCommand = PageViewModel.CreateGuardedSyncCommand(_errorSink, ClearSelectedLessons, () => CanClearSelectedLessons);
        CancelMoveCommand = PageViewModel.CreateGuardedSyncCommand(_errorSink, CancelMove, () => IsMoving);

        BuildGridCells();
        PopulateTeachersAndSubjects();

        _workspace.DraftChanged += OnWorkspaceDraftChanged;
    }

    private void BuildGridCells()
    {
        GridCells.Clear();
        foreach (string day in TimetableDays.StandardDays)
        {
            foreach (DayPeriod period in HalfDays)
            {
                foreach (string slot in HalfDaySlots)
                {
                    GridCells.Add(new TimetableGridCellViewModel(day, period, slot));
                }
            }
        }
    }

    public TimetableGridCellViewModel? GetCell(string day, DayPeriod period, string slotKey)
    {
        string normDay = TimetableDays.TryNormalizeDay(day, out string d, out _) ? d : (day ?? string.Empty);
        return GridCells.FirstOrDefault(c =>
            string.Equals(c.Day, normDay, StringComparison.Ordinal)
            && c.Period == period
            && string.Equals(c.SlotKey, slotKey, StringComparison.OrdinalIgnoreCase));
    }

    public void PopulateTeachersAndSubjects()
    {
        var subjects = _workspace.DraftDocument.Activities
            .Select(a => a.Subject?.SubjectName)
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(s => s, StringComparer.OrdinalIgnoreCase)
            .ToList();

        AvailableSubjectsFilter.Clear();
        AvailableSubjectsFilter.Add("جميع المواد");
        foreach (string? s in subjects)
        {
            if (s is not null)
            {
                AvailableSubjectsFilter.Add(s);
            }
        }
        _selectedSubjectFilter = AvailableSubjectsFilter[0];

        FilterTeachers();
    }

    private void FilterTeachers()
    {
        var activities = _workspace.DraftDocument.Activities;
        var distinctTeachers = new Dictionary<string, TeacherIdentity>(StringComparer.OrdinalIgnoreCase);

        foreach (TimetableActivity a in activities)
        {
            if (string.IsNullOrWhiteSpace(a.TeacherKey))
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(_selectedSubjectFilter)
                && _selectedSubjectFilter != "جميع المواد"
                && !string.Equals(a.Subject?.SubjectName, _selectedSubjectFilter, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!distinctTeachers.ContainsKey(a.TeacherKey))
            {
                TeacherIdentity teacher = a.Teacher ?? _workspace.DraftDocument.ResolveTeacher(a.TeacherKey);
                distinctTeachers[a.TeacherKey] = teacher;
            }
        }

        if (distinctTeachers.Count == 0 && _workspace.DraftDocument.TeacherMetaByKey.Count > 0)
        {
            foreach (string key in _workspace.DraftDocument.TeacherMetaByKey.Keys)
            {
                distinctTeachers[key] = _workspace.DraftDocument.ResolveTeacher(key);
            }
        }

        AvailableTeachers.Clear();
        foreach (TeacherIdentity t in distinctTeachers.Values.OrderBy(t => t.GetSafeDisplayName(), StringComparer.OrdinalIgnoreCase))
        {
            AvailableTeachers.Add(t);
        }

        if (_selectedTeacher is not null && distinctTeachers.TryGetValue(_selectedTeacher.TeacherKey, out TeacherIdentity? current))
        {
            SelectedTeacher = current;
        }
        else if (AvailableTeachers.Count > 0)
        {
            SelectedTeacher = AvailableTeachers[0];
        }
        else
        {
            SelectedTeacher = null;
        }
    }

    public void RefreshGrid()
    {
        if (_selectedTeacher is null)
        {
            foreach (TimetableGridCellViewModel cell in GridCells)
            {
                cell.SetLesson(null);
                cell.ConflictWarningText = null;
                cell.NoticeText = null;
            }
            OnPropertyChanged(nameof(TotalLessonsCount));
            OnPropertyChanged(nameof(TotalHoursCount));
            return;
        }

        var teacherLessons = _workspace.GetTeacherLessons(SelectedTeacherKey);

        foreach (TimetableGridCellViewModel cell in GridCells)
        {
            TimetableActivity[] lessons = teacherLessons.Where(a =>
                string.Equals(a.Span.Day, cell.Day, StringComparison.Ordinal)
                && a.Span.ContainsSlot(cell.Period, cell.SlotKey)).ToArray();

            cell.SetLessons(lessons);

            if (lessons.Length > 0)
            {
                // Distinguish actual clashes from notices
                var clashes = _workspace.ValidationResult.Violations
                    .Where(v => (v.Kind == TimetableViolationKind.TeacherOverlap || v.Kind == TimetableViolationKind.RoomOverlap)
                                && lessons.Any(a => a.Id == v.ActivityId || a.Id == v.ConflictingActivityId))
                    .Select(v => v.Message)
                    .ToList();

                var notices = _workspace.ValidationResult.Violations
                    .Where(v => v.Kind == TimetableViolationKind.UnresolvedIdentity
                                && lessons.Any(a => a.Id == v.ActivityId))
                    .Select(_ => "ملاحظة: مطابقة الهوية بحاجة لمراجعة")
                    .ToList();

                cell.ConflictWarningText = clashes.Count > 0 ? string.Join("; ", clashes) : null;
                cell.NoticeText = notices.Count > 0 ? string.Join("; ", notices) : null;
            }
            else
            {
                cell.ConflictWarningText = null;
                cell.NoticeText = null;
            }
        }

        OnPropertyChanged(nameof(TotalLessonsCount));
        OnPropertyChanged(nameof(TotalHoursCount));
    }

    public void SyncGridModelStates(TimetableGridModel? model)
    {
        if (model is null)
        {
            return;
        }

        foreach (var cell in model.Cells)
        {
            bool isSource = MovingActivity is not null && cell.Lessons.Any(l => l.ActivityId == MovingActivity.Id);
            cell.IsSelected = cell.Lessons.Any(lesson => _selectedActivityIds.Contains(lesson.ActivityId));
            cell.IsMoveSource = isSource;
            cell.IsMoveTarget = false;
            cell.IsMoveBlocked = false;
        }
    }

    private void OnWorkspaceDraftChanged(object? sender, TimetableDraftChangedEventArgs e)
    {
        _uiDispatcher.Refresh(() =>
        {
            RefreshGrid();
            if (MovingActivity is { } moving && !_workspace.DraftDocument.Activities.Any(a => a.Id == moving.Id))
            {
                CancelMove();
            }
            else if (IsMoving)
            {
                RefreshMoveTargets();
            }
            if (IsMoving && MovePreview?.TargetSpan is { } target)
            {
                HoverMoveTarget(target.Day, target.Period, target.StartSlot);
            }
            NotifyEditingCommandsCanExecute();
        });
    }

    public void SelectCell(TimetableGridCellViewModel cell, bool addToSelection = false)
    {
        ArgumentNullException.ThrowIfNull(cell);

        if (!addToSelection)
        {
            ClearSelection();
        }

        cell.IsSelected = true;
        if (!SelectedCells.Contains(cell))
        {
            SelectedCells.Add(cell);
        }
        _selectedActivityIds.UnionWith(cell.Lessons.Select(lesson => lesson.Id));

        OnPropertyChanged(nameof(HasSelectedCells));
        NotifyEditingCommandsCanExecute();
    }

    public void ToggleCellSelection(TimetableGridCellViewModel cell)
    {
        ArgumentNullException.ThrowIfNull(cell);

        if (cell.IsSelected)
        {
            cell.IsSelected = false;
            SelectedCells.Remove(cell);
        }
        else
        {
            cell.IsSelected = true;
            if (!SelectedCells.Contains(cell))
            {
                SelectedCells.Add(cell);
            }
        }

        _selectedActivityIds.Clear();
        _selectedActivityIds.UnionWith(SelectedCells.SelectMany(selected => selected.Lessons).Select(lesson => lesson.Id));
        OnPropertyChanged(nameof(HasSelectedCells));
        NotifyEditingCommandsCanExecute();
    }

    public void SelectActivity(TimetableActivity activity, bool toggle = false)
    {
        if (!toggle)
        {
            ClearSelection();
        }
        if (!_selectedActivityIds.Add(activity.Id))
        {
            _selectedActivityIds.Remove(activity.Id);
        }
        foreach (var cell in GridCells)
        {
            cell.IsSelected = cell.Lessons.Any(lesson => _selectedActivityIds.Contains(lesson.Id));
        }
        SelectedCells.Clear();
        foreach (var selected in _workspace.DraftDocument.Activities.Where(lesson => _selectedActivityIds.Contains(lesson.Id)))
        {
            var cell = GetCell(selected.Span.Day, selected.Span.Period, selected.Span.StartSlot);
            if (cell is not null && !SelectedCells.Contains(cell))
            {
                SelectedCells.Add(cell);
            }
        }
        OnPropertyChanged(nameof(HasSelectedCells));
        NotifyEditingCommandsCanExecute();
    }

    public void ClearSelection()
    {
        DragRejectionMessage = null;
        foreach (TimetableGridCellViewModel cell in GridCells)
        {
            cell.IsSelected = false;
        }
        SelectedCells.Clear();
        _selectedActivityIds.Clear();

        OnPropertyChanged(nameof(HasSelectedCells));
        NotifyEditingCommandsCanExecute();
    }

    public void ClearSelectedLessons()
    {
        if (!CanEdit || SelectedCells.Count == 0 || _selectedTeacher is null)
        {
            return;
        }

        var activitiesToRemove = _workspace.DraftDocument.Activities
            .Where(activity => _selectedActivityIds.Contains(activity.Id))
            .ToList();

        if (activitiesToRemove.Count > 0)
        {
            _workspace.ClearLessons(activitiesToRemove);
        }

        ClearSelection();
    }

    public void StartMove(TimetableGridCellViewModel cell)
    {
        ArgumentNullException.ThrowIfNull(cell);
        if (!CanEdit || cell.Lesson is null)
        {
            return;
        }

        StartMove(cell.Lesson);
    }

    public void StartMove(TimetableActivity activity)
    {
        ArgumentNullException.ThrowIfNull(activity);
        if (!CanEdit)
        {
            return;
        }

        DragRejectionMessage = null;
        MovingActivity = _workspace.DraftDocument.Activities.FirstOrDefault(a => a.Id == activity.Id);
        if (MovingActivity is null)
        {
            CancelMove();
            return;
        }
        MovePreview = null;
        MoveStatusMessage = $"اختر خانة الوجهة لنقل حصة {activity.Subject.SubjectName} ({activity.Span.Duration} س)...";

        foreach (TimetableGridCellViewModel c in GridCells)
        {
            c.ResetMoveState();
            if (c.Lesson?.Id == activity.Id || c.Lessons.Any(l => l.Id == activity.Id))
            {
                c.IsMoveSource = true;
            }
        }
        RefreshMoveTargets();
        IsMoving = true;
    }

    public void StartDrag(TimetableActivity activity)
    {
        if (!CanEdit)
        {
            return;
        }
        IsDragging = true;
        _releasedDragRejection = null;
        StartMove(activity);
    }

    public void LeaveDragTarget()
    {
        if (!IsDragging)
        {
            return;
        }
        MovePreview = null;
        MoveStatusMessage = null;
        foreach (TimetableGridCellViewModel cell in GridCells)
        {
            cell.IsMoveTarget = false;
            cell.IsMoveBlocked = false;
        }
    }

    public void RecordDragRelease()
    {
        // A blocked destination can end the native drag without raising Drop.
        _releasedDragRejection = IsDragging && MovePreview?.IsAllowed == false ? MoveStatusMessage : null;
    }

    public void FinishDrag()
    {
        string? rejection = _releasedDragRejection;
        CancelMove();
        DragRejectionMessage = rejection;
    }

    private void RefreshMoveTargets()
    {
        _moveTargets.Clear();
        foreach (TimetableGridCellViewModel cell in GridCells)
        {
            cell.CanAcceptMove = null;
            if (cell.IsOccupied)
            {
                continue;
            }
            var preview = PreviewEmptyTarget(cell);
            _moveTargets[cell.CellKey] = preview;
            cell.CanAcceptMove = preview.IsAllowed;
        }
        OnPropertyChanged(nameof(GridCells));
    }

    private TimetableMovePreviewResult PreviewEmptyTarget(TimetableGridCellViewModel cell)
    {
        var preview = _workspace.PreviewMove(MovingActivity!, cell.Day, cell.Period, cell.SlotKey);
        if (preview.TargetSpan is { } span && GridCells.Any(cell => cell.Day == span.Day
            && span.ContainsSlot(cell.Period, cell.SlotKey)
            && cell.Lessons.Any(lesson => lesson.Id != MovingActivity!.Id)))
        {
            return TimetableMovePreviewResult.Blocked("تحتاج الحصة إلى خانات فارغة متتالية طوال مدتها.", span);
        }
        string[] clashes = preview.Violations.Where(v => v.Severity == ViolationSeverity.Blocking
            && (v.ActivityId == MovingActivity!.Id || v.ConflictingActivityId == MovingActivity.Id)
            && v.Kind is TimetableViolationKind.TeacherOverlap or TimetableViolationKind.StudentGroupOverlap or TimetableViolationKind.RoomOverlap)
            .Select(v => v.Message).Distinct(StringComparer.Ordinal).ToArray();
        return preview.IsAllowed && clashes.Length > 0
            ? TimetableMovePreviewResult.Blocked(preview.TargetSpan, preview.TargetActivity, clashes,
                preview.WarningReasons, preview.Violations, preview.Diagnostics, preview.ConflictingActivities)
            : preview;
    }

    public TimetableMovePreviewResult? HoverMoveTarget(string targetDay, DayPeriod targetPeriod, string targetStartSlot)
    {
        if (!CanEdit || !IsMoving || MovingActivity is null)
        {
            return null;
        }

        var cell = GetCell(targetDay, targetPeriod, targetStartSlot);
        var preview = cell is not null && _moveTargets.TryGetValue(cell.CellKey, out var destination)
            ? destination : _notEmptyTargetPreview;
        if (ReferenceEquals(MovePreview, preview))
        {
            // DragOver repeats while the pointer rests on one slot; nothing changed.
            return preview;
        }
        MovePreview = preview;

        foreach (TimetableGridCellViewModel c in GridCells)
        {
            c.IsMoveTarget = false;
            c.IsMoveBlocked = false;
        }

        if (preview.TargetSpan is not null)
        {
            foreach (TimetableGridCellViewModel c in GridCells)
            {
                if (string.Equals(c.Day, preview.TargetSpan.Day, StringComparison.Ordinal)
                    && preview.TargetSpan.ContainsSlot(c.Period, c.SlotKey))
                {
                    c.IsMoveTarget = true;
                    c.IsMoveBlocked = !preview.IsAllowed;
                }
            }
        }

        if (!preview.IsAllowed)
        {
            MoveStatusMessage = $"لا يمكن النقل: {preview.ErrorMessage}";
        }
        else
        {
            MoveStatusMessage = "نقل صالح. اضغط تأكيد النقل لتطبيقه."
                + (preview.WarningReasons.Count > 0 ? $" تنبيهات مرتبطة بالنقل: {preview.WarningReasons.Count}." : string.Empty);
        }

        return preview;
    }

    public TimetableApplyResult? ConfirmMove(string targetDay, DayPeriod targetPeriod, string targetStartSlot)
    {
        if (!CanEdit || !IsMoving || MovingActivity is null)
        {
            return null;
        }

        var preview = HoverMoveTarget(targetDay, targetPeriod, targetStartSlot)!;
        if (!preview.IsAllowed)
        {
            return TimetableApplyResult.Rejected(new TimetableValidationResult(preview.Violations, preview.Diagnostics), preview.ErrorMessage!);
        }
        var result = _workspace.MoveActivity(MovingActivity, targetDay, targetPeriod, targetStartSlot);
        if (result.Success)
        {
            CancelMove();
        }
        else
        {
            MoveStatusMessage = $"فشل النقل: {result.ErrorMessage}";
            if (IsDragging)
            {
                _releasedDragRejection = MoveStatusMessage;
            }
        }

        return result;
    }

    public void CancelMove()
    {
        _releasedDragRejection = null;
        DragRejectionMessage = null;
        MovingActivity = null;
        IsMoving = false;
        IsDragging = false;
        _moveTargets.Clear();
        MovePreview = null;
        MoveStatusMessage = null;

        foreach (TimetableGridCellViewModel cell in GridCells)
        {
            cell.ResetMoveState();
        }
    }

    public bool OpenAddLessonDialog(TimetableGridCellViewModel? initialCell)
    {
        if (!CanEdit || _selectedTeacher is null)
        {
            return false;
        }

        var vm = new TimetableTeacherEditViewModel(
            workspace: _workspace,
            teacherKey: SelectedTeacherKey,
            teacher: _selectedTeacher,
            existingActivity: null,
            initialDay: initialCell?.Day,
            initialPeriod: initialCell?.Period,
            initialSlot: initialCell?.SlotKey,
            errorSink: _errorSink,
            messages: _messages);

        bool confirmed = ShowDialog(vm);
        if (confirmed)
        {
            RefreshGrid();
        }
        return confirmed;
    }

    public bool OpenEditLessonDialog(TimetableActivity activity)
    {
        ArgumentNullException.ThrowIfNull(activity);
        if (!CanEdit)
        {
            return false;
        }

        TeacherIdentity teacher = activity.Teacher ?? _workspace.DraftDocument.ResolveTeacher(activity.TeacherKey);

        var vm = new TimetableTeacherEditViewModel(
            workspace: _workspace,
            teacherKey: activity.TeacherKey,
            teacher: teacher,
            existingActivity: activity,
            errorSink: _errorSink,
            messages: _messages,
            confirmDelete: _messages is null && DialogOpener is null ? ConfirmDeleteWithDialog : null);

        bool confirmed = ShowDialog(vm);
        if (confirmed)
        {
            RefreshGrid();
        }
        return confirmed;
    }

    private static bool ConfirmDeleteWithDialog()
    {
        Window? owner = System.Windows.Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive)
            ?? (System.Windows.Application.Current?.MainWindow is { IsVisible: true } main ? main : null);
        DialogWindow dialog = new()
        {
            Owner = owner,
            WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
        };
        dialog.Configure(
            title: "حذف الحصة",
            message: "هل تريد حذف هذه الحصة من جدول الحصص؟",
            detail: null,
            severity: DialogSeverity.Danger,
            wide: false,
            buttons:
            [
                new DialogButton("حذف الحصة", Danger: true, IsDefault: true),
                new DialogButton("إلغاء", IsCancel: true),
            ]);
        dialog.ShowDialog();
        return dialog.SelectedButtonIndex == 0;
    }

    public bool DeleteLesson(TimetableActivity activity)
    {
        ArgumentNullException.ThrowIfNull(activity);
        if (!CanEdit)
        {
            return false;
        }

        var result = _workspace.DeleteLesson(activity);
        if (result.Success)
        {
            RefreshGrid();
            return true;
        }
        return false;
    }

    private bool ShowDialog(TimetableTeacherEditViewModel vm)
    {
        if (DialogOpener is not null)
        {
            return DialogOpener(vm);
        }

        var dialog = new TimetableTeacherEditDialog
        {
            DataContext = vm,
            Owner = System.Windows.Application.Current?.MainWindow
        };

        return dialog.ShowDialog() == true;
    }

    private void NotifyEditingCommandsCanExecute()
    {
        OnPropertyChanged(nameof(CanClearSelectedLessons));
        OnPropertyChanged(nameof(CanEdit));
        OnPropertyChanged(nameof(CanStartMove));
        ClearSelectedLessonsCommand.NotifyCanExecuteChanged();
        OpenAddLessonCommand.NotifyCanExecuteChanged();
        CancelMoveCommand.NotifyCanExecuteChanged();
        ToggleEditModeCommand.NotifyCanExecuteChanged();
        StartMoveCommand.NotifyCanExecuteChanged();
        ConfirmMoveCommand.NotifyCanExecuteChanged();
    }

    public void Dispose() => _workspace.DraftChanged -= OnWorkspaceDraftChanged;
}
