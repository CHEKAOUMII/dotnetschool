// M1 Students — shared viewmodel infrastructure + students-list viewmodel.
// Electron sources: students-list page + FilterManager + message-system contracts.
// NOTE (shell-foundation seam): F5/F6 will provide the app-wide ViewModelBase,
// dialog/message/shortcut services and IDirtyAware navigation guard. The minimal
// versions below keep this slice self-contained; the shell package should adapt
// or supersede them (see needs). No business logic lives in these viewmodels —
// role/cycle checks stay in Application services.

using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using Pencil2.App.Navigation;
using Pencil2.Application.Students;

namespace Pencil2.App.Students;

/// <summary>Minimal host prompts (Confirm/Toast/Loading). Shell F6 adapts this.</summary>
public interface IUserPrompts
{
    Task<bool> ConfirmAsync(string title, string message, CancellationToken ct = default);
    void Toast(string message, bool isError = false);
}

/// <summary>Session-resolved actor for the current view. Shell implements this.</summary>
public interface IActorProvider
{
    ActorContext Current { get; }
}

public abstract class ViewModelBase : INotifyPropertyChanged, IDirtyAware
{
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>H15: every dirtiness-tracking page participates in the navigation guard.</summary>
    public virtual string DirtyMessageKey => "Nav.UnsavedMessage";

    private bool _isBusy;
    public bool IsBusy
    {
        get => _isBusy;
        protected set => SetProperty(ref _isBusy, value);
    }

    private bool _isDirty;
    public bool IsDirty
    {
        get => _isDirty;
        protected set => SetProperty(ref _isDirty, value);
    }

    protected bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }

    protected void MarkDirty() => IsDirty = true;
    protected void MarkClean() => IsDirty = false;
}

public sealed class AsyncRelayCommand : ICommand
{
    private readonly Func<CancellationToken, Task> _execute;
    private readonly Func<bool>? _canExecute;
    private bool _running;

    public AsyncRelayCommand(Func<CancellationToken, Task> execute, Func<bool>? canExecute = null)
    {
        _execute = execute;
        _canExecute = canExecute;
    }

    public event EventHandler? CanExecuteChanged;

    public bool CanExecute(object? parameter) => !_running && (_canExecute?.Invoke() != false);

    public async void Execute(object? parameter)
    {
        if (!CanExecute(parameter))
        {
            return;
        }

        _running = true;
        CanExecuteChanged?.Invoke(this, EventArgs.Empty);
        try { await _execute(CancellationToken.None); }
        finally { _running = false; CanExecuteChanged?.Invoke(this, EventArgs.Empty); }
    }

    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}

/// <summary>
/// students-list page: read-only roster with free-text search (name/Massar code,
/// birth-date fallback), level/class/gender filters, sortable headers (ar),
/// 25/page paging, count badge, student card dialog, print of all filtered rows,
/// full-profile navigation and an import shortcut. Legacy parity: searchStudents,
/// sl_filters persistence, PAGE_SIZE 25, '#' unsortable, Ctrl+F in the view.
/// Delete stays in students-register (PF-5, pending Q2): the command is kept for
/// compatibility but unbound in the view.
/// </summary>
public sealed class StudentsListViewModel : ViewModelBase, Pencil2.App.Navigation.IPageActivation
{
    public const int ListPageSize = StudentListQueryService.DefaultListPageSize;

    private const int SearchDebounceMs = 300;

    private readonly StudentQueryService _queries;
    private readonly StudentCommandService _commands;
    private readonly IActorProvider _actor;
    private readonly IUserPrompts _prompts;
    private readonly IStudentListQueryService _listQueries;
    private readonly IStudentCardQuery _cardQuery;
    private readonly IStudentListFilterStore _filterStore;
    private readonly IStudentListPrintService _printer;
    private readonly Pencil2.App.Navigation.INavigationService? _navigation;
    private readonly Pencil2.App.Navigation.ISchoolYearProvider? _yearProvider;

    private readonly AsyncRelayCommand _firstPageCommand;
    private readonly AsyncRelayCommand _prevPageCommand;
    private readonly AsyncRelayCommand _nextPageCommand;
    private readonly AsyncRelayCommand _lastPageCommand;
    private readonly AsyncRelayCommand _printCommand;
    private readonly AsyncRelayCommand _deleteCommand;

    private CancellationTokenSource? _searchDebounce;
    private bool _restoringFilters;
    private bool _optionsLoaded;
    private List<StudentDto> _roster = [];
    private List<StudentDto> _filtered = [];
    private IReadOnlyDictionary<string, string> _sectionToLevel =
        new Dictionary<string, string>(StringComparer.Ordinal);
    private IReadOnlyDictionary<string, string>? _derivedLevels;

    public StudentsListViewModel(
        StudentQueryService queries, StudentCommandService commands,
        IActorProvider actor, IUserPrompts prompts,
        IStudentListQueryService? listQueries = null,
        IStudentCardQuery? cardQuery = null,
        Pencil2.Application.Absences.IAbsenceRepository? absences = null,
        Pencil2.Application.Grades.IGradeStore? grades = null,
        IStudentListFilterStore? filterStore = null,
        IStudentListPrintService? printer = null,
        Pencil2.App.Navigation.INavigationService? navigation = null,
        Pencil2.App.Navigation.ISchoolYearProvider? yearProvider = null,
        Pencil2.Application.StageRules.IStageRuleSetStore? ruleSets = null)
    {
        _queries = queries;
        _commands = commands;
        _actor = actor;
        _prompts = prompts;
        _listQueries = listQueries ?? new StudentListQueryService(queries);
        _cardQuery = cardQuery ?? new StudentCardQuery(absences, grades, ruleSets);
        _filterStore = filterStore ?? new JsonStudentListFilterStore();
        _printer = printer ?? new FlowDocumentStudentListPrintService();
        _navigation = navigation;
        _yearProvider = yearProvider;

        LoadCommand = new AsyncRelayCommand(ct => LoadAsync(ct));
        SearchCommand = new AsyncRelayCommand(ct => SearchNowAsync(ct));
        ClearFiltersCommand = new AsyncRelayCommand(ct => ClearFiltersAsync(ct));
        SortCommand = new ParameterizedCommand(parameter => ApplySort(parameter as string));
        _firstPageCommand = new AsyncRelayCommand(_ => GoToPageAsync(1), () => Page > 1);
        _prevPageCommand = new AsyncRelayCommand(_ => GoToPageAsync(Page - 1), () => Page > 1);
        _nextPageCommand = new AsyncRelayCommand(_ => GoToPageAsync(Page + 1), () => Page < TotalPages);
        _lastPageCommand = new AsyncRelayCommand(_ => GoToPageAsync(TotalPages), () => Page < TotalPages);
        FirstPageCommand = _firstPageCommand;
        PrevPageCommand = _prevPageCommand;
        NextPageCommand = _nextPageCommand;
        LastPageCommand = _lastPageCommand;
        GoToPageCommand = new ParameterizedCommand(
            parameter => parameter is int page ? GoToPageAsync(page) : Task.CompletedTask,
            parameter => parameter is int page && page >= 1 && page <= TotalPages && page != Page);
        OpenCardCommand = new ParameterizedCommand(parameter => OpenCardAsync(ResolveCardStudent(parameter)));
        CloseCardCommand = new AsyncRelayCommand(_ => { CloseCard(); return Task.CompletedTask; });
        _printCommand = new AsyncRelayCommand(ct => PrintAsync(ct), () => Total > 0);
        PrintCommand = _printCommand;
        NavigateToProfileCommand = new AsyncRelayCommand(ct => NavigateToProfileAsync(ct));
        OpenImportCommand = new AsyncRelayCommand(ct => OpenImportCenterAsync(ct));
        _deleteCommand = new AsyncRelayCommand(ct => DeleteSelectedAsync(ct), () => Selected is not null);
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
    public ICommand OpenCardCommand { get; }
    public ICommand CloseCardCommand { get; }
    public ICommand PrintCommand { get; }
    public ICommand NavigateToProfileCommand { get; }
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
                _ = LoadAsync();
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
                _deleteCommand.RaiseCanExecuteChanged();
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

    private bool _isCardOpen;
    public bool IsCardOpen
    {
        get => _isCardOpen;
        private set => SetProperty(ref _isCardOpen, value);
    }

    private bool _isCardLoading;
    public bool IsCardLoading
    {
        get => _isCardLoading;
        private set => SetProperty(ref _isCardLoading, value);
    }

    private StudentDto? _cardStudent;
    public StudentDto? CardStudent
    {
        get => _cardStudent;
        private set => SetProperty(ref _cardStudent, value);
    }

    private StudentCardDto? _card;
    public StudentCardDto? Card
    {
        get => _card;
        private set => SetProperty(ref _card, value);
    }

    private string? _cardError;
    public string? CardError
    {
        get => _cardError;
        private set => SetProperty(ref _cardError, value);
    }

    public bool HasActiveSearch =>
        SearchText.Trim().Length > 0 || SelectedLevel.Length > 0 ||
        SelectedClass.Length > 0 || SelectedGender.Length > 0;

    /// <summary>Called by the shell each time the page is shown.</summary>
    public Task ActivateAsync(CancellationToken ct = default) =>
        IsBusy ? Task.CompletedTask : LoadAsync(ct);

    /// <summary>Initial load: restores persisted filters, loads the roster, renders page 1.</summary>
    public async Task LoadAsync(CancellationToken ct = default)
    {
        IsBusy = true;
        try
        {
            if (string.IsNullOrWhiteSpace(SchoolYear) && _yearProvider is not null)
            {
                SchoolYear = await _yearProvider.GetActiveAsync(ct).ConfigureAwait(true) ?? string.Empty;
            }

            RestoreFilters();
            // Microsoft.Data.Sqlite "async" calls run synchronously, so both
            // queries run on the thread pool to keep the UI responsive; the
            // continuation returns to the UI thread before any bound state changes.
            // Filter options come from the query service, which merges the
            // sections-table level derivation (Step 3). Building them from
            // the stored students.level alone leaves the level filter empty
            // whenever that column is blank.
            string year = SchoolYear;
            ActorContext actor = _actor.Current;
            (List<StudentDto> roster, StudentListFilterOptions options) = await Task.Run(async () =>
            {
                List<StudentDto> rows = (await _listQueries.ListAllAsync(new StudentListFilter(), year, actor, ct)
                    .ConfigureAwait(false)).ToList();
                StudentListFilterOptions filterOptions = await _listQueries
                    .GetFilterOptionsAsync(year, actor, ct).ConfigureAwait(false);
                return (rows, filterOptions);
            }, ct).ConfigureAwait(true);
            _roster = roster;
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
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _roster = [];
            _filtered = [];
            Rows = [];
            Total = 0;
            Page = 1;
            TotalPages = 1;
            PageNumbers = [];
            RangeText = string.Empty;
            ErrorMessage = "تعذر جلب بيانات التلاميذ. حاول مرة أخرى.";
            FeedbackMessage = "تعذر جلب بيانات التلاميذ.";
            _prompts.Toast("حدث خطأ أثناء جلب البيانات", isError: true);
            RefreshDerivedFlags();
            RefreshCommands();
        }
        finally
        {
            IsBusy = false;
            RefreshDerivedFlags();
        }
    }

    public Task SearchNowAsync(CancellationToken ct = default)
    {
        CancelDebounce();
        if (!_optionsLoaded)
        {
            return LoadAsync(ct);
        }

        ApplyView(resetPage: true, persist: true);
        return Task.CompletedTask;
    }

    public Task ClearFiltersAsync(CancellationToken ct = default)
    {
        CancelDebounce();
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

    public async Task OpenCardAsync(StudentDto? student, CancellationToken ct = default)
    {
        if (student is null)
        {
            return;
        }

        IsCardOpen = true;
        IsCardLoading = true;
        CardError = null;
        CardStudent = student;
        Card = null;
        try
        {
            Card = await _cardQuery.BuildAsync(student, SchoolYear, _actor.Current, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            CardError = "تعذر تحميل بطاقة التلميذ.";
            _prompts.Toast(CardError, isError: true);
        }
        finally
        {
            IsCardLoading = false;
        }
    }

    public void CloseCard()
    {
        IsCardOpen = false;
        CardStudent = null;
        Card = null;
        CardError = null;
    }

    public async Task PrintAsync(CancellationToken ct = default)
    {
        if (Total == 0)
        {
            _prompts.Toast("لا توجد بيانات للطباعة", isError: true);
            return;
        }

        IsBusy = true;
        try
        {
            string classLabel = SelectedClass.Length > 0 ? SelectedClass : "كل الأقسام";
            await _printer.PrintAsync(
                new StudentListPrintRequest(_filtered, classLabel, SchoolYear, DateTime.Now), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _prompts.Toast(ex.Message, isError: true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task NavigateToProfileAsync(CancellationToken ct = default)
    {
        string code = Card?.Student.Code ?? Selected?.Student.Code ?? string.Empty;
        if (code.Length == 0)
        {
            return;
        }

        if (_navigation is null)
        {
            _prompts.Toast("التنقل غير متوفر", isError: true);
            return;
        }

        bool navigated = await _navigation.NavigateAsync("student-profile-prototype", ct).ConfigureAwait(false);
        if (!navigated)
        {
            _prompts.Toast("تعذر فتح الملف الكامل", isError: true);
            return;
        }

        if (_navigation is Pencil2.App.Navigation.NavigationService shell &&
            shell.CurrentViewModel is Pencil2.App.StudentProfile.StudentProfileViewModel profile)
        {
            profile.StudentCode = code;
            profile.SchoolYear = SchoolYear;
            profile.CycleCode = _actor.Current.CycleCode;
            try
            {
                await profile.LoadAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _prompts.Toast(ex.Message, isError: true);
            }
        }
    }

    public async Task OpenImportCenterAsync(CancellationToken ct = default)
    {
        if (_navigation is null)
        {
            return;
        }

        await _navigation.NavigateAsync("settings-imports", ct).ConfigureAwait(false);
    }

    public async Task DeleteSelectedAsync(CancellationToken ct = default)
    {
        StudentDto? student = Selected?.Student;
        if (student is null)
        {
            return;
        }

        bool ok = await _prompts.ConfirmAsync("تأكيد الحذف",
            $"سيتم حذف التلميذ {student.FullName} ({student.Code}). يمكن استرجاعه لاحقاً.", ct);
        if (!ok)
        {
            return;
        }

        IsBusy = true;
        try
        {
            var (success, error, deleted) = await _commands.DeleteAsync(student.Id, _actor.Current, ct);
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
            _prompts.Toast(ex.Message, isError: true);
        }
        finally
        {
            IsBusy = false;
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

        CancelDebounce();
        CancellationTokenSource debounce = new();
        _searchDebounce = debounce;
        _ = DebouncedSearchAsync(debounce);
    }

    private async Task DebouncedSearchAsync(CancellationTokenSource debounce)
    {
        try
        {
            await Task.Delay(SearchDebounceMs, debounce.Token).ConfigureAwait(true);
        }
        catch (TaskCanceledException)
        {
            return;
        }

        if (!ReferenceEquals(_searchDebounce, debounce))
        {
            return;
        }

        ApplyView(resetPage: true, persist: true);
    }

    private void CancelDebounce()
    {
        CancellationTokenSource? debounce = _searchDebounce;
        _searchDebounce = null;
        try
        {
            debounce?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Already disposed by a concurrent search; nothing to cancel.
        }

        debounce?.Dispose();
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
        _firstPageCommand.RaiseCanExecuteChanged();
        _prevPageCommand.RaiseCanExecuteChanged();
        _nextPageCommand.RaiseCanExecuteChanged();
        _lastPageCommand.RaiseCanExecuteChanged();
        _printCommand.RaiseCanExecuteChanged();
        ((ParameterizedCommand)GoToPageCommand).RaiseCanExecuteChanged();
    }

    private StudentDto? ResolveCardStudent(object? parameter) => parameter switch
    {
        StudentListRow row => row.Student,
        StudentDto student => student,
        _ => Selected?.Student,
    };

    /// <summary>Parameter-aware command (AsyncRelayCommand carries no parameter).</summary>
    private sealed class ParameterizedCommand : ICommand
    {
        private readonly Func<object?, Task> _execute;
        private readonly Predicate<object?>? _canExecute;
        private bool _running;

        public ParameterizedCommand(Func<object?, Task> execute, Predicate<object?>? canExecute = null)
        {
            _execute = execute;
            _canExecute = canExecute;
        }

        public event EventHandler? CanExecuteChanged;

        public bool CanExecute(object? parameter) => !_running && (_canExecute?.Invoke(parameter) != false);

        public async void Execute(object? parameter)
        {
            if (!CanExecute(parameter))
            {
                return;
            }

            _running = true;
            CanExecuteChanged?.Invoke(this, EventArgs.Empty);
            try
            {
                await _execute(parameter);
            }
            finally
            {
                _running = false;
                CanExecuteChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
    }
}

/// <summary>One grid row: global 1-based index, student, and its effective level
/// (sections-derived when the stored level is empty), shown in the grid.</summary>
public sealed record StudentListRow(int Index, StudentDto Student, string Level = "");

/// <summary>One pager button.</summary>
public sealed record PageNumberItem(int Number, bool IsCurrent);

/// <summary>One gender filter option.</summary>
public sealed record GenderOption(string Value, string Label);
