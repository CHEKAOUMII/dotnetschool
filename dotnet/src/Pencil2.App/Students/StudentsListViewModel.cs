// M1 Students — students-list viewmodel.
// Electron sources: students-list page + FilterManager + message-system contracts.
// MVVM plumbing comes from Common/Mvvm (PageViewModel, GuardedCommand, Debouncer).
// No business logic lives in these viewmodels — role/cycle checks stay in
// Application services.

using System.ComponentModel;
using System.Windows.Input;
using Pencil2.App.Common.Documents;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Errors;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.StudentProfile;
using Pencil2.Application.Auth;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Students;

namespace Pencil2.App.Students;

/// <summary>
/// students-list page: read-only roster with free-text search (name/Massar code,
/// birth-date fallback), level/class/gender filters, sortable headers (ar),
/// 25/page paging, count badge, inline student profile, print of all filtered rows,
/// and an import shortcut. Legacy parity: searchStudents,
/// sl_filters persistence, PAGE_SIZE 25, '#' unsortable, Ctrl+F in the view.
/// Delete stays in students-register (PF-5, pending Q2): the command is kept for
/// compatibility but unbound in the view.
/// </summary>
public sealed class StudentsListViewModel : PageViewModel, IPageActivation, IDisposable
{
    /// <summary>Legacy students-list page size (students-list.js PAGE_SIZE = 25; PQ §5.1).</summary>
    public const int ListPageSize = 25;

    internal const int SearchDebounceMs = 300;

    private readonly StudentQueryService _queries;
    private readonly StudentCommandService _commands;
    private readonly IActorProvider _actor;
    private readonly IUserPrompts _prompts;
    private readonly IMessageService? _messages;
    private readonly IStudentListQueryService _listQueries;
    private readonly Func<StudentProfileViewModel> _createProfile;
    private readonly IStudentListFilterStore _filterStore;
    private readonly IStudentListPrintService _printer;
    private readonly IDocumentOutputService? _documents;
    private readonly ISchoolIdentityStore? _identityStore;
    private readonly IAsyncRelayCommand _pdfPreviewCommand;
    private readonly INavigationService? _navigation;
    private readonly ISchoolYearProvider? _yearProvider;
    private readonly TimeProvider _clock;
    private readonly Debouncer _searchDebouncer;

    /// <summary>Task 22: the pending debounce run, so tests await it instead of sleeping.</summary>
    internal Task SearchDebouncePending => _searchDebouncer.Pending;

    private readonly IAsyncRelayCommand _loadCommand;
    private readonly IAsyncRelayCommand _firstPageCommand;
    private readonly IAsyncRelayCommand _prevPageCommand;
    private readonly IAsyncRelayCommand _nextPageCommand;
    private readonly IAsyncRelayCommand _lastPageCommand;
    private readonly IAsyncRelayCommand<object?> _goToPageCommand;
    private readonly IAsyncRelayCommand _printCommand;
    private readonly IAsyncRelayCommand _deleteCommand;

    private bool _restoringFilters;
    private bool _optionsLoaded;
    private bool _hasPendingSearch;
    private bool _showSeal;
    private int _loadGeneration;
    private CancellationTokenSource? _loadCts;
    private string? _loadedSchoolYear;
    private List<StudentDto> _roster = [];
    private List<StudentDto> _filtered = [];
    private IReadOnlyDictionary<string, string> _sectionToLevel =
        new Dictionary<string, string>(StringComparer.Ordinal);
    private IReadOnlyDictionary<string, string>? _derivedLevels;

    public StudentsListViewModel(
        StudentQueryService queries, StudentCommandService commands,
        IActorProvider actor, IUserPrompts prompts,
        ICommandErrorSink errors,
        IStudentListQueryService listQueries,
        Func<StudentProfileViewModel> createProfile,
        IStudentListFilterStore filterStore,
        IStudentListPrintService printer,
        INavigationService? navigation = null,
        ISchoolYearProvider? yearProvider = null,
        TimeProvider? timeProvider = null,
        IDocumentOutputService? documentOutput = null,
        ISchoolIdentityStore? identityStore = null,
        IMessageService? messages = null)
        : base(errors)
    {
        _queries = queries;
        _commands = commands;
        _actor = actor;
        _prompts = prompts;
        _messages = messages;
        _listQueries = listQueries;
        _createProfile = createProfile;
        _filterStore = filterStore;
        _printer = printer;
        _documents = documentOutput;
        _identityStore = identityStore;
        _navigation = navigation;
        _yearProvider = yearProvider;
        _clock = timeProvider ?? TimeProvider.System;
        _searchDebouncer = new Debouncer(TimeSpan.FromMilliseconds(SearchDebounceMs), errors.Report, timeProvider);

        _loadCommand = GuardedCommand(
            ct => LoadAsync(ct),
            options: AsyncRelayCommandOptions.AllowConcurrentExecutions);
        LoadCommand = _loadCommand;
        SearchCommand = GuardedCommand(ct => SearchNowAsync(ct));
        ClearFiltersCommand = GuardedCommand(ct => ClearFiltersAsync(ct));
        SortCommand = GuardedCommand<object?>((parameter, _) => ApplySort(parameter as string));
        _firstPageCommand = GuardedCommand(_ => GoToPageAsync(1), () => Page > 1);
        _prevPageCommand = GuardedCommand(_ => GoToPageAsync(Page - 1), () => Page > 1);
        _nextPageCommand = GuardedCommand(_ => GoToPageAsync(Page + 1), () => Page < TotalPages);
        _lastPageCommand = GuardedCommand(_ => GoToPageAsync(TotalPages), () => Page < TotalPages);
        FirstPageCommand = _firstPageCommand;
        PrevPageCommand = _prevPageCommand;
        NextPageCommand = _nextPageCommand;
        LastPageCommand = _lastPageCommand;
        _goToPageCommand = GuardedCommand<object?>(
            (parameter, _) => parameter is int page ? GoToPageAsync(page) : Task.CompletedTask,
            parameter => parameter is int page && page >= 1 && page <= TotalPages && page != Page);
        GoToPageCommand = _goToPageCommand;
        OpenProfileCommand = GuardedCommand<StudentListRow>(OpenProfileAsync);
        _printCommand = GuardedCommand(ct => PrintAsync(ct), () => Total > 0);
        PrintCommand = _printCommand;
        _pdfPreviewCommand = GuardedCommand(PreviewPdfAsync, () => _documents is not null && Total > 0 && !IsBusy);
        PdfPreviewCommand = _pdfPreviewCommand;
        OpenImportCommand = GuardedCommand(ct => OpenImportCenterAsync(ct));
        _deleteCommand = GuardedCommand(ct => DeleteSelectedAsync(ct), () => Selected is not null);
        DeleteCommand = _deleteCommand;
    }

    public ICommand LoadCommand { get; }
    public ICommand SearchCommand { get; }
    public ICommand ClearFiltersCommand { get; }
    public ICommand SortCommand { get; }
    public ICommand FirstPageCommand { get; }
    public ICommand PrevPageCommand { get; }
    public ICommand NextPageCommand { get; }
    public ICommand LastPageCommand { get; }
    public ICommand GoToPageCommand { get; }
    public ICommand OpenProfileCommand { get; }
    public ICommand PrintCommand { get; }
    public ICommand PdfPreviewCommand { get; }
    public ICommand OpenImportCommand { get; }
    public ICommand DeleteCommand { get; }

    private string _schoolYear = string.Empty;
    public string SchoolYear
    {
        get => _schoolYear;
        set
        {
            if (SetProperty(ref _schoolYear, value) && _optionsLoaded)
            {
                _loadCommand.Execute(null);
            }
        }
    }

    private string _searchText = string.Empty;
    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value))
            {
                TriggerAutoSearch();
            }
        }
    }

    private string _selectedLevel = string.Empty;
    public string SelectedLevel
    {
        get => _selectedLevel;
        set
        {
            if (SetProperty(ref _selectedLevel, value ?? string.Empty))
            {
                CascadeClasses();
                TriggerAutoSearch();
            }
        }
    }

    private string _selectedClass = string.Empty;
    public string SelectedClass
    {
        get => _selectedClass;
        set
        {
            if (SetProperty(ref _selectedClass, value ?? string.Empty))
            {
                TriggerAutoSearch();
            }
        }
    }

    private string _selectedGender = string.Empty;
    public string SelectedGender
    {
        get => _selectedGender;
        set
        {
            if (SetProperty(ref _selectedGender, value ?? string.Empty))
            {
                TriggerAutoSearch();
            }
        }
    }

    private IReadOnlyList<string> _levels = [];
    public IReadOnlyList<string> Levels
    {
        get => _levels;
        private set => SetProperty(ref _levels, value);
    }

    private IReadOnlyList<string> _classes = [];
    public IReadOnlyList<string> Classes
    {
        get => _classes;
        private set => SetProperty(ref _classes, value);
    }

    public IReadOnlyList<GenderOption> GenderOptions { get; } =
    [
        new GenderOption(string.Empty, "كل الأجناس"),
        new GenderOption(StudentGender.MaleFilter, "ذكر"),
        new GenderOption(StudentGender.FemaleFilter, "أنثى"),
    ];

    private string? _sortColumn;
    public string? SortColumn
    {
        get => _sortColumn;
        private set => SetProperty(ref _sortColumn, value);
    }

    private bool _sortDescending;
    public bool SortDescending
    {
        get => _sortDescending;
        private set => SetProperty(ref _sortDescending, value);
    }

    private IReadOnlyList<StudentListRow> _rows = [];
    public IReadOnlyList<StudentListRow> Rows
    {
        get => _rows;
        private set => SetProperty(ref _rows, value);
    }

    private int _total;
    public int Total { get => _total; private set => SetProperty(ref _total, value); }

    private int _page = 1;
    public int Page { get => _page; private set => SetProperty(ref _page, value); }

    private int _totalPages = 1;
    public int TotalPages { get => _totalPages; private set => SetProperty(ref _totalPages, value); }

    public int PageSize { get; set; } = ListPageSize;

    private IReadOnlyList<PageNumberItem> _pageNumbers = [];
    public IReadOnlyList<PageNumberItem> PageNumbers
    {
        get => _pageNumbers;
        private set => SetProperty(ref _pageNumbers, value);
    }

    private string _rangeText = string.Empty;
    public string RangeText
    {
        get => _rangeText;
        private set => SetProperty(ref _rangeText, value);
    }

    private bool _hasRows;
    public bool HasRows
    {
        get => _hasRows;
        private set => SetProperty(ref _hasRows, value);
    }

    private bool _isEmpty;
    public bool IsEmpty
    {
        get => _isEmpty;
        private set => SetProperty(ref _isEmpty, value);
    }

    private StudentListRow? _selected;
    public StudentListRow? Selected
    {
        get => _selected;
        set
        {
            if (SetProperty(ref _selected, value))
            {
                _deleteCommand.NotifyCanExecuteChanged();
            }
        }
    }

    private string _feedbackMessage = string.Empty;
    public string FeedbackMessage
    {
        get => _feedbackMessage;
        private set => SetProperty(ref _feedbackMessage, value);
    }

    private string? _errorMessage;
    public string? ErrorMessage
    {
        get => _errorMessage;
        private set => SetProperty(ref _errorMessage, value);
    }

    private StudentProfileViewModel? _openedProfile;
    public StudentProfileViewModel? OpenedProfile
    {
        get => _openedProfile;
        private set => SetProperty(ref _openedProfile, value);
    }

    public bool HasActiveSearch =>
        SearchText.Trim().Length > 0 || SelectedLevel.Length > 0 ||
        SelectedClass.Length > 0 || SelectedGender.Length > 0;

    /// <summary>Called by the shell each time the page is shown.</summary>
    public Task ActivateAsync(CancellationToken ct = default) =>
        IsBusy ? Task.CompletedTask : LoadAsync(ct);

    /// <summary>Cancels a pending debounced search. The shell disposes pages on navigation.</summary>
    public override void Dispose()
    {
        _loadGeneration++;
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = null;
        _searchDebouncer.Dispose();
        CloseProfile();
        base.Dispose();
    }

    /// <summary>Initial load: restores persisted filters, loads the roster, renders page 1.</summary>
    public async Task LoadAsync(CancellationToken ct = default)
    {
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken);
        CancellationToken loadToken = _loadCts.Token;
        int myGen = ++_loadGeneration;
        IDisposable busy = BeginBusy();
        try
        {
            if (_yearProvider is not null)
            {
                string activeYear = await _yearProvider.GetActiveAsync(loadToken).ConfigureAwait(true) ?? string.Empty;
                if (loadToken.IsCancellationRequested || myGen != _loadGeneration)
                {
                    return;
                }

                SetProperty(ref _schoolYear, activeYear, nameof(SchoolYear));
            }

            RestoreFilters();
            // Microsoft.Data.Sqlite "async" calls run synchronously, so the
            // load runs on the thread pool to keep the UI responsive; the
            // continuation returns to the UI thread before any bound state changes.
            // Candidate 07: one scoped application load returns the roster rows,
            // the derived levels, and the initial filter options together, so a
            // refresh performs exactly one roster read and one derived-level read.
            // Filter options merge the sections-table level derivation (Step 3);
            // building them from the stored students.level alone leaves the level
            // filter empty whenever that column is blank.
            string year = SchoolYear;
            (List<StudentDto> roster, StudentListFilterOptions options) = await Task.Run(async () =>
            {
                StudentListLoad load = await _listQueries.LoadListAsync(year, loadToken)
                    .ConfigureAwait(false);
                return (load.Roster.ToList(), load.Options);
            }, loadToken).ConfigureAwait(true);
            if (loadToken.IsCancellationRequested || myGen != _loadGeneration)
            {
                return;
            }

            _roster = roster;
            _loadedSchoolYear = year;
            _sectionToLevel = options.SectionToLevel;
            _derivedLevels = options.DerivedLevels;
            Levels = WithAllOption(options.Levels);
            if (!Levels.Contains(SelectedLevel))
            {
                _selectedLevel = string.Empty;
            }

            CascadeClasses();
            _optionsLoaded = true;
            ErrorMessage = null;
            ApplyView(resetPage: true, persist: true);
        }
        catch (OperationCanceledException) when (loadToken.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (loadToken.IsCancellationRequested || myGen != _loadGeneration)
            {
                return;
            }

            UserError error = DescribeError(ex);
            if (error.Kind == ErrorKind.Cancelled)
            {
                return;
            }

            _roster = [];
            _filtered = [];
            _hasPendingSearch = false;
            Rows = [];
            Total = 0;
            Page = 1;
            TotalPages = 1;
            PageNumbers = [];
            RangeText = string.Empty;
            ErrorMessage = error.Kind is ErrorKind.Expected or ErrorKind.Known
                ? error.Message
                : "تعذر جلب بيانات التلاميذ. حاول مرة أخرى." + error.ReferenceSuffix;
            FeedbackMessage = "تعذر جلب بيانات التلاميذ.";
            _prompts.Toast("حدث خطأ أثناء جلب البيانات" + error.ReferenceSuffix, isError: true);
            RefreshDerivedFlags();
            RefreshCommands();
        }
        finally
        {
            busy.Dispose();
            RefreshDerivedFlags();
        }
    }

    public Task SearchNowAsync(CancellationToken ct = default)
    {
        _searchDebouncer.Cancel();
        if (!_optionsLoaded)
        {
            return LoadAsync(ct);
        }

        ApplyView(resetPage: true, persist: true);
        return Task.CompletedTask;
    }

    public Task ClearFiltersAsync(CancellationToken ct = default)
    {
        _searchDebouncer.Cancel();
        _restoringFilters = true;
        try
        {
            SearchText = string.Empty;
            SelectedLevel = string.Empty;
            SelectedClass = string.Empty;
            SelectedGender = string.Empty;
            SortColumn = null;
            SortDescending = false;
            CascadeClasses();
        }
        finally
        {
            _restoringFilters = false;
        }

        if (!_optionsLoaded)
        {
            return LoadAsync(ct);
        }

        ApplyView(resetPage: true, persist: true);
        return Task.CompletedTask;
    }

    private async Task OpenProfileAsync(StudentListRow? row, CancellationToken ct)
    {
        if (OpenedProfile is not null || row is null || string.IsNullOrWhiteSpace(row.Student.Code))
        {
            return;
        }

        StudentProfileViewModel profile = _createProfile();
        profile.PropertyChanged += OnProfilePropertyChanged;
        try
        {
            Task loading = profile.LoadFromRosterAsync(
                row.Student, _loadedSchoolYear ?? SchoolYear, ReturnToRosterAsync, ct);
            OpenedProfile = profile;
            await loading.ConfigureAwait(true);
        }
        catch
        {
            if (ReferenceEquals(OpenedProfile, profile))
            {
                CloseProfile();
            }
            throw;
        }
    }

    private async Task ReturnToRosterAsync(CancellationToken ct)
    {
        StudentProfileViewModel? profile = OpenedProfile;
        if (IsDirty && (_navigation is null || !await _navigation.CanLeaveAsync(ct).ConfigureAwait(true)))
        {
            return;
        }
        if (ReferenceEquals(OpenedProfile, profile))
        {
            CloseProfile();
        }
    }

    private void CloseProfile()
    {
        if (OpenedProfile is { } profile)
        {
            profile.PropertyChanged -= OnProfilePropertyChanged;
            OpenedProfile = null;
            IsDirty = false;
            profile.Dispose();
        }
    }

    private void OnProfilePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(IsDirty) && sender is StudentProfileViewModel profile)
        {
            IsDirty = profile.IsDirty;
        }
    }

    public bool ShowSeal
    {
        get => _showSeal;
        set => SetProperty(ref _showSeal, value);
    }

    public async Task PrintAsync(CancellationToken ct = default)
    {
        using IDisposable busy = BeginBusy();
        try
        {
            StudentListDocumentSnapshot? snapshot = await PrepareDocumentSnapshotAsync(
                DocumentOutputTarget.Print, ct).ConfigureAwait(true);
            if (snapshot is null)
            {
                return;
            }

            await _printer.PrintAsync(snapshot.ToPrintRequest(), ct).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ReportError(ex);
        }
    }

    public async Task PreviewPdfAsync(CancellationToken ct = default)
    {
        if (_documents is null)
        {
            return;
        }

        using CancellationTokenSource admission = CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken);
        StudentListDocumentSnapshot? snapshot = await PrepareDocumentSnapshotAsync(
            DocumentOutputTarget.Pdf, admission.Token).ConfigureAwait(true);
        if (snapshot is null)
        {
            return;
        }

        var document = snapshot.ToPdfDocument();
        PdfDocumentMetadata metadata = document.Metadata;
        PreviewAdmission result = await _documents.TryOpenPreviewAsync(
            new(metadata, document, document.InputSize),
            admission.Token).ConfigureAwait(true);
        DocumentPreviewFeedback.NotifyIfClosing(result, _messages, prompts: _prompts);
    }

    private Task<StudentListDocumentSnapshot?> PrepareDocumentSnapshotAsync(
        DocumentOutputTarget target, CancellationToken ct) =>
        DocumentSnapshotFactory.PrepareAsync(target, new DocumentSnapshotPreparation<StudentListDocumentSnapshot>
        {
            ResolveSelectionAsync = EnsureSelectionFreshAsync,
            CaptureSelection = CaptureDocumentSnapshot,
            IdentityStore = _identityStore,
            AttachBranding = static (snapshot, branding) => snapshot with { Branding = branding },
            OnEmpty = () => _prompts.Toast(target == DocumentOutputTarget.Print
                ? "لا توجد بيانات للطباعة" : "لا توجد بيانات للمعاينة", isError: true),
        }, ct);

    private Task EnsureSelectionFreshAsync(CancellationToken ct)
    {
        if (!_optionsLoaded || _hasPendingSearch)
        {
            return SearchNowAsync(ct);
        }

        return Task.CompletedTask;
    }

    private StudentListDocumentSnapshot CaptureDocumentSnapshot() =>
        StudentListDocumentSnapshot.Capture(new StudentListDocumentSelection
        {
            Rows = _filtered,
            DocumentSchoolYear = _loadedSchoolYear ?? SchoolYear,
            SelectedClass = SelectedClass,
            SelectedLevel = SelectedLevel,
            SelectedGender = SelectedGender,
            SearchText = SearchText,
            SortColumn = SortColumn,
            SortDescending = SortDescending
        },
            _clock.GetLocalNow(), ShowSeal);

    public async Task OpenImportCenterAsync(CancellationToken ct = default)
    {
        if (_navigation is null)
        {
            return;
        }

        await _navigation.NavigateAsync("settings-imports", ct).ConfigureAwait(true);
    }

    public async Task DeleteSelectedAsync(CancellationToken ct = default)
    {
        StudentDto? student = Selected?.Student;
        if (student is null)
        {
            return;
        }

        string confirmMessage = $"سيتم حذف التلميذ {student.FullName} ({student.Code}). يمكن استرجاعه لاحقاً.";
        bool ok = _messages is not null
            ? (await _messages.ConfirmAsync(new ConfirmRequest(
                "تأكيد حذف التلميذ",
                confirmMessage,
                ConfirmType.Danger,
                ConfirmText: "حذف التلميذ"), ct)).Confirmed
            : await _prompts.ConfirmAsync("تأكيد الحذف", confirmMessage, ct);
        if (!ok)
        {
            return;
        }

        using IDisposable busy = BeginBusy();
        try
        {
            var (success, error, deleted) = await _commands.DeleteAsync(student.Id, ct);
            if (!success || deleted == 0)
            {
                _prompts.Toast(error ?? "لم يتم الحذف", isError: true);
            }
            else
            {
                _prompts.Toast("تم حذف التلميذ");
                await LoadAsync(ct);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ReportError(ex);
        }
    }

    private Task GoToPageAsync(int page)
    {
        Page = Math.Max(1, Math.Min(page, TotalPages));
        ApplyView(resetPage: false, persist: false);
        return Task.CompletedTask;
    }

    private Task ApplySort(string? column)
    {
        if (string.IsNullOrEmpty(column) || !StudentListSortColumns.IsSortable(column))
        {
            return Task.CompletedTask;
        }

        if (string.Equals(SortColumn, column, StringComparison.Ordinal))
        {
            SortDescending = !SortDescending;
        }
        else
        {
            SortColumn = column;
            SortDescending = false;
        }

        ApplyView(resetPage: false, persist: false);
        return Task.CompletedTask;
    }

    /// <summary>Legacy renderStudents(): filter → sort → slice, all client-side.</summary>
    private void ApplyView(bool resetPage, bool persist)
    {
        _hasPendingSearch = false;
        _filtered = StudentListFiltering.Sort(
            StudentListFiltering.Apply(_roster, SearchText, SelectedLevel, SelectedClass, SelectedGender, _sectionToLevel, _derivedLevels),
            SortColumn,
            SortDescending);

        PagedResult<StudentDto> paged = StudentListFiltering.Page(_filtered, resetPage ? 1 : Page, PageSize);
        Total = paged.Total;
        Page = paged.Page;
        TotalPages = paged.TotalPages;
        Rows = paged.Rows
            .Select((row, index) => new StudentListRow(
                (paged.Page - 1) * paged.PageSize + index + 1,
                row,
                StudentListFiltering.EffectiveLevel(row, _sectionToLevel, _derivedLevels)))
            .ToList();
        PageNumbers = BuildPageNumbers(paged.Page, paged.TotalPages);
        RangeText = paged.Total == 0
            ? "0 من 0"
            : $"{(paged.Page - 1) * paged.PageSize + 1}-{Math.Min(paged.Page * paged.PageSize, paged.Total)} من {paged.Total}";
        FeedbackMessage = $"تم عرض {paged.Total} تلميذ(ة).";
        if (Selected is not null && Rows.All(r => r.Student.Id != Selected.Student.Id))
        {
            Selected = null;
        }

        if (persist)
        {
            PersistFilters();
        }

        RefreshDerivedFlags();
        RefreshCommands();
    }

    private void RefreshDerivedFlags()
    {
        HasRows = Total > 0;
        IsEmpty = Total == 0 && !IsBusy && string.IsNullOrEmpty(ErrorMessage);
    }

    private static List<PageNumberItem> BuildPageNumbers(int page, int totalPages)
    {
        if (totalPages <= 1)
        {
            return [];
        }

        const int window = 7;
        int start = Math.Max(1, Math.Min(page - window / 2, totalPages - window + 1));
        int end = Math.Min(totalPages, start + window - 1);
        List<PageNumberItem> items = [];
        for (int number = start; number <= end; number++)
        {
            items.Add(new PageNumberItem(number, number == page));
        }

        return items;
    }

    private void CascadeClasses()
    {
        IReadOnlyList<string> classes =
            StudentListFiltering.DistinctClasses(_roster, SelectedLevel, _sectionToLevel, _derivedLevels);
        Classes = WithAllOption(classes);
        if (!Classes.Contains(SelectedClass))
        {
            _selectedClass = string.Empty;
        }
    }

    private static List<string> WithAllOption(IReadOnlyList<string> values)
    {
        List<string> options = new(values.Count + 1) { string.Empty };
        options.AddRange(values);
        return options;
    }

    private void TriggerAutoSearch()
    {
        if (_restoringFilters || !_optionsLoaded)
        {
            return;
        }

        _hasPendingSearch = true;
        _searchDebouncer.Debounce(_ =>
        {
            ApplyView(resetPage: true, persist: true);
            return Task.CompletedTask;
        });
    }

    private void RestoreFilters()
    {
        _restoringFilters = true;
        try
        {
            StudentListFilterState saved = _filterStore.Load();
            SearchText = saved.Query;
            SelectedLevel = saved.Level;
            SelectedClass = saved.Class;
            SelectedGender = saved.Gender;
        }
        finally
        {
            _restoringFilters = false;
        }
    }

    private void PersistFilters() =>
        _filterStore.Save(new StudentListFilterState(SearchText, SelectedLevel, SelectedClass, SelectedGender));

    private void RefreshCommands()
    {
        _firstPageCommand.NotifyCanExecuteChanged();
        _prevPageCommand.NotifyCanExecuteChanged();
        _nextPageCommand.NotifyCanExecuteChanged();
        _lastPageCommand.NotifyCanExecuteChanged();
        _printCommand.NotifyCanExecuteChanged();
        _pdfPreviewCommand.NotifyCanExecuteChanged();
        _goToPageCommand.NotifyCanExecuteChanged();
    }

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName == nameof(IsBusy))
        {
            _pdfPreviewCommand?.NotifyCanExecuteChanged();
        }
    }

}

/// <summary>One grid row: global 1-based index, student, and its effective level
/// (sections-derived when the stored level is empty), shown in the grid.</summary>
public sealed record StudentListRow(int Index, StudentDto Student, string Level = "");

/// <summary>One pager button.</summary>
public sealed record PageNumberItem(int Number, bool IsCurrent);

/// <summary>One gender filter option.</summary>
public sealed record GenderOption(string Value, string Label);
