// M6 teachers view model: list/add/edit/delete + affiliations + review queue.
// Staff-list slice (§5.2): client-side search (debounced 150 ms), filters,
// stat cards, pager (20/page) — ported from teachers-list.js. Filtering runs
// over the scoped set loaded by RefreshAsync; there is no server sort/paging.

using System.ComponentModel;
using System.Collections.Immutable;
using Pencil2.App.Common.Documents;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Errors;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.Application.Auth;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Teachers;

namespace Pencil2.App.Teachers;

/// <summary>One grid row: global (cross-page) row number plus the teacher.</summary>
public sealed record TeacherGridRow(int RowNumber, TeacherListItem Teacher);

/// <summary>One filter dropdown entry: stored value plus Arabic label.</summary>
public sealed record TeacherFilterOption(string Value, string Label);

public sealed partial class TeachersViewModel : PageViewModel, Pencil2.App.Navigation.IPageActivation, IDisposable
{
    internal const int SearchDebounceMs = 150;
    private const string LoadErrorMessage = "تعذر تحميل قائمة الأساتذة. حاول مرة أخرى.";

    private readonly TeacherService _teachers;
    private readonly AffiliationService _affiliations;
    private readonly IMessageService? _messages;
    private readonly ISchoolYearProvider? _schoolYears;
    private readonly INavigationService? _navigation;
    private readonly ITeacherListPrintService? _printer;
    private readonly IDocumentOutputService? _documents;
    private readonly ISchoolIdentityStore? _identityStore;
    private readonly IActorProvider? _documentActor;
    private readonly IAsyncRelayCommand _pdfPreviewCommand;
    private string _loadedCycle = string.Empty;
    private bool _loadedReviewOnly;
    private bool _showSeal;
    private readonly TimeProvider _clock;
    private readonly TeacherDetailViewModel? _detail;
    private readonly TeacherEditorViewModel? _editor;
    private IReadOnlyList<TeacherListItem> _resolveTeacherOptions = [];
    private bool _isEditorOpen;
    private string _schoolYear = string.Empty;
    private readonly AssignmentReviewService? _assignmentReview;
    private readonly Debouncer _detailDebouncer;
    private readonly Debouncer _searchDebouncer;

    /// <summary>Task 22: the pending debounce run, so tests await it instead of sleeping.</summary>
    internal Task SearchDebouncePending => _searchDebouncer.Pending;
    private readonly IAsyncRelayCommand _refreshCommand;
    private readonly IAsyncRelayCommand _deleteSelectedCommand;
    private readonly IAsyncRelayCommand _addAffiliationCommand;
    private readonly IAsyncRelayCommand _removeAffiliationCommand;
    private readonly IRelayCommand _toggleSurplusOnlyCommand;
    private readonly IRelayCommand _nextPageCommand;
    private readonly IRelayCommand _prevPageCommand;
    private readonly IRelayCommand<object?> _goToPageCommand;
    private readonly IAsyncRelayCommand<object?> _deleteRowCommand;
    private readonly IAsyncRelayCommand _openImportCommand;
    private readonly IAsyncRelayCommand _printCommand;
    private readonly IAsyncRelayCommand<UnresolvedGradeGroup> _resolveGradeCommand;
    private IReadOnlyList<UnresolvedGradeGroup> _unresolvedGroups = [];
    private TeacherListItem? _selectedResolveTeacher;
    private string? _statusMessage;
    private string? _errorMessage;
    private bool _showReviewQueueOnly;
    private TeacherListItem? _selectedTeacher;
    private TeacherGridRow? _selectedRow;
    private string _affiliationCycleCode = string.Empty;
    private string? _affiliationNote;
    private string? _loadedSchoolYear;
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

    public TeachersViewModel(
        TeacherService teachers, AffiliationService affiliations,
        ICommandErrorSink errors,
        IMessageService? messages = null, ISchoolYearProvider? schoolYears = null,
        TimeProvider? timeProvider = null,
        INavigationService? navigation = null,
        ITeacherListPrintService? printer = null,
        TeacherDetailViewModel? detail = null,
        AssignmentReviewService? assignmentReview = null,
        TeacherEditorViewModel? editor = null,
        Pencil2.Application.Auth.IActorProvider? actorProvider = null,
        CorrectionExecution? corrections = null,
        IDocumentOutputService? documentOutput = null,
        ISchoolIdentityStore? identityStore = null)
        : base(errors)
    {
        _teachers = teachers;
        _affiliations = affiliations;
        _messages = messages;
        _schoolYears = schoolYears;
        _navigation = navigation;
        _printer = printer;
        _documents = documentOutput;
        _identityStore = identityStore;
        _documentActor = actorProvider;
        _detail = detail;
        _editor = editor;
        InitializeCorrection(actorProvider, schoolYears, corrections, timeProvider);
        if (_detail is not null)
        {
            _detail.Deleted += OnDetailDeleted;
            _detail.EditRequested += OnEditRequested;
            _detail.PropertyChanged += OnDetailPropertyChanged;
        }
        if (_editor is not null) { _editor.Saved += OnEditorSaved; }
        if (_schoolYears is not null) { _schoolYears.ActiveYearChanged += OnSchoolYearChanged; }
        _assignmentReview = assignmentReview;
        _clock = timeProvider ?? TimeProvider.System;
        _detailDebouncer = new Debouncer(TimeSpan.FromMilliseconds(50), errors.Report, timeProvider);
        _searchDebouncer = new Debouncer(TimeSpan.FromMilliseconds(SearchDebounceMs), errors.Report, timeProvider);
        _refreshCommand = GuardedCommand(ct => RefreshAsync(ct), () => !IsBusy);
        RefreshCommand = _refreshCommand;
        _deleteSelectedCommand = GuardedCommand(
            ct => DeleteSelectedAsync(ct), () => !IsBusy && SelectedTeacher is not null);
        DeleteSelectedCommand = _deleteSelectedCommand;
        _addAffiliationCommand = GuardedCommand(
            ct => AddSelectedAffiliationAsync(ct), HasSelectionAndCycle);
        AddAffiliationCommand = _addAffiliationCommand;
        _removeAffiliationCommand = GuardedCommand(
            ct => RemoveSelectedAffiliationAsync(ct), HasSelectionAndCycle);
        RemoveAffiliationCommand = _removeAffiliationCommand;
        _toggleSurplusOnlyCommand = GuardedSyncCommand(ToggleSurplusOnly, () => !IsBusy);
        ToggleSurplusOnlyCommand = _toggleSurplusOnlyCommand;
        _nextPageCommand = GuardedSyncCommand(() => SetPage(_page + 1), () => !IsBusy && _page < _totalPages);
        NextPageCommand = _nextPageCommand;
        _prevPageCommand = GuardedSyncCommand(() => SetPage(_page - 1), () => !IsBusy && _page > 1);
        PrevPageCommand = _prevPageCommand;
        _goToPageCommand = GuardedSyncCommand<object?>(
            p => { if (p is int target) { SetPage(target); } },
            p => !IsBusy && p is int target && target >= 1 && target <= _totalPages && target != _page);
        GoToPageCommand = _goToPageCommand;
        _deleteRowCommand = GuardedCommand<object?>(
            (p, ct) => p is TeacherGridRow row ? DeleteRowAsync(row, ct) : Task.CompletedTask,
            _ => !IsBusy);
        DeleteRowCommand = _deleteRowCommand;
        _openImportCommand = GuardedCommand(ct => OpenImportCenterAsync(ct));
        OpenImportCommand = _openImportCommand;
        _printCommand = GuardedCommand(
            ct => PrintAsync(ct), () => !IsBusy && _filteredItems.Count > 0);
        PrintCommand = _printCommand;
        _pdfPreviewCommand = GuardedCommand(PreviewPdfAsync, () => _documents is not null && !IsBusy && _filteredItems.Count > 0);
        PdfPreviewCommand = _pdfPreviewCommand;
        _resolveGradeCommand = GuardedCommand<UnresolvedGradeGroup>(
            (row, ct) => ResolveGradeAsync(row, ct),
            row => !IsBusy && CanReviewGrades && row is not null && SelectedResolveTeacher is not null);
        ResolveGradeCommand = _resolveGradeCommand;
        ClearFiltersCommand = GuardedSyncCommand(ClearFilters);
        AddTeacherCommand = GuardedSyncCommand(() => { _editor?.BeginNew(SchoolYear); IsEditorOpen = _editor is not null; });
        OpenRowCommand = GuardedSyncCommand<object?>(p => { if (p is TeacherGridRow row) { TriggerDetailLoad(row.Teacher.Id); } });
        EditTeacherCommand = GuardedCommand<int>((id, ct) => OpenEditorAsync(id, ct));
    }

    public IRelayCommand OpenImportCommand { get; }

    public IRelayCommand PrintCommand { get; }
    public IRelayCommand PdfPreviewCommand { get; }

    public IRelayCommand ResolveGradeCommand { get; }

    /// <summary>Managers can resolve unresolved grade-teacher identities.</summary>
    public bool CanReviewGrades => _assignmentReview?.CanReview == true;

    public IReadOnlyList<TeacherListItem> ResolveTeacherOptions => _resolveTeacherOptions;

    public TeacherListItem? SelectedResolveTeacher
    {
        get => _selectedResolveTeacher;
        set => SetProperty(ref _selectedResolveTeacher, value);
    }

    public IReadOnlyList<UnresolvedGradeGroup> UnresolvedGroups
    {
        get => _unresolvedGroups;
        private set
        {
            if (SetProperty(ref _unresolvedGroups, value))
            {
                OnPropertyChanged(nameof(HasUnresolvedGroups));
            }
        }
    }

    public bool HasUnresolvedGroups => UnresolvedGroups.Count > 0;

    /// <summary>Detail drawer view-model (null when the host did not supply one).</summary>
    public TeacherDetailViewModel? Detail => _detail;

    internal Task DetailDebouncePending => _detailDebouncer.Pending;

    public string SchoolYear { get => _schoolYear; set => SetProperty(ref _schoolYear, value); }
    public TeacherEditorViewModel? Editor => _editor;
    public bool IsEditorOpen { get => _isEditorOpen; set => SetProperty(ref _isEditorOpen, value); }
    public ICommand AddTeacherCommand { get; }
    public ICommand OpenRowCommand { get; }
    public ICommand EditTeacherCommand { get; }

    private async Task OpenEditorAsync(int id, CancellationToken ct)
    {
        if (_editor is not null && await _editor.BeginEditAsync(id, ct).ConfigureAwait(true))
        {
            _detail?.Close();
            IsEditorOpen = true;
        }
    }
    private void OnEditRequested(object? sender, int id) => EditTeacherCommand.Execute(id);
    private void OnDetailPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TeacherDetailViewModel.IsOpen) && _detail?.IsOpen == false)
        {
            _detailDebouncer.Cancel();
            SelectedRow = null;
        }
    }
    private void OnDetailDeleted(object? sender, int id) { SelectedRow = null; _refreshCommand.Execute(null); }
    private void OnEditorSaved(object? sender, TeacherSavedEventArgs e) { IsEditorOpen = false; SelectedRow = null; _refreshCommand.Execute(null); }
    private void OnSchoolYearChanged(string year)
    {
        SchoolYear = year;
        SelectedRow = null;
        _detail?.Close();
        _editor?.Cancel();
        IsEditorOpen = false;
        _refreshCommand.Execute(null);
    }

    private bool HasSelectionAndCycle() =>
        !IsBusy && SelectedTeacher is not null && !string.IsNullOrWhiteSpace(AffiliationCycleCode);

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName == nameof(IsBusy))
        {
            _pdfPreviewCommand?.NotifyCanExecuteChanged();
        }
        if (e.PropertyName is nameof(SelectedTeacher) or nameof(SchoolYear) or nameof(IsBusy))
        {
            RaiseCorrectionState();
        }

        if (e.PropertyName is null
            or nameof(IsBusy)
            or nameof(SelectedTeacher)
            or nameof(SelectedRow)
            or nameof(AffiliationCycleCode)
            or nameof(Page)
            or nameof(TotalPages)
            or nameof(SelectedResolveTeacher)
            or nameof(CanReviewGrades))
        {
            _refreshCommand.NotifyCanExecuteChanged();
            _deleteSelectedCommand.NotifyCanExecuteChanged();
            _addAffiliationCommand.NotifyCanExecuteChanged();
            _removeAffiliationCommand.NotifyCanExecuteChanged();
            _toggleSurplusOnlyCommand.NotifyCanExecuteChanged();
            _nextPageCommand.NotifyCanExecuteChanged();
            _prevPageCommand.NotifyCanExecuteChanged();
            _goToPageCommand.NotifyCanExecuteChanged();
            _deleteRowCommand.NotifyCanExecuteChanged();
            _printCommand.NotifyCanExecuteChanged();
            _resolveGradeCommand.NotifyCanExecuteChanged();
        }
    }

    /// <summary>Cancels a pending debounced search. The shell disposes pages on navigation.</summary>
    public override void Dispose()
    {
        if (_detail is not null)
        {
            _detail.Deleted -= OnDetailDeleted;
            _detail.EditRequested -= OnEditRequested;
            _detail.PropertyChanged -= OnDetailPropertyChanged;
        }
        if (_editor is not null) { _editor.Saved -= OnEditorSaved; }
        if (_schoolYears is not null) { _schoolYears.ActiveYearChanged -= OnSchoolYearChanged; }
        _searchDebouncer.Dispose();
        _detailDebouncer.Dispose();
        DisposeCorrection();
        base.Dispose();
    }

    partial void InitializeCorrection(
        Pencil2.Application.Auth.IActorProvider? actorProvider,
        ISchoolYearProvider? schoolYears,
        CorrectionExecution? corrections,
        TimeProvider? timeProvider);

    partial void DisposeCorrection();

    /// <summary>Filtered (unpaged) list; the grid binds <see cref="PagedRows"/>.</summary>
    public List<TeacherListItem> Items { get; private set; } = [];

    public List<TeacherGridRow> PagedRows { get; private set; } = [];

    public string? StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    /// <summary>Friendly page-level load error shown by the shared StateView.</summary>
    public string? ErrorMessage
    {
        get => _errorMessage;
        private set => SetProperty(ref _errorMessage, value);
    }

    public bool ShowReviewQueueOnly
    {
        get => _showReviewQueueOnly;
        set
        {
            if (SetProperty(ref _showReviewQueueOnly, value))
            {
                _refreshCommand.Execute(null);
            }
        }
    }

    public TeacherListItem? SelectedTeacher
    {
        get => _selectedTeacher;
        set
        {
            if (SetProperty(ref _selectedTeacher, value) && value is not null)
            {
                TriggerDetailLoad(value.Id);
            }
        }
    }

    private void TriggerDetailLoad(int teacherId)
    {
        if (_detail is null)
        {
            return;
        }

        _detailDebouncer.Debounce(async ct =>
        {
            await _detail.LoadAsync(teacherId, ct).ConfigureAwait(true);
        });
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
        set
        {
            string previous = _affiliationCycleCode;
            if (SetProperty(ref _affiliationCycleCode, value))
            {
                OnAffiliationCycleCodeChanged(previous, value);
            }
        }
    }

    partial void OnAffiliationCycleCodeChanged(string? previous, string? current);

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

    public ICommand ClearFiltersCommand { get; }

    public async Task RefreshAsync(CancellationToken ct = default)
    {
        using IDisposable busy = BeginBusy();
        StatusMessage = null;
        ErrorMessage = null;
        try
        {
            string year = SchoolYear;
            string cycle = _documentActor?.Current.CycleCode ?? string.Empty;
            bool reviewOnly = _showReviewQueueOnly;
            var items = await Task.Run(() => _teachers.List(year, ct), ct).ConfigureAwait(true);
            _loadedSchoolYear = year;
            _loadedCycle = cycle;
            _loadedReviewOnly = reviewOnly;
            _resolveTeacherOptions = items;
            SelectedResolveTeacher = null;
            _allItems = (reviewOnly ? items.Where(t => t.NeedsReview) : items).ToList();
            RebuildOptions();
            _stats = TeacherListPredicates.ComputeStats(_allItems);
            OnPropertyChanged(nameof(Stats));
            OnPropertyChanged(nameof(ResolveTeacherOptions));
            ApplyFilters();
            await LoadUnresolvedAsync(ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Keep the page usable and show friendly copy instead of the raw store error.
            var error = DescribeError(ex);
            _allItems = [];
            _stats = new TeacherStats(0, 0, 0, 0, 0);
            OnPropertyChanged(nameof(Stats));
            ApplyFilters();
            ErrorMessage = error.Kind == ErrorKind.Expected ? error.Message : LoadErrorMessage + error.ReferenceSuffix;
        }
    }

    /// <summary>H17: the page opened with an empty year and never loaded; seed it, then refresh.</summary>
    public async Task ActivateAsync(CancellationToken ct = default)
    {
        if (_schoolYears is not null)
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
        _printCommand.NotifyCanExecuteChanged();
        _pdfPreviewCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Opens the Import Center (legacy agent-xml import shortcut).</summary>
    public async Task OpenImportCenterAsync(CancellationToken ct = default)
    {
        if (_navigation is null)
        {
            return;
        }

        await _navigation.NavigateAsync("settings-imports", ct).ConfigureAwait(true);
    }

    public bool ShowSeal
    {
        get => _showSeal;
        set => SetProperty(ref _showSeal, value);
    }

    /// <summary>Prints every filtered teacher grouped by specialty (legacy full-list print).</summary>
    public async Task PrintAsync(CancellationToken ct = default)
    {
        if (_printer is null || _filteredItems.Count == 0)
        {
            return;
        }

        string documentYear = _loadedSchoolYear ?? SchoolYear;
        DocumentBrandingSnapshot? branding = _identityStore is null
            ? null
            : DocumentBrandingSnapshot.FromIdentity(
                await _identityStore.GetAsync(ct).ConfigureAwait(true),
                documentSchoolYear: documentYear,
                showSeal: ShowSeal);

        List<TeacherPrintRow> rows = _filteredItems
            .Select(teacher => new TeacherPrintRow(
                teacher.FullName,
                teacher.Ppr,
                teacher.Subject,
                teacher.Cadre,
                teacher.Grade,
                teacher.Phone,
                teacher.SurplusFlag))
            .ToList();
        bool filtered = HasAnyFilter();
        string label = filtered ? "نتائج التصفية الحالية" : "كل الأساتذة";
        await _printer.PrintAsync(
            new TeacherPrintRequest(rows, documentYear, label, _clock.GetLocalNow().DateTime)
            {
                Branding = branding,
                ShowSeal = ShowSeal,
            },
            ct).ConfigureAwait(true);
    }

    private bool HasAnyFilter() =>
        _searchText.Trim().Length > 0
        || _genderFilter.Length > 0
        || _subjectFilter.Length > 0
        || _cadreFilter.Length > 0
        || _sourceFilter.Length > 0
        || _functionFilter.Length > 0
        || _surplusOnly;

    public async Task PreviewPdfAsync(CancellationToken ct = default)
    {
        if (_documents is null)
        {
            return;
        }
        _searchDebouncer.Cancel();
        ApplyFilters();
        if (_filteredItems.Count == 0)
        {
            return;
        }
        DocumentOutputService.CheckInputSize(new(_filteredItems.Count, 0));
        using var admission = CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken);
        string documentYear = _loadedSchoolYear ?? SchoolYear;
        DocumentBrandingSnapshot? branding = _identityStore is null
            ? null
            : DocumentBrandingSnapshot.FromIdentity(
                await _identityStore.GetAsync(admission.Token).ConfigureAwait(true),
                documentSchoolYear: documentYear,
                showSeal: ShowSeal);
        var rows = _filteredItems.Select(row => new TeacherPdfRow(row.FullName, row.Ppr ?? "—",
            row.SubjectLabel ?? "غير محدد", row.Cadre ?? "—", row.Grade ?? "—", row.Phone ?? "—", row.IsSurplus)).ToImmutableArray();
        var metadata = new PdfDocumentMetadata
        {
            Kind = "teachers",
            Title = "قائمة الأساتذة",
            SchoolYear = documentYear,
            Context = $"البحث: {_searchText} — المادة: {_subjectFilter} — الجنس: {_genderFilter} — الإطار: {_cadreFilter} — المصدر: {_sourceFilter} — الوظيفة: {_functionFilter} — الفائض فقط: {(_surplusOnly ? "نعم" : "لا")} — للمراجعة فقط: {(_loadedReviewOnly ? "نعم" : "لا")} — النطاق: {string.Join(" + ", _filteredItems.Select(row => row.Scope).Distinct())}",
            Cycle = _loadedCycle,
            CapturedAt = _clock.GetLocalNow(),
            RowCount = rows.Length,
            SuggestedFileName = "teachers.pdf",
            Branding = branding,
            ShowSeal = ShowSeal,
        };
        var document = new TeacherListPdfDocument(metadata, rows);
        PreviewAdmission result = await _documents.TryOpenPreviewAsync(new(metadata, document, document.InputSize), admission.Token).ConfigureAwait(true);
        if (result == PreviewAdmission.Closing)
        {
            StatusMessage = "انتظر اكتمال إغلاق المعاينة السابقة قبل فتح وثيقة أخرى.";
        }
    }

    /// <summary>Resets the search, dropdown filters and surplus toggle without reloading.</summary>
    public void ClearFilters()
    {
        _searchDebouncer.Cancel();
        bool surplusWasOn = _surplusOnly;
        _searchText = string.Empty;
        _genderFilter = string.Empty;
        _subjectFilter = string.Empty;
        _cadreFilter = string.Empty;
        _sourceFilter = string.Empty;
        _functionFilter = string.Empty;
        _surplusOnly = false;
        OnPropertyChanged(nameof(SearchText));
        OnPropertyChanged(nameof(GenderFilter));
        OnPropertyChanged(nameof(SubjectFilter));
        OnPropertyChanged(nameof(CadreFilter));
        OnPropertyChanged(nameof(SourceFilter));
        OnPropertyChanged(nameof(FunctionFilter));
        if (surplusWasOn)
        {
            OnPropertyChanged(nameof(SurplusOnly));
        }

        ResetAndApply();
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
        _searchDebouncer.Debounce(_ =>
        {
            ResetAndApply();
            return Task.CompletedTask;
        });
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

    private async Task LoadUnresolvedAsync(CancellationToken ct)
    {
        if (_assignmentReview is null || !_assignmentReview.CanReview)
        {
            UnresolvedGroups = [];
            return;
        }

        try
        {
            UnresolvedGroups = await _assignmentReview.GetUnresolvedGradesAsync(ct)
                .ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            ReportError(ex);
            UnresolvedGroups = [];
        }
    }

    private async Task ResolveGradeAsync(UnresolvedGradeGroup? row, CancellationToken ct)
    {
        if (_assignmentReview is null || row is null || SelectedResolveTeacher is null)
        {
            return;
        }

        using IDisposable busy = BeginBusy();
        ResolveGradeResult result = await _assignmentReview.ResolveGradesAsync(
            new ResolveGradeRequest(
                SelectedResolveTeacher.Id,
                row.TeacherName,
                row.Subject,
                row.Section),
            ct).ConfigureAwait(true);
        if (result.Error is not null)
        {
            StatusMessage = result.Error;
            _messages?.Toast(result.Error, MessageSeverity.Error);
            return;
        }

        StatusMessage = $"تم حسم {result.Updated} سجل نقط وتوليد {result.SuggestionsCreated} اقتراح تعيين";
        _messages?.Toast(StatusMessage, MessageSeverity.Success);
        await LoadUnresolvedAsync(ct).ConfigureAwait(true);
    }

    public async Task<bool> AddAsync(TeacherUpsert upsert, CancellationToken ct = default) =>
        await MutateAsync(token => _teachers.AddAsync(upsert with { SchoolYear = SchoolYear }, token), ct)
            .ConfigureAwait(true);

    public async Task<bool> UpdateAsync(int id, TeacherUpsert upsert, CancellationToken ct = default) =>
        await MutateAsync(token => _teachers.UpdateAsync(id, upsert with { SchoolYear = SchoolYear }, token), ct)
            .ConfigureAwait(true);

    public async Task<bool> DeleteAsync(int id, CancellationToken ct = default) =>
        await MutateAsync(token => _teachers.DeleteAsync(id, token), ct).ConfigureAwait(true);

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

        if (!await ConfirmDeleteAsync(SelectedTeacher, ct).ConfigureAwait(true))
        {
            return false;
        }

        return await DeleteAsync(SelectedTeacher.Id, ct).ConfigureAwait(true);
    }

    public async Task<bool> DeleteRowAsync(TeacherGridRow row, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (!await ConfirmDeleteAsync(row.Teacher, ct).ConfigureAwait(true))
        {
            return false;
        }

        return await DeleteAsync(row.Teacher.Id, ct).ConfigureAwait(true);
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
            ConfirmType.Danger), ct).ConfigureAwait(true);
        return answer.Confirmed;
    }

    public async Task<bool> AddSelectedAffiliationAsync(CancellationToken ct = default)
    {
        if (SelectedTeacher is null)
        {
            return false;
        }

        return await AddAffiliationAsync(SelectedTeacher.Id, AffiliationCycleCode.Trim(), AffiliationNote, ct)
            .ConfigureAwait(true);
    }

    public async Task<bool> RemoveSelectedAffiliationAsync(CancellationToken ct = default)
    {
        if (SelectedTeacher is null)
        {
            return false;
        }

        return await RemoveAffiliationAsync(SelectedTeacher.Id, AffiliationCycleCode.Trim(), ct)
            .ConfigureAwait(true);
    }

    public async Task<bool> AddAffiliationAsync(int teacherId, string cycleCode, string? note,
        CancellationToken ct = default)
    {
        using IDisposable busy = BeginBusy();
        string year = SchoolYear;
        var failure = await _affiliations.AddManualAsync(teacherId, year, cycleCode, note, ct)
            .ConfigureAwait(true);
        StatusMessage = failure?.Message ?? "تمت إضافة الانتماء";
        return failure is null;
    }

    public async Task<bool> RemoveAffiliationAsync(int teacherId, string cycleCode,
        CancellationToken ct = default)
    {
        using IDisposable busy = BeginBusy();
        string year = SchoolYear;
        var failure = await _affiliations.RemoveManualAsync(teacherId, year, cycleCode, ct)
            .ConfigureAwait(true);
        StatusMessage = failure?.Message ?? "تم حذف الانتماء";
        return failure is null;
    }

    private async Task<bool> MutateAsync(Func<CancellationToken, Task<TeacherFailure?>> action,
        CancellationToken ct)
    {
        using IDisposable busy = BeginBusy();
        var failure = await action(ct).ConfigureAwait(true);
        StatusMessage = failure?.Message ?? "تم الحفظ";
        if (failure is null)
        {
            await RefreshAsync(ct).ConfigureAwait(true);
        }

        return failure is null;
    }
}
