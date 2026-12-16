// M6 staff section: staff-attendance view-model (core lifecycle, school year, read-only guard,
// busy/loading separation, and commands). Split into partial files by responsibility:
// - StaffAttendanceViewModel.cs (core lifecycle, commands, read-only guard)
// - StaffAttendanceViewModel.Form.cs (add/edit form, field validation, save/edit/reset)
// - StaffAttendanceViewModel.Impact.cs (async timetable absence-impact preview)
// - StaffAttendanceViewModel.Registry.cs (stat cards, filters, paging, delete, grid projection)
using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Errors;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.Application.Auth;
using Pencil2.Application.Staff;
using Pencil2.App.Services.Pilot;
using Pencil2.Contracts;
using Pencil2.Domain.Staff;
using Pencil2.Domain.Teachers;
using ISchoolYearProvider = Pencil2.App.Common.Session.ISchoolYearProvider;

namespace Pencil2.App.Staff;

/// <summary>One weekday-period choice for the absence form.</summary>
public sealed record PeriodOption(AbsencePeriod Value, string Label);

/// <summary>One type choice for the form and the list filter.</summary>
public sealed record AttendanceTypeOption(string Code, string Label);

/// <summary>One reason choice: standard reasons plus the dynamic medical option (PQ-5).</summary>
public sealed record ReasonOption(string Value, string Label);

/// <summary>Grid projection: formatting stays in the VM so XAML needs no value converters.</summary>
public sealed record StaffAttendanceGridRow(
    int Index,
    StaffAttendanceRow Source,
    string DateText,
    string TypeLabel,
    string PeriodLabel,
    string TimeText,
    string ReasonText,
    string SectionsText,
    bool IsBeingEdited = false)
{
    public StaffAttendanceRecord Record => Source.Record;

    public bool IsLate => Record.Type == AttendanceType.Late;

    public string TeacherName => Record.TeacherName ?? string.Empty;

    public string SubjectText => string.IsNullOrWhiteSpace(Record.Subject) ? "—" : Record.Subject;

    public string NotesText => Record.Notes ?? string.Empty;

    public bool HasNotes => !string.IsNullOrWhiteSpace(Record.Notes);

    public bool HasSections => !IsLate && Source.AffectedSections.Count > 0;
}

/// <summary>One lost session in the form's absence-impact panel (date, slot, section, subject).</summary>
public sealed record AbsenceImpactRow(
    string DateText,
    string DayName,
    string Time,
    string Section,
    string Subject);

public sealed partial class StaffAttendanceViewModel : PageViewModel, IPageActivation, IDisposable
{
    public const int DefaultPageSize = 20;
    public const int DebounceMs = 150;
    internal const string DisplayDateFormat = "dd/MM/yyyy";

    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    private static readonly CultureInfo ArabicCulture = CultureInfo.GetCultureInfo("ar");
    private static readonly string[] AcceptedDateFormats = [DisplayDateFormat, "d/M/yyyy", "yyyy-MM-dd"];

    private readonly IStaffAttendanceService _service;
    private readonly ILocalizer _localizer;
    private readonly IUserPrompts _prompts;
    private readonly IMessageService? _messages;
    private readonly IActorProvider _actor;
    private readonly ISchoolYearProvider? _schoolYears;
    private readonly IAcademicWriteGuard? _writeGuard;
    private readonly TimeProvider _clock;
    private readonly Debouncer _subjectDebouncer;
    private readonly Debouncer _filterDebouncer;
    private readonly Debouncer _impactDebouncer;

    private readonly IAsyncRelayCommand _refreshCommand;
    private readonly IAsyncRelayCommand _clearFiltersCommand;
    private readonly IAsyncRelayCommand _saveCommand;
    private readonly IRelayCommand _cancelEditCommand;
    private readonly IRelayCommand _toggleFormCommand;
    private readonly IRelayCommand _showFormCommand;
    private readonly IRelayCommand<StaffAttendanceGridRow> _editRowCommand;
    private readonly IAsyncRelayCommand<StaffAttendanceGridRow> _deleteRowCommand;
    private readonly IAsyncRelayCommand _nextPageCommand;
    private readonly IAsyncRelayCommand _prevPageCommand;
    private readonly IAsyncRelayCommand<int> _goToPageCommand;

    private bool _isActivated;
    private bool _isUpdatingForm;
    private int _listLoadingCount;
    private bool _isSaving;
    private bool _isFormExpanded = true;
    private bool _isReadOnlyYear;
    private string? _readOnlyReason;
    private string _schoolYear = string.Empty;
    private string? _errorMessage;
    private string? _liveAnnouncement;
    private bool _hasTimetableData = true;
    private int _impactRequestId;
    private int _queryRequestId;
    private readonly PilotSessionState? _pilotSession;
    private readonly ITeachersStaffAttendanceScreenGateway? _teachersStaffScreen;
    private StaffAttendanceScreenResponse? _cachedServerAttendance;

    internal const string ServerReadOnlyReason =
        "عرض الحضور من الخادم للقراءة فقط في تاريخ واحد. التسجيل والتعديل والحذف غير متاحة.";

    /// <summary>Central-server read-only fallback when <see cref="IStaffAttendanceService"/> is not server-backed.</summary>
    public bool IsServerReadOnly => _pilotSession is { IsPilotMode: true } && _service is not PilotStaffAttendanceService;

    public StaffAttendanceViewModel(
        IStaffAttendanceService service,
        ICommandErrorSink errors,
        ILocalizer localizer,
        IUserPrompts prompts,
        IActorProvider actor,
        ISchoolYearProvider? schoolYears = null,
        TimeProvider? timeProvider = null,
        IMessageService? messages = null,
        IAcademicWriteGuard? writeGuard = null,
        PilotSessionState? pilotSession = null,
        ITeachersStaffAttendanceScreenGateway? teachersStaffScreen = null)
        : base(errors)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(localizer);
        ArgumentNullException.ThrowIfNull(prompts);
        ArgumentNullException.ThrowIfNull(actor);

        _service = service;
        _localizer = localizer;
        _prompts = prompts;
        _messages = messages;
        _actor = actor;
        _schoolYears = schoolYears;
        _writeGuard = writeGuard;
        _pilotSession = pilotSession;
        _teachersStaffScreen = teachersStaffScreen;
        _clock = timeProvider ?? TimeProvider.System;
        _subjectDebouncer = new Debouncer(TimeSpan.FromMilliseconds(DebounceMs), errors.Report, timeProvider);
        _filterDebouncer = new Debouncer(TimeSpan.FromMilliseconds(DebounceMs), errors.Report, timeProvider);
        _impactDebouncer = new Debouncer(TimeSpan.FromMilliseconds(DebounceMs), errors.Report, timeProvider);

        _refreshCommand = GuardedCommand(ct => RefreshAsync(ct), () => !IsBusy);
        RefreshCommand = _refreshCommand;
        _clearFiltersCommand = GuardedCommand(ct => ClearFiltersAsync(ct), () => !IsBusy);
        ClearFiltersCommand = _clearFiltersCommand;
        _saveCommand = GuardedCommand(ct => SaveAsync(ct), () => !IsBusy && CanWrite && IsFormExpanded);
        SaveCommand = _saveCommand;
        _cancelEditCommand = GuardedSyncCommand(CancelEdit, () => !IsBusy && IsEditing);
        CancelEditCommand = _cancelEditCommand;
        _toggleFormCommand = GuardedSyncCommand(ToggleForm, () => CanWrite);
        ToggleFormCommand = _toggleFormCommand;
        _showFormCommand = GuardedSyncCommand(ShowForm, () => CanWrite);
        ShowFormCommand = _showFormCommand;
        _editRowCommand = GuardedSyncCommand<StaffAttendanceGridRow>(
            EditRow, row => !IsBusy && CanWrite && row is not null);
        EditRowCommand = _editRowCommand;
        _deleteRowCommand = GuardedCommand<StaffAttendanceGridRow>(
            (row, ct) => DeleteRowAsync(row, ct), row => !IsBusy && CanWrite && row is not null);
        DeleteRowCommand = _deleteRowCommand;
        _nextPageCommand = GuardedCommand(ct => GoToPageAsync(Page + 1, ct), () => !IsBusy && Page < TotalPages);
        NextPageCommand = _nextPageCommand;
        _prevPageCommand = GuardedCommand(ct => GoToPageAsync(Page - 1, ct), () => !IsBusy && Page > 1);
        PrevPageCommand = _prevPageCommand;
        _goToPageCommand = GuardedCommand<int>(
            (target, ct) => GoToPageAsync(target, ct),
            target => !IsBusy && target >= 1 && target <= TotalPages && target != Page);
        GoToPageCommand = _goToPageCommand;

        TypeOptions =
        [
            new(AttendanceTypeCodes.Absence, localizer.GetString("StaffAttendance.TypeAbsence")),
            new(AttendanceTypeCodes.Late, localizer.GetString("StaffAttendance.TypeLate")),
        ];
        PeriodOptions =
        [
            new(AbsencePeriod.FullDay, localizer.GetString("StaffAttendance.PeriodFullDay")),
            new(AbsencePeriod.Morning, localizer.GetString("StaffAttendance.PeriodMorning")),
            new(AbsencePeriod.Afternoon, localizer.GetString("StaffAttendance.PeriodAfternoon")),
        ];
        FilterTypeOptions =
        [
            new(string.Empty, localizer.GetString("StaffAttendance.AllTypes")),
            new(AttendanceTypeCodes.Absence, localizer.GetString("StaffAttendance.TypeAbsence")),
            new(AttendanceTypeCodes.Late, localizer.GetString("StaffAttendance.TypeLate")),
        ];
        ReasonOptions =
        [
            .. StaffAttendanceReasons.Options.Select(reason => new ReasonOption(reason, reason)),
            new(StaffAttendanceReasons.MedicalValue,
                localizer.GetString("StaffAttendance.MedicalReason")),
        ];
        _subjectFilterOptions =
        [
            new(string.Empty, localizer.GetString("StaffAttendance.AllSubjects")),
        ];

        _fromDate = TodayText();
        _toDate = _fromDate;
    }

    /// <summary>Notifies the view to focus a named field (e.g., first invalid input or edit target).</summary>
    public event EventHandler<string?>? FocusFieldRequested;

    internal Task SubjectDebouncePending => _subjectDebouncer.Pending;

    internal Task FilterDebouncePending => _filterDebouncer.Pending;

    internal Task ImpactDebouncePending => _impactDebouncer.Pending;

    public static IReadOnlyList<string> TypeCodes { get; } =
        [AttendanceTypeCodes.Absence, AttendanceTypeCodes.Late];

    // ── School year, read-only & loading state ──

    public string SchoolYear
    {
        get => _schoolYear;
        set
        {
            string normalized = value ?? string.Empty;
            if (SetProperty(ref _schoolYear, normalized))
            {
                _cachedServerAttendance = null;
                UpdateReadOnlyState();
                NotifyStatLabelsChanged();
                if (_isActivated && normalized.Length > 0)
                {
                    ResetForm();
                    Page = 1;
                }
            }
        }
    }

    public bool IsReadOnlyYear
    {
        get => _isReadOnlyYear;
        private set
        {
            if (SetProperty(ref _isReadOnlyYear, value))
            {
                OnPropertyChanged(nameof(CanWrite));
                OnPropertyChanged(nameof(ShowFormCard));
                OnPropertyChanged(nameof(ShowHeaderAddAction));
                OnPropertyChanged(nameof(ShowEmptyAddAction));
            }
        }
    }

    public string? ReadOnlyReason
    {
        get => _readOnlyReason;
        private set
        {
            if (SetProperty(ref _readOnlyReason, value))
            {
                OnPropertyChanged(nameof(HasReadOnlyReason));
            }
        }
    }

    public bool HasReadOnlyReason => IsReadOnlyYear && !string.IsNullOrWhiteSpace(ReadOnlyReason);

    public bool CanWrite =>
        !IsServerReadOnly
        && AccessPolicy.IsAllowed(_actor.Current, Capability.StaffWrite)
        && !IsReadOnlyYear;

    public bool IsLoadingList => _listLoadingCount > 0;

    public bool IsSaving
    {
        get => _isSaving;
        private set => SetProperty(ref _isSaving, value);
    }

    public bool IsFormExpanded
    {
        get => _isFormExpanded;
        set
        {
            if (SetProperty(ref _isFormExpanded, value))
            {
                OnPropertyChanged(nameof(ShowFormCard));
                OnPropertyChanged(nameof(ShowHeaderAddAction));
                OnPropertyChanged(nameof(ToggleFormLabel));
                _saveCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public bool ShowFormCard => CanWrite && IsFormExpanded;

    public bool ShowHeaderAddAction => CanWrite && !IsFormExpanded;

    public string ToggleFormLabel => IsFormExpanded
        ? _localizer.GetString("StaffAttendance.HideFormButton")
        : _localizer.GetString("StaffAttendance.ShowFormButton");

    public string? ErrorMessage
    {
        get => _errorMessage;
        private set => SetProperty(ref _errorMessage, value);
    }

    public string? LiveAnnouncement
    {
        get => _liveAnnouncement;
        private set => SetProperty(ref _liveAnnouncement, value);
    }

    public bool HasNoResults => !IsLoadingList && Total == 0 && string.IsNullOrEmpty(ErrorMessage);

    public bool HasResults => !IsLoadingList && Total > 0 && string.IsNullOrEmpty(ErrorMessage);

    public bool HasTimetableData
    {
        get => _hasTimetableData;
        private set
        {
            if (SetProperty(ref _hasTimetableData, value))
            {
                AcknowledgeNoTimetable = false;
                OnPropertyChanged(nameof(ShowNoTimetable));
                OnPropertyChanged(nameof(ShowNoTimetableAck));
            }
        }
    }

    /// <summary>Shared no-timetable banner (rebuild plan §5.3): the fallback keeps every date.</summary>
    public bool ShowNoTimetable => !HasTimetableData && !IsLoadingList && _isActivated;

    public string NoTimetableText => _localizer.GetString("Staff.NoTimetable");

    // ── Commands ──

    public IRelayCommand RefreshCommand { get; }
    public IRelayCommand ClearFiltersCommand { get; }
    public IRelayCommand SaveCommand { get; }
    public IRelayCommand CancelEditCommand { get; }
    public IRelayCommand ToggleFormCommand { get; }
    public IRelayCommand ShowFormCommand { get; }
    public IRelayCommand<StaffAttendanceGridRow> EditRowCommand { get; }
    public IRelayCommand<StaffAttendanceGridRow> DeleteRowCommand { get; }
    public IRelayCommand NextPageCommand { get; }
    public IRelayCommand PrevPageCommand { get; }
    public IRelayCommand<int> GoToPageCommand { get; }

    // ── Lifecycle ──

    public Task ActivateAsync(CancellationToken ct = default) =>
        InitializeOrRefreshAsync(resetPageAndFilters: true, ct);

    public Task RefreshAsync(CancellationToken ct = default) =>
        InitializeOrRefreshAsync(resetPageAndFilters: false, ct);

    private async Task InitializeOrRefreshAsync(bool resetPageAndFilters, CancellationToken ct)
    {
        using IDisposable busy = BeginBusy();
        using IDisposable listBusy = BeginListLoading();
        await ResolveYearAsync(ct).ConfigureAwait(true);
        UpdateReadOnlyState();

        if (string.IsNullOrWhiteSpace(SchoolYear))
        {
            ErrorMessage = _localizer.GetString("StaffAttendance.NoYear");
            return;
        }

        _isActivated = true;
        if (resetPageAndFilters)
        {
            _subjectDebouncer.Cancel();
            FilterDateError = null;
            Page = 1;
            IsFormExpanded = CanWrite;
        }

        _filterDebouncer.Cancel();
        _impactDebouncer.Cancel();
        _impactRequestId++;
        ClearImpactData();
        AcknowledgeNoTimetable = false;
        ErrorMessage = null;
        _cachedServerAttendance = null;

        try
        {
            if (!IsServerReadOnly)
            {
                await LoadOptionsAsync(ct).ConfigureAwait(true);
            }

            await LoadAsync(ct).ConfigureAwait(true);
            if (!IsServerReadOnly)
            {
                TriggerImpactReload();
            }
        }
        catch (OperationCanceledException cancellation) when (ErrorClassifier.IsCancellation(cancellation))
        {
        }
        catch (Exception ex)
        {
            SetLoadError(ex);
        }
    }

    public override void Dispose()
    {
        _impactRequestId++;
        _queryRequestId++;
        ClearImpactData();
        _subjectDebouncer.Dispose();
        _filterDebouncer.Dispose();
        _impactDebouncer.Dispose();
        base.Dispose();
    }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        switch (e.PropertyName)
        {
            case null:
                NotifyListStateProperties();
                NotifyAllCommands();
                break;
            case nameof(IsBusy):
                NotifyAllCommands();
                break;
            case nameof(IsLoadingList):
                NotifyListStateProperties();
                break;
            case nameof(ErrorMessage):
            case nameof(Total):
                OnPropertyChanged(nameof(HasNoResults));
                OnPropertyChanged(nameof(HasResults));
                break;
            case nameof(CanWrite):
                _saveCommand.NotifyCanExecuteChanged();
                _editRowCommand.NotifyCanExecuteChanged();
                _deleteRowCommand.NotifyCanExecuteChanged();
                _toggleFormCommand.NotifyCanExecuteChanged();
                _showFormCommand.NotifyCanExecuteChanged();
                break;
            case nameof(IsEditing):
                _cancelEditCommand.NotifyCanExecuteChanged();
                break;
            case nameof(Page):
            case nameof(TotalPages):
                _nextPageCommand.NotifyCanExecuteChanged();
                _prevPageCommand.NotifyCanExecuteChanged();
                _goToPageCommand.NotifyCanExecuteChanged();
                break;
        }
    }

    private void NotifyListStateProperties()
    {
        OnPropertyChanged(nameof(HasNoResults));
        OnPropertyChanged(nameof(HasResults));
        OnPropertyChanged(nameof(ShowNoTimetable));
    }

    private void NotifyAllCommands()
    {
        _refreshCommand.NotifyCanExecuteChanged();
        _clearFiltersCommand.NotifyCanExecuteChanged();
        _saveCommand.NotifyCanExecuteChanged();
        _cancelEditCommand.NotifyCanExecuteChanged();
        _toggleFormCommand.NotifyCanExecuteChanged();
        _showFormCommand.NotifyCanExecuteChanged();
        _editRowCommand.NotifyCanExecuteChanged();
        _deleteRowCommand.NotifyCanExecuteChanged();
        _nextPageCommand.NotifyCanExecuteChanged();
        _prevPageCommand.NotifyCanExecuteChanged();
        _goToPageCommand.NotifyCanExecuteChanged();
    }

    private void ToggleForm()
    {
        if (!CanWrite)
        {
            return;
        }

        if (IsFormExpanded)
        {
            if (IsEditing)
            {
                ResetForm();
            }

            IsFormExpanded = false;
        }
        else
        {
            ShowForm();
        }
    }

    private void ShowForm()
    {
        if (!CanWrite)
        {
            return;
        }

        IsFormExpanded = true;
        RequestFocus("Teacher");
    }

    private void RequestFocus(string? fieldKey) => FocusFieldRequested?.Invoke(this, fieldKey);

    private void Announce(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return;
        }

        // Toggle via null when repeating an identical message so the view observes each event.
        if (string.Equals(_liveAnnouncement, message, StringComparison.Ordinal))
        {
            LiveAnnouncement = null;
        }

        LiveAnnouncement = message;
    }

    private void UpdateReadOnlyState()
    {
        if (IsServerReadOnly)
        {
            IsReadOnlyYear = true;
            ReadOnlyReason = ServerReadOnlyReason;
            if (!IsEditing)
            {
                IsFormExpanded = false;
            }

            return;
        }

        if (_writeGuard is null || string.IsNullOrWhiteSpace(SchoolYear))
        {
            IsReadOnlyYear = false;
            ReadOnlyReason = null;
            return;
        }

        bool hasRoleCapability = AccessPolicy.IsAllowed(_actor.Current, Capability.StaffWrite);
        AcademicWriteDecision decision = _writeGuard.Evaluate(
            AcademicWriteIntent.ForYear(Capability.StaffWrite, SchoolYear));
        IsReadOnlyYear = decision.IsRefused && hasRoleCapability;
        ReadOnlyReason = IsReadOnlyYear ? decision.Reason : null;
        if (IsReadOnlyYear && !IsEditing)
        {
            IsFormExpanded = false;
        }
    }

    private async Task ResolveYearAsync(CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(SchoolYear) || _schoolYears is null)
        {
            return;
        }

        string? activeYear = await _schoolYears.GetActiveAsync(ct).ConfigureAwait(true);
        if (!string.IsNullOrWhiteSpace(activeYear))
        {
            SchoolYear = activeYear.Trim();
        }
    }

    private ListLoadingScope BeginListLoading()
    {
        if (_listLoadingCount++ == 0)
        {
            OnPropertyChanged(nameof(IsLoadingList));
        }

        return new ListLoadingScope(this);
    }

    private sealed class ListLoadingScope(StaffAttendanceViewModel owner) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            if (--owner._listLoadingCount == 0)
            {
                owner.OnPropertyChanged(nameof(IsLoadingList));
            }
        }
    }

    internal static bool TryParseDate(string? value, out DateOnly date)
    {
        ReadOnlySpan<char> text = value.AsSpan().Trim();
        if (text.IsEmpty)
        {
            date = default;
            return false;
        }

        return DateOnly.TryParseExact(text, AcceptedDateFormats, Invariant, DateTimeStyles.None, out date);
    }

    internal static string FormatDate(DateOnly date) =>
        date.ToString(DisplayDateFormat, Invariant);

    private static string? NullIfBlank(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private string TodayText() =>
        FormatDate(DateOnly.FromDateTime(_clock.GetLocalNow().DateTime));
}
