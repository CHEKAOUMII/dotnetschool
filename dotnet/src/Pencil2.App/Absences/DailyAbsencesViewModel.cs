using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Errors;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Navigation;
using Pencil2.App.InputProtection;
using Pencil2.App.Services;
using Pencil2.App.Services.Pilot;
using Pencil2.App.Timetable;
using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Application.Students;
using Pencil2.Application.Timetable;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Students;
using Serilog;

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
                EditVersion++;
                _onEdited?.Invoke();
            }
        }
    }

    internal int EditVersion { get; private set; }

    public AbsenceType AbsenceType
    {
        get => _absenceType;
        set
        {
            if (SetProperty(ref _absenceType, value) && !_suppressDirty)
            {
                IsDirty = true;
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
public sealed partial class DailyAbsencesViewModel : PageViewModel, IPageActivation, IProtectedPage, IOfficeWatchGrid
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
    private readonly ILocalizer _localizer;
    private readonly Pencil2.Application.Auth.IAcademicWriteGuard? _guard;

    private string _schoolYear = string.Empty;
    private string? _selectedLevel;
    private string? _selectedSection;
    private DateOnly _date;
    private string? _statusMessage;

    private IReadOnlyList<(string Section, string? Level)> _sectionCatalog = [];
    private readonly Dictionary<string, DailyAbsenceRowDto> _openedDays = new(StringComparer.OrdinalIgnoreCase);
    private readonly IAsyncRelayCommand _saveCommand;

    private readonly IMessageService? _messages;
    private readonly ILogger? _logger;
    private readonly IPilotDailyAbsencesGateway? _pilotGateway;
    private readonly PilotSessionState? _pilotSession;
    private bool _suppressDirty;
    private int _loadGeneration;
    private int _filterGeneration;
    private CancellationTokenSource? _loadCts;
    private int _editVersion;
    private PendingPilotSave? _pendingPilotSave;

    private sealed record PendingPilotSave(
        SaveDailyAbsencesRequest Request,
        string Sessions,
        string OperationId,
        int EditVersion,
        IReadOnlyDictionary<DailyAbsenceStudentRow, int> RowVersions);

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
        Pencil2.Application.Auth.CorrectionExecution? corrections = null,
        ILocalizer? localizer = null,
        INavigationService? navigation = null,
        ILogger? logger = null,
        IPilotDailyAbsencesGateway? pilotGateway = null,
        PilotSessionState? pilotSession = null)
        : base(errors)
    {
        ArgumentNullException.ThrowIfNull(service);
        _service = service;
        _students = students;
        _schoolYears = schoolYears;
        _timetableQuery = timetableQuery;
        _cycleCode = cycleCode;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _localizer = localizer ?? new ResxLocalizer();
        _guard = guard;
        _messages = messages;
        _logger = logger;
        _pilotGateway = pilotGateway;
        _pilotSession = pilotSession;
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
        var openImport = GuardedCommand(
            ct => navigation?.NavigateAsync("settings-imports", Pencil2.Application.ImportCenter.ImportKind.Absences, ct) ?? Task.CompletedTask,
            () => navigation is not null && CanOpenImportCenter);
        OpenImportCommand = openImport;
        PilotImportAccess.Observe(_pilotSession, () =>
        {
            OnPropertyChanged(nameof(CanOpenImportCenter));
            openImport.NotifyCanExecuteChanged();
        }, PageToken);
        RefreshCommand = GuardedCommand(
            RefreshWithDirtyGuardAsync,
            () => CanLoadRoster || _dateValidationFailed || _filterLoadFailed,
            options: AsyncRelayCommandOptions.AllowConcurrentExecutions);
        ClearLegacyHoursCommand = GuardedSyncCommand<DailyAbsenceStudentRow>(
            row => row?.ClearLegacyHours(),
            row => row is { IsEditable: true, HasLegacyHours: true });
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
                row.PropertyChanged += OnStudentRowPropertyChanged;
            }
        };
        InitializeSessionSlots();
        UpdateReadOnlyState();
    }

    public bool IsPilotMode => _pilotGateway is not null || _pilotSession is { IsPilotMode: true };
    public bool CanOpenImportCenter => !IsPilotMode
        || PilotImportAccess.AllowsImport(_pilotSession?.Bootstrap);

    public IAsyncRelayCommand SaveCommand { get; }
    public ICommand OpenImportCommand { get; }
    public IAsyncRelayCommand RefreshCommand { get; }
    public IRelayCommand<DailyAbsenceStudentRow> ClearLegacyHoursCommand { get; }

    private void OnStudentRowPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(DailyAbsenceStudentRow.LegacyHours) or nameof(DailyAbsenceStudentRow.IsEditable))
        {
            ClearLegacyHoursCommand.NotifyCanExecuteChanged();
        }
    }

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
                _filterGeneration++;
                RestartDateValidation();
                SetSelectedSectionCore(null);
                _sectionCatalog = [];
                Levels.Clear();
                Sections.Clear();
                ClearRoster();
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

            GuardDirtyChange(
                () => SetSelectedLevelCore(value),
                () => OnPropertyChanged(nameof(SelectedLevel)));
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

            GuardDirtyChange(
                () => SetSelectedSectionCore(value),
                () => OnPropertyChanged(nameof(SelectedSection)));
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

            GuardDirtyChange(
                () => SetDateCore(value),
                () =>
                {
                    OnPropertyChanged(nameof(Date));
                    OnPropertyChanged(nameof(SelectedDate));
                });
        }
    }

    private void GuardDirtyChange(Action apply, Action revert)
    {
        if (_draft is not null && (IsDirty || _sending))
        {
            ChangeAfterLeaveAsync(apply, revert).LogFault(nameof(ChangeAfterLeaveAsync));
            return;
        }
        if (IsDirty && _messages is not null)
        {
            int generation = _loadGeneration;
            Task<ConfirmResult> confirmTask = _messages.ConfirmAsync(new ConfirmRequest(
                "تأكيد",
                "هناك تعديلات غير محفوظة. هل تريد المتابعة وتجاهل التغييرات؟",
                ConfirmType.Warning));
            if (confirmTask.IsCompleted)
            {
                if (!confirmTask.GetAwaiter().GetResult().Confirmed)
                {
                    revert();
                    return;
                }

                ClearDirty();
            }
            else
            {
                AttachConfirmation(confirmTask, confirmed =>
                {
                    if (generation != _loadGeneration)
                    {
                        return;
                    }
                    if (!confirmed)
                    {
                        revert();
                        return;
                    }

                    ClearDirty();
                    apply();
                });
                return;
            }
        }

        apply();
    }

    private void SetDateCore(DateOnly value)
    {
        if (SetProperty(ref _date, value))
        {
            OnPropertyChanged(nameof(SelectedDate));
            RestartDateValidation();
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
            if (!value.HasValue)
            {
                RejectUnparseableDate();
                return;
            }

            DateOnly date = DateOnly.FromDateTime(value.Value);
            if (Date == date && DateValidationError is not null)
            {
                RestartDateValidation();
                if (!IsDirty)
                {
                    ReloadForScope();
                }
            }
            else
            {
                Date = date;
            }
        }
    }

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
                    row.IsEditable = !IsRosterReadOnly;
                }
            }
        }
    }

    public bool HasSelectedSection => !string.IsNullOrWhiteSpace(SelectedSection);

    public bool CanLoadRoster => HasSelectedSection && IsDateValid && !string.IsNullOrWhiteSpace(SchoolYear);

    public bool IsRosterReadOnly => IsReadOnly || _draft is { CanEdit: false };

    public bool IsDailyEntryEnabled => CanSave && !IsBusy;

    private string? _readOnlyReason;
    public string? ReadOnlyReason
    {
        get => _readOnlyReason;
        private set => SetProperty(ref _readOnlyReason, value);
    }

    public bool CanSave => !IsReadOnly && CanLoadRoster && _hasLoadedRoster && (_draft?.CanEdit ?? true);

    internal void RefreshWriteAccess()
    {
        InvalidateAbsenceCorrection();
        UpdateReadOnlyState();
    }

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
        if (e.PropertyName == nameof(CanSave))
        {
            OnPropertyChanged(nameof(IsRosterReadOnly));
            foreach (var row in Students) { row.IsEditable = !IsRosterReadOnly; }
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
        StopRealtime();
        _draft?.Dispose();
        if (_correctionSessionEvents is not null)
        {
            _correctionSessionEvents.ContextChanged -= OnCorrectionSessionChanged;
        }

        InvalidateDateValidation();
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

    public bool IsEmpty => _hasLoadedRoster && Students.Count == 0;
    public bool CanShowRoster => HasSelectedSection && ReadError is null && DateValidationError is null;
    public bool NeedsSection => !HasSelectedSection && ReadError is null && DateValidationError is null;
    public string EmptySectionText => _localizer.GetString("Absence_Daily_EmptySection");
    public string ChooseSectionText => _localizer.GetString("Absence_Daily_ChooseSection");
    public string RefreshText => _localizer.GetString(
        ReadError is not null || _dateValidationFailed ? "Absence_Daily_Retry" : "Absence_Daily_Refresh");
    public string DateLabel => _localizer.GetString("Absence_Daily_Date");

    private bool _filterLoadFailed;
    private string? _readError;
    public string? ReadError
    {
        get => _readError;
        private set
        {
            if (SetProperty(ref _readError, value))
            {
                OnPropertyChanged(nameof(NeedsSection));
                OnPropertyChanged(nameof(CanShowRoster));
                OnPropertyChanged(nameof(RefreshText));
                RefreshCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public async Task ActivateAsync(CancellationToken ct = default)
    {
        int generation = ++_filterGeneration;
        SetSelectedSectionCore(null);
        _sectionCatalog = [];
        Levels.Clear();
        Sections.Clear();
        if (_schoolYears is not null)
        {
            string? year = await _schoolYears.GetActiveAsync(ct).ConfigureAwait(true);
            ct.ThrowIfCancellationRequested();
            if (_correctionDisposed || generation != _filterGeneration)
            {
                return;
            }
            SchoolYear = year ?? string.Empty;
        }

        if (string.IsNullOrWhiteSpace(SchoolYear))
        {
            StatusMessage = "السنة الدراسية غير محددة";
            return;
        }

        generation = _filterGeneration;
        await AwaitCurrentDateValidationAsync(ct).ConfigureAwait(true);
        ct.ThrowIfCancellationRequested();
        if (_correctionDisposed || generation != _filterGeneration)
        {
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
        int generation = ++_filterGeneration;
        string year = SchoolYear;
        _filterLoadFailed = false;
        ReadError = null;
        IReadOnlyList<(string Section, string? Level)> catalog;
        try
        {
            // Microsoft.Data.Sqlite "async" calls run synchronously, so offload
            // the section lookup to the thread pool and publish on the caller context.
            catalog = await Task.Run(
                () => _students.ListSectionLevelsAsync(year, _cycleCode, ct), ct)
                .ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (!_correctionDisposed && !ct.IsCancellationRequested && generation == _filterGeneration)
            {
                _filterLoadFailed = true;
                ShowReadFailure(ex);
            }
            return;
        }
        ct.ThrowIfCancellationRequested();
        if (_correctionDisposed || generation != _filterGeneration)
        {
            return;
        }
        _sectionCatalog = catalog;
        Levels.Clear();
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
        if (_students is not null && HasSelectedSection && !string.IsNullOrWhiteSpace(SchoolYear))
        {
            // Queue the reload; LoadRosterAsync waits for date validation before reading data.
            RefreshCommand.Execute(null);
        }
    }

    private void ClearRoster()
    {
        StopRealtime();
        _draft?.Dispose();
        _draft = null;
        DraftStatus = null;
        _hasLoadedRoster = false;
        _pendingPilotSave = null;
        _filterLoadFailed = false;
        ReadError = null;
        OnPropertyChanged(nameof(CanSave));
        SelectedCorrectionStudent = null;
        Students.Clear();
        _openedDays.Clear();
        ResetSessionSlots();
        ClearDirty();
        StatusMessage = ReadOnlyReason;
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(NeedsSection));
        OnPropertyChanged(nameof(CanShowRoster));
    }

    private void CancelRosterLoad()
    {
        _loadGeneration++;
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = null;
    }

    private async Task RefreshWithDirtyGuardAsync(CancellationToken ct)
    {
        if (_sending && _draft is not null) { return; }
        if (_filterLoadFailed)
        {
            await LoadFiltersAsync(ct).ConfigureAwait(true);
            return;
        }

        int generation = _loadGeneration;
        if (IsDirty && _draft is not null)
        {
            if (!await TryLeaveAsync(ct) || generation != _loadGeneration) { return; }
            ClearDirty();
        }
        else if (IsDirty && _messages is not null)
        {
            ConfirmResult answer = await _messages.ConfirmAsync(new ConfirmRequest(
                "تأكيد",
                "هناك تعديلات غير محفوظة. هل تريد المتابعة وتجاهل التغييرات؟",
                ConfirmType.Warning), ct).ConfigureAwait(true);
            if (!answer.Confirmed || generation != _loadGeneration)
            {
                return;
            }

            ClearDirty();
        }

        if (_dateValidationFailed)
        {
            await ValidateDateAsync(ct).ConfigureAwait(true);
        }
        if (HasSelectedSection)
        {
            await LoadRosterAsync(ct).ConfigureAwait(true);
        }
    }

    public async Task LoadRosterAsync(CancellationToken ct = default)
    {
        if (_draft is not null && (_sending || IsDirty && !await TryLeaveAsync(ct))) { return; }
        InvalidateAbsenceCorrection();
        CancelRosterLoad();
        ClearRoster();
        _loadCts = CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken);
        await LoadRosterCoreAsync(_loadCts.Token);
    }

    private async Task<bool> LoadRosterCoreAsync(CancellationToken loadToken, Func<bool>? mayApply = null)
    {
        bool automatic = mayApply is not null;
        string year = SchoolYear;
        string? section = SelectedSection;
        DateOnly date = Date;

        if (string.IsNullOrWhiteSpace(year) || string.IsNullOrWhiteSpace(section)) { return false; }

        int myGen = _loadGeneration;
        using IDisposable? busy = automatic ? null : BeginBusy();
        bool CanApply() => !loadToken.IsCancellationRequested && myGen == _loadGeneration
            && year == SchoolYear && section == SelectedSection && date == Date && (mayApply?.Invoke() ?? true);

        try
        {
            if (!automatic) { await AwaitCurrentDateValidationAsync(loadToken).ConfigureAwait(true); }
            if (!CanApply() || !automatic && !IsDateValid) { return false; }

            IReadOnlyList<Student> sectionStudents;
            HashSet<string> scheduledSlots;
            IReadOnlyList<ClassSessionStatus> statuses;
            IReadOnlyList<AbsenceDay> dayRows;

            if (_pilotGateway is not null)
            {
                DailyAbsencesScreenResponse screen = await _pilotGateway
                    .LoadDailyScreenAsync(year, section, date, loadToken)
                    .ConfigureAwait(true);
                if (!CanApply()) { return false; }

                if (screen.IsHoliday)
                {
                    if (!automatic) { ClearRoster(); }
                    else
                    {
                        _hasLoadedRoster = false;
                        _openedDays.Clear();
                        bool hadSelection = SelectedCorrectionStudent is not null;
                        SelectedCorrectionStudent = null;
                        Students.Clear();
                        ResetSessionSlots();
                        if (hadSelection) { NotifyRemovedSelection(); }
                    }
                    DateValidationError = _localizer.GetString("Errors.HOLIDAY");
                    OnPropertyChanged(nameof(CanSave));
                    StartRealtime(year, section, date);
                    return true;
                }

                if (automatic) { DateValidationError = null; }

                sectionStudents = screen.Students
                    .Select(s => new Student
                    {
                        Id = checked((int)s.StudentId),
                        Code = s.Code,
                        FullName = s.FullName,
                        Section = s.Section,
                        SchoolYear = screen.SchoolYear,
                        CycleCode = screen.CycleCode,
                    })
                    .ToList();
                scheduledSlots = new HashSet<string>(SlotKeys, StringComparer.OrdinalIgnoreCase);
                statuses = screen.SessionStatuses
                    .Select(s => new ClassSessionStatus
                    {
                        Section = screen.Section,
                        SessionDate = screen.AbsenceDate,
                        Slot = s.SlotKey,
                        Status = s.Status,
                        SchoolYear = screen.SchoolYear,
                        CycleCode = screen.CycleCode,
                    })
                    .ToList();
                dayRows = screen.AbsenceDays
                    .Select(row => PilotAbsenceRepository.MapAbsenceDay(
                        row, screen.SchoolYear, screen.CycleCode, screen.AbsenceDate))
                    .ToList();
            }
            else
            {
                // Microsoft.Data.Sqlite "async" calls run synchronously; keep the
                // roster reads sequential on the thread pool and publish on the caller context.
                (sectionStudents, scheduledSlots, statuses, dayRows) = await Task.Run(async () =>
                {
                    IReadOnlyList<Student> loadedStudents = _students is null
                        ? []
                        : await _students.SearchAsync(year, _cycleCode, string.Empty, section, string.Empty, loadToken)
                            .ConfigureAwait(false);
                    loadToken.ThrowIfCancellationRequested();

                    HashSet<string> loadedScheduledSlots = await GetScheduledSlotsAsync(section, date, loadToken)
                        .ConfigureAwait(false);
                    loadToken.ThrowIfCancellationRequested();

                    IReadOnlyList<ClassSessionStatus> loadedStatuses = await _service
                        .GetSessionStatusesAsync(year, section, date, loadToken)
                        .ConfigureAwait(false);
                    loadToken.ThrowIfCancellationRequested();

                    IReadOnlyList<AbsenceDay> loadedDayRows = await _service
                        .ListDaysAsync(year, section, date, loadToken)
                        .ConfigureAwait(false);

                    return (loadedStudents, loadedScheduledSlots, loadedStatuses, loadedDayRows);
                }, loadToken).ConfigureAwait(true);
            }
            if (!CanApply()) { return false; }
            long? selection = SelectedCorrectionStudent?.StudentId;
            Action restoreScroll = OfficeWatchGrid.CaptureScroll(automatic ? _realtimeGrid : null);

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

            _openedDays.Clear();
            foreach (var day in dayRowByCode.Values)
            {
                _openedDays[day.StudentCode] = PilotAbsenceRepository.MapRowDto(day);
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

                DailyAbsenceStudentRow row = new(MarkDailyEdit)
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

                HashSet<string> checkedSlots = existingDay is not null
                    ? AbsenceSlotMapping.ParseRecordedSlots(existingDay.Slots)
                    : [];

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
            if (!automatic) { await OpenDailyDraftAsync(year, section, date, loadToken); }
            if (!CanApply()) { return false; }
            _hasLoadedRoster = true;
            if (automatic && selection is { } id)
            {
                SelectedCorrectionStudent = Students.FirstOrDefault(row => row.StudentId == id);
                if (SelectedCorrectionStudent is null) { NotifyRemovedSelection(); }
            }
            restoreScroll();
            OnPropertyChanged(nameof(CanSave));
            OnPropertyChanged(nameof(IsEmpty));
            StartRealtime(year, section, date);
            return true;
        }
        catch (OperationCanceledException) when (loadToken.IsCancellationRequested)
        {
            // Superseded load was canceled.
        }
        catch (Exception ex) when (!automatic && ex is not OperationCanceledException)
        {
            if (!loadToken.IsCancellationRequested && myGen == _loadGeneration)
            {
                ClearRoster();
                ShowReadFailure(ex);
            }
        }

        return false;
    }

    private void ShowReadFailure(Exception exception) =>
        ReadError = _localizer.GetString("Absence_Daily_ReadFailed") + DescribeError(exception).ReferenceSuffix;

    public async Task SaveAsync(CancellationToken ct = default)
    {
        if (!CanSave || _sending)
        {
            return;
        }

        ct.ThrowIfCancellationRequested();
        using IDisposable busy = BeginBusy();
        var measurements = _pilotSession?.Measurements;
        long saveStartedAt = _timeProvider.GetTimestamp();

        int scopeGeneration = _loadGeneration;
        string year = SchoolYear;
        string section = SelectedSection!;
        DateOnly date = Date;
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
                    AbsenceDate = date,
                    IsFullDay = student.IsFullDay,
                    Slots = student.IsFullDay ? string.Empty : string.Join(",", checkedSlots),
                    Hours = hours,
                    AbsenceType = student.AbsenceType,
                    Reason = string.IsNullOrWhiteSpace(student.Reason) ? null : student.Reason.Trim(),
                    Source = "manual",
                    SchoolYear = year,
                });
            }
            else
            {
                if (_openedDays.ContainsKey(student.StudentCode))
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
                    Section = section,
                    SessionDate = date,
                    Slot = slot.Slot,
                    Status = ClassSessionStatus.NotHeld,
                    SchoolYear = year,
                });
            }
            else if (slot.NoAbsence)
            {
                sessionStatuses.Add(new ClassSessionStatus
                {
                    Section = section,
                    SessionDate = date,
                    Slot = slot.Slot,
                    Status = ClassSessionStatus.NoAbsence,
                    SchoolYear = year,
                });
            }
        }

        // The gateway fingerprints the request. Replay the original payload even if the draft has changed.
        PendingPilotSave? pilotSave = _pendingPilotSave;
        if (_pilotGateway is not null && pilotSave is null)
        {
            string sessions = CaptureSessions();
            List<DailySessionStatusChangeDto> sessionChanges = [];
            for (int i = 0; i < sessions.Length; i++)
            {
                if (_sessionBaseline[i] != sessions[i])
                {
                    sessionChanges.Add(new DailySessionStatusChangeDto(
                        SessionSlots[i].Slot, SessionStatus(_sessionBaseline[i]), SessionStatus(sessions[i])));
                }
            }

            pilotSave = new PendingPilotSave(new SaveDailyAbsencesRequest(
                year,
                section,
                date,
                dayRows.Select(PilotAbsenceRepository.MapRowDto).ToList(),
                deleteCodes,
                CycleCode: _cycleCode)
            {
                ExpectedDayRows = dayRows.Select(day => day.StudentCode).Concat(deleteCodes)
                    .Select(code => _openedDays.GetValueOrDefault(code)).OfType<DailyAbsenceRowDto>().ToArray(),
                SessionStatusChanges = sessionChanges.Count == 0 ? null : sessionChanges,
            }, sessions, _draft?.NewOperationId() ?? Guid.NewGuid().ToString("N"), _editVersion,
                Students.Where(row => row.IsDirty).ToDictionary(row => row, row => row.EditVersion));
        }

        var draft = _draft;
        _sending = true;
        try
        {
            if (pilotSave is not null)
            {
                const string route = PilotDailyAbsencesGateway.DailySaveOperationKey;
                if (draft is not null && !await draft.PrepareAsync(route, pilotSave.OperationId, pilotSave.Request))
                {
                    if (_pendingPilotSave is null) { await draft.CompleteAsync(true); }
                    return;
                }
                // Older servers without durable checkpoints retain the gateway's
                // bounded retries within this explicit save, never a reconnect queue.
                if (draft is { Durable: true })
                {
                    await PilotIdempotentOperationRunner.SendCheckpointAsync(route, pilotSave.OperationId,
                        () => _pilotGateway!.SaveDailyAbsencesAsync(pilotSave.Request, ct));
                }
                else { await _pilotGateway!.SaveDailyAbsencesAsync(pilotSave.Request, ct); }
            }
            else
            {
                await Task.Run(() => _service.RecordDailySaveAsync(
                    year, section, date, dayRows, deleteCodes, sessionStatuses, ct), ct).ConfigureAwait(true);
            }
        }
        catch (Exception ex) when (scopeGeneration != _loadGeneration)
        {
            LogStaleSaveFailure(ex, scopeGeneration);
            return;
        }
        catch (Exception ex) when (pilotSave is not null && IsUnconfirmedPilotSave(ex))
        {
            _pendingPilotSave = pilotSave;
            MarkDirty();
            StatusMessage = _localizer.CurrentCulture.TwoLetterISOLanguageName == "fr"
                ? "L’enregistrement des absences reste à confirmer. Vos modifications sont conservées ici. Cliquez de nouveau sur Enregistrer pour réessayer."
                : "لم يتم تأكيد حفظ الغياب. تعديلاتك ما زالت في هذه الصفحة. اضغط على حفظ مرة أخرى لإعادة المحاولة.";
            measurements?.Record(OfficeScreen.DailyAbsences, OfficeMetric.SaveUnconfirmed,
                OfficeMeasurements.ElapsedMs(_timeProvider, saveStartedAt));
            return;
        }
        catch (Pencil2ApiException ex) when (pilotSave is not null &&
            ex.ErrorCode is "ABSENCE_DAY_CONFLICT" or "ABSENCE_SESSION_CONFLICT")
        {
            _pendingPilotSave = null;
            MarkDirty();
            if (draft is not null) { await draft.CompleteAsync(true); }
            if (scopeGeneration == _loadGeneration)
            {
                StatusMessage = ex.ErrorCode == "ABSENCE_SESSION_CONFLICT"
                    ? French
                        ? "Une autre session a modifié l’état d’un cours. Votre saisie est conservée ici. Vérifiez l’état actualisé avant d’enregistrer."
                        : "تغيّرت حالة إحدى الحصص في جلسة أخرى. تعديلاتك باقية هنا. راجع الحالة المحدّثة قبل إعادة الحفظ."
                    : French
                        ? "Une autre session a modifié les absences. Aucun changement enregistré. Conservez votre saisie et vérifiez la feuille actualisée."
                        : "تغيّر الغياب في جلسة أخرى. لم تُحفظ تعديلاتك وهي باقية هنا. احتفظ بها وراجع اللائحة المحدّثة قبل الحفظ.";
            }
            measurements?.Record(OfficeScreen.DailyAbsences, OfficeMetric.SaveConflict,
                OfficeMeasurements.ElapsedMs(_timeProvider, saveStartedAt));
            return;
        }
        catch (Exception) when (pilotSave is not null)
        {
            _pendingPilotSave = null;
            if (draft is not null) { await draft.CompleteAsync(true); }
            StatusMessage = null;
            measurements?.Record(OfficeScreen.DailyAbsences, OfficeMetric.SaveFailed,
                OfficeMeasurements.ElapsedMs(_timeProvider, saveStartedAt));
            throw;
        }
        finally { _sending = false; }

        if (scopeGeneration != _loadGeneration || draft is { IsCurrent: false })
        {
            return;
        }

        if (draft?.Pending is { } submitted) { AdvanceDailyBaseline(submitted.Sent); }
        if (pilotSave is not null) { _sessionBaseline = pilotSave.Sessions; }
        _pendingPilotSave = null;
        foreach (string code in pilotSave?.Request.DeleteStudentCodes ?? deleteCodes)
        {
            _openedDays.Remove(code);
        }
        foreach (var row in pilotSave?.Request.DayRows ?? dayRows.Select(PilotAbsenceRepository.MapRowDto))
        {
            _openedDays[row.StudentCode] = row;
        }

        foreach (DailyAbsenceStudentRow student in Students)
        {
            if (pilotSave is null || (pilotSave.RowVersions.TryGetValue(student, out int sentVersion)
                && sentVersion == student.EditVersion))
            {
                student.MarkClean();
            }
        }

        if (pilotSave is not null && pilotSave.EditVersion != _editVersion)
        {
            MarkDirty();
            if (draft is not null) { await draft.CompleteAsync(true); }
            StatusMessage = _localizer.CurrentCulture.TwoLetterISOLanguageName == "fr"
                ? "L’enregistrement précédent est confirmé. Cliquez sur Enregistrer pour appliquer les modifications plus récentes."
                : "تم تأكيد الحفظ السابق. اضغط على حفظ لتطبيق التعديلات الأحدث.";
            measurements?.Record(OfficeScreen.DailyAbsences, OfficeMetric.SaveConfirmed,
                OfficeMeasurements.ElapsedMs(_timeProvider, saveStartedAt));
            return;
        }

        ClearDirty();
        if (draft is not null) { await draft.CompleteAsync(false); }
        StatusMessage = _localizer.CurrentCulture.TwoLetterISOLanguageName == "fr"
            ? "Absences enregistrées sur le serveur" : "تم حفظ الغياب بنجاح";
        if (pilotSave is not null)
        {
            measurements?.Record(OfficeScreen.DailyAbsences, OfficeMetric.SaveConfirmed,
                OfficeMeasurements.ElapsedMs(_timeProvider, saveStartedAt));
        }
    }


    private static string? SessionStatus(char state) => state switch
    {
        'N' => ClassSessionStatus.NotHeld,
        'A' => ClassSessionStatus.NoAbsence,
        _ => null,
    };

    private static bool IsUnconfirmedPilotSave(Exception exception) => exception switch
    {
        Pencil2ApiException apiException =>
            PilotIdempotentOperationRunner.ClassifyApiException(apiException) == PilotOperationFailureKind.Retryable,
        OperationCanceledException or JsonException => true,
        _ => PilotIdempotentOperationRunner.IsTransientTransportException(exception, callerCancelled: false),
    };

    private void MarkDailyEdit()
    {
        _editVersion++;
        if (_pendingPilotSave is null) { StatusMessage = null; }
        MarkDirty();
        _draft?.Changed();
    }

    private void LogStaleSaveFailure(Exception exception, int scopeGeneration)
    {
        ErrorClassification classification = ErrorClassifier.Classify(exception);
        if (classification.Kind is ErrorKind.Cancelled or ErrorKind.Expected)
        {
            return;
        }

        (_logger ?? Log.Logger).Warning(
            "Superseded daily absence save failed ({ErrorKind}, {ExceptionType}) for generation {ScopeGeneration} (current {CurrentGeneration})",
            classification.Kind,
            classification.Root.GetType().Name,
            scopeGeneration,
            _loadGeneration);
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
                    MarkDailyEdit();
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
                .ConfigureAwait(false);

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
                scheduled.UnionWith(
                    AbsenceSlotMapping.AttendanceSlotsFor(lesson.Period, lesson.SlotKey));
            }

            return scheduled;
        }
        catch (ModuleNotAvailableException)
        {
            return new HashSet<string>(SlotKeys, StringComparer.OrdinalIgnoreCase);
        }
    }
}
