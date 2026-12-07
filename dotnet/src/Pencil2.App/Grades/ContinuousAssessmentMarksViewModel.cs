using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Common.Session;
using Pencil2.App.Navigation;
using Pencil2.Application.Grades;
using Pencil2.Application.ImportCenter;

namespace Pencil2.App.Grades;

public sealed class ContinuousAssessmentMarksViewModel : PageViewModel, IPageActivation
{
    private const int PageSize = 20;
    private readonly IContinuousAssessmentMarksQuery _query;
    private readonly ISchoolYearProvider _schoolYears;
    private readonly List<ContinuousAssessmentMarksRowViewModel> _rows = [];
    private CancellationTokenSource? _loadCts;
    private int _generation;
    private bool _synchronizing;
    private bool _refreshCatalog = true;
    private bool _hasLoaded;
    private string _section = string.Empty;
    private string _semester = string.Empty;
    private string _subject = string.Empty;
    private string _search = string.Empty;
    private string? _sortKey;
    private bool _sortDescending;
    private int _page = 1;

    public ContinuousAssessmentMarksViewModel(
        IContinuousAssessmentMarksQuery query,
        ISchoolYearProvider schoolYears,
        ICommandErrorSink errors)
        : base(errors)
    {
        _query = query ?? throw new ArgumentNullException(nameof(query));
        _schoolYears = schoolYears ?? throw new ArgumentNullException(nameof(schoolYears));
        RefreshCommand = GuardedCommand(ct =>
        {
            Schedule(refreshSubjects: true, ct);
            return PendingLoad;
        });
        ClearSearchCommand = GuardedSyncCommand(() => SearchText = string.Empty);
        PreviousPageCommand = GuardedSyncCommand(() => ChangePage(Page - 1));
        NextPageCommand = GuardedSyncCommand(() => ChangePage(Page + 1));
        GoToPageCommand = GuardedSyncCommand<int>(ChangePage);
        SemesterOptions =
        [
            new ContinuousAssessmentFilterOption("1", "الدورة الأولى"),
            new ContinuousAssessmentFilterOption("2", "الدورة الثانية"),
        ];
    }

    public Task PendingLoad { get; private set; } = Task.CompletedTask;

    public string SchoolYear { get; private set; } = string.Empty;

    public IReadOnlyList<ContinuousAssessmentFilterOption> SemesterOptions { get; }

    public IReadOnlyList<ContinuousAssessmentFilterOption> SectionOptions { get; private set; } = [];

    public IReadOnlyList<ContinuousAssessmentFilterOption> SubjectOptions { get; private set; } = [];

    public IReadOnlyList<ContinuousAssessmentColumn> Columns { get; private set; } = [];

    public IReadOnlyList<ContinuousAssessmentMarksRowViewModel> VisibleRows { get; private set; } = [];

    public string StatusText { get; private set; } = string.Empty;
    public string ErrorText { get; private set; } = string.Empty;
    public bool IsLoading { get; private set; }
    public bool IsEmpty => VisibleRows.Count == 0;
    public bool HasSearch => _rows.Count > 0 && !string.IsNullOrWhiteSpace(SearchText);
    public string EmptyTitle => !_hasLoaded ? "اختر القسم والدورة والمادة"
        : HasSearch ? "لا توجد نتائج مطابقة" : "لا يوجد تلاميذ في القسم المحدد";
    public int Page => _page;
    public int Total { get; private set; }
    public int TotalPages => Math.Max(1, (Total + PageSize - 1) / PageSize);
    public IAsyncRelayCommand RefreshCommand { get; }
    public IRelayCommand ClearSearchCommand { get; }
    public IRelayCommand PreviousPageCommand { get; }
    public IRelayCommand NextPageCommand { get; }
    public IRelayCommand<int> GoToPageCommand { get; }

    public string SelectedSection
    {
        get => _section;
        set
        {
            if (SetProperty(ref _section, value ?? string.Empty) && !_synchronizing)
            {
                Schedule(refreshSubjects: true);
            }
        }
    }

    public string SelectedSemester
    {
        get => _semester;
        set
        {
            if (SetProperty(ref _semester, value ?? string.Empty) && !_synchronizing)
            {
                Schedule(refreshSubjects: false);
            }
        }
    }

    public string SelectedSubject
    {
        get => _subject;
        set
        {
            if (SetProperty(ref _subject, value ?? string.Empty) && !_synchronizing)
            {
                Schedule(refreshSubjects: false);
            }
        }
    }

    public string SearchText
    {
        get => _search;
        set
        {
            if (SetProperty(ref _search, value ?? string.Empty))
            {
                _page = 1;
                RefreshVisible();
            }
        }
    }

    public async Task ActivateAsync(CancellationToken ct = default)
    {
        _loadCts?.Cancel();
        string? year = await _schoolYears.GetActiveAsync(ct).ConfigureAwait(true);
        ct.ThrowIfCancellationRequested();
        SchoolYear = year ?? string.Empty;
        OnPropertyChanged(nameof(SchoolYear));
        Schedule(refreshSubjects: true, ct);
        await PendingLoad.ConfigureAwait(true);
    }

    public void ApplySort(string? columnKey, bool descending)
    {
        _sortKey = columnKey ?? string.Empty;
        _sortDescending = descending;
        _page = 1;
        RefreshVisible();
    }

    private void Schedule(bool refreshSubjects, CancellationToken ct = default)
    {
        _loadCts?.Cancel();
        _refreshCatalog |= refreshSubjects;
        var request = CancellationTokenSource.CreateLinkedTokenSource(PageToken, ct);
        _loadCts = request;
        PendingLoad = LoadAsync(++_generation, request);
    }

    private async Task LoadAsync(int generation, CancellationTokenSource request)
    {
        using var ownedRequest = request;
        CancellationToken token = request.Token;
        try
        {
            IsLoading = true;
            OnPropertyChanged(nameof(IsLoading));
            ClearSheet();
            if (_refreshCatalog)
            {
                ContinuousAssessmentMarksCatalog catalog = await _query.GetCatalogAsync(
                    SchoolYear, BlankToNull(_section), token).ConfigureAwait(true);
                if (generation != _generation || token.IsCancellationRequested)
                {
                    return;
                }

                if (catalog.GradeReadFailed)
                {
                    SetLoadError("تعذر قراءة سجلات النقط.");
                    return;
                }

                ApplyCatalog(catalog);
                _refreshCatalog = false;
            }

            if (generation != _generation || token.IsCancellationRequested)
            {
                return;
            }

            if (_section.Trim().Length == 0 || _semester.Trim().Length == 0 || _subject.Trim().Length == 0)
            {
                return;
            }

            ContinuousAssessmentMarksSheet sheet = await _query.GetSheetAsync(
                new ContinuousAssessmentMarksRequest(SchoolYear, _section, _semester, _subject),
                token).ConfigureAwait(true);
            if (generation != _generation || token.IsCancellationRequested)
            {
                return;
            }

            if (sheet.ReadFailed)
            {
                SetLoadError(sheet.StatusText);
                return;
            }

            Apply(sheet);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (generation != _generation || token.IsCancellationRequested)
            {
                return;
            }

            ReportError(ex);
            SetLoadError("تعذر تحميل نقاط المراقبة المستمرة.");
        }
        finally
        {
            if (generation == _generation)
            {
                _loadCts = null;
                IsLoading = false;
                OnPropertyChanged(nameof(IsLoading));
            }
        }
    }

    private void ApplyCatalog(ContinuousAssessmentMarksCatalog catalog)
    {
        string section = catalog.Sections.FirstOrDefault(option => Same(option.Key, _section))?.Key ?? string.Empty;
        string subject = catalog.Subjects.FirstOrDefault(option => Same(option.Key, _subject))?.Key ?? string.Empty;
        _synchronizing = true;
        try
        {
            SectionOptions = catalog.Sections;
            SubjectOptions = catalog.Subjects;
            OnPropertyChanged(nameof(SectionOptions));
            OnPropertyChanged(nameof(SubjectOptions));
            SelectedSection = section;
            SelectedSubject = subject;
        }
        finally
        {
            _synchronizing = false;
        }
    }

    private void SetLoadError(string message)
    {
        ErrorText = message;
        OnPropertyChanged(nameof(ErrorText));
    }

    private void Apply(ContinuousAssessmentMarksSheet sheet)
    {
        Columns = sheet.Columns;
        _hasLoaded = true;
        _rows.Clear();
        _rows.AddRange(sheet.Rows.Select(row => new ContinuousAssessmentMarksRowViewModel(row)));
        StatusText = sheet.StatusText;
        OnPropertyChanged(nameof(Columns));
        OnPropertyChanged(nameof(StatusText));
        RefreshVisible();
    }

    private void ClearSheet()
    {
        _rows.Clear();
        _hasLoaded = false;
        _page = 1;
        _sortKey = null;
        Columns = [];
        StatusText = string.Empty;
        SetLoadError(string.Empty);
        OnPropertyChanged(nameof(Columns));
        OnPropertyChanged(nameof(StatusText));
        RefreshVisible();
    }

    private void RefreshVisible()
    {
        string query = ImportNormalizer.FoldArabic(_search);
        IEnumerable<ContinuousAssessmentMarksRowViewModel> rows = _rows.Where(row =>
            query.Length == 0
            || ImportNormalizer.FoldArabic(row.StudentName).Contains(query, StringComparison.OrdinalIgnoreCase)
            || row.StudentCode.Contains(query, StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrEmpty(_sortKey))
        {
            rows = rows.OrderBy(row => row, new RowComparer(_sortKey, _sortDescending));
        }

        ContinuousAssessmentMarksRowViewModel[] all = rows.ToArray();
        Total = all.Length;
        _page = Math.Clamp(_page, 1, TotalPages);
        VisibleRows = all.Skip((_page - 1) * PageSize).Take(PageSize).ToArray();
        OnPropertyChanged(nameof(Total));
        OnPropertyChanged(nameof(TotalPages));
        OnPropertyChanged(nameof(Page));
        OnPropertyChanged(nameof(VisibleRows));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(HasSearch));
        OnPropertyChanged(nameof(EmptyTitle));
    }

    private void ChangePage(int page)
    {
        _page = Math.Clamp(page, 1, TotalPages);
        RefreshVisible();
    }

    private static string? BlankToNull(string value)
    {
        string trimmed = value.Trim();
        return trimmed.Length == 0 ? null : trimmed;
    }

    private static bool Same(string? left, string? right) =>
        string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private sealed class RowComparer(string sortKey, bool descending) : IComparer<ContinuousAssessmentMarksRowViewModel>
    {
        public int Compare(ContinuousAssessmentMarksRowViewModel? left, ContinuousAssessmentMarksRowViewModel? right)
        {
            if (left is null || right is null)
            {
                return 0;
            }

            int byColumn = sortKey switch
            {
                ContinuousAssessmentMarkOrdering.StudentNameColumnKey => CompareText(left.StudentName, right.StudentName),
                ContinuousAssessmentMarkOrdering.StudentCodeColumnKey => CompareText(left.StudentCode, right.StudentCode),
                ContinuousAssessmentMarkOrdering.AverageColumnKey => ContinuousAssessmentMarkOrdering.Compare(
                    left.AverageKind, left.Average, right.AverageKind, right.Average, descending),
                _ => CompareCell(left, right),
            };
            if (byColumn != 0)
            {
                return byColumn;
            }

            int byName = string.Compare(left.StudentName, right.StudentName, StringComparison.OrdinalIgnoreCase);
            return byName != 0
                ? byName
                : string.Compare(left.StudentCode, right.StudentCode, StringComparison.OrdinalIgnoreCase);
        }

        private int CompareCell(ContinuousAssessmentMarksRowViewModel left, ContinuousAssessmentMarksRowViewModel right)
        {
            ContinuousAssessmentCell leftCell = left.Cell(sortKey);
            ContinuousAssessmentCell rightCell = right.Cell(sortKey);
            return ContinuousAssessmentMarkOrdering.Compare(
                leftCell.Kind, leftCell.Mark, rightCell.Kind, rightCell.Mark, descending);
        }

        private int CompareText(string left, string right)
        {
            int comparison = string.Compare(left, right, StringComparison.OrdinalIgnoreCase);
            return descending ? -comparison : comparison;
        }
    }
}

public sealed class ContinuousAssessmentMarksRowViewModel
{
    private readonly Dictionary<string, ContinuousAssessmentCell> _cells;

    public ContinuousAssessmentMarksRowViewModel(ContinuousAssessmentMarksRow row)
    {
        StudentCode = row.StudentCode;
        StudentName = row.StudentName;
        AverageText = row.AverageText;
        Average = row.Average;
        AverageKind = row.AverageKind;
        _cells = row.Cells.ToDictionary(cell => cell.ColumnKey, StringComparer.Ordinal);
    }

    public string StudentCode { get; }

    public string StudentName { get; }

    public string AverageText { get; }

    public double? Average { get; }

    public ContinuousAssessmentCellKind AverageKind { get; }

    public string this[string key] => Cell(key).Text;

    public ContinuousAssessmentCell Cell(string key) =>
        _cells.TryGetValue(key, out ContinuousAssessmentCell? cell)
            ? cell
            : new ContinuousAssessmentCell(key, ContinuousAssessmentCellKind.Empty, null, "—");
}
