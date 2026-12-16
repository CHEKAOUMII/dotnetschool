// M6 staff section: Inspectors view-model (§5.3 / rebuild plan §6.2).
// Implements inspectors management: backend stats, specialty junk-name filter,
// soft delete with confirmation, InspectorsWrite capability gate,
// accent/spacing-sensitive substring search (PQ-6), debounced search, paging.

using System.ComponentModel;
using System.Runtime.CompilerServices;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Errors;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.Application.Auth;
using Pencil2.Application.Staff;
using Pencil2.Domain.Teachers;
using ISchoolYearProvider = Pencil2.App.Common.Session.ISchoolYearProvider;

namespace Pencil2.App.Staff;

public sealed class InspectorsViewModel : PageViewModel, IPageActivation, IDisposable
{
    public const int DefaultPageSize = 20;
    public const int SearchDebounceMs = 150;
    public const string StatusActive = "نشط";
    public const string StatusInactive = "غير نشط";

    private readonly IInspectorService _service;
    private readonly ILocalizer _localizer;
    private readonly IUserPrompts _prompts;
    private readonly IMessageService? _messages;
    private readonly IActorProvider _actor;
    private readonly ISchoolYearProvider? _schoolYears;
    private readonly Debouncer _searchDebouncer;

    private readonly IAsyncRelayCommand _refreshCommand;
    private readonly IAsyncRelayCommand _clearFiltersCommand;
    private readonly IAsyncRelayCommand _saveCommand;
    private readonly IRelayCommand _cancelEditCommand;
    private readonly IRelayCommand<InspectorRow> _editRowCommand;
    private readonly IAsyncRelayCommand<InspectorRow> _deleteRowCommand;
    private readonly IAsyncRelayCommand _nextPageCommand;
    private readonly IAsyncRelayCommand _prevPageCommand;
    private readonly IAsyncRelayCommand<int> _goToPageCommand;

    private bool _isActivated;
    private bool _isUpdatingForm;
    private string _editingName = string.Empty;

    private string _schoolYear = string.Empty;
    private string? _errorMessage;
    private InspectorStats? _stats;

    private int? _editingId;
    private string _lastName = string.Empty;
    private string _firstName = string.Empty;
    private string _specialty = string.Empty;
    private string _phone = string.Empty;
    private string _email = string.Empty;
    private string _status = StatusActive;
    private string _lastVisitDate = string.Empty;
    private string _notes = string.Empty;
    private string? _formError;
    private IReadOnlyList<string> _specialtyOptions = [];

    private string _searchText = string.Empty;
    private string _statusFilter = string.Empty;
    private string _specialtyFilter = string.Empty;
    private IReadOnlyList<string> _filterSpecialties = [];

    private IReadOnlyList<InspectorRow> _rows = [];
    private InspectorRow? _selectedRow;
    private int _page = 1;
    private int _total;
    private int _totalPages = 1;

    public InspectorsViewModel(
        IInspectorService service,
        ICommandErrorSink errors,
        ILocalizer localizer,
        IUserPrompts prompts,
        IActorProvider actor,
        ISchoolYearProvider? schoolYears = null,
        TimeProvider? timeProvider = null,
        IMessageService? messages = null)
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
        _searchDebouncer = new Debouncer(TimeSpan.FromMilliseconds(SearchDebounceMs), errors.Report, timeProvider);

        _refreshCommand = GuardedCommand(ct => RefreshAsync(ct), () => !IsBusy);
        RefreshCommand = _refreshCommand;

        _clearFiltersCommand = GuardedCommand(ct => ClearFiltersAsync(ct), () => !IsBusy);
        ClearFiltersCommand = _clearFiltersCommand;

        _saveCommand = GuardedCommand(ct => SaveAsync(ct), () => !IsBusy && CanWrite);
        SaveCommand = _saveCommand;

        _cancelEditCommand = GuardedSyncCommand(CancelEdit, () => !IsBusy && IsEditing);
        CancelEditCommand = _cancelEditCommand;

        _editRowCommand = GuardedSyncCommand<InspectorRow>(EditRow, row => !IsBusy && CanWrite && row is not null);
        EditRowCommand = _editRowCommand;

        _deleteRowCommand = GuardedCommand<InspectorRow>((row, ct) => DeleteRowAsync(row, ct), row => !IsBusy && CanWrite && row is not null);
        DeleteRowCommand = _deleteRowCommand;

        _nextPageCommand = GuardedCommand(ct => GoToPageAsync(Page + 1, ct), () => !IsBusy && Page < TotalPages);
        NextPageCommand = _nextPageCommand;

        _prevPageCommand = GuardedCommand(ct => GoToPageAsync(Page - 1, ct), () => !IsBusy && Page > 1);
        PrevPageCommand = _prevPageCommand;

        _goToPageCommand = GuardedCommand<int>(
            (targetPage, ct) => GoToPageAsync(targetPage, ct),
            targetPage => !IsBusy && targetPage >= 1 && targetPage <= TotalPages && targetPage != Page);
        GoToPageCommand = _goToPageCommand;
    }

    internal Task SearchDebouncePending => _searchDebouncer.Pending;

    // ── School Year & State ──

    public string SchoolYear
    {
        get => _schoolYear;
        set
        {
            string normalized = value ?? string.Empty;
            if (SetProperty(ref _schoolYear, normalized))
            {
                if (_isActivated && !string.IsNullOrWhiteSpace(normalized))
                {
                    ResetForm();
                    MarkClean();
                    Page = 1;
                }
            }
        }
    }

    public bool CanWrite => AccessPolicy.IsAllowed(_actor.Current, Capability.InspectorsWrite);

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

    // ── Backend Stats Cards ──

    public InspectorStats? Stats
    {
        get => _stats;
        private set
        {
            if (SetProperty(ref _stats, value))
            {
                OnPropertyChanged(nameof(TotalCount));
                OnPropertyChanged(nameof(ActiveCount));
                OnPropertyChanged(nameof(SpecialtiesCount));
                OnPropertyChanged(nameof(VisitsThisMonthCount));
            }
        }
    }

    public int TotalCount => Stats?.Total ?? 0;

    public int ActiveCount => Stats?.Active ?? 0;

    public int SpecialtiesCount => Stats?.Specialties ?? 0;

    public int VisitsThisMonthCount => Stats?.VisitsThisMonth ?? 0;

    // ── Inline Form ──

    public string FormTitle
    {
        get
        {
            if (!IsEditing)
            {
                return _localizer.GetString("Inspectors.AddTitle");
            }

            string name = !string.IsNullOrWhiteSpace(_editingName)
                ? _editingName
                : string.Concat(LastName, " ", FirstName).Trim();
            return _localizer.GetString("Inspectors.EditTitle", name);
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
                OnPropertyChanged(nameof(FormTitle));
            }
        }
    }

    public bool IsEditing => EditingId.HasValue;

    public string LastName
    {
        get => _lastName;
        set => SetFormField(ref _lastName, value ?? string.Empty);
    }

    public string FirstName
    {
        get => _firstName;
        set => SetFormField(ref _firstName, value ?? string.Empty);
    }

    public string Specialty
    {
        get => _specialty;
        set => SetFormField(ref _specialty, value ?? string.Empty);
    }

    public string Phone
    {
        get => _phone;
        set => SetFormField(ref _phone, value ?? string.Empty);
    }

    public string Email
    {
        get => _email;
        set => SetFormField(ref _email, value ?? string.Empty);
    }

    public string Status
    {
        get => _status;
        set => SetFormField(ref _status, value ?? StatusActive);
    }

    public string LastVisitDate
    {
        get => _lastVisitDate;
        set => SetFormField(ref _lastVisitDate, value ?? string.Empty);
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

    public IReadOnlyList<string> SpecialtyOptions
    {
        get => _specialtyOptions;
        private set => SetProperty(ref _specialtyOptions, value);
    }

    public IReadOnlyList<string> StatusOptions { get; } = [StatusActive, StatusInactive];

    // ── Search & Filters ──

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value ?? string.Empty))
            {
                Page = 1;
                TriggerDebouncedSearch();
            }
        }
    }

    public string StatusFilter
    {
        get => _statusFilter;
        set
        {
            if (SetProperty(ref _statusFilter, value ?? string.Empty))
            {
                Page = 1;
                TriggerDebouncedSearch();
            }
        }
    }

    public string SpecialtyFilter
    {
        get => _specialtyFilter;
        set
        {
            if (SetProperty(ref _specialtyFilter, value ?? string.Empty))
            {
                Page = 1;
                TriggerDebouncedSearch();
            }
        }
    }

    public IReadOnlyList<string> FilterSpecialties
    {
        get => _filterSpecialties;
        private set => SetProperty(ref _filterSpecialties, value);
    }

    // ── Pager & Grid Rows ──

    public IReadOnlyList<InspectorRow> Rows
    {
        get => _rows;
        private set => SetProperty(ref _rows, value);
    }

    public InspectorRow? SelectedRow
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

    public string CounterText => _localizer.GetString("Inspectors.Counter", Total);

    // ── Public Commands ──

    public IRelayCommand RefreshCommand { get; }
    public IRelayCommand ClearFiltersCommand { get; }
    public IRelayCommand SaveCommand { get; }
    public IRelayCommand CancelEditCommand { get; }
    public IRelayCommand<InspectorRow> EditRowCommand { get; }
    public IRelayCommand<InspectorRow> DeleteRowCommand { get; }
    public IRelayCommand NextPageCommand { get; }
    public IRelayCommand PrevPageCommand { get; }
    public IRelayCommand<int> GoToPageCommand { get; }

    // ── Public Lifecycle & Methods ──

    public async Task ActivateAsync(CancellationToken ct = default)
    {
        using IDisposable busy = BeginBusy();

        if (string.IsNullOrWhiteSpace(SchoolYear) && _schoolYears is not null)
        {
            string? activeYear = await _schoolYears.GetActiveAsync(ct).ConfigureAwait(true);
            if (!string.IsNullOrWhiteSpace(activeYear))
            {
                SchoolYear = activeYear;
            }
        }

        if (string.IsNullOrWhiteSpace(SchoolYear))
        {
            ErrorMessage = _localizer.GetString("Inspectors.NoYear");
            return;
        }

        _isActivated = true;
        _searchDebouncer.Cancel();
        ErrorMessage = null;
        Page = 1;

        try
        {
            Stats = await _service.GetStatsAsync(ct).ConfigureAwait(true);
            SpecialtyOptions = await _service.GetSpecialtyOptionsAsync(ct).ConfigureAwait(true);
            FilterSpecialties = await _service.GetFilterSpecialtiesAsync(ct).ConfigureAwait(true);
            await QueryPageAsync(ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException cancellation) when (ErrorClassifier.IsCancellation(cancellation))
        {
        }
        catch (Exception ex)
        {
            SetLoadError(ex);
        }
    }

    public async Task RefreshAsync(CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(SchoolYear) && _schoolYears is not null)
        {
            string? activeYear = await _schoolYears.GetActiveAsync(ct).ConfigureAwait(true);
            if (!string.IsNullOrWhiteSpace(activeYear))
            {
                SchoolYear = activeYear;
            }
        }

        if (string.IsNullOrWhiteSpace(SchoolYear))
        {
            ErrorMessage = _localizer.GetString("Inspectors.NoYear");
            return;
        }

        _searchDebouncer.Cancel();
        ErrorMessage = null;

        try
        {
            Stats = await _service.GetStatsAsync(ct).ConfigureAwait(true);
            SpecialtyOptions = await _service.GetSpecialtyOptionsAsync(ct).ConfigureAwait(true);
            FilterSpecialties = await _service.GetFilterSpecialtiesAsync(ct).ConfigureAwait(true);
            await QueryPageAsync(ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException cancellation) when (ErrorClassifier.IsCancellation(cancellation))
        {
        }
        catch (Exception ex)
        {
            SetLoadError(ex);
        }
    }

    public void ResetForm()
    {
        _isUpdatingForm = true;
        try
        {
            EditingId = null;
            _editingName = string.Empty;
            LastName = string.Empty;
            FirstName = string.Empty;
            Specialty = string.Empty;
            Phone = string.Empty;
            Email = string.Empty;
            Status = StatusActive;
            LastVisitDate = string.Empty;
            Notes = string.Empty;
            FormError = null;
        }
        finally
        {
            _isUpdatingForm = false;
            MarkClean();
        }
        OnPropertyChanged(nameof(FormTitle));
        OnPropertyChanged(nameof(IsEditing));
    }

    public override void Dispose()
    {
        _searchDebouncer.Dispose();
        base.Dispose();
    }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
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

    // ── Command Handlers & Internal Logic ──

    private void SetFormField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (SetProperty(ref field, value, propertyName))
        {
            if (!_isUpdatingForm)
            {
                MarkDirty();
            }
        }
    }

    private void CancelEdit()
    {
        ResetForm();
        MarkClean();
    }

    private void EditRow(InspectorRow? row)
    {
        if (row is null || !CanWrite)
        {
            return;
        }

        _isUpdatingForm = true;
        try
        {
            EditingId = row.Inspector.Id;
            _editingName = row.Inspector.FullName;
            LastName = row.Inspector.LastName;
            FirstName = row.Inspector.FirstName;
            Specialty = row.Inspector.Specialty;
            Phone = row.Inspector.Phone ?? string.Empty;
            Email = row.Inspector.Email ?? string.Empty;
            Status = string.IsNullOrWhiteSpace(row.Inspector.Status) ? StatusActive : row.Inspector.Status;
            LastVisitDate = row.Inspector.LastVisitDate ?? string.Empty;
            Notes = row.Inspector.Notes ?? string.Empty;
            FormError = null;
        }
        finally
        {
            _isUpdatingForm = false;
            MarkClean();
        }
        OnPropertyChanged(nameof(FormTitle));
        OnPropertyChanged(nameof(IsEditing));
    }

    private async Task SaveAsync(CancellationToken ct)
    {
        if (!CanWrite)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(LastName) ||
            string.IsNullOrWhiteSpace(FirstName) ||
            string.IsNullOrWhiteSpace(Specialty))
        {
            FormError = _localizer.GetString("Inspectors.RequiredField");
            return;
        }

        FormError = null;

        try
        {
            InspectorSaveResult result;
            bool wasEditing = IsEditing;

            if (wasEditing)
            {
                Inspector inspector = new()
                {
                    Id = EditingId!.Value,
                    SchoolYear = SchoolYear,
                    LastName = LastName.Trim(),
                    FirstName = FirstName.Trim(),
                    Specialty = Specialty.Trim(),
                    Phone = string.IsNullOrWhiteSpace(Phone) ? null : Phone.Trim(),
                    Email = string.IsNullOrWhiteSpace(Email) ? null : Email.Trim(),
                    Status = string.IsNullOrWhiteSpace(Status) ? StatusActive : Status.Trim(),
                    LastVisitDate = string.IsNullOrWhiteSpace(LastVisitDate) ? null : LastVisitDate.Trim(),
                    Notes = string.IsNullOrWhiteSpace(Notes) ? null : Notes.Trim()
                };
                result = await _service.UpdateAsync(inspector, ct).ConfigureAwait(true);
            }
            else
            {
                Inspector inspector = new()
                {
                    SchoolYear = SchoolYear,
                    LastName = LastName.Trim(),
                    FirstName = FirstName.Trim(),
                    Specialty = Specialty.Trim(),
                    Phone = string.IsNullOrWhiteSpace(Phone) ? null : Phone.Trim(),
                    Email = string.IsNullOrWhiteSpace(Email) ? null : Email.Trim(),
                    Status = string.IsNullOrWhiteSpace(Status) ? StatusActive : Status.Trim(),
                    LastVisitDate = string.IsNullOrWhiteSpace(LastVisitDate) ? null : LastVisitDate.Trim(),
                    Notes = string.IsNullOrWhiteSpace(Notes) ? null : Notes.Trim()
                };
                result = await _service.AddAsync(inspector, ct).ConfigureAwait(true);
            }

            if (!string.IsNullOrEmpty(result.Error))
            {
                FormError = result.Error;
                return;
            }

            string toastKey = wasEditing ? "Inspectors.Updated" : "Inspectors.Added";
            _prompts.Toast(_localizer.GetString(toastKey));
            ResetForm();
            MarkClean();
            Page = 1;
            await ReloadAsync(ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException cancellation) when (ErrorClassifier.IsCancellation(cancellation))
        {
        }
        catch (Exception ex)
        {
            UserError err = DescribeError(ex);
            if (err.Kind == ErrorKind.Cancelled)
            {
                return;
            }

            FormError = err.Message;
        }
    }

    private async Task DeleteRowAsync(InspectorRow? row, CancellationToken ct)
    {
        if (row is null || !CanWrite)
        {
            return;
        }

        string fullName = row.Inspector.FullName;
        string title = _localizer.GetString("Inspectors.DeleteTitle");
        string message = _localizer.GetString("Inspectors.DeleteMessage", fullName);

        bool confirmed = _messages is not null
            ? (await _messages.ConfirmAsync(
                new ConfirmRequest(title, message, ConfirmType.Danger, ConfirmText: "حذف المفتش"), ct)
                .ConfigureAwait(true)).Confirmed
            : await _prompts.ConfirmAsync(title, message, ct).ConfigureAwait(true);
        if (!confirmed)
        {
            return;
        }

        try
        {
            await _service.DeleteAsync(row.Inspector.Id, ct).ConfigureAwait(true);
            _prompts.Toast(_localizer.GetString("Inspectors.Deleted"));
            if (EditingId == row.Inspector.Id)
            {
                ResetForm();
                MarkClean();
            }
            await ReloadAsync(ct).ConfigureAwait(true);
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
        _searchDebouncer.Cancel();
        _searchText = string.Empty;
        _statusFilter = string.Empty;
        _specialtyFilter = string.Empty;
        Page = 1;
        OnPropertyChanged(nameof(SearchText));
        OnPropertyChanged(nameof(StatusFilter));
        OnPropertyChanged(nameof(SpecialtyFilter));

        if (_isActivated && !string.IsNullOrWhiteSpace(SchoolYear))
        {
            await QueryPageGuardedAsync(ct).ConfigureAwait(true);
        }
    }

    private async Task GoToPageAsync(int targetPage, CancellationToken ct)
    {
        if (targetPage < 1 || targetPage > TotalPages || targetPage == Page)
        {
            return;
        }

        Page = targetPage;
        await QueryPageGuardedAsync(ct).ConfigureAwait(true);
    }

    private void TriggerDebouncedSearch()
    {
        if (!_isActivated || string.IsNullOrWhiteSpace(SchoolYear))
        {
            return;
        }

        _searchDebouncer.Debounce(async ct =>
        {
            await QueryPageGuardedAsync(ct).ConfigureAwait(true);
        });
    }

    private async Task QueryPageGuardedAsync(CancellationToken ct)
    {
        using IDisposable busy = BeginBusy();
        try
        {
            await QueryPageAsync(ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException cancellation) when (ErrorClassifier.IsCancellation(cancellation))
        {
        }
        catch (Exception ex)
        {
            SetLoadError(ex);
        }
    }

    private async Task QueryPageAsync(CancellationToken ct)
    {
        InspectorFilter filter = new(
            SchoolYear: SchoolYear,
            SearchText: SearchText,
            Status: string.IsNullOrEmpty(StatusFilter) ? null : StatusFilter,
            Specialty: string.IsNullOrEmpty(SpecialtyFilter) ? null : SpecialtyFilter,
            Page: Page,
            PageSize: PageSize);

        InspectorPage result = await _service.QueryAsync(filter, ct).ConfigureAwait(true);
        Rows = result.Rows;
        Total = result.Total;
        TotalPages = Math.Max(1, (int)Math.Ceiling((double)Total / PageSize));
        if (_page > TotalPages)
        {
            _page = TotalPages;
            OnPropertyChanged(nameof(Page));
        }

        if (SelectedRow is not null && !Rows.Any(r => r.Inspector.Id == SelectedRow.Inspector.Id))
        {
            SelectedRow = null;
        }

        UpdateRangeAndCounter();
    }

    private async Task ReloadAsync(CancellationToken ct)
    {
        ErrorMessage = null;
        try
        {
            Stats = await _service.GetStatsAsync(ct).ConfigureAwait(true);
            FilterSpecialties = await _service.GetFilterSpecialtiesAsync(ct).ConfigureAwait(true);
            await QueryPageAsync(ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException cancellation) when (ErrorClassifier.IsCancellation(cancellation))
        {
        }
        catch (Exception ex)
        {
            SetLoadError(ex);
        }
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
            : _localizer.GetString("Inspectors.LoadError") + error.ReferenceSuffix;
    }

    private void UpdateRangeAndCounter()
    {
        OnPropertyChanged(nameof(RangeText));
        OnPropertyChanged(nameof(CounterText));
    }
}
