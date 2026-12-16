using System.Globalization;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Errors;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Navigation;
using Pencil2.Application.Grades;
using Pencil2.Application.ImportCenter;
using Pencil2.Domain.Grading;

namespace Pencil2.App.Grades;

public sealed class ContinuousAssessmentMarksViewModel : PageViewModel, IPageActivation
{
    private const int PageSize = 20;
    private static readonly ContinuousAssessmentFilterOption AllAssessments = new(string.Empty, "كل الفروض والأنشطة");
    private readonly IContinuousAssessmentMarksQuery _query;
    private readonly ISchoolYearProvider _schoolYears;
    private readonly List<ContinuousAssessmentMarksRowViewModel> _rows = [];
    private IReadOnlyList<ContinuousAssessmentFilterOption> _allSections = [];
    private IReadOnlyList<ContinuousAssessmentColumn> _sheetColumns = [];
    private CancellationTokenSource? _loadCts;
    private int _generation;
    private bool _synchronizing;
    private bool _refreshCatalog = true;
    private bool _hasLoaded;
    private string _cycleCode = string.Empty;
    private string _level = string.Empty;
    private string _section = string.Empty;
    private string _semester = string.Empty;
    private string _subject = string.Empty;
    private string _assessment = string.Empty;
    private string _mentionFilter = string.Empty;
    private bool _zeroOnly;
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
        ClearSearchCommand = GuardedSyncCommand(ClearFilters);
        PreviousPageCommand = GuardedSyncCommand(() => ChangePage(Page - 1));
        NextPageCommand = GuardedSyncCommand(() => ChangePage(Page + 1));
        GoToPageCommand = GuardedSyncCommand<int>(ChangePage);
        SemesterOptions =
        [
            new ContinuousAssessmentFilterOption(string.Empty, "اختر الدورة"),
            new ContinuousAssessmentFilterOption("1", "الدورة الأولى"),
            new ContinuousAssessmentFilterOption("2", "الدورة الثانية"),
        ];
        LevelOptions = [new ContinuousAssessmentFilterOption(string.Empty, "كل المستويات")];
        SectionOptions = [new ContinuousAssessmentFilterOption(string.Empty, "اختر القسم")];
        SubjectOptions = [new ContinuousAssessmentFilterOption(string.Empty, "اختر المادة")];
        MentionOptions = [new ResultsFilterOption(string.Empty, "كل التقديرات")];
        RefreshScope();
    }

    public Task PendingLoad { get; private set; } = Task.CompletedTask;

    public string SchoolYear { get; private set; } = string.Empty;

    public IReadOnlyList<ContinuousAssessmentFilterOption> LevelOptions { get; private set; } = [];

    public IReadOnlyList<ContinuousAssessmentFilterOption> SemesterOptions { get; }

    public IReadOnlyList<ContinuousAssessmentFilterOption> SectionOptions { get; private set; } = [];

    public IReadOnlyList<ContinuousAssessmentFilterOption> SubjectOptions { get; private set; } = [];

    public IReadOnlyList<ContinuousAssessmentFilterOption> AssessmentOptions { get; private set; } = [AllAssessments];
    public bool CanChooseAssessment => AssessmentOptions.Count > 1;

    public IReadOnlyList<ResultsFilterOption> MentionOptions { get; private set; } = [];

    public IReadOnlyList<ResultsMetric> Metrics { get; private set; } = [];

    public IReadOnlyList<ContinuousAssessmentColumn> Columns { get; private set; } = [];

    public IReadOnlyList<ContinuousAssessmentMarksRowViewModel> VisibleRows { get; private set; } = [];

    public int ZeroStudentCount { get; private set; }
    public string VisibleCountText => $"{Total} من {_rows.Count}";
    public string StatusText { get; private set; } = string.Empty;
    public string ReferenceDateLabel { get; private set; } = "تاريخ المرجعية غير محدد";
    public bool HasStatusWarning { get; private set; }
    public string ErrorText { get; private set; } = string.Empty;
    public bool IsLoading { get; private set; }
    public bool IsEmpty => VisibleRows.Count == 0;
    public bool HasSearch => _rows.Count > 0
        && (!string.IsNullOrWhiteSpace(SearchText) || ZeroOnly || !string.IsNullOrWhiteSpace(MentionFilter));
    public string EmptyTitle => !_hasLoaded ? "اختر القسم والدورة والمادة"
        : HasSearch ? "لا توجد نتائج مطابقة" : "لا يوجد تلاميذ في القسم المحدد";
    public string EmptyText => !_hasLoaded
        ? "حدّد المستوى والقسم والدورة والمادة لعرض نقط الفروض ومعدل المادة."
        : HasSearch ? "غيّر معايير التصفية أو البحث لعرض التلاميذ." : "لا يوجد تلاميذ مسجلون في القسم المحدد.";
    public int Page => _page;
    public int Total { get; private set; }
    public int TotalPages => Math.Max(1, (Total + PageSize - 1) / PageSize);
    public IAsyncRelayCommand RefreshCommand { get; }
    public IRelayCommand ClearSearchCommand { get; }
    public IRelayCommand PreviousPageCommand { get; }
    public IRelayCommand NextPageCommand { get; }
    public IRelayCommand<int> GoToPageCommand { get; }

    public string SelectedLevel
    {
        get => _level;
        set
        {
            if (value is not null && SetProperty(ref _level, value) && !_synchronizing)
            {
                bool sectionCleared = UpdateSectionOptionsForLevel();
                if (sectionCleared)
                {
                    Schedule(refreshSubjects: true);
                }
            }
        }
    }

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

    public string SelectedAssessment
    {
        get => _assessment;
        set
        {
            if (value is not null && AssessmentOptions.Any(option => option.Key == value)
                && SetProperty(ref _assessment, value))
            {
                _sortKey = null;
                _page = 1;
                RefreshColumns();
                RefreshVisible();
            }
        }
    }

    public string MentionFilter
    {
        get => _mentionFilter;
        set
        {
            if (value is not null && SetProperty(ref _mentionFilter, value))
            {
                _page = 1;
                RefreshVisible();
            }
        }
    }

    public bool ZeroOnly
    {
        get => _zeroOnly;
        set
        {
            if (SetProperty(ref _zeroOnly, value))
            {
                _page = 1;
                RefreshVisible();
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

    private void ClearFilters()
    {
        _search = string.Empty;
        _zeroOnly = false;
        _mentionFilter = string.Empty;
        _page = 1;
        OnPropertyChanged(nameof(SearchText));
        OnPropertyChanged(nameof(ZeroOnly));
        OnPropertyChanged(nameof(MentionFilter));
        if (_assessment.Length == 0)
        {
            RefreshVisible();
        }
        else
        {
            SelectedAssessment = string.Empty;
        }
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
        catch (OperationCanceledException cancellation) when (ErrorClassifier.IsCancellation(cancellation))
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
        _cycleCode = catalog.CycleCode;
        _allSections = catalog.Sections;
        ContinuousAssessmentFilterOption[] levels =
        [
            new(string.Empty, "كل المستويات"),
            .. _allSections
                .Select(section => section.LevelCode)
                .OfType<string>()
                .Where(level => !string.IsNullOrWhiteSpace(level))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.CurrentCulture)
                .Select(code => new ContinuousAssessmentFilterOption(code, LevelLabel(code))),
        ];
        string level = levels.FirstOrDefault(option => Same(option.Key, _level))?.Key ?? string.Empty;
        ContinuousAssessmentFilterOption[] sections = FilterSections(level);
        string section = sections.FirstOrDefault(option => Same(option.Key, _section))?.Key ?? string.Empty;
        ContinuousAssessmentFilterOption[] subjects =
        [
            new(string.Empty, "اختر المادة"),
            .. catalog.Subjects,
        ];
        string subject = subjects.FirstOrDefault(option => Same(option.Key, _subject))?.Key ?? string.Empty;
        _synchronizing = true;
        try
        {
            LevelOptions = levels;
            SectionOptions = sections;
            SubjectOptions = subjects;
            OnPropertyChanged(nameof(LevelOptions));
            OnPropertyChanged(nameof(SectionOptions));
            OnPropertyChanged(nameof(SubjectOptions));
            SelectedLevel = level;
            SelectedSection = section;
            SelectedSubject = subject;
        }
        finally
        {
            _synchronizing = false;
        }
    }

    private bool UpdateSectionOptionsForLevel()
    {
        ContinuousAssessmentFilterOption[] sections = FilterSections(_level);
        string nextSection = sections.FirstOrDefault(option => Same(option.Key, _section))?.Key ?? string.Empty;
        bool sectionChanged = !Same(nextSection, _section);
        _synchronizing = true;
        try
        {
            SectionOptions = sections;
            OnPropertyChanged(nameof(SectionOptions));
            if (sectionChanged)
            {
                SelectedSection = nextSection;
            }
        }
        finally
        {
            _synchronizing = false;
        }

        return sectionChanged;
    }

    private ContinuousAssessmentFilterOption[] FilterSections(string level) =>
        [
            new(string.Empty, "اختر القسم"),
            .. _allSections.Where(section => level.Length == 0 || Same(section.LevelCode, level)),
        ];

    private void SetLoadError(string message)
    {
        ErrorText = message;
        OnPropertyChanged(nameof(ErrorText));
    }

    private void Apply(ContinuousAssessmentMarksSheet sheet)
    {
        SetAssessmentOptions(sheet.Columns);
        _hasLoaded = true;
        _rows.Clear();
        _rows.AddRange(sheet.Rows.Select(row => new ContinuousAssessmentMarksRowViewModel(row, _cycleCode)));
        StatusText = sheet.StatusText;
        ReferenceDateLabel = string.IsNullOrWhiteSpace(sheet.ReferenceDateText)
            ? "تاريخ المرجعية غير محدد"
            : sheet.ReferenceDateText;
        HasStatusWarning = !sheet.RulesAvailable
            || !sheet.ExpectedExamCountAvailable
            || !string.IsNullOrWhiteSpace(sheet.LevelNotice)
            || sheet.ReferencePreviewLabel is not null;
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(ReferenceDateLabel));
        OnPropertyChanged(nameof(HasStatusWarning));
        RefreshScope();
    }

    private void ClearSheet()
    {
        _rows.Clear();
        _hasLoaded = false;
        _page = 1;
        _sortKey = null;
        SetAssessmentOptions([]);
        StatusText = string.Empty;
        ReferenceDateLabel = "تاريخ المرجعية غير محدد";
        HasStatusWarning = false;
        SetLoadError(string.Empty);
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(ReferenceDateLabel));
        OnPropertyChanged(nameof(HasStatusWarning));
        RefreshScope();
    }

    private void SetAssessmentOptions(IReadOnlyList<ContinuousAssessmentColumn> columns)
    {
        _sheetColumns = columns;
        _assessment = string.Empty;
        AssessmentOptions =
        [
            AllAssessments,
            .. columns.Select(column => new ContinuousAssessmentFilterOption(column.Key, column.Header)),
        ];
        OnPropertyChanged(nameof(AssessmentOptions));
        OnPropertyChanged(nameof(CanChooseAssessment));
        OnPropertyChanged(nameof(SelectedAssessment));
        RefreshColumns();
    }

    private void RefreshColumns()
    {
        Columns = _assessment.Length == 0
            ? _sheetColumns
            : _sheetColumns.Where(column => column.Key == _assessment).ToArray();
        OnPropertyChanged(nameof(Columns));
    }

    private void RefreshScope()
    {
        MentionOptions =
        [
            new(string.Empty, "كل التقديرات"),
            .. _rows
                .Select(row => row.Mention)
                .OfType<string>()
                .Where(mention => !string.IsNullOrWhiteSpace(mention))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.CurrentCulture)
                .Select(mention => new ResultsFilterOption(mention, mention)),
        ];
        if (!MentionOptions.Any(option => Same(option.Value, _mentionFilter)))
        {
            _mentionFilter = string.Empty;
        }
        OnPropertyChanged(nameof(MentionOptions));
        OnPropertyChanged(nameof(MentionFilter));

        ZeroStudentCount = _rows.Count(row => row.HasZeroAssessments);
        int passed = _rows.Count(row => row.PassingText == "ناجح");
        int failed = _rows.Count(row => row.PassingText == "غير ناجح");
        double[] averages = _rows.Select(row => row.Average).OfType<double>().ToArray();
        string Format(double? average) => GradeValues.FormatResultAverage(average, _cycleCode);
        Metrics =
        [
            new("التلاميذ", Number(_rows.Count)),
            new("ناجحون", Number(passed), ResultsMetricTone.Success,
                passed + failed == 0 ? null : $"({Number((int)Math.Round(100d * passed / (passed + failed)))}%)"),
            new("غير ناجحين", Number(failed), ResultsMetricTone.Danger),
            new("صفر في فرض", Number(ZeroStudentCount), ResultsMetricTone.Warning, "تلميذ"),
            new("معدل المادة",
                Format(averages.Length == 0 ? null : averages.Average()), ResultsMetricTone.Accent),
            new("أعلى / أدنى معدل", Format(averages.Length == 0 ? null : averages.Max()),
                Detail: averages.Length == 0 ? null : Format(averages.Min()) + " /"),
        ];
        OnPropertyChanged(nameof(ZeroStudentCount));
        OnPropertyChanged(nameof(Metrics));
        RefreshVisible();
    }

    private void RefreshVisible()
    {
        string query = ImportNormalizer.FoldArabic(_search);
        IEnumerable<ContinuousAssessmentMarksRowViewModel> rows = _rows.Where(row =>
            (!_zeroOnly || row.HasZeroAssessments)
            && (_mentionFilter.Length == 0 || Same(row.Mention, _mentionFilter))
            && (query.Length == 0
                || ImportNormalizer.FoldArabic(row.StudentName).Contains(query, StringComparison.OrdinalIgnoreCase)
                || row.StudentCode.Contains(query, StringComparison.OrdinalIgnoreCase)));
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
        OnPropertyChanged(nameof(VisibleCountText));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(HasSearch));
        OnPropertyChanged(nameof(EmptyTitle));
        OnPropertyChanged(nameof(EmptyText));
    }

    private void ChangePage(int page)
    {
        _page = Math.Clamp(page, 1, TotalPages);
        RefreshVisible();
    }

    private static string LevelLabel(string code)
    {
        string label = MassarTemplateMatcher.NormalizeLevel(code);
        return label.Length == 0 ? code : label;
    }

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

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

    public ContinuousAssessmentMarksRowViewModel(ContinuousAssessmentMarksRow row, string? cycleCode = null)
    {
        StudentCode = row.StudentCode;
        StudentName = row.StudentName;
        AverageText = row.AverageText;
        Average = row.Average;
        AverageKind = row.AverageKind;
        Mention = row.Mention;
        PassingText = row.PassingText;
        AveragePercent = 100 * Math.Clamp((row.Average ?? 0) / GradeValues.MaximumForCycle(cycleCode), 0, 1);
        _cells = row.Cells.ToDictionary(cell => cell.ColumnKey, StringComparer.Ordinal);
        HasZeroAssessments = row.Cells.Any(cell =>
            cell.Kind == ContinuousAssessmentCellKind.Mark
            && cell.Mark == 0d
            && !string.Equals(cell.ColumnKey, "ACTIVITIES", StringComparison.OrdinalIgnoreCase));
        AverageToolTip = (Mention, PassingText) switch
        {
            ({ Length: > 0 } mention, { Length: > 0 } passing) => $"{mention} · {passing}",
            ({ Length: > 0 } mention, _) => mention,
            (_, { Length: > 0 } passing) => passing,
            _ => null,
        };
    }

    public string StudentCode { get; }

    public string StudentName { get; }

    public string AverageText { get; }

    public double? Average { get; }

    public ContinuousAssessmentCellKind AverageKind { get; }

    public string? Mention { get; }

    public string? PassingText { get; }

    public double AveragePercent { get; }

    public bool HasZeroAssessments { get; }

    public string? AverageToolTip { get; }

    public string this[string key] => Cell(key).Text;

    public ContinuousAssessmentCell Cell(string key) =>
        _cells.TryGetValue(key, out ContinuousAssessmentCell? cell)
            ? cell
            : new ContinuousAssessmentCell(key, ContinuousAssessmentCellKind.Empty, null, "—");
}
