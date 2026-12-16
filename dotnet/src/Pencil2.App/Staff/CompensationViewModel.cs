// M6 staff section: compensation-tracking view-model (rebuild plan §6.4, old plan §5.5).
// Ports js/pages/compensation-tracking.js: idempotent auto-seed from staff absences on
// activation/refresh/range change (lates never seed), pending + completed rows with the
// merged consecutive-slot groups, mark-done/undo for the whole merged group, stats and
// top-3 lists computed before the status filter, pager 20 and the FlowDocument print.
using System.Globalization;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Documents;
using Pencil2.App.Common.Errors;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Services.Pilot;
using Pencil2.Application.Auth;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Staff;
using Pencil2.Domain.Common;
using Pencil2.Domain.Teachers;
using ISchoolYearProvider = Pencil2.App.Common.Session.ISchoolYearProvider;

namespace Pencil2.App.Staff;

/// <summary>Union of the merged consecutive-slot group, formatted for the grid.</summary>
public sealed record CompensationGridRow(
    int Index,
    CompensationRowGroup Group,
    string DateText,
    string Section,
    string TeacherName,
    string SubjectText,
    string PeriodText,
    string StatusLabel,
    string SessionsText,
    string ActionText,
    bool IsDone)
{
    public IReadOnlyList<int> Ids => [.. Group.Sessions.Select(session => session.Id)];
}

/// <summary>One status choice for the filter (legacy default = pending).</summary>
public sealed record CompensationStatusOption(string Code, string Label);

public sealed class CompensationViewModel : PageViewModel, IPageActivation, IDisposable
{
    public const int DefaultPageSize = 20;
    public const int DebounceMs = 300;

    public const string StatusPending = "pending";
    public const string StatusDone = "done";
    public const string StatusAll = "all";

    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    private readonly ICompensationService _service;
    private readonly ICompensationPrintService _printer;
    private readonly ILocalizer _localizer;
    private readonly IUserPrompts _prompts;
    private readonly IActorProvider _actor;
    private readonly ISchoolYearProvider? _schoolYears;
    private readonly ISchoolIdentityStore? _identityStore;
    private readonly TimeProvider _clock;
    private readonly Debouncer _rangeDebouncer;
    private readonly Debouncer _filterDebouncer;

    private readonly IAsyncRelayCommand _refreshCommand;
    private readonly IAsyncRelayCommand _clearFiltersCommand;
    private readonly IAsyncRelayCommand _printCommand;
    private readonly IAsyncRelayCommand<CompensationGridRow> _toggleDoneCommand;
    private readonly IAsyncRelayCommand _nextPageCommand;
    private readonly IAsyncRelayCommand _prevPageCommand;
    private readonly IAsyncRelayCommand<int> _goToPageCommand;

    private bool _isActivated;
    private bool _showSeal;
    private AcademicWriteDecision _writeDecision = AcademicWriteDecision.Allowed;
    private string _schoolYear = string.Empty;
    private string? _loadedSchoolYear;
    private string? _errorMessage;
    private string? _seedNotice;
    private CompensationStats? _stats;
    private IReadOnlyList<CompensationTopItem> _topTeachers = [];
    private IReadOnlyList<CompensationTopItem> _topSections = [];

    private string _fromDate = string.Empty;
    private string _toDate = string.Empty;
    private string _sectionFilter = string.Empty;
    private string _subjectFilter = string.Empty;
    private string _teacherFilter = string.Empty;
    private string _statusFilterCode = StatusPending;
    private IReadOnlyList<string> _sections = [];
    private IReadOnlyList<string> _subjects = [];
    private IReadOnlyList<string> _teachers = [];

    private IReadOnlyList<CompensationGridRow> _rows = [];
    private CompensationGridRow? _selectedRow;
    private int _page = 1;
    private int _total;
    private int _totalPages = 1;

    public CompensationViewModel(
        ICompensationService service,
        ICompensationPrintService printer,
        ICommandErrorSink errors,
        ILocalizer localizer,
        IUserPrompts prompts,
        IActorProvider actor,
        ISchoolYearProvider? schoolYears = null,
        TimeProvider? timeProvider = null,
        ISchoolIdentityStore? identityStore = null)
        : base(errors)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(printer);
        ArgumentNullException.ThrowIfNull(localizer);
        ArgumentNullException.ThrowIfNull(prompts);
        ArgumentNullException.ThrowIfNull(actor);

        _service = service;
        _printer = printer;
        _localizer = localizer;
        _prompts = prompts;
        _actor = actor;
        _schoolYears = schoolYears;
        _identityStore = identityStore;
        _clock = timeProvider ?? TimeProvider.System;
        _rangeDebouncer = new Debouncer(TimeSpan.FromMilliseconds(DebounceMs), errors.Report, timeProvider);
        _filterDebouncer = new Debouncer(TimeSpan.FromMilliseconds(DebounceMs), errors.Report, timeProvider);

        _refreshCommand = GuardedCommand(ct => RefreshCoreAsync(seed: true, ct), () => !IsBusy);
        RefreshCommand = _refreshCommand;
        _clearFiltersCommand = GuardedCommand(ct => ClearFiltersAsync(ct), () => !IsBusy);
        ClearFiltersCommand = _clearFiltersCommand;
        _printCommand = GuardedCommand(ct => PrintAsync(ct), () => !IsBusy && CanPrint);
        PrintCommand = _printCommand;
        _toggleDoneCommand = GuardedCommand<CompensationGridRow>(
            (row, ct) => ToggleDoneAsync(row, ct),
            row => !IsBusy && CanWrite && row is not null);
        ToggleDoneCommand = _toggleDoneCommand;
        _nextPageCommand = GuardedCommand(ct => GoToPageAsync(Page + 1, ct), () => !IsBusy && Page < TotalPages);
        NextPageCommand = _nextPageCommand;
        _prevPageCommand = GuardedCommand(ct => GoToPageAsync(Page - 1, ct), () => !IsBusy && Page > 1);
        PrevPageCommand = _prevPageCommand;
        _goToPageCommand = GuardedCommand<int>(
            (target, ct) => GoToPageAsync(target, ct),
            target => !IsBusy && target >= 1 && target <= TotalPages && target != Page);
        GoToPageCommand = _goToPageCommand;

        StatusOptions =
        [
            new(StatusPending, localizer.GetString("Compensation.StatusPending")),
            new(StatusDone, localizer.GetString("Compensation.StatusDone")),
            new(StatusAll, localizer.GetString("Compensation.StatusAll")),
        ];

        DateOnly today = Today();
        _fromDate = today.AddDays(-30).ToString("yyyy-MM-dd", Invariant);
        _toDate = today.ToString("yyyy-MM-dd", Invariant);
    }

    internal Task RangeDebouncePending => _rangeDebouncer.Pending;

    internal Task FilterDebouncePending => _filterDebouncer.Pending;

    // ── School year & state ──

    public string SchoolYear
    {
        get => _schoolYear;
        set
        {
            string normalized = value ?? string.Empty;
            if (SetProperty(ref _schoolYear, normalized) && _isActivated && normalized.Length > 0)
            {
                Page = 1;
            }
        }
    }

    public bool CanWrite => AccessPolicy.IsAllowed(_actor.Current, Capability.StaffWrite) && _writeDecision.IsAllowed;

    public string? WriteReason => _writeDecision.IsAllowed ? null : _localizer.GetString(_writeDecision.Code switch
    {
        AcademicWriteGuardErrorCodes.YearClosed => "Errors.YEAR_CLOSED",
        AcademicWriteGuardErrorCodes.NonCurrentYear => "Errors.NON_CURRENT_SCHOOL_YEAR",
        AcademicWriteGuardErrorCodes.TermClosed => "Errors.TERM_CLOSED",
        AcademicWriteGuardErrorCodes.DestinationSwitching => "Compensation.Switching",
        "LICENSE_EXPIRED" or "DirectorLicenseExpired" => "Compensation.LicenseExpired",
        string code when code.StartsWith("Subscription", StringComparison.OrdinalIgnoreCase) => "Compensation.SubscriptionReadOnly",
        _ => "Errors.FORBIDDEN",
    });

    public bool CanPrint => Rows.Count > 0;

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

    /// <summary>«تم توليد N حصة» after a seed that inserted rows (silent when nothing new).</summary>
    public string? SeedNotice
    {
        get => _seedNotice;
        private set => SetProperty(ref _seedNotice, value);
    }

    public bool HasNoResults => !IsBusy && Total == 0 && string.IsNullOrEmpty(ErrorMessage);

    public bool HasResults => !IsBusy && Total > 0 && string.IsNullOrEmpty(ErrorMessage);

    // ── Stat cards (computed before the status filter) ──

    public CompensationStats? Stats
    {
        get => _stats;
        private set
        {
            if (SetProperty(ref _stats, value))
            {
                OnPropertyChanged(nameof(TotalCount));
                OnPropertyChanged(nameof(PendingCount));
                OnPropertyChanged(nameof(DoneCount));
            }
        }
    }

    public int TotalCount => Stats?.Total ?? 0;

    public int PendingCount => Stats?.Pending ?? 0;

    public int DoneCount => Stats?.Done ?? 0;

    public IReadOnlyList<CompensationTopItem> TopTeachers
    {
        get => _topTeachers;
        private set
        {
            if (SetProperty(ref _topTeachers, value))
            {
                OnPropertyChanged(nameof(HasTopTeachers));
            }
        }
    }

    public IReadOnlyList<CompensationTopItem> TopSections
    {
        get => _topSections;
        private set
        {
            if (SetProperty(ref _topSections, value))
            {
                OnPropertyChanged(nameof(HasTopSections));
            }
        }
    }

    public bool HasTopTeachers => TopTeachers.Count > 0;

    public bool HasTopSections => TopSections.Count > 0;

    // ── Filters ──

    /// <summary>Range change reseeds (legacy auto-seed happens on load/range change).</summary>
    public string FromDate
    {
        get => _fromDate;
        set
        {
            if (SetProperty(ref _fromDate, value ?? string.Empty))
            {
                Page = 1;
                TriggerRangeRefresh();
            }
        }
    }

    public string ToDate
    {
        get => _toDate;
        set
        {
            if (SetProperty(ref _toDate, value ?? string.Empty))
            {
                Page = 1;
                TriggerRangeRefresh();
            }
        }
    }

    public IReadOnlyList<string> Sections
    {
        get => _sections;
        private set => SetProperty(ref _sections, value);
    }

    public IReadOnlyList<string> Subjects
    {
        get => _subjects;
        private set => SetProperty(ref _subjects, value);
    }

    public IReadOnlyList<string> Teachers
    {
        get => _teachers;
        private set => SetProperty(ref _teachers, value);
    }

    public string SectionFilter
    {
        get => _sectionFilter;
        set
        {
            if (SetProperty(ref _sectionFilter, value ?? string.Empty))
            {
                Page = 1;
                TriggerFilterRefresh();
            }
        }
    }

    public string SubjectFilter
    {
        get => _subjectFilter;
        set
        {
            if (SetProperty(ref _subjectFilter, value ?? string.Empty))
            {
                Page = 1;
                TriggerFilterRefresh();
            }
        }
    }

    public string TeacherFilter
    {
        get => _teacherFilter;
        set
        {
            if (SetProperty(ref _teacherFilter, value ?? string.Empty))
            {
                Page = 1;
                TriggerFilterRefresh();
            }
        }
    }

    public IReadOnlyList<CompensationStatusOption> StatusOptions { get; }

    public string StatusFilterCode
    {
        get => _statusFilterCode;
        set
        {
            string normalized = value switch
            {
                StatusDone => StatusDone,
                StatusAll => StatusAll,
                _ => StatusPending,
            };
            if (SetProperty(ref _statusFilterCode, normalized))
            {
                Page = 1;
                TriggerFilterRefresh();
            }
        }
    }

    // ── Grid & pager ──

    public IReadOnlyList<CompensationGridRow> Rows
    {
        get => _rows;
        private set
        {
            if (SetProperty(ref _rows, value))
            {
                OnPropertyChanged(nameof(CanPrint));
            }
        }
    }

    public CompensationGridRow? SelectedRow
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

    public string CounterText => _localizer.GetString("Compensation.Counter", Total);

    // ── Commands ──

    public IRelayCommand RefreshCommand { get; }
    public IRelayCommand ClearFiltersCommand { get; }
    public IRelayCommand PrintCommand { get; }
    public IRelayCommand<CompensationGridRow> ToggleDoneCommand { get; }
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
            ErrorMessage = _localizer.GetString("Compensation.NoYear");
            return;
        }

        _isActivated = true;
        _rangeDebouncer.Cancel();
        _filterDebouncer.Cancel();
        ErrorMessage = null;
        Page = 1;
        await RefreshCoreAsync(seed: true, ct).ConfigureAwait(true);
    }

    public async Task RefreshAsync(CancellationToken ct = default)
    {
        using IDisposable busy = BeginBusy();
        await ResolveYearAsync(ct).ConfigureAwait(true);
        if (string.IsNullOrWhiteSpace(SchoolYear))
        {
            ErrorMessage = _localizer.GetString("Compensation.NoYear");
            return;
        }

        _isActivated = true;
        ErrorMessage = null;
        await RefreshCoreAsync(seed: true, ct).ConfigureAwait(true);
    }

    public override void Dispose()
    {
        _rangeDebouncer.Dispose();
        _filterDebouncer.Dispose();
        base.Dispose();
    }

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is null
            or nameof(IsBusy)
            or nameof(CanWrite)
            or nameof(CanPrint)
            or nameof(Page)
            or nameof(TotalPages)
            or nameof(Total)
            or nameof(ErrorMessage))
        {
            OnPropertyChanged(nameof(HasNoResults));
            OnPropertyChanged(nameof(HasResults));
            _refreshCommand.NotifyCanExecuteChanged();
            _clearFiltersCommand.NotifyCanExecuteChanged();
            _printCommand.NotifyCanExecuteChanged();
            _toggleDoneCommand.NotifyCanExecuteChanged();
            _nextPageCommand.NotifyCanExecuteChanged();
            _prevPageCommand.NotifyCanExecuteChanged();
            _goToPageCommand.NotifyCanExecuteChanged();
        }
    }

    // ── Core load ──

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

    private async Task RefreshCoreAsync(bool seed, CancellationToken ct)
    {
        if (!TryParseRange(out DateOnly from, out DateOnly to))
        {
            ErrorMessage = _localizer.GetString("Compensation.InvalidDate");
            return;
        }

        try
        {
            if (_service is ICompensationScreenLoader screenLoader)
            {
                CompensationFilter filter = BuildFilter(from, to);
                CompensationScreenSnapshot snapshot = await screenLoader
                    .LoadScreenAsync(filter, StatusFilterCode, seed, ct).ConfigureAwait(true);
                SetWriteDecision(snapshot.WriteDecision ?? AcademicWriteDecision.Allowed);
                if (seed)
                {
                    SeedNotice = snapshot.SeedOutcome.Inserted > 0
                        ? _localizer.GetString("Compensation.Seeded", snapshot.SeedOutcome.Inserted)
                        : null;
                }

                Sections = snapshot.FilterOptions.Sections;
                Subjects = snapshot.FilterOptions.Subjects;
                Teachers = snapshot.FilterOptions.Teachers;
                Stats = snapshot.Stats;
                TopTeachers = snapshot.TopTeachers;
                TopSections = snapshot.TopSections;
                ApplyCompensationPage(snapshot.Page, filter.SchoolYear);
                ErrorMessage = null;
                return;
            }

            AcademicWriteDecision writeDecision = _writeDecision;
            if (seed)
            {
                try
                {
                    CompensationSeedOutcome outcome = await _service
                        .SeedFromAttendanceAsync(from, to, ct).ConfigureAwait(true);
                    writeDecision = AcademicWriteDecision.Allowed;
                    SeedNotice = outcome.Inserted > 0
                        ? _localizer.GetString("Compensation.Seeded", outcome.Inserted)
                        : null;
                }
                catch (Exception ex) when (TryGetReadOnlyRefusal(ex, out AcademicWriteDecision? refusal))
                {
                    writeDecision = refusal!;
                    SeedNotice = null;
                }
            }

            SetWriteDecision(writeDecision);

            CompensationFilterOptions options = await _service
                .GetFilterOptionsAsync(from, to, ct).ConfigureAwait(true);
            Sections = options.Sections;
            Subjects = options.Subjects;
            Teachers = options.Teachers;

            Stats = await _service.GetStatsAsync(from, to, ct).ConfigureAwait(true);
            TopTeachers = await _service.TopPendingTeachersAsync(from, to, ct).ConfigureAwait(true);
            TopSections = await _service.TopPendingSectionsAsync(from, to, ct).ConfigureAwait(true);
            await QueryPageAsync(from, to, ct).ConfigureAwait(true);
            ErrorMessage = null;
        }
        catch (OperationCanceledException cancellation) when (ErrorClassifier.IsCancellation(cancellation))
        {
        }
        catch (Exception ex)
        {
            SetLoadError(ex);
        }
    }

    private CompensationFilter BuildFilter(DateOnly from, DateOnly to)
    {
        bool? done = StatusFilterCode switch
        {
            StatusDone => true,
            StatusAll => null,
            _ => false,
        };

        return new CompensationFilter(
            SchoolYear: SchoolYear,
            From: from,
            To: to,
            Section: NullIfBlank(SectionFilter),
            Subject: NullIfBlank(SubjectFilter),
            TeacherName: NullIfBlank(TeacherFilter),
            Done: done,
            Page: Page,
            PageSize: PageSize);
    }

    private async Task QueryPageAsync(DateOnly from, DateOnly to, CancellationToken ct)
    {
        CompensationFilter filter = BuildFilter(from, to);
        CompensationPage result = await _service.QueryAsync(filter, ct).ConfigureAwait(true);
        ApplyCompensationPage(result, filter.SchoolYear);
    }

    private void ApplyCompensationPage(CompensationPage result, string schoolYear)
    {
        int offset = (Math.Max(1, Page) - 1) * PageSize;
        List<CompensationGridRow> rows = new(result.Groups.Count);
        for (int i = 0; i < result.Groups.Count; i++)
        {
            rows.Add(ToGridRow(offset + i + 1, result.Groups[i]));
        }

        Rows = rows;
        _loadedSchoolYear = schoolYear;
        Total = result.Total;
        TotalPages = Math.Max(1, (int)Math.Ceiling((double)Total / PageSize));
        if (Page > TotalPages)
        {
            _page = TotalPages;
            OnPropertyChanged(nameof(Page));
        }

        if (SelectedRow is not null && !Rows.Any(row => row.Ids.SequenceEqual(SelectedRow.Ids)))
        {
            SelectedRow = null;
        }

        UpdateRangeAndCounter();
    }

    private CompensationGridRow ToGridRow(int index, CompensationRowGroup group)
    {
        IReadOnlyList<CompensationSession> sessions = group.Sessions;
        CompensationSession first = sessions[0];
        CompensationSession last = sessions[^1];
        bool done = sessions.All(session => session.Compensated);

        string firstTime = first.PeriodTime ?? first.PeriodSlot;
        string lastTime = last.PeriodTime ?? last.PeriodSlot;
        string periodText = MergePeriodText(sessions.Count, firstTime, lastTime);

        return new CompensationGridRow(
            index,
            group,
            first.AbsenceDate.ToString("yyyy-MM-dd", Invariant),
            first.Section,
            first.TeacherName,
            NullIfBlank(first.Subject) ?? "—",
            string.IsNullOrWhiteSpace(periodText) ? "—" : periodText,
            done
                ? _localizer.GetString("Compensation.StatusDone")
                : _localizer.GetString("Compensation.StatusPending"),
            sessions.Count > 1
                ? _localizer.GetString("Compensation.SessionsCount", sessions.Count)
                : string.Empty,
            done
                ? _localizer.GetString("Compensation.Undo")
                : _localizer.GetString("Compensation.MarkDone"),
            done);
    }

    private async Task ToggleDoneAsync(CompensationGridRow? row, CancellationToken ct)
    {
        if (row is null || !CanWrite)
        {
            return;
        }

        try
        {
            await _service.SetDoneAsync(row.Ids, !row.IsDone, ct).ConfigureAwait(true);
            _prompts.Toast(_localizer.GetString("Compensation.Toggled", row.Ids.Count));
            await RefreshCoreAsync(seed: false, ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException cancellation) when (ErrorClassifier.IsCancellation(cancellation))
        {
        }
        catch (Exception ex)
        {
            ReportError(ex);
        }
    }

    public bool ShowSeal
    {
        get => _showSeal;
        set => SetProperty(ref _showSeal, value);
    }

    private async Task PrintAsync(CancellationToken ct)
    {
        if (!CanPrint)
        {
            return;
        }

        IReadOnlyList<CompensationPrintRow> rows =
        [
            .. Rows.Select(row => new CompensationPrintRow(
                row.DateText,
                row.Section,
                row.TeacherName,
                row.SubjectText,
                row.PeriodText,
                row.IsDone)),
        ];

        string documentYear = _loadedSchoolYear ?? SchoolYear;
        string filterLabel = _localizer.GetString("Compensation.PrintRange", FromDate, ToDate);
        try
        {
            DocumentBrandingSnapshot? branding = _identityStore is null
                ? null
                : DocumentBrandingSnapshot.FromIdentity(
                    await _identityStore.GetAsync(ct).ConfigureAwait(true),
                    documentSchoolYear: documentYear,
                    showSeal: ShowSeal);

            await _printer.PrintAsync(
                new CompensationPrintRequest(rows, filterLabel, documentYear,
                    _clock.GetLocalNow().DateTime)
                {
                    Branding = branding,
                    ShowSeal = ShowSeal,
                },
                ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException cancellation) when (ErrorClassifier.IsCancellation(cancellation))
        {
        }
        catch (Exception ex)
        {
            ReportError(ex);
        }
    }

    private async Task ClearFiltersAsync(CancellationToken ct)
    {
        _rangeDebouncer.Cancel();
        _filterDebouncer.Cancel();
        DateOnly today = Today();
        _fromDate = today.AddDays(-30).ToString("yyyy-MM-dd", Invariant);
        _toDate = today.ToString("yyyy-MM-dd", Invariant);
        _sectionFilter = string.Empty;
        _subjectFilter = string.Empty;
        _teacherFilter = string.Empty;
        _statusFilterCode = StatusPending;
        Page = 1;
        OnPropertyChanged(nameof(FromDate));
        OnPropertyChanged(nameof(ToDate));
        OnPropertyChanged(nameof(SectionFilter));
        OnPropertyChanged(nameof(SubjectFilter));
        OnPropertyChanged(nameof(TeacherFilter));
        OnPropertyChanged(nameof(StatusFilterCode));

        if (_isActivated && !string.IsNullOrWhiteSpace(SchoolYear))
        {
            await RefreshCoreAsync(seed: true, ct).ConfigureAwait(true);
        }
    }

    private async Task GoToPageAsync(int targetPage, CancellationToken ct)
    {
        if (targetPage < 1 || targetPage > TotalPages || targetPage == Page)
        {
            return;
        }

        if (!TryParseRange(out DateOnly from, out DateOnly to))
        {
            ErrorMessage = _localizer.GetString("Compensation.InvalidDate");
            return;
        }

        Page = targetPage;
        using IDisposable busy = BeginBusy();
        try
        {
            await QueryPageAsync(from, to, ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException cancellation) when (ErrorClassifier.IsCancellation(cancellation))
        {
        }
        catch (Exception ex)
        {
            SetLoadError(ex);
        }
    }

    private void TriggerRangeRefresh()
    {
        if (!_isActivated || string.IsNullOrWhiteSpace(SchoolYear))
        {
            return;
        }

        _rangeDebouncer.Debounce(async ct =>
        {
            using IDisposable busy = BeginBusy();
            await RefreshCoreAsync(seed: true, ct).ConfigureAwait(true);
        });
    }

    private void TriggerFilterRefresh()
    {
        if (!_isActivated || string.IsNullOrWhiteSpace(SchoolYear))
        {
            return;
        }

        _filterDebouncer.Debounce(async ct =>
        {
            using IDisposable busy = BeginBusy();
            if (!TryParseRange(out DateOnly from, out DateOnly to))
            {
                ErrorMessage = _localizer.GetString("Compensation.InvalidDate");
                return;
            }

            try
            {
                await QueryPageAsync(from, to, ct).ConfigureAwait(true);
            }
            catch (OperationCanceledException cancellation) when (ErrorClassifier.IsCancellation(cancellation))
            {
            }
            catch (Exception ex)
            {
                SetLoadError(ex);
            }
        });
    }

    private void SetWriteDecision(AcademicWriteDecision decision)
    {
        if (Equals(_writeDecision, decision))
        {
            return;
        }

        _writeDecision = decision;
        OnPropertyChanged(nameof(CanWrite));
        OnPropertyChanged(nameof(WriteReason));
    }

    private static bool TryGetReadOnlyRefusal(Exception ex, out AcademicWriteDecision? refusal)
    {
        if (ex is AuthorizationException authEx
            && string.Equals(authEx.Code, AuthorizationErrorCodes.Forbidden, StringComparison.OrdinalIgnoreCase))
        {
            refusal = AcademicWriteDecision.Refused(
                AuthorizationErrorCodes.Forbidden,
                AcademicWriteGuard.DefaultForbiddenReason);
            return true;
        }

        if (ex is BusinessRuleException bre
            && (string.Equals(bre.Code, AcademicWriteGuardErrorCodes.YearClosed, StringComparison.OrdinalIgnoreCase)
                || string.Equals(bre.Code, AcademicWriteGuardErrorCodes.NonCurrentYear, StringComparison.OrdinalIgnoreCase)
                || string.Equals(bre.Code, AcademicWriteGuardErrorCodes.TermClosed, StringComparison.OrdinalIgnoreCase)
                || string.Equals(bre.Code, AcademicWriteGuardErrorCodes.DestinationSwitching, StringComparison.OrdinalIgnoreCase)))
        {
            refusal = AcademicWriteDecision.Refused(
                bre.Code!,
                AcademicWriteGuard.DefaultYearClosedReason);
            return true;
        }

        refusal = null;
        return false;
    }

    private void SetLoadError(Exception ex)
    {
        UserError error = DescribeError(ex);
        if (error.Kind == ErrorKind.Cancelled)
        {
            return;
        }

        ErrorMessage = error.Kind is ErrorKind.Expected or ErrorKind.Known
            ? error.Message
            : _localizer.GetString("Compensation.LoadError") + error.ReferenceSuffix;
    }

    private void UpdateRangeAndCounter()
    {
        OnPropertyChanged(nameof(RangeText));
        OnPropertyChanged(nameof(CounterText));
    }

    private bool TryParseRange(out DateOnly from, out DateOnly to)
    {
        from = default;
        to = default;
        return TryParseDate(FromDate, out from)
               && TryParseDate(ToDate, out to)
               && to >= from;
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

    /// <summary>Legacy merged block text: start of the first slot → end of the last
    /// (e.g. h1 08:30-09:30 + h2 09:30-10:30 → 08:30-10:30).</summary>
    private static string MergePeriodText(int count, string firstTime, string lastTime)
    {
        if (count <= 1 || firstTime.Length == 0)
        {
            return firstTime;
        }

        if (firstTime == lastTime)
        {
            return firstTime;
        }

        int firstDash = firstTime.IndexOf('-');
        int lastDash = lastTime.LastIndexOf('-');
        return firstDash > 0 && lastDash >= 0 && lastDash < lastTime.Length - 1
            ? $"{firstTime[..firstDash]}-{lastTime[(lastDash + 1)..]}"
            : $"{firstTime}–{lastTime}";
    }

    private DateOnly Today() => DateOnly.FromDateTime(_clock.GetLocalNow().DateTime);
}
