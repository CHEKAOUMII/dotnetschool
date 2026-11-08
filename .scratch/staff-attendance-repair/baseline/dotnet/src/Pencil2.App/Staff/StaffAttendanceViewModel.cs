// M6 staff section: staff-attendance view-model (rebuild plan §6.3, old plan §5.4).
// Ports js/pages/staff-attendance.js: the «تسجيل غياب أو تأخر» form (type toggle,
// subject filter, teacher, absence period, single date or range + day pill, reason,
// late arrival/duration, notes), the month-scoped stat cards (PQ-A1), the
// type/date-filtered registry with paging 20, edit (single record) and delete
// (soft delete + audit, PF-6). Duplicate/partial saves are reported from the
// service outcome; the no-timetable banner makes the legacy fallback visible.
using System.Globalization;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common;
using Pencil2.App.Common.Errors;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Common.Session;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.Application.Auth;
using Pencil2.Application.Staff;
using Pencil2.Domain.Staff;
using Pencil2.Domain.Teachers;
using ISchoolYearProvider = Pencil2.App.Common.Session.ISchoolYearProvider;

namespace Pencil2.App.Staff;

/// <summary>One weekday-period choice for the absence form (legacy period select).</summary>
public sealed record PeriodOption(AbsencePeriod Value, string Label);

/// <summary>One type choice for the form and the list filter.</summary>
public sealed record AttendanceTypeOption(string Code, string Label);

/// <summary>One reason choice: legacy values are the labels, except the medical option
/// injected on load with value <c>medical</c> and label «شهادة طبية» (PQ-5).</summary>
public sealed record ReasonOption(string Value, string Label);

/// <summary>Grid projection: formatting stays in the VM so the XAML has no converters
/// for Arabic labels and the legacy date/period text.</summary>
public sealed record StaffAttendanceGridRow(
    int Index,
    StaffAttendanceRow Source,
    string DateText,
    string TypeLabel,
    string PeriodLabel,
    string TimeText,
    string ReasonText,
    string SectionsText)
{
    public StaffAttendanceRecord Record => Source.Record;

    public bool IsLate => Record.Type == AttendanceType.Late;

    public string TeacherName => Record.TeacherName ?? string.Empty;

    public string SubjectText => string.IsNullOrWhiteSpace(Record.Subject) ? "—" : Record.Subject;

    public string NotesText => Record.Notes ?? string.Empty;
}

/// <summary>One lost session in the form's absence-impact panel (date, slot, section, subject).</summary>
public sealed record AbsenceImpactRow(
    string DateText,
    string DayName,
    string Time,
    string Section,
    string Subject);

public sealed class StaffAttendanceViewModel : PageViewModel, IPageActivation, IDisposable
{
    public const int DefaultPageSize = 20;
    public const int DebounceMs = 150;

    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    private readonly IStaffAttendanceService _service;
    private readonly ILocalizer _localizer;
    private readonly IUserPrompts _prompts;
    private readonly IActorProvider _actor;
    private readonly ISchoolYearProvider? _schoolYears;
    private readonly TimeProvider _clock;
    private readonly Debouncer _subjectDebouncer;
    private readonly Debouncer _filterDebouncer;
    private readonly Debouncer _impactDebouncer;
    private readonly ICompensationService? _compensation;

    private readonly IAsyncRelayCommand _refreshCommand;
    private readonly IAsyncRelayCommand _clearFiltersCommand;
    private readonly IAsyncRelayCommand _saveCommand;
    private readonly IRelayCommand _cancelEditCommand;
    private readonly IRelayCommand<StaffAttendanceGridRow> _editRowCommand;
    private readonly IAsyncRelayCommand<StaffAttendanceGridRow> _deleteRowCommand;
    private readonly IAsyncRelayCommand _nextPageCommand;
    private readonly IAsyncRelayCommand _prevPageCommand;
    private readonly IAsyncRelayCommand<int> _goToPageCommand;

    private bool _isActivated;
    private bool _isUpdatingForm;
    private string _schoolYear = string.Empty;
    private string? _errorMessage;
    private StaffAttendanceMonthStats? _stats;
    private bool _hasTimetableData = true;

    private string _typeCode = AttendanceTypeCodes.Absence;
    private string _subjectFilter = string.Empty;
    private StaffTeacherOption? _selectedTeacher;
    private AbsencePeriod _selectedPeriod = AbsencePeriod.FullDay;
    private string _fromDate = string.Empty;
    private string _toDate = string.Empty;
    private string _selectedReason = string.Empty;
    private string _arrivalTime = string.Empty;
    private string _lateMinutesText = string.Empty;
    private string _notes = string.Empty;
    private string? _formError;
    private int? _editingId;
    private string _editingName = string.Empty;

    private IReadOnlyList<string> _subjectOptions = [];
    private IReadOnlyList<AttendanceTypeOption> _subjectFilterOptions = [];
    private IReadOnlyList<StaffTeacherOption> _teacherOptions = [];

    private string _filterTypeCode = string.Empty;
    private string _filterDate = string.Empty;

    private IReadOnlyList<StaffAttendanceGridRow> _rows = [];
    private IReadOnlyList<AbsenceImpactRow> _impactRows = [];
    private string _impactSummary = string.Empty;
    private string _impactSections = string.Empty;
    private string _impactNotice = string.Empty;
    private bool _isImpactLoading;
    private StaffAttendanceGridRow? _selectedRow;
    private int _page = 1;
    private int _total;
    private int _totalPages = 1;

    public StaffAttendanceViewModel(
        IStaffAttendanceService service,
        ICommandErrorSink errors,
        ILocalizer localizer,
        IUserPrompts prompts,
        IActorProvider actor,
        ISchoolYearProvider? schoolYears = null,
        TimeProvider? timeProvider = null,
        ICompensationService? compensation = null)
        : base(errors)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(localizer);
        ArgumentNullException.ThrowIfNull(prompts);
        ArgumentNullException.ThrowIfNull(actor);

        _service = service;
        _localizer = localizer;
        _prompts = prompts;
        _actor = actor;
        _schoolYears = schoolYears;
        _clock = timeProvider ?? TimeProvider.System;
        _subjectDebouncer = new Debouncer(TimeSpan.FromMilliseconds(DebounceMs), errors.Report, timeProvider);
        _filterDebouncer = new Debouncer(TimeSpan.FromMilliseconds(DebounceMs), errors.Report, timeProvider);
        _impactDebouncer = new Debouncer(TimeSpan.FromMilliseconds(DebounceMs), errors.Report, timeProvider);
        _compensation = compensation;

        _refreshCommand = GuardedCommand(ct => RefreshAsync(ct), () => !IsBusy);
        RefreshCommand = _refreshCommand;
        _clearFiltersCommand = GuardedCommand(ct => ClearFiltersAsync(ct), () => !IsBusy);
        ClearFiltersCommand = _clearFiltersCommand;
        _saveCommand = GuardedCommand(ct => SaveAsync(ct), () => !IsBusy && CanWrite);
        SaveCommand = _saveCommand;
        _cancelEditCommand = GuardedSyncCommand(CancelEdit, () => !IsBusy && IsEditing);
        CancelEditCommand = _cancelEditCommand;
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
            .. StaffAttendanceService.ReasonOptions.Select(reason => new ReasonOption(reason, reason)),
            new(StaffAttendanceService.MedicalReasonValue,
                localizer.GetString("StaffAttendance.MedicalReason")),
        ];
        _subjectFilterOptions =
        [
            new(string.Empty, localizer.GetString("StaffAttendance.AllSubjects")),
        ];

        _fromDate = TodayText();
        _toDate = _fromDate;
    }

    internal Task SubjectDebouncePending => _subjectDebouncer.Pending;

    internal Task FilterDebouncePending => _filterDebouncer.Pending;

    internal Task ImpactDebouncePending => _impactDebouncer.Pending;

    public static IReadOnlyList<string> TypeCodes { get; } =
        [AttendanceTypeCodes.Absence, AttendanceTypeCodes.Late];

    // ── School year & state ──

    public string SchoolYear
    {
        get => _schoolYear;
        set
        {
            string normalized = value ?? string.Empty;
            if (SetProperty(ref _schoolYear, normalized) && _isActivated && normalized.Length > 0)
            {
                ResetForm();
                Page = 1;
            }
        }
    }

    public bool CanWrite => AccessPolicy.IsAllowed(_actor.Current, Capability.StaffWrite);

    public string? ErrorMessage
    {
        get => _errorMessage;
        private set
        {
            if (SetProperty(ref _errorMessage, value))
            {
                OnPropertyChanged(nameof(HasNoResults));
                OnPropertyChanged(nameof(HasResults));
            }
        }
    }

    public bool HasNoResults => !IsBusy && Total == 0 && string.IsNullOrEmpty(ErrorMessage);

    public bool HasResults => !IsBusy && Total > 0 && string.IsNullOrEmpty(ErrorMessage);

    // ── Stat cards (PQ-A1: month-scoped absences/lates, year-scoped total) ──

    public StaffAttendanceMonthStats? Stats
    {
        get => _stats;
        private set
        {
            if (SetProperty(ref _stats, value))
            {
                OnPropertyChanged(nameof(AbsencesThisMonth));
                OnPropertyChanged(nameof(LatesThisMonth));
                OnPropertyChanged(nameof(YearTotal));
            }
        }
    }

    public int AbsencesThisMonth => Stats?.AbsencesThisMonth ?? 0;

    public int LatesThisMonth => Stats?.LatesThisMonth ?? 0;

    public int YearTotal => Stats?.YearTotal ?? 0;

    public bool HasTimetableData
    {
        get => _hasTimetableData;
        private set
        {
            if (SetProperty(ref _hasTimetableData, value))
            {
                OnPropertyChanged(nameof(ShowNoTimetable));
            }
        }
    }

    /// <summary>Shared no-timetable banner (rebuild plan §5.3): the fallback keeps every date.</summary>
    public bool ShowNoTimetable => !HasTimetableData && !IsBusy && _isActivated;

    public string NoTimetableText => _localizer.GetString("Staff.NoTimetable");

    // ── Form ──

    public IReadOnlyList<AttendanceTypeOption> TypeOptions { get; }

    public string TypeCode
    {
        get => _typeCode;
        set
        {
            string normalized = string.Equals(value, AttendanceTypeCodes.Late, StringComparison.Ordinal)
                ? AttendanceTypeCodes.Late
                : AttendanceTypeCodes.Absence;
            if (SetProperty(ref _typeCode, normalized))
            {
                OnPropertyChanged(nameof(IsLate));
                OnPropertyChanged(nameof(IsAbsence));
                OnPropertyChanged(nameof(CanEditRange));
                OnPropertyChanged(nameof(DaysCountText));
                OnPropertyChanged(nameof(FormTitle));
                MarkDirty();
                TriggerImpactReload();
            }
        }
    }

    public bool IsLate => string.Equals(TypeCode, AttendanceTypeCodes.Late, StringComparison.Ordinal);

    public bool IsAbsence => !IsLate;

    public bool CanEditRange => IsAbsence && !IsEditing;

    public string SubjectFilter
    {
        get => _subjectFilter;
        set
        {
            if (SetFormField(ref _subjectFilter, value ?? string.Empty))
            {
                TriggerSubjectReload();
            }
        }
    }

    public StaffTeacherOption? SelectedTeacher
    {
        get => _selectedTeacher;
        set
        {
            if (SetFormField(ref _selectedTeacher, value))
            {
                TriggerImpactReload();
            }
        }
    }

    public AbsencePeriod SelectedPeriod
    {
        get => _selectedPeriod;
        set
        {
            if (SetFormField(ref _selectedPeriod, value))
            {
                TriggerImpactReload();
            }
        }
    }

    public string FromDate
    {
        get => _fromDate;
        set
        {
            if (SetFormField(ref _fromDate, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(DaysCountText));
                TriggerImpactReload();
            }
        }
    }

    public string ToDate
    {
        get => _toDate;
        set
        {
            if (SetFormField(ref _toDate, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(DaysCountText));
                TriggerImpactReload();
            }
        }
    }

    public string SelectedReason
    {
        get => _selectedReason;
        set => SetFormField(ref _selectedReason, value ?? string.Empty);
    }

    public string ArrivalTime
    {
        get => _arrivalTime;
        set => SetFormField(ref _arrivalTime, value ?? string.Empty);
    }

    public string LateMinutesText
    {
        get => _lateMinutesText;
        set => SetFormField(ref _lateMinutesText, value ?? string.Empty);
    }

    public string Notes
    {
        get => _notes;
        set => SetFormField(ref _notes, value ?? string.Empty);
    }

    public string? FormError
    {
        get => _formError;
        private set
        {
            if (SetProperty(ref _formError, value))
            {
                OnPropertyChanged(nameof(HasFormError));
            }
        }
    }

    public bool HasFormError => !string.IsNullOrEmpty(FormError);

    public string FormTitle
    {
        get
        {
            if (!IsEditing)
            {
                return _localizer.GetString("StaffAttendance.FormTitleAdd");
            }

            string name = string.IsNullOrWhiteSpace(_editingName) ? TeacherName : _editingName;
            return _localizer.GetString("StaffAttendance.FormTitleEdit", name);
        }
    }

    public int? EditingId
    {
        get => _editingId;
        private set
        {
            if (SetProperty(ref _editingId, value))
            {
                OnPropertyChanged(nameof(IsEditing));
                OnPropertyChanged(nameof(CanEditRange));
                OnPropertyChanged(nameof(FormTitle));
            }
        }
    }

    public bool IsEditing => EditingId.HasValue;

    public string DaysCountText
    {
        get
        {
            if (IsLate || !TryParseDate(FromDate, out DateOnly from))
            {
                return string.Empty;
            }

            DateOnly to = TryParseDate(ToDate, out DateOnly parsedTo) ? parsedTo : from;
            if (to < from)
            {
                return string.Empty;
            }

            return _localizer.GetString("StaffAttendance.DaysPill", to.DayNumber - from.DayNumber + 1);
        }
    }

    public IReadOnlyList<ReasonOption> ReasonOptions { get; }

    public IReadOnlyList<PeriodOption> PeriodOptions { get; }

    public IReadOnlyList<string> SubjectOptions
    {
        get => _subjectOptions;
        private set
        {
            if (SetProperty(ref _subjectOptions, value))
            {
                SubjectFilterOptions =
                [
                    new(string.Empty, _localizer.GetString("StaffAttendance.AllSubjects")),
                    .. value.Select(subject => new AttendanceTypeOption(subject, subject)),
                ];
            }
        }
    }

    public IReadOnlyList<AttendanceTypeOption> SubjectFilterOptions
    {
        get => _subjectFilterOptions;
        private set => SetProperty(ref _subjectFilterOptions, value);
    }

    public IReadOnlyList<StaffTeacherOption> TeacherOptions
    {
        get => _teacherOptions;
        private set => SetProperty(ref _teacherOptions, value);
    }

    public string TeacherName => SelectedTeacher?.Name ?? string.Empty;

    // ── Absence impact (affected sections / lost sessions to compensate) ──

    /// <summary>Lost sessions of the selected teacher over the form's range/period.</summary>
    public IReadOnlyList<AbsenceImpactRow> ImpactRows
    {
        get => _impactRows;
        private set
        {
            if (SetProperty(ref _impactRows, value))
            {
                OnPropertyChanged(nameof(HasImpactRows));
            }
        }
    }

    public bool HasImpactRows => ImpactRows.Count > 0;

    /// <summary>«N حصة ضائعة في M قسم خلال D يوم — يجب تعويضها».</summary>
    public string ImpactSummary
    {
        get => _impactSummary;
        private set => SetProperty(ref _impactSummary, value);
    }

    /// <summary>Affected (assigned) sections, comma-joined.</summary>
    public string ImpactSections
    {
        get => _impactSections;
        private set => SetProperty(ref _impactSections, value);
    }

    /// <summary>Why no impact can be shown (no timetable, teacher not scheduled, no lessons in range).</summary>
    public string ImpactNotice
    {
        get => _impactNotice;
        private set
        {
            if (SetProperty(ref _impactNotice, value))
            {
                OnPropertyChanged(nameof(HasImpactNotice));
            }
        }
    }

    public bool HasImpactNotice => !string.IsNullOrEmpty(ImpactNotice);

    public bool IsImpactLoading
    {
        get => _isImpactLoading;
        private set => SetProperty(ref _isImpactLoading, value);
    }

    /// <summary>The panel shows for absences once a teacher is selected.</summary>
    public bool ShowImpactPanel => IsAbsence && SelectedTeacher is not null;

    // ── List filters ──

    public IReadOnlyList<AttendanceTypeOption> FilterTypeOptions { get; }

    public string FilterTypeCode
    {
        get => _filterTypeCode;
        set
        {
            string normalized = value ?? string.Empty;
            if (SetProperty(ref _filterTypeCode, normalized))
            {
                Page = 1;
                TriggerFilterQuery();
            }
        }
    }

    /// <summary>Exact-date filter, legacy format YYYY-MM-DD (empty = all dates).</summary>
    public string FilterDate
    {
        get => _filterDate;
        set
        {
            if (SetProperty(ref _filterDate, value ?? string.Empty))
            {
                Page = 1;
                TriggerFilterQuery();
            }
        }
    }

    // ── Grid & pager ──

    public IReadOnlyList<StaffAttendanceGridRow> Rows
    {
        get => _rows;
        private set => SetProperty(ref _rows, value);
    }

    public StaffAttendanceGridRow? SelectedRow
    {
        get => _selectedRow;
        set => SetProperty(ref _selectedRow, value);
    }

    public int Page
    {
        get => _page;
        private set
        {
            if (SetProperty(ref _page, value))
            {
                UpdateRangeAndCounter();
            }
        }
    }

    public int PageSize { get; } = DefaultPageSize;

    public int Total
    {
        get => _total;
        private set
        {
            if (SetProperty(ref _total, value))
            {
                OnPropertyChanged(nameof(HasNoResults));
                OnPropertyChanged(nameof(HasResults));
                UpdateRangeAndCounter();
            }
        }
    }

    public int TotalPages
    {
        get => _totalPages;
        private set => SetProperty(ref _totalPages, value);
    }

    public string RangeText
    {
        get
        {
            if (Total == 0)
            {
                return string.Empty;
            }

            int from = ((Page - 1) * PageSize) + 1;
            int to = Math.Min(Page * PageSize, Total);
            return $"{from}–{to} من {Total}";
        }
    }

    public string CounterText => _localizer.GetString("StaffAttendance.Counter", Total);

    // ── Commands ──

    public IRelayCommand RefreshCommand { get; }
    public IRelayCommand ClearFiltersCommand { get; }
    public IRelayCommand SaveCommand { get; }
    public IRelayCommand CancelEditCommand { get; }
    public IRelayCommand<StaffAttendanceGridRow> EditRowCommand { get; }
    public IRelayCommand<StaffAttendanceGridRow> DeleteRowCommand { get; }
    public IRelayCommand NextPageCommand { get; }
    public IRelayCommand PrevPageCommand { get; }
    public IRelayCommand<int> GoToPageCommand { get; }

    // ── Lifecycle ──

    public async Task ActivateAsync(CancellationToken ct = default)
    {
        using IDisposable busy = BeginBusy();
        await ResolveYearAsync(ct).ConfigureAwait(true);

        if (string.IsNullOrWhiteSpace(SchoolYear))
        {
            ErrorMessage = _localizer.GetString("StaffAttendance.NoYear");
            return;
        }

        _isActivated = true;
        _subjectDebouncer.Cancel();
        _filterDebouncer.Cancel();
        ErrorMessage = null;
        Page = 1;

        try
        {
            await LoadOptionsAsync(ct).ConfigureAwait(true);
            await LoadAsync(ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            ErrorMessage = _localizer.GetString("StaffAttendance.LoadError");
            ReportError(ex);
        }
    }

    public async Task RefreshAsync(CancellationToken ct = default)
    {
        using IDisposable busy = BeginBusy();
        await ResolveYearAsync(ct).ConfigureAwait(true);

        if (string.IsNullOrWhiteSpace(SchoolYear))
        {
            ErrorMessage = _localizer.GetString("StaffAttendance.NoYear");
            return;
        }

        _isActivated = true;
        _filterDebouncer.Cancel();
        ErrorMessage = null;

        try
        {
            await LoadOptionsAsync(ct).ConfigureAwait(true);
            await LoadAsync(ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            ErrorMessage = _localizer.GetString("StaffAttendance.LoadError");
            ReportError(ex);
        }
    }

    public void ResetForm()
    {
        _isUpdatingForm = true;
        try
        {
            EditingId = null;
            _editingName = string.Empty;
            _typeCode = AttendanceTypeCodes.Absence;
            _subjectFilter = string.Empty;
            _selectedTeacher = null;
            _selectedPeriod = AbsencePeriod.FullDay;
            _fromDate = TodayText();
            _toDate = _fromDate;
            _selectedReason = string.Empty;
            _arrivalTime = string.Empty;
            _lateMinutesText = string.Empty;
            _notes = string.Empty;
            FormError = null;
        }
        finally
        {
            _isUpdatingForm = false;
            MarkClean();
        }

        OnPropertyChanged(nameof(TypeCode));
        OnPropertyChanged(nameof(IsLate));
        OnPropertyChanged(nameof(IsAbsence));
        OnPropertyChanged(nameof(CanEditRange));
        OnPropertyChanged(nameof(SubjectFilter));
        OnPropertyChanged(nameof(SelectedTeacher));
        OnPropertyChanged(nameof(SelectedPeriod));
        OnPropertyChanged(nameof(FromDate));
        OnPropertyChanged(nameof(ToDate));
        OnPropertyChanged(nameof(SelectedReason));
        OnPropertyChanged(nameof(ArrivalTime));
        OnPropertyChanged(nameof(LateMinutesText));
        OnPropertyChanged(nameof(Notes));
        OnPropertyChanged(nameof(DaysCountText));
        OnPropertyChanged(nameof(IsEditing));
        OnPropertyChanged(nameof(FormTitle));
    }

    public override void Dispose()
    {
        _subjectDebouncer.Dispose();
        _filterDebouncer.Dispose();
        base.Dispose();
    }

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is null
            or nameof(IsBusy)
            or nameof(CanWrite)
            or nameof(IsEditing)
            or nameof(Page)
            or nameof(TotalPages)
            or nameof(Total)
            or nameof(ErrorMessage))
        {
            OnPropertyChanged(nameof(HasNoResults));
            OnPropertyChanged(nameof(HasResults));
            OnPropertyChanged(nameof(ShowNoTimetable));
            _refreshCommand.NotifyCanExecuteChanged();
            _clearFiltersCommand.NotifyCanExecuteChanged();
            _saveCommand.NotifyCanExecuteChanged();
            _cancelEditCommand.NotifyCanExecuteChanged();
            _editRowCommand.NotifyCanExecuteChanged();
            _deleteRowCommand.NotifyCanExecuteChanged();
            _nextPageCommand.NotifyCanExecuteChanged();
            _prevPageCommand.NotifyCanExecuteChanged();
            _goToPageCommand.NotifyCanExecuteChanged();
        }
    }

    // ── Handlers ──

    private bool SetFormField<T>(ref T field, T value, [System.Runtime.CompilerServices.CallerMemberName] string? propertyName = null)
    {
        if (SetProperty(ref field, value, propertyName))
        {
            if (!_isUpdatingForm)
            {
                MarkDirty();
            }

            return true;
        }

        return false;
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

    private async Task LoadOptionsAsync(CancellationToken ct)
    {
        HasTimetableData = await _service.HasTimetableDataAsync(ct).ConfigureAwait(true);
        SubjectOptions = await _service.GetSubjectOptionsAsync(ct).ConfigureAwait(true);
        TeacherOptions = await _service.GetTeacherOptionsAsync(null, ct).ConfigureAwait(true);
    }

    private async Task LoadAsync(CancellationToken ct)
    {
        Stats = await _service.GetStatsAsync(ct).ConfigureAwait(true);
        await QueryPageAsync(ct).ConfigureAwait(true);
    }

    private void TriggerSubjectReload()
    {
        if (!_isActivated || string.IsNullOrWhiteSpace(SchoolYear))
        {
            return;
        }

        _subjectDebouncer.Debounce(async ct =>
        {
            try
            {
                IReadOnlyList<StaffTeacherOption> options = await _service
                    .GetTeacherOptionsAsync(SubjectFilter, ct).ConfigureAwait(true);
                TeacherOptions = options;
                if (SelectedTeacher is not null &&
                    !options.Any(o => o.Id == SelectedTeacher.Id && o.Name == SelectedTeacher.Name))
                {
                    SelectedTeacher = null;
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                ReportError(ex);
            }
        });
    }

    private void TriggerFilterQuery()
    {
        if (!_isActivated || string.IsNullOrWhiteSpace(SchoolYear))
        {
            return;
        }

        _filterDebouncer.Debounce(async ct =>
        {
            using IDisposable busy = BeginBusy();
            try
            {
                await QueryPageAsync(ct).ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                ErrorMessage = _localizer.GetString("StaffAttendance.LoadError");
                ReportError(ex);
            }
        });
    }

    private async Task SaveAsync(CancellationToken ct)
    {
        if (!CanWrite)
        {
            return;
        }

        if (!TryParseDate(FromDate, out DateOnly from))
        {
            FormError = _localizer.GetString("StaffAttendance.InvalidDate");
            return;
        }

        DateOnly? to = null;
        if (IsAbsence && !string.IsNullOrWhiteSpace(ToDate))
        {
            if (!TryParseDate(ToDate, out DateOnly parsedTo))
            {
                FormError = _localizer.GetString("StaffAttendance.InvalidDate");
                return;
            }

            to = parsedTo;
        }

        int? lateMinutes = null;
        if (IsLate)
        {
            if (!int.TryParse(LateMinutesText.Trim(), NumberStyles.Integer, Invariant, out int minutes))
            {
                FormError = _localizer.GetString("StaffAttendance.InvalidMinutes");
                return;
            }

            lateMinutes = minutes;
        }

        FormError = null;

        try
        {
            var request = new StaffAttendanceSaveRequest(
                Id: EditingId,
                TeacherId: SelectedTeacher?.Id,
                TeacherName: TeacherName,
                Subject: SelectedTeacher?.Subject,
                Type: IsLate ? AttendanceType.Late : AttendanceType.Absence,
                Period: IsLate ? AbsencePeriod.FullDay : SelectedPeriod,
                From: from,
                To: IsLate ? null : to,
                Reason: NullIfBlank(SelectedReason),
                ArrivalTime: IsLate ? NullIfBlank(ArrivalTime) : null,
                LateDurationMinutes: IsLate ? lateMinutes : null,
                Notes: NullIfBlank(Notes));

            bool wasEditing = IsEditing;
            if (wasEditing)
            {
                await _service.UpdateAsync(request, ct).ConfigureAwait(true);
                _prompts.Toast(_localizer.GetString("StaffAttendance.Updated"));
            }
            else
            {
                StaffAttendanceSaveOutcome outcome = await _service.SaveAsync(request, ct).ConfigureAwait(true);
                if (outcome.Saved == 0 && outcome.Duplicates.Count == 0)
                {
                    FormError = _localizer.GetString("StaffAttendance.NoSchedulable");
                    return;
                }

                if (outcome.Duplicates.Count > 0)
                {
                    _prompts.Toast(_localizer.GetString(
                        "StaffAttendance.SavedWithDuplicates", outcome.Saved, outcome.Duplicates.Count));
                }
                else
                {
                    _prompts.Toast(_localizer.GetString("StaffAttendance.Saved", outcome.Saved));
                }
            }

            ResetForm();
            Page = 1;
            await ReloadAsync(ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            // Describe logs once and yields the inline message; Report would log a second
            // time under another reference id and toast the same failure again.
            FormError = DescribeError(ex).Message;
        }
    }

    private void CancelEdit()
    {
        ResetForm();
    }

    private void EditRow(StaffAttendanceGridRow? row)
    {
        if (row is null || !CanWrite)
        {
            return;
        }

        StaffAttendanceRecord record = row.Record;
        _isUpdatingForm = true;
        try
        {
            EditingId = record.Id;
            _editingName = record.TeacherName ?? string.Empty;
            _typeCode = record.Type == AttendanceType.Late
                ? AttendanceTypeCodes.Late
                : AttendanceTypeCodes.Absence;
            _subjectFilter = string.Empty;
            _selectedTeacher = ResolveTeacherOption(record);
            _selectedPeriod = record.AbsencePeriod;
            string recordDate = record.AttendanceDate.ToString("yyyy-MM-dd", Invariant);
            _fromDate = recordDate;
            _toDate = recordDate;
            _selectedReason = string.Equals(
                record.Reason, StaffAttendanceService.MedicalCertificateReason, StringComparison.Ordinal)
                ? StaffAttendanceService.MedicalReasonValue
                : record.Reason ?? string.Empty;
            _arrivalTime = record.ArrivalTime ?? string.Empty;
            _lateMinutesText = record.LateDuration?.ToString(Invariant) ?? string.Empty;
            _notes = record.Notes ?? string.Empty;
            FormError = null;
        }
        finally
        {
            _isUpdatingForm = false;
            MarkClean();
        }

        OnPropertyChanged(nameof(TypeCode));
        OnPropertyChanged(nameof(IsLate));
        OnPropertyChanged(nameof(IsAbsence));
        OnPropertyChanged(nameof(CanEditRange));
        OnPropertyChanged(nameof(SubjectFilter));
        OnPropertyChanged(nameof(SelectedTeacher));
        OnPropertyChanged(nameof(SelectedPeriod));
        OnPropertyChanged(nameof(FromDate));
        OnPropertyChanged(nameof(ToDate));
        OnPropertyChanged(nameof(SelectedReason));
        OnPropertyChanged(nameof(ArrivalTime));
        OnPropertyChanged(nameof(LateMinutesText));
        OnPropertyChanged(nameof(Notes));
        OnPropertyChanged(nameof(DaysCountText));
        OnPropertyChanged(nameof(IsEditing));
        OnPropertyChanged(nameof(FormTitle));
    }

    private StaffTeacherOption ResolveTeacherOption(StaffAttendanceRecord record)
    {
        StaffTeacherOption? existing = TeacherOptions.FirstOrDefault(option =>
            (record.TeacherId is not null && option.Id == record.TeacherId) ||
            (record.TeacherId is null && string.Equals(option.Name, record.TeacherName, StringComparison.Ordinal)));
        if (existing is not null)
        {
            return existing;
        }

        var added = new StaffTeacherOption(record.TeacherId, record.TeacherName ?? string.Empty, record.Subject);
        TeacherOptions = [added, .. TeacherOptions];
        return added;
    }

    private async Task DeleteRowAsync(StaffAttendanceGridRow? row, CancellationToken ct)
    {
        if (row is null || !CanWrite)
        {
            return;
        }

        string title = _localizer.GetString("StaffAttendance.DeleteTitle");
        string message = _localizer.GetString(
            "StaffAttendance.DeleteMessage", row.TeacherName, row.DateText);
        bool confirmed = await _prompts.ConfirmAsync(title, message, ct).ConfigureAwait(true);
        if (!confirmed)
        {
            return;
        }

        try
        {
            await _service.DeleteAsync(row.Record.Id, ct).ConfigureAwait(true);
            _prompts.Toast(_localizer.GetString("StaffAttendance.Deleted"));
            if (EditingId == row.Record.Id)
            {
                ResetForm();
            }

            await ReloadAsync(ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            // Report logs once and toasts; describing first would log and toast twice.
            ReportError(ex);
        }
    }

    private async Task ClearFiltersAsync(CancellationToken ct)
    {
        _filterDebouncer.Cancel();
        _filterTypeCode = string.Empty;
        _filterDate = string.Empty;
        Page = 1;
        OnPropertyChanged(nameof(FilterTypeCode));
        OnPropertyChanged(nameof(FilterDate));

        if (_isActivated && !string.IsNullOrWhiteSpace(SchoolYear))
        {
            using IDisposable busy = BeginBusy();
            try
            {
                await QueryPageAsync(ct).ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                ErrorMessage = _localizer.GetString("StaffAttendance.LoadError");
                ReportError(ex);
            }
        }
    }

    private async Task GoToPageAsync(int targetPage, CancellationToken ct)
    {
        if (targetPage < 1 || targetPage > TotalPages || targetPage == Page)
        {
            return;
        }

        Page = targetPage;
        using IDisposable busy = BeginBusy();
        try
        {
            await QueryPageAsync(ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            ErrorMessage = _localizer.GetString("StaffAttendance.LoadError");
            ReportError(ex);
        }
    }

    private async Task ReloadAsync(CancellationToken ct)
    {
        ErrorMessage = null;
        try
        {
            Stats = await _service.GetStatsAsync(ct).ConfigureAwait(true);
            await QueryPageAsync(ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            ErrorMessage = _localizer.GetString("StaffAttendance.LoadError");
            ReportError(ex);
        }
    }

    private async Task QueryPageAsync(CancellationToken ct)
    {
        AttendanceType? typeFilter = FilterTypeCode switch
        {
            AttendanceTypeCodes.Absence => AttendanceType.Absence,
            AttendanceTypeCodes.Late => AttendanceType.Late,
            _ => null,
        };
        DateOnly? dateFilter = TryParseDate(FilterDate, out DateOnly filterDate) ? filterDate : null;

        var filter = new StaffAttendanceEntryFilter(
            SchoolYear: SchoolYear,
            From: dateFilter,
            To: dateFilter,
            Type: typeFilter,
            Page: Page,
            PageSize: PageSize);

        StaffAttendancePage result = await _service.QueryAsync(filter, ct).ConfigureAwait(true);
        int offset = (Math.Max(1, Page) - 1) * PageSize;
        List<StaffAttendanceGridRow> rows = new(result.Rows.Count);
        for (int i = 0; i < result.Rows.Count; i++)
        {
            rows.Add(ToGridRow(offset + i + 1, result.Rows[i]));
        }

        Rows = rows;
        Total = result.Total;
        TotalPages = Math.Max(1, (int)Math.Ceiling((double)Total / PageSize));
        if (Page > TotalPages)
        {
            _page = TotalPages;
            OnPropertyChanged(nameof(Page));
        }

        if (SelectedRow is not null && !Rows.Any(r => r.Record.Id == SelectedRow.Record.Id))
        {
            SelectedRow = null;
        }

        UpdateRangeAndCounter();
    }

    private StaffAttendanceGridRow ToGridRow(int index, StaffAttendanceRow row)
    {
        StaffAttendanceRecord record = row.Record;
        string typeLabel = record.Type == AttendanceType.Late
            ? _localizer.GetString("StaffAttendance.TypeLate")
            : _localizer.GetString("StaffAttendance.TypeAbsence");
        string periodLabel = record.Type == AttendanceType.Late
            ? "—"
            : record.AbsencePeriod switch
            {
                AbsencePeriod.Morning => _localizer.GetString("StaffAttendance.PeriodMorning"),
                AbsencePeriod.Afternoon => _localizer.GetString("StaffAttendance.PeriodAfternoon"),
                _ => _localizer.GetString("StaffAttendance.PeriodFullDay"),
            };
        string timeText = record.Type == AttendanceType.Late
            ? _localizer.GetString(
                "StaffAttendance.LateSummary", record.ArrivalTime ?? "—", record.LateDuration ?? 0)
            : row.ScheduleBlocks is { Count: > 0 } blocks
                ? string.Join("، ", blocks)
                : "—";
        // Legacy renders the sections column only for absences (late rows show '—').
        string sections = record.Type == AttendanceType.Late || row.AffectedSections.Count == 0
            ? "—"
            : string.Join("، ", row.AffectedSections);

        return new StaffAttendanceGridRow(
            index,
            row,
            record.AttendanceDate.ToString("yyyy-MM-dd", Invariant),
            typeLabel,
            periodLabel,
            timeText,
            record.Reason ?? "—",
            sections);
    }

    private void UpdateRangeAndCounter()
    {
        OnPropertyChanged(nameof(RangeText));
        OnPropertyChanged(nameof(CounterText));
    }

    private static bool TryParseDate(string? value, out DateOnly date)
    {
        string text = value?.Trim() ?? string.Empty;
        return DateOnly.TryParseExact(
                   text, "yyyy-MM-dd", Invariant, DateTimeStyles.None, out date)
               || DateOnly.TryParse(text, Invariant, DateTimeStyles.None, out date);
    }

    private static string? NullIfBlank(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private string TodayText() =>
        DateOnly.FromDateTime(_clock.GetLocalNow().DateTime).ToString("yyyy-MM-dd", Invariant);
}
