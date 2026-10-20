// M6 teachers view model: list/add/edit/delete + affiliations + review queue.
// Staff-list slice (§5.2): client-side search (debounced 150 ms), filters,
// stat cards, pager (20/page) — ported from teachers-list.js. Filtering runs
// over the scoped set loaded by RefreshAsync; there is no server sort/paging.

using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using Pencil2.App.Services;
using Pencil2.App.Shell;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Teachers;

namespace Pencil2.App.Teachers;

/// <summary>One grid row: global (cross-page) row number plus the teacher.</summary>
public sealed record TeacherGridRow(int RowNumber, TeacherListItem Teacher);

/// <summary>One filter dropdown entry: stored value plus Arabic label.</summary>
public sealed record TeacherFilterOption(string Value, string Label);

public sealed class TeachersViewModel : INotifyPropertyChanged, Pencil2.App.Navigation.IPageActivation
{
    private const int SearchDebounceMs = 150;

    private readonly TeacherService _teachers;
    private readonly AffiliationService _affiliations;
    private readonly IMessageService? _messages;
    private readonly Pencil2.App.Navigation.ISchoolYearProvider? _schoolYears;
    private bool _isBusy;
    private string? _statusMessage;
    private bool _showReviewQueueOnly;
    private TeacherListItem? _selectedTeacher;
    private TeacherGridRow? _selectedRow;
    private string _affiliationCycleCode = string.Empty;
    private string? _affiliationNote;

    private List<TeacherListItem> _allItems = [];
    private IReadOnlyList<TeacherListItem> _filteredItems = [];
    private string _searchText = string.Empty;
    private string _genderFilter = string.Empty;
    private string _subjectFilter = string.Empty;
    private string _cadreFilter = string.Empty;
    private string _sourceFilter = string.Empty;
    private string _functionFilter = string.Empty;
    private bool _surplusOnly;
    private TeacherStats _stats = new(0, 0, 0, 0, 0);
    private IReadOnlyList<TeacherFilterOption> _cadreOptions = [];
    private IReadOnlyList<TeacherFilterOption> _subjectOptions = [];
    private int _page = 1;
    private int _totalPages = 1;
    private int _pageSize = TeacherQuery.DefaultPageSize;
    private CancellationTokenSource? _searchCts;

    public TeachersViewModel(TeacherService teachers, AffiliationService affiliations,
        IMessageService? messages = null, Pencil2.App.Navigation.ISchoolYearProvider? schoolYears = null)
    {
        _teachers = teachers;
        _affiliations = affiliations;
        _messages = messages;
        _schoolYears = schoolYears;
        RefreshCommand = new RelayCommand(_ => _ = RefreshAsync(), _ => !IsBusy);
        DeleteSelectedCommand = new RelayCommand(_ => _ = DeleteSelectedAsync(), _ => !IsBusy && SelectedTeacher is not null);
        AddAffiliationCommand = new RelayCommand(_ => _ = AddSelectedAffiliationAsync(), _ => !IsBusy && SelectedTeacher is not null && !string.IsNullOrWhiteSpace(AffiliationCycleCode));
        RemoveAffiliationCommand = new RelayCommand(_ => _ = RemoveSelectedAffiliationAsync(), _ => !IsBusy && SelectedTeacher is not null && !string.IsNullOrWhiteSpace(AffiliationCycleCode));
        ToggleSurplusOnlyCommand = new RelayCommand(_ => ToggleSurplusOnly(), _ => !IsBusy);
        NextPageCommand = new RelayCommand(_ => SetPage(_page + 1), _ => !IsBusy && _page < _totalPages);
        PrevPageCommand = new RelayCommand(_ => SetPage(_page - 1), _ => !IsBusy && _page > 1);
        GoToPageCommand = new RelayCommand(
            p => { if (p is int target) { SetPage(target); } },
            p => !IsBusy && p is int target && target >= 1 && target <= _totalPages && target != _page);
        DeleteRowCommand = new RelayCommand(
            p => { if (p is TeacherGridRow row) { _ = DeleteRowAsync(row); } },
            _ => !IsBusy);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string SchoolYear { get; set; } = string.Empty;

    /// <summary>Filtered (unpaged) list; the grid binds <see cref="PagedRows"/>.</summary>
    public List<TeacherListItem> Items { get; private set; } = [];

    public List<TeacherGridRow> PagedRows { get; private set; } = [];

    public bool IsBusy
    {
        get => _isBusy;
        private set => SetProperty(ref _isBusy, value);
    }

    public string? StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    public bool ShowReviewQueueOnly
    {
        get => _showReviewQueueOnly;
        set
        {
            if (SetProperty(ref _showReviewQueueOnly, value))
            {
                _ = RefreshAsync();
            }
        }
    }

    public TeacherListItem? SelectedTeacher
    {
        get => _selectedTeacher;
        set => SetProperty(ref _selectedTeacher, value);
    }

    public TeacherGridRow? SelectedRow
    {
        get => _selectedRow;
        set
        {
            if (SetProperty(ref _selectedRow, value))
            {
                SelectedTeacher = value?.Teacher;
            }
        }
    }

    public string AffiliationCycleCode
    {
        get => _affiliationCycleCode;
        set => SetProperty(ref _affiliationCycleCode, value);
    }

    public string? AffiliationNote
    {
        get => _affiliationNote;
        set => SetProperty(ref _affiliationNote, value);
    }

    public ICommand RefreshCommand { get; }

    public ICommand DeleteSelectedCommand { get; }

    public ICommand AddAffiliationCommand { get; }

    public ICommand RemoveAffiliationCommand { get; }

    public ICommand ToggleSurplusOnlyCommand { get; }

    public ICommand NextPageCommand { get; }

    public ICommand PrevPageCommand { get; }

    public ICommand GoToPageCommand { get; }

    public ICommand DeleteRowCommand { get; }

    public async Task RefreshAsync(CancellationToken ct = default)
    {
        IsBusy = true;
        StatusMessage = null;
        try
        {
            string year = SchoolYear;
            bool reviewOnly = _showReviewQueueOnly;
            var items = await Task.Run(() => reviewOnly
                ? _teachers.ReviewQueue(year, ct)
                : _teachers.List(year, ct), ct).ConfigureAwait(true);
            _allItems = items.ToList();
            RebuildOptions();
            _stats = TeacherListPredicates.ComputeStats(_allItems);
            OnPropertyChanged(nameof(Stats));
            ApplyFilters();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // H17: RefreshCommand fire-and-forgets this method; without this catch a
            // failure escaped as an unobserved task (and the page stayed empty).
            StatusMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>H17: the page opened with an empty year and never loaded; seed it, then refresh.</summary>
    public async Task ActivateAsync(CancellationToken ct = default)
    {
        if (_schoolYears is not null && string.IsNullOrWhiteSpace(SchoolYear))
        {
            string? year = await _schoolYears.GetActiveAsync(ct).ConfigureAwait(true);
            if (!string.IsNullOrWhiteSpace(year))
            {
                SchoolYear = year;
            }
        }

        await RefreshAsync(ct).ConfigureAwait(true);
    }

    public TeacherStats Stats => _stats;

    public int FilteredCount => _filteredItems.Count;

    public int TotalCount => _allItems.Count;

    public string CounterText => _surplusOnly
        ? $"{FilteredCount} / {TotalCount} أستاذ (فائضون)"
        : $"{FilteredCount} / {TotalCount} أستاذ";

    public string RangeText
    {
        get
        {
            if (_filteredItems.Count == 0)
            {
                return string.Empty;
            }

            int from = ((_page - 1) * _pageSize) + 1;
            int to = Math.Min(_page * _pageSize, _filteredItems.Count);
            return $"{from}–{to} من {FilteredCount}";
        }
    }

    public string PageText => $"صفحة {_page} / {_totalPages}";

    public bool HasResults => _filteredItems.Count > 0;

    public bool HasNoResults => !HasResults;

    public bool ShowPager => HasResults && _totalPages > 1;

    public static string EmptyText => "لا توجد بيانات بخصوص معايير البحث المحددة";

    public int Page => _page;

    public int TotalPages => _totalPages;

    public int PageSize
    {
        get => _pageSize;
        set
        {
            if (SetProperty(ref _pageSize, Math.Max(1, value)))
            {
                ResetAndApply();
            }
        }
    }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value ?? string.Empty))
            {
                ClearSurplusOnly();
                DebouncedApply();
            }
        }
    }

    public string GenderFilter
    {
        get => _genderFilter;
        set => SetFilter(ref _genderFilter, value);
    }

    public string SubjectFilter
    {
        get => _subjectFilter;
        set => SetFilter(ref _subjectFilter, value);
    }

    public string CadreFilter
    {
        get => _cadreFilter;
        set => SetFilter(ref _cadreFilter, value);
    }

    public string SourceFilter
    {
        get => _sourceFilter;
        set => SetFilter(ref _sourceFilter, value);
    }

    public string FunctionFilter
    {
        get => _functionFilter;
        set => SetFilter(ref _functionFilter, value);
    }

    public bool SurplusOnly
    {
        get => _surplusOnly;
        set
        {
            if (SetProperty(ref _surplusOnly, value))
            {
                ResetAndApply();
            }
        }
    }

    public IReadOnlyList<TeacherFilterOption> GenderOptions { get; } =
    [
        new(string.Empty, "كل الأنواع"),
        new(TeacherQuery.GenderMale, TeacherQuery.GenderMale),
        new(TeacherQuery.GenderFemale, TeacherQuery.GenderFemale),
    ];

    public IReadOnlyList<TeacherFilterOption> SourceOptions { get; } =
    [
        new(string.Empty, "كل المصادر"),
        new(TeacherQuery.SourceMinistryFile, "ملف الوزارة"),
        new(TeacherQuery.SourceFet, "FET"),
        new(TeacherQuery.SourceManual, "يدوي"),
    ];

    public IReadOnlyList<TeacherFilterOption> FunctionOptions { get; } =
    [
        new(string.Empty, "كل الوظائف"),
        new(TeacherQuery.FunctionTeaching, TeacherQuery.FunctionTeaching),
        new(TeacherQuery.FunctionNonTeaching, TeacherQuery.FunctionNonTeaching),
    ];

    public IReadOnlyList<TeacherFilterOption> CadreOptions
    {
        get => _cadreOptions;
        private set => SetProperty(ref _cadreOptions, value);
    }

    public IReadOnlyList<TeacherFilterOption> SubjectOptions
    {
        get => _subjectOptions;
        private set => SetProperty(ref _subjectOptions, value);
    }

    /// <summary>
    /// Applies the current filters + paging over the loaded set (legacy
    /// `applyFilters` + `renderTeachers`). Public as a test seam.
    /// </summary>
    public void ApplyFilters()
    {
        var query = new TeacherQuery(
            Text: _searchText,
            Gender: _genderFilter,
            Subject: _subjectFilter,
            Cadre: _cadreFilter,
            Source: _sourceFilter,
            Function: _functionFilter,
            SurplusOnly: _surplusOnly);
        _filteredItems = TeacherListPredicates.Apply(_allItems, query);
        _totalPages = TeacherListPaging.TotalPages(_filteredItems.Count, _pageSize);
        _page = TeacherListPaging.ClampPage(_page, _totalPages);
        Items = _filteredItems.ToList();

        int start = (_page - 1) * _pageSize;
        PagedRows = _filteredItems.Skip(start).Take(_pageSize)
            .Select((t, i) => new TeacherGridRow(start + i + 1, t))
            .ToList();

        OnPropertyChanged(nameof(Items));
        OnPropertyChanged(nameof(PagedRows));
        OnPropertyChanged(nameof(Page));
        OnPropertyChanged(nameof(TotalPages));
        OnPropertyChanged(nameof(FilteredCount));
        OnPropertyChanged(nameof(TotalCount));
        OnPropertyChanged(nameof(CounterText));
        OnPropertyChanged(nameof(RangeText));
        OnPropertyChanged(nameof(PageText));
        OnPropertyChanged(nameof(HasResults));
        OnPropertyChanged(nameof(HasNoResults));
        OnPropertyChanged(nameof(ShowPager));
    }

    public void SetPage(int page)
    {
        int clamped = TeacherListPaging.ClampPage(page, _totalPages);
        if (clamped == _page && PagedRows.Count > 0)
        {
            return;
        }

        _page = clamped;
        ApplyFilters();
    }

    public void ToggleSurplusOnly() => SurplusOnly = !SurplusOnly;

    private void SetFilter(ref string field, string? value, [CallerMemberName] string? name = null)
    {
        if (SetProperty(ref field, value ?? string.Empty, name))
        {
            ClearSurplusOnly();
            ResetAndApply();
        }
    }

    private void ResetAndApply()
    {
        _page = 1;
        ApplyFilters();
    }

    private void ClearSurplusOnly()
    {
        if (_surplusOnly)
        {
            _surplusOnly = false;
            OnPropertyChanged(nameof(SurplusOnly));
        }
    }

    private void DebouncedApply()
    {
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        var cts = new CancellationTokenSource();
        _searchCts = cts;
        _ = DebouncedApplyAsync(cts.Token);
    }

    private async Task DebouncedApplyAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(SearchDebounceMs, ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        ResetAndApply();
    }

    private void RebuildOptions()
    {
        CadreOptions = PrependAll("كل الأطر", TeacherListPredicates.DistinctCadres(_allItems));
        SubjectOptions = PrependAll("كل التخصصات", TeacherListPredicates.DistinctSubjects(_allItems));

        if (CadreOptions.All(o => o.Value != _cadreFilter))
        {
            _cadreFilter = string.Empty;
            OnPropertyChanged(nameof(CadreFilter));
        }

        if (SubjectOptions.All(o => o.Value != _subjectFilter))
        {
            _subjectFilter = string.Empty;
            OnPropertyChanged(nameof(SubjectFilter));
        }
    }

    private static List<TeacherFilterOption> PrependAll(
        string allLabel, IReadOnlyList<string> values)
    {
        var options = new List<TeacherFilterOption>(values.Count + 1)
        {
            new(string.Empty, allLabel)
        };
        options.AddRange(values.Select(v => new TeacherFilterOption(v, v)));
        return options;
    }

    public async Task<bool> AddAsync(TeacherUpsert upsert, CancellationToken ct = default) =>
        await MutateAsync(token => _teachers.Add(upsert with { SchoolYear = SchoolYear }, token), ct)
            .ConfigureAwait(false);

    public async Task<bool> UpdateAsync(int id, TeacherUpsert upsert, CancellationToken ct = default) =>
        await MutateAsync(token => _teachers.Update(id, upsert with { SchoolYear = SchoolYear }, token), ct)
            .ConfigureAwait(false);

    public async Task<bool> DeleteAsync(int id, CancellationToken ct = default) =>
        await MutateAsync(token => _teachers.Delete(id, token), ct).ConfigureAwait(false);

    /// <summary>
    /// Deletes the grid selection after a danger Confirm (Electron shows a
    /// confirm before delete). Without a message service the confirm is skipped.
    /// </summary>
    public async Task<bool> DeleteSelectedAsync(CancellationToken ct = default)
    {
        if (SelectedTeacher is null)
        {
            return false;
        }

        if (!await ConfirmDeleteAsync(SelectedTeacher, ct).ConfigureAwait(false))
        {
            return false;
        }

        return await DeleteAsync(SelectedTeacher.Id, ct).ConfigureAwait(false);
    }

    public async Task<bool> DeleteRowAsync(TeacherGridRow row, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (!await ConfirmDeleteAsync(row.Teacher, ct).ConfigureAwait(false))
        {
            return false;
        }

        return await DeleteAsync(row.Teacher.Id, ct).ConfigureAwait(false);
    }

    private async Task<bool> ConfirmDeleteAsync(TeacherListItem teacher, CancellationToken ct)
    {
        if (_messages is null)
        {
            return true;
        }

        ConfirmResult answer = await _messages.ConfirmAsync(new ConfirmRequest(
            "حذف الأستاذ",
            $"هل تريد حذف «{teacher.FullName}»؟",
            ConfirmType.Danger), ct).ConfigureAwait(false);
        return answer.Confirmed;
    }

    public async Task<bool> AddSelectedAffiliationAsync(CancellationToken ct = default)
    {
        if (SelectedTeacher is null)
        {
            return false;
        }

        return await AddAffiliationAsync(SelectedTeacher.Id, AffiliationCycleCode.Trim(), AffiliationNote, ct)
            .ConfigureAwait(false);
    }

    public async Task<bool> RemoveSelectedAffiliationAsync(CancellationToken ct = default)
    {
        if (SelectedTeacher is null)
        {
            return false;
        }

        return await RemoveAffiliationAsync(SelectedTeacher.Id, AffiliationCycleCode.Trim(), ct)
            .ConfigureAwait(false);
    }

    public async Task<bool> AddAffiliationAsync(int teacherId, string cycleCode, string? note,
        CancellationToken ct = default)
    {
        IsBusy = true;
        try
        {
            string year = SchoolYear;
            var failure = await Task.Run(
                () => _affiliations.AddManual(teacherId, year, cycleCode, note, ct), ct).ConfigureAwait(false);
            StatusMessage = failure?.Message ?? "تمت إضافة الانتماء";
            return failure is null;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<bool> RemoveAffiliationAsync(int teacherId, string cycleCode,
        CancellationToken ct = default)
    {
        IsBusy = true;
        try
        {
            string year = SchoolYear;
            var failure = await Task.Run(
                () => _affiliations.RemoveManual(teacherId, year, cycleCode, ct), ct).ConfigureAwait(false);
            StatusMessage = failure?.Message ?? "تم حذف الانتماء";
            return failure is null;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task<bool> MutateAsync(Func<CancellationToken, TeacherFailure?> action,
        CancellationToken ct)
    {
        IsBusy = true;
        try
        {
            var failure = await Task.Run(() => action(ct), ct).ConfigureAwait(false);
            StatusMessage = failure?.Message ?? "تم الحفظ";
            if (failure is null)
            {
                await RefreshAsync(ct).ConfigureAwait(false);
            }

            return failure is null;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(name);
        return true;
    }

    private void OnPropertyChanged(string? name) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
