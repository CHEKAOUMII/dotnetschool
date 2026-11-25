using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Timetable;
using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Application.Students;
using Pencil2.Application.Timetable;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Students;

namespace Pencil2.App.Absences;

public sealed class ClassSessionSlotItem : ObservableObject
{
    private bool _notHeld;
    private bool _noAbsence;

    public required string Slot { get; init; }

    public bool NotHeld
    {
        get => _notHeld;
        set
        {
            if (SetProperty(ref _notHeld, value) && value)
            {
                NoAbsence = false;
            }
        }
    }

    public bool NoAbsence
    {
        get => _noAbsence;
        set
        {
            if (SetProperty(ref _noAbsence, value) && value)
            {
                NotHeld = false;
            }
        }
    }
}

public sealed class DailySlotCell : ObservableObject
{
    private bool _isChecked;
    private bool _isEnabled = true;
    private bool _isEntryEnabled = true;
    private bool _isTimetableActive = true;
    private bool _isLockedByFullDay;

    public required string SlotKey { get; init; }
    public required string AccessibleName { get; init; }

    public bool IsChecked
    {
        get => _isChecked;
        set => SetProperty(ref _isChecked, value);
    }

    public bool IsEnabled
    {
        get => _isEnabled;
        set => SetProperty(ref _isEnabled, value);
    }

    public bool IsEntryEnabled
    {
        get => _isEntryEnabled;
        set
        {
            if (SetProperty(ref _isEntryEnabled, value))
            {
                UpdateEnabled();
            }
        }
    }

    public bool IsTimetableActive
    {
        get => _isTimetableActive;
        set
        {
            if (SetProperty(ref _isTimetableActive, value))
            {
                UpdateEnabled();
            }
        }
    }

    public bool IsLockedByFullDay
    {
        get => _isLockedByFullDay;
        set
        {
            if (SetProperty(ref _isLockedByFullDay, value))
            {
                UpdateEnabled();
            }
        }
    }

    private void UpdateEnabled()
    {
        IsEnabled = _isEntryEnabled && _isTimetableActive && !_isLockedByFullDay;
    }
}

public sealed class DailyAbsenceStudentRow : ObservableObject
{
    private bool _isFullDay;
    private AbsenceType _absenceType = AbsenceType.Unjustified;
    private string? _reason;
    private bool _isDirty;
    private bool _suppressDirty;
    private bool _isEditable = true;
    private double _legacyHours;
    private readonly Action? _onEdited;

    public int Rank { get; init; }
    public long? StudentId { get; init; }
    public required string StudentCode { get; init; }
    public required string FullName { get; init; }

    public double LegacyHours
    {
        get => _legacyHours;
        set
        {
            if (SetProperty(ref _legacyHours, value))
            {
                OnPropertyChanged(nameof(HasLegacyHours));
                OnPropertyChanged(nameof(LegacyHoursText));
                OnPropertyChanged(nameof(LegacyHoursNote));
            }
        }
    }

    public bool HasLegacyHours => LegacyHours > 0;
    public string? LegacyHoursText => HasLegacyHours ? $"{LegacyHours} س" : null;
    public string? LegacyHoursNote => HasLegacyHours ? $"ساعات سابقة: {LegacyHours}" : null;

    /// <summary>False when the viewed date is an ordinary read-only (historical) date.</summary>
    public bool IsEditable
    {
        get => _isEditable;
        set
        {
            if (SetProperty(ref _isEditable, value))
            {
                foreach (DailySlotCell slot in Slots)
                {
                    slot.IsEntryEnabled = value;
                }
            }
        }
    }

    public void ClearLegacyHours()
    {
        LegacyHours = 0;
        foreach (var slot in Slots)
        {
            slot.IsChecked = false;
        }
        IsFullDay = false;
        if (!_suppressDirty)
        {
            IsDirty = true;
            _onEdited?.Invoke();
        }
    }

    public bool IsDirty
    {
        get => _isDirty;
        set
        {
            SetProperty(ref _isDirty, value);
            if (value && !_suppressDirty)
            {
                _onEdited?.Invoke();
            }
        }
    }

    public AbsenceType AbsenceType
    {
        get => _absenceType;
        set
        {
            if (SetProperty(ref _absenceType, value) && !_suppressDirty)
            {
                IsDirty = true;
                _onEdited?.Invoke();
            }
        }
    }

    public string? Reason
    {
        get => _reason;
        set
        {
            if (SetProperty(ref _reason, value) && !_suppressDirty)
            {
                IsDirty = true;
                _onEdited?.Invoke();
            }
        }
    }

    public bool IsFullDay
    {
        get => _isFullDay;
        set
        {
            if (SetProperty(ref _isFullDay, value))
            {
                OnFullDayChanged(value);
                if (!_suppressDirty)
                {
                    IsDirty = true;
                    _onEdited?.Invoke();
                }
            }
        }
    }

    public ObservableCollection<DailySlotCell> Slots { get; } = [];

    public DailyAbsenceStudentRow(Action? onEdited = null)
    {
        _onEdited = onEdited;
        Slots.CollectionChanged += (s, e) =>
        {
            if (e.NewItems != null)
            {
                foreach (DailySlotCell cell in e.NewItems)
                {
                    cell.IsEntryEnabled = _isEditable;
                    cell.PropertyChanged += (cellSender, cellArgs) =>
                    {
                        if (cellArgs.PropertyName == nameof(DailySlotCell.IsChecked) && !_suppressDirty)
                        {
                            IsDirty = true;
                            _onEdited?.Invoke();
                        }
                    };
                }
            }
        };
    }

    public void MarkClean()
    {
        _suppressDirty = true;
        try
        {
            IsDirty = false;
        }
        finally
        {
            _suppressDirty = false;
        }
    }

    private void OnFullDayChanged(bool fullDay)
    {
        foreach (DailySlotCell slot in Slots)
        {
            if (fullDay)
            {
                slot.IsChecked = true;
                slot.IsLockedByFullDay = true;
            }
            else
            {
                slot.IsLockedByFullDay = false;
                slot.IsChecked = false; // D6: un-ticking 'يوم' unlocks the slots and clears them all
            }
        }
    }
}

/// <summary>
/// Daily absences page ViewModel (Phase C3).
/// Supports level -> section cascade, day selection with future/holiday validation,
/// session status tracking (تتبع الحصص) for 11 slots, timetable integration,
/// full-day lock toggle, and single unit-of-work save.
/// </summary>
public sealed partial class DailyAbsencesViewModel : PageViewModel, IPageActivation
{
    public static readonly IReadOnlyList<string> SlotKeys =
    [
        "8-9", "9-10", "10-11", "11-12", "12-13",
        "13-14", "14-15", "15-16", "16-17", "17-18", "18-19"
    ];

    private readonly AbsenceService _service;
    private readonly IStudentRepository? _students;
    private readonly ISchoolYearProvider? _schoolYears;
    private readonly ITimetableQuery? _timetableQuery;
    private readonly string _cycleCode;
    private readonly TimeProvider _timeProvider;
    private readonly Pencil2.Application.Auth.IAcademicWriteGuard? _guard;

    private string _schoolYear = string.Empty;
    private string? _selectedLevel;
    private string? _selectedSection;
    private DateOnly _date;
    private string? _dateValidationError;
    private string? _statusMessage;

    private IReadOnlyList<(string Section, string? Level)> _sectionCatalog = [];
    private readonly HashSet<string> _previouslyAbsentCodes = new(StringComparer.OrdinalIgnoreCase);
    private readonly IAsyncRelayCommand _saveCommand;

    private readonly IMessageService? _messages;
    private bool _suppressDirty;
    private int _loadGeneration;
    private CancellationTokenSource? _loadCts;

    public DailyAbsencesViewModel(
        AbsenceService service,
        ICommandErrorSink errors,
        IStudentRepository? students = null,
        ISchoolYearProvider? schoolYears = null,
        ITimetableQuery? timetableQuery = null,
        [CycleCode] string cycleCode = "",
        TimeProvider? timeProvider = null,
        Pencil2.Application.Auth.IAcademicWriteGuard? guard = null,
        IMessageService? messages = null,
        Pencil2.Application.Auth.ICorrectionSession? correctionSession = null,
        Pencil2.Application.Auth.CorrectionExecution? corrections = null)
        : base(errors)
    {
        ArgumentNullException.ThrowIfNull(service);
        _service = service;
        _students = students;
        _schoolYears = schoolYears;
        _timetableQuery = timetableQuery;
        _cycleCode = cycleCode;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _guard = guard;
        _messages = messages;
        _correctionSession = correctionSession;
        _correctionSessionEvents = correctionSession as ICorrectionSessionEvents;
        if (_correctionSessionEvents is not null)
        {
            _correctionSessionEvents.ContextChanged += OnCorrectionSessionChanged;
        }
        _corrections = corrections;
        _date = DateOnly.FromDateTime(_timeProvider.GetLocalNow().DateTime);

        _saveCommand = GuardedCommand(SaveAsync, () => !IsBusy && CanSave);
        SaveCommand = _saveCommand;
        RefreshCommand = GuardedCommand(
            ct => LoadRosterAsync(ct),
            () => CanLoadRoster,
            options: AsyncRelayCommandOptions.AllowConcurrentExecutions);
        BeginAbsenceCorrectionCommand = GuardedCommand(BeginAbsenceCorrectionAsync, () => CanCorrectAbsence);
        ConfirmAbsenceCorrectionCommand = GuardedCommand(ConfirmAbsenceCorrectionAsync,
            () => CorrectionEditor is not null && CanCorrectAbsence);
        CancelAbsenceCorrectionCommand = GuardedSyncCommand(InvalidateAbsenceCorrection);

        Students.CollectionChanged += (_, args) =>
        {
            if (args.NewItems is null)
            {
                return;
            }
            foreach (DailyAbsenceStudentRow row in args.NewItems)
            {
                row.IsEditable = !IsReadOnly;
            }
        };
        InitializeSessionSlots();
        ValidateDate();
        UpdateReadOnlyState();
    }

    public IAsyncRelayCommand SaveCommand { get; }
    public IAsyncRelayCommand RefreshCommand { get; }

    public ObservableCollection<string> Levels { get; } = [];
    public ObservableCollection<string> Sections { get; } = [];
    public ObservableCollection<ClassSessionSlotItem> SessionSlots { get; } = [];
    public ObservableCollection<DailyAbsenceStudentRow> Students { get; } = [];

    public string SchoolYear
    {
        get => _schoolYear;
        set
        {
            if (SetProperty(ref _schoolYear, value))
            {
                SetSelectedSectionCore(null);
                UpdateReadOnlyState();
            }
        }
    }

    public string? SelectedLevel
    {
        get => _selectedLevel;
        set
        {
            if (string.Equals(_selectedLevel, value, StringComparison.Ordinal))
            {
                return;
            }

            if (IsDirty && _messages is not null)
            {
                Task<ConfirmResult> confirmTask = _messages.ConfirmAsync(new ConfirmRequest(
                    "تأكيد",
                    "هناك تعديلات غير محفوظة. هل تريد المتابعة وتجاهل التغييرات؟",
                    ConfirmType.Warning));
                if (confirmTask.IsCompleted)
                {
                    if (!confirmTask.GetAwaiter().GetResult().Confirmed)
                    {
                        OnPropertyChanged(nameof(SelectedLevel));
                        return;
                    }

                    ClearDirty();
                }
                else
                {
                    AttachConfirmation(confirmTask, confirmed =>
                    {
                        if (!confirmed)
                        {
                            OnPropertyChanged(nameof(SelectedLevel));
                            return;
                        }

                        ClearDirty();
                        SetSelectedLevelCore(value);
                    });
                    return;
                }
            }

            SetSelectedLevelCore(value);
        }
    }

    private void SetSelectedLevelCore(string? value)
    {
        if (SetProperty(ref _selectedLevel, value))
        {
            SetSelectedSectionCore(null);
            PopulateSections();
        }
    }

    public string? SelectedSection
    {
        get => _selectedSection;
        set
        {
            if (string.Equals(_selectedSection, value, StringComparison.Ordinal))
            {
                return;
            }

            if (IsDirty && _messages is not null)
            {
                Task<ConfirmResult> confirmTask = _messages.ConfirmAsync(new ConfirmRequest(
                    "تأكيد",
                    "هناك تعديلات غير محفوظة. هل تريد المتابعة وتجاهل التغييرات؟",
                    ConfirmType.Warning));
                if (confirmTask.IsCompleted)
                {
                    if (!confirmTask.GetAwaiter().GetResult().Confirmed)
                    {
                        OnPropertyChanged(nameof(SelectedSection));
                        return;
                    }

                    ClearDirty();
                }
                else
                {
                    AttachConfirmation(confirmTask, confirmed =>
                    {
                        if (!confirmed)
                        {
                            OnPropertyChanged(nameof(SelectedSection));
                            return;
                        }

                        ClearDirty();
                        SetSelectedSectionCore(value);
                    });
                    return;
                }
            }

            SetSelectedSectionCore(value);
        }
    }

    private void SetSelectedSectionCore(string? value)
    {
        if (SetProperty(ref _selectedSection, value))
        {
            UpdateReadOnlyState();
            OnPropertyChanged(nameof(HasSelectedSection));
            ReloadForScope();
        }
    }

    public DateOnly Date
    {
        get => _date;
        set
        {
            if (_date == value)
            {
                return;
            }

            if (IsDirty && _messages is not null)
            {
                Task<ConfirmResult> confirmTask = _messages.ConfirmAsync(new ConfirmRequest(
                    "تأكيد",
                    "هناك تعديلات غير محفوظة. هل تريد المتابعة وتجاهل التغييرات؟",
                    ConfirmType.Warning));
                if (confirmTask.IsCompleted)
                {
                    if (!confirmTask.GetAwaiter().GetResult().Confirmed)
                    {
                        OnPropertyChanged(nameof(Date));
                        OnPropertyChanged(nameof(SelectedDate));
                        return;
                    }

                    ClearDirty();
                }
                else
                {
                    AttachConfirmation(confirmTask, confirmed =>
                    {
                        if (!confirmed)
                        {
                            OnPropertyChanged(nameof(Date));
                            OnPropertyChanged(nameof(SelectedDate));
                            return;
                        }

                        ClearDirty();
                        SetDateCore(value);
                    });
                    return;
                }
            }

            SetDateCore(value);
        }
    }

    private void SetDateCore(DateOnly value)
    {
        if (SetProperty(ref _date, value))
        {
            OnPropertyChanged(nameof(SelectedDate));
            ValidateDate();
            UpdateReadOnlyState();
            ReloadForScope();
        }
    }

    private void AttachConfirmation(Task<ConfirmResult> confirmTask, Action<bool> onComplete)
    {
        confirmTask.ContinueWith(t =>
        {
            if (t.IsCanceled || _correctionDisposed)
            {
                return;
            }

            if (t.IsFaulted && t.Exception is not null)
            {
                ReportError(t.Exception.InnerException ?? t.Exception);
                return;
            }

            onComplete(t.Result.Confirmed);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    public DateTime? SelectedDate
    {
        get => Date.ToDateTime(TimeOnly.MinValue);
        set
        {
            if (value.HasValue)
            {
                Date = DateOnly.FromDateTime(value.Value);
            }
        }
    }

    public string? DateValidationError
    {
        get => _dateValidationError;
        private set
        {
            if (SetProperty(ref _dateValidationError, value))
            {
                OnPropertyChanged(nameof(IsDateValid));
            }
        }
    }

    public bool IsDateValid => DateValidationError == null;

    private bool _isReadOnly;
    private bool _hasLoadedRoster;
    public bool IsReadOnly
    {
        get => _isReadOnly;
        private set
        {
            if (SetProperty(ref _isReadOnly, value))
            {
                OnPropertyChanged(nameof(CanSave));
                foreach (DailyAbsenceStudentRow row in Students)
                {
                    row.IsEditable = !value;
                }
            }
        }
    }

    public bool HasSelectedSection => !string.IsNullOrWhiteSpace(SelectedSection);

    public bool CanLoadRoster => HasSelectedSection && IsDateValid && !string.IsNullOrWhiteSpace(SchoolYear);

    public bool IsDailyEntryEnabled => CanSave && !IsBusy;

    private string? _readOnlyReason;
    public string? ReadOnlyReason
    {
        get => _readOnlyReason;
        private set => SetProperty(ref _readOnlyReason, value);
    }

    public bool CanSave => !IsReadOnly && CanLoadRoster && _hasLoadedRoster;

    private void UpdateReadOnlyState()
    {
        if (_guard is null || string.IsNullOrWhiteSpace(SchoolYear))
        {
            IsReadOnly = false;
            ReadOnlyReason = null;
            return;
        }

        var decision = _guard.Evaluate(
            Pencil2.Application.Auth.AcademicWriteIntent.ForAbsenceDate(SchoolYear, Date, SelectedSection));
        IsReadOnly = decision.IsRefused;
        ReadOnlyReason = decision.Reason;
        if (IsReadOnly)
        {
            StatusMessage = ReadOnlyReason;
        }
    }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (_correctionDisposed)
        {
            return;
        }

        _saveCommand?.NotifyCanExecuteChanged();
        if (e.PropertyName is nameof(SchoolYear) or nameof(SelectedSection) or nameof(Date))
        {
            InvalidateAbsenceCorrection();
        }
        if (e.PropertyName is nameof(SchoolYear) or nameof(SelectedSection) or nameof(IsDateValid))
        {
            OnPropertyChanged(nameof(CanLoadRoster));
            OnPropertyChanged(nameof(CanSave));
            RefreshCommand?.NotifyCanExecuteChanged();
        }
        if (e.PropertyName is nameof(CanSave) or nameof(IsBusy))
        {
            OnPropertyChanged(nameof(IsDailyEntryEnabled));
        }
    }

    public override void Dispose()
    {
        if (_correctionDisposed)
        {
            base.Dispose();
            return;
        }

        _correctionDisposed = true;
        if (_correctionSessionEvents is not null)
        {
            _correctionSessionEvents.ContextChanged -= OnCorrectionSessionChanged;
        }

        CancelRosterLoad();

        _correctionGeneration++;
        _correctionCts?.Cancel();
        _correctionCts?.Dispose();
        _correctionCts = null;
        _correctionContext = null;
        // Silent clear: the bound UI may be owned by another thread during
        // teardown. Raising PropertyChanged here would fault the binding's
        // CanExecute requery; the page is discarded, so no live view needs
        // the cleared-editor notification.
        _correctionEditor = null;

        base.Dispose();
    }

    private void OnCorrectionSessionChanged() => InvalidateAbsenceCorrection();

    public string? StatusMessage
    {
        get => _statusMessage;
        set => SetProperty(ref _statusMessage, value);
    }

    public bool IsEmpty => Students.Count == 0 && string.IsNullOrEmpty(DateValidationError);

    public async Task ActivateAsync(CancellationToken ct = default)
    {
        SetSelectedSectionCore(null);
        _sectionCatalog = [];
        Levels.Clear();
        Sections.Clear();
        if (_schoolYears is not null)
        {
            string? year = await _schoolYears.GetActiveAsync(ct).ConfigureAwait(true);
            ct.ThrowIfCancellationRequested();
            SchoolYear = year ?? string.Empty;
        }

        if (string.IsNullOrWhiteSpace(SchoolYear))
        {
            StatusMessage = "السنة الدراسية غير محددة";
            return;
        }

        await LoadFiltersAsync(ct).ConfigureAwait(true);
    }

    public async Task LoadFiltersAsync(CancellationToken ct = default)
    {
        if (_students is null)
        {
            return;
        }

        using IDisposable busy = BeginBusy();
        IReadOnlyList<(string Section, string? Level)> catalog =
            await _students.ListSectionLevelsAsync(SchoolYear, _cycleCode, ct).ConfigureAwait(true);
        ct.ThrowIfCancellationRequested();
        _sectionCatalog = catalog;
        foreach (string level in AbsenceSectionOptions.Levels(catalog))
        {
            Levels.Add(level);
        }
        SetProperty(ref _selectedLevel, AbsenceSectionOptions.AllLevels, nameof(SelectedLevel));
        PopulateSections();
    }

    private void PopulateSections()
    {
        Sections.Clear();
        foreach (string section in AbsenceSectionOptions.Sections(_sectionCatalog, SelectedLevel))
        {
            Sections.Add(section);
        }
    }

    private void ReloadForScope()
    {
        CancelRosterLoad();
        ClearRoster();
        if (CanLoadRoster)
        {
            RefreshCommand.Execute(null);
        }
    }

    private void ClearRoster()
    {
        _hasLoadedRoster = false;
        OnPropertyChanged(nameof(CanSave));
        SelectedCorrectionStudent = null;
        Students.Clear();
        _previouslyAbsentCodes.Clear();
        ResetSessionSlots();
        ClearDirty();
        StatusMessage = ReadOnlyReason;
        OnPropertyChanged(nameof(IsEmpty));
    }

    private void CancelRosterLoad()
    {
        _loadGeneration++;
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = null;
    }

    public void ValidateDate()
    {
        try
        {
            _service.ValidateDailyDate(Date);
            DateValidationError = null;
        }
        catch (AbsenceValidationException ex)
        {
            // Shown inline: the error sink resolves the localized message without a toast.
            DateValidationError = DescribeError(ex).Message;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Failed holiday validation must disable saving, including when the page first opens.
            DateValidationError = "تعذر التحقق من العطل المدرسية. أعد المحاولة." + DescribeError(ex).ReferenceSuffix;
        }
    }

    public async Task LoadRosterAsync(CancellationToken ct = default)
    {
        InvalidateAbsenceCorrection();
        CancelRosterLoad();
        string year = SchoolYear;
        string? section = SelectedSection;
        DateOnly date = Date;

        if (string.IsNullOrWhiteSpace(year) || string.IsNullOrWhiteSpace(section) || !IsDateValid)
        {
            ClearRoster();
            return;
        }

        _loadCts = CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken);
        CancellationToken loadToken = _loadCts.Token;
        int myGen = _loadGeneration;
        using IDisposable busy = BeginBusy();

        try
        {
            IReadOnlyList<Student> sectionStudents = _students is null
                ? []
                : await _students.SearchAsync(year, _cycleCode, string.Empty, section, string.Empty, loadToken)
                    .ConfigureAwait(true);
            if (loadToken.IsCancellationRequested || myGen != _loadGeneration)
            {
                return;
            }

            HashSet<string> scheduledSlots = await GetScheduledSlotsAsync(section, date, loadToken).ConfigureAwait(true);
            if (loadToken.IsCancellationRequested || myGen != _loadGeneration)
            {
                return;
            }

            IReadOnlyList<ClassSessionStatus> statuses = await _service
                .GetSessionStatusesAsync(year, section, date, loadToken)
                .ConfigureAwait(true);
            if (loadToken.IsCancellationRequested || myGen != _loadGeneration)
            {
                return;
            }

            IReadOnlyList<AbsenceDay> dayRows = await _service
                .ListDaysAsync(year, section, date, loadToken)
                .ConfigureAwait(true);
            if (loadToken.IsCancellationRequested || myGen != _loadGeneration)
            {
                return;
            }

            Dictionary<string, string> statusBySlot = statuses
                .GroupBy(s => s.Slot, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().Status, StringComparer.OrdinalIgnoreCase);

            bool prevSuppress = _suppressDirty;
            _suppressDirty = true;
            try
            {
                ResetSessionSlots();
                foreach (ClassSessionSlotItem slotItem in SessionSlots)
                {
                    if (statusBySlot.TryGetValue(slotItem.Slot, out string? status))
                    {
                        if (string.Equals(status, ClassSessionStatus.NotHeld, StringComparison.OrdinalIgnoreCase))
                        {
                            slotItem.NotHeld = true;
                        }
                        else if (string.Equals(status, ClassSessionStatus.NoAbsence, StringComparison.OrdinalIgnoreCase))
                        {
                            slotItem.NoAbsence = true;
                        }
                    }
                }
            }
            finally
            {
                _suppressDirty = prevSuppress;
            }

            Dictionary<string, AbsenceDay> dayRowByCode = dayRows
                .GroupBy(d => d.StudentCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            _previouslyAbsentCodes.Clear();
            foreach (string code in dayRowByCode.Keys)
            {
                _previouslyAbsentCodes.Add(code);
            }

            Students.Clear();
            int rank = 1;
            foreach (Student student in sectionStudents.OrderBy(
                student => student.FullName, StringComparer.Create(CultureInfo.GetCultureInfo("ar"), ignoreCase: true)))
            {
                dayRowByCode.TryGetValue(student.Code, out AbsenceDay? existingDay);

                double legacyHours = 0;
                if (existingDay != null && existingDay.Hours > 0 && string.IsNullOrWhiteSpace(existingDay.Slots) && !existingDay.IsFullDay)
                {
                    legacyHours = existingDay.Hours;
                }

                DailyAbsenceStudentRow row = new(() => MarkDirty())
                {
                    Rank = rank++,
                    StudentId = student.Id,
                    StudentCode = student.Code,
                    FullName = student.FullName,
                    AbsenceType = existingDay?.AbsenceType ?? AbsenceType.Unjustified,
                    Reason = existingDay?.Reason,
                    LegacyHours = legacyHours,
                    IsEditable = !IsReadOnly,
                };

                HashSet<string> checkedSlots = [];
                if (existingDay != null && !string.IsNullOrWhiteSpace(existingDay.Slots))
                {
                    string[] parts = existingDay.Slots.Split([',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries);
                    foreach (string part in parts)
                    {
                        checkedSlots.Add(part.Trim());
                    }
                }

                foreach (string slotKey in SlotKeys)
                {
                    bool isScheduled = scheduledSlots.Contains(slotKey);
                    bool isChecked = existingDay != null && (existingDay.IsFullDay || checkedSlots.Contains(slotKey));
                    row.Slots.Add(new DailySlotCell
                    {
                        SlotKey = slotKey,
                        AccessibleName = $"{student.FullName} – {slotKey}",
                        IsChecked = isChecked,
                        IsTimetableActive = isScheduled,
                        IsEnabled = isScheduled && !(existingDay?.IsFullDay ?? false),
                        IsLockedByFullDay = existingDay?.IsFullDay ?? false,
                    });
                }

                if (existingDay != null && existingDay.IsFullDay)
                {
                    row.IsFullDay = true;
                }

                row.MarkClean();
                Students.Add(row);
            }

            ClearDirty();
            _hasLoadedRoster = true;
            OnPropertyChanged(nameof(CanSave));
            OnPropertyChanged(nameof(IsEmpty));
        }
        catch (OperationCanceledException) when (loadToken.IsCancellationRequested)
        {
            // Superseded load was canceled.
        }
    }

    public async Task SaveAsync(CancellationToken ct = default)
    {
        if (!CanSave)
        {
            return;
        }

        using IDisposable busy = BeginBusy();

        int scopeGeneration = _loadGeneration;
        List<AbsenceDay> dayRows = [];
        List<string> deleteCodes = [];

        foreach (DailyAbsenceStudentRow student in Students)
        {
            if (!student.IsDirty)
            {
                continue;
            }

            bool isAbsent = student.IsFullDay || student.Slots.Any(s => s.IsChecked) || student.HasLegacyHours;
            if (isAbsent)
            {
                List<string> checkedSlots = student.Slots
                    .Where(s => s.IsChecked)
                    .Select(s => s.SlotKey)
                    .ToList();

                double hours;
                if (student.IsFullDay)
                {
                    hours = 0;
                }
                else if (checkedSlots.Count > 0)
                {
                    hours = checkedSlots.Count;
                }
                else
                {
                    hours = student.LegacyHours;
                }

                dayRows.Add(new AbsenceDay
                {
                    StudentId = student.StudentId,
                    StudentCode = student.StudentCode,
                    AbsenceDate = Date,
                    IsFullDay = student.IsFullDay,
                    Slots = student.IsFullDay ? string.Empty : string.Join(",", checkedSlots),
                    Hours = hours,
                    AbsenceType = student.AbsenceType,
                    Reason = string.IsNullOrWhiteSpace(student.Reason) ? null : student.Reason.Trim(),
                    Source = "manual",
                    SchoolYear = SchoolYear,
                });
            }
            else
            {
                if (_previouslyAbsentCodes.Contains(student.StudentCode))
                {
                    deleteCodes.Add(student.StudentCode);
                }
            }
        }

        List<ClassSessionStatus> sessionStatuses = [];
        foreach (ClassSessionSlotItem slot in SessionSlots)
        {
            if (slot.NotHeld)
            {
                sessionStatuses.Add(new ClassSessionStatus
                {
                    Section = SelectedSection!,
                    SessionDate = Date,
                    Slot = slot.Slot,
                    Status = ClassSessionStatus.NotHeld,
                    SchoolYear = SchoolYear,
                });
            }
            else if (slot.NoAbsence)
            {
                sessionStatuses.Add(new ClassSessionStatus
                {
                    Section = SelectedSection!,
                    SessionDate = Date,
                    Slot = slot.Slot,
                    Status = ClassSessionStatus.NoAbsence,
                    SchoolYear = SchoolYear,
                });
            }
        }

        await _service.RecordDailySaveAsync(
            SchoolYear, SelectedSection!, Date, dayRows, deleteCodes, sessionStatuses, ct).ConfigureAwait(true);

        if (scopeGeneration != _loadGeneration)
        {
            return;
        }

        foreach (DailyAbsenceStudentRow student in Students)
        {
            student.MarkClean();
        }

        foreach (string code in deleteCodes)
        {
            _previouslyAbsentCodes.Remove(code);
        }

        foreach (AbsenceDay row in dayRows)
        {
            _previouslyAbsentCodes.Add(row.StudentCode);
        }

        ClearDirty();
        StatusMessage = "تم حفظ الغياب بنجاح";
    }

    private void InitializeSessionSlots()
    {
        SessionSlots.Clear();
        foreach (string slot in SlotKeys)
        {
            ClassSessionSlotItem item = new() { Slot = slot };
            item.PropertyChanged += (s, e) =>
            {
                if (!_suppressDirty && (e.PropertyName == nameof(ClassSessionSlotItem.NotHeld) || e.PropertyName == nameof(ClassSessionSlotItem.NoAbsence)))
                {
                    MarkDirty();
                }
            };
            SessionSlots.Add(item);
        }
    }

    private void ResetSessionSlots()
    {
        bool prev = _suppressDirty;
        _suppressDirty = true;
        try
        {
            foreach (ClassSessionSlotItem slot in SessionSlots)
            {
                slot.NotHeld = false;
                slot.NoAbsence = false;
            }
        }
        finally
        {
            _suppressDirty = prev;
        }
    }

    private async Task<HashSet<string>> GetScheduledSlotsAsync(string section, DateOnly date, CancellationToken ct)
    {
        if (_timetableQuery is null || _timetableQuery is UnavailablePort || string.IsNullOrWhiteSpace(section))
        {
            return new HashSet<string>(SlotKeys, StringComparer.OrdinalIgnoreCase);
        }

        try
        {
            IReadOnlyList<LessonCell> lessons = await _timetableQuery
                .GetLessonsAsync(TimetableViewKind.Class, section, ct)
                .ConfigureAwait(true);

            if (lessons is null || lessons.Count == 0)
            {
                return new HashSet<string>(SlotKeys, StringComparer.OrdinalIgnoreCase);
            }

            int dayIndex = (int)date.DayOfWeek - 1;
            if (dayIndex < 0 || dayIndex > 5)
            {
                return [];
            }

            List<LessonCell> dayLessons = lessons.Where(l => l.DayIndex == dayIndex).ToList();
            if (dayLessons.Count == 0)
            {
                return [];
            }

            HashSet<string> scheduled = new(StringComparer.OrdinalIgnoreCase);
            foreach (LessonCell lesson in dayLessons)
            {
                string key = (lesson.SlotKey ?? string.Empty).ToUpperInvariant();
                if (lesson.Period == DayPeriod.Morning)
                {
                    if (key.Contains('1')) { scheduled.Add("8-9"); scheduled.Add("9-10"); }
                    if (key.Contains('2')) { scheduled.Add("9-10"); scheduled.Add("10-11"); }
                    if (key.Contains('3')) { scheduled.Add("10-11"); scheduled.Add("11-12"); }
                    if (key.Contains('4')) { scheduled.Add("11-12"); scheduled.Add("12-13"); }
                }
                else
                {
                    if (key.Contains('1') || key.Contains('5')) { scheduled.Add("14-15"); scheduled.Add("15-16"); }
                    if (key.Contains('2') || key.Contains('6')) { scheduled.Add("15-16"); scheduled.Add("16-17"); }
                    if (key.Contains('3') || key.Contains('7')) { scheduled.Add("16-17"); scheduled.Add("17-18"); }
                    if (key.Contains('4') || key.Contains('8')) { scheduled.Add("17-18"); scheduled.Add("18-19"); }
                }
            }

            return scheduled;
        }
        catch (ModuleNotAvailableException)
        {
            return new HashSet<string>(SlotKeys, StringComparer.OrdinalIgnoreCase);
        }
    }
}
