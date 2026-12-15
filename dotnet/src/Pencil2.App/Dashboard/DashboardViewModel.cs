// Home page view-model (index.html "Student Journey"). Exposes ready-to-bind bar
// geometry and summary text; the view stays declarative. Loads asynchronously with
// busy/empty/error states and never touches the DB thread directly. The shell
// re-navigates on school-year / cycle change, so no event subscription is needed.
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Errors;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Navigation;
using Pencil2.Contracts;
using Pencil2.Domain.Common;
using Pencil2.Domain.Students;
using Pencil2.App.Students;

namespace Pencil2.App.Dashboard;

/// <summary>One column of a two-series bar chart; heights are device-independent pixels.</summary>
public sealed record BarPair(
    string Label, string ValueText, double FirstHeight, double SecondHeight,
    string FirstTip, string SecondTip, string Description)
{
    public int Age { get; init; }
    public int Males { get; init; }
    public int Females { get; init; }
    public int TotalCount => Males + Females;
    public string PercentText { get; init; } = string.Empty;
    public bool IsPeak { get; init; }
    public bool IsOverAge { get; init; }
    public bool ShowFirst { get; init; } = true;
    public bool ShowSecond { get; init; } = true;
    public string LegalStatus { get; init; } = string.Empty;
}

public sealed record SubjectRatioItem(
    string Subject,
    string TeachersLabel,
    string TotalPerTeacherText,
    string FemalesPerTeacherText,
    double TotalPercent,
    double FemalePercent)
{
    public string SectionsAndTeachersLabel { get; init; } = string.Empty;
    public string PrimaryMetricText { get; init; } = string.Empty;
    public string SecondaryMetricText { get; init; } = string.Empty;
    public string StudentsShareText { get; init; } = string.Empty;
    public string GenderBreakdownText { get; init; } = string.Empty;
    public string StatusLabel { get; init; } = string.Empty;
    public RiskLevel LoadLevel { get; init; } = RiskLevel.Stable;
}

public sealed record DashboardLevelOption(string Code, string Name);

public sealed record LevelBreakdownItem(
    string LevelCode,
    string Name,
    string ClassesText,
    int TotalStudents,
    int SharePercent,
    string ShareText,
    string AvgPerClassText,
    string GenderBreakdownText,
    bool IsSelected)
{
    public string CrowdingBadgeText { get; init; } = string.Empty;
    public RiskLevel CrowdingLevel { get; init; } = RiskLevel.Stable;
    public int MaleSharePercent { get; init; } = 50;
    public string AverageAgeText { get; init; } = string.Empty;
    public string AgeRiskText { get; init; } = string.Empty;
    public string BirthDateCoverageText { get; init; } = string.Empty;
}

public sealed class DashboardViewModel : PageViewModel, IPageActivation
{
    public const double MaxBarHeight = 142;
    private const double MinVisibleBarHeight = 8;
    private const string LoadErrorMessage = "تعذر تحميل بيانات مسار الطالب. حاول مرة أخرى.";

    private readonly IDashboardQuery _query;
    private readonly IStudentDashboardRemoteSource? _remoteDashboard;
    private readonly ISchoolYearProvider _years;
    private readonly ICycleProvider _cycles;
    private readonly IAsyncRelayCommand _refreshCommand;
    private readonly INavigationService? _navigation;
    private readonly TimeProvider _clock;

    private DashboardSnapshot? _lastSnapshot;
    private bool _isLoaded;
    private string _schoolYear = string.Empty;
    private string _cycleCode = string.Empty;
    private string? _errorMessage;

    private string _totalText = "—";
    private string _activeText = "—";
    private string _sectionsText = "—";
    private string _totalFoot = "المسجلون في سنة الجلسة";
    private string _activeFoot = "المواظبون على الدراسة";
    private string _sectionsFoot = "موزعون على المستويات";

    private string _selectedLevel = "all";
    private string _selectedLevelLabel = "جميع المستويات";

    private int _malesCount;
    private int _femalesCount;
    private int _femalePercentage;
    private int _malePercentage;
    private string _genderCountsSummary = "—";
    private string _enrollmentRateBadge = "التحاق —";
    private string _unjoinedSummary = string.Empty;
    private string _sectionsAverageBadge = string.Empty;
    private string _genderBalanceText = "—";
    private string _genderBalanceSubtext = "—";
    private string _maleBalanceText = "—";
    private string _maleBalanceSubtext = "—";
    private string _genderBalanceStatusText = "بانتظار البيانات";
    private string _femalesLegendText = "● إناث: 0 (0%)";
    private string _malesLegendText = "● ذكور: 0 (0%)";

    private string _ageGenderFilter = "all";
    private bool _showAgePercentages;
    private string _averageAgeText = "متوسط السن: —";
    private string _normalAgeRangeText = "الفئات العمرية الاعتيادية للسلك (11 - 16 سنة)";
    private int _overAgeCount;
    private BarPair? _selectedAgeBar;

    private string _subjectCountSummaryText = "توزيع المواد الدراسية";

    private bool _expandZeroRiskCards;

    private int _seasonProgressPercent;
    private string _seasonProgressText = "0%";

    public DashboardViewModel(
        IDashboardQuery query, ISchoolYearProvider years, ICycleProvider cycles,
        ICommandErrorSink errors, INavigationService? navigation = null, TimeProvider? clock = null,
        IStudentDashboardRemoteSource? remoteDashboard = null)
        : base(errors)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(years);
        ArgumentNullException.ThrowIfNull(cycles);
        _query = query;
        _remoteDashboard = remoteDashboard;
        _years = years;
        _cycles = cycles;
        _navigation = navigation;
        _clock = clock ?? TimeProvider.System;
        _refreshCommand = GuardedCommand(ct => RefreshAsync(ct), () => !IsBusy);
        RefreshCommand = _refreshCommand;
        ExportReportCommand = CreateGuardedAsyncCommand(
            ErrorSink, ExportReportAsync, () => !IsBusy && !HasError && _lastSnapshot is not null);

        SetAgeGenderFilterCommand = GuardedSyncCommand<string?>(SetAgeGenderFilter);
        ToggleAgePercentagesCommand = GuardedSyncCommand(ToggleAgePercentages);
        SelectAgeBarCommand = GuardedSyncCommand<BarPair?>(SelectAgeBar);
        ClearSelectedAgeBarCommand = GuardedSyncCommand(ClearSelectedAgeBar);
        SelectLevelCommand = GuardedSyncCommand<string?>(SelectLevel);
        ResetLevelFilterCommand = GuardedSyncCommand(ResetLevelFilter);
        ToggleExpandZeroRiskCardsCommand = GuardedSyncCommand(ToggleExpandZeroRiskCards);
        OpenAgeRiskStudentsCommand = GuardedCommand<RiskCohort>(OpenAgeRiskStudentsAsync);
    }

    public ObservableCollection<BarPair> AgeBars { get; } = new();
    public ObservableCollection<SubjectRatioItem> SubjectRatios { get; } = new();
    public ObservableCollection<RiskCohort> Risks { get; } = new();
    public ObservableCollection<Milestone> Milestones { get; } = new();
    public ObservableCollection<LevelBreakdownItem> Levels { get; } = new();

    public ICommand RefreshCommand { get; }
    public IRelayCommand ExportReportCommand { get; }

    private static readonly DashboardLevelOption AllLevels = new("all", "جميع المستويات");
    public IReadOnlyList<DashboardLevelOption> LevelOptions { get; private set; } = [AllLevels];

    // The cards toggle on a second click. A selector instead keeps its current value.
    public string? LevelFilter
    {
        get => SelectedLevel;
        set
        {
            if (value is not null && value != SelectedLevel && LevelOptions.Any(option => option.Code == value))
            {
                SelectLevelCommand.Execute(value);
            }
        }
    }

    public IRelayCommand<string?> SetAgeGenderFilterCommand { get; }
    public IRelayCommand ToggleAgePercentagesCommand { get; }
    public IRelayCommand<BarPair?> SelectAgeBarCommand { get; }
    public IRelayCommand ClearSelectedAgeBarCommand { get; }
    public IRelayCommand<string?> SelectLevelCommand { get; }
    public IRelayCommand ResetLevelFilterCommand { get; }
    public IRelayCommand ToggleExpandZeroRiskCardsCommand { get; }
    public IAsyncRelayCommand<RiskCohort> OpenAgeRiskStudentsCommand { get; }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is null or nameof(IsBusy))
        {
            _refreshCommand.NotifyCanExecuteChanged();
            ExportReportCommand.NotifyCanExecuteChanged();
            base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(IsLoading)));
        }
    }

    public string SchoolYear
    {
        get => _schoolYear;
        private set => SetProperty(ref _schoolYear, value);
    }

    public string CycleCode
    {
        get => _cycleCode;
        private set => SetProperty(ref _cycleCode, value);
    }

    public bool IsLoaded
    {
        get => _isLoaded;
        private set
        {
            if (SetProperty(ref _isLoaded, value))
            {
                OnPropertyChanged(nameof(IsLoading));
            }
        }
    }

    /// <summary>Shows the loading note until the first snapshot (or error) arrives.</summary>
    public bool IsLoading => IsBusy && !IsLoaded;

    public string? ErrorMessage
    {
        get => _errorMessage;
        private set
        {
            if (SetProperty(ref _errorMessage, value))
            {
                OnPropertyChanged(nameof(HasError));
            }
        }
    }

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

    public bool HasAgeData => AgeBars.Count > 0;
    public bool HasRatioData => SubjectRatios.Count > 0;
    public bool HasLevelsData => Levels.Count > 0;

    public string TotalText { get => _totalText; private set => SetProperty(ref _totalText, value); }
    public string ActiveText { get => _activeText; private set => SetProperty(ref _activeText, value); }
    public string SectionsText { get => _sectionsText; private set => SetProperty(ref _sectionsText, value); }
    public string TotalFoot { get => _totalFoot; private set => SetProperty(ref _totalFoot, value); }
    public string ActiveFoot { get => _activeFoot; private set => SetProperty(ref _activeFoot, value); }
    public string SectionsFoot { get => _sectionsFoot; private set => SetProperty(ref _sectionsFoot, value); }

    public string SelectedLevel
    {
        get => _selectedLevel;
        private set
        {
            if (SetProperty(ref _selectedLevel, value))
            {
                OnPropertyChanged(nameof(LevelFilter));
                OnPropertyChanged(nameof(IsLevelFiltered));
                OnPropertyChanged(nameof(IsAllLevelsSelected));
            }
        }
    }

    public string SelectedLevelLabel
    {
        get => _selectedLevelLabel;
        private set => SetProperty(ref _selectedLevelLabel, value);
    }

    public bool IsLevelFiltered => !string.Equals(SelectedLevel, "all", StringComparison.Ordinal);
    public bool IsAllLevelsSelected => !IsLevelFiltered;

    public int MalesCount
    {
        get => _malesCount;
        private set => SetProperty(ref _malesCount, value);
    }

    public int FemalesCount
    {
        get => _femalesCount;
        private set => SetProperty(ref _femalesCount, value);
    }

    public int FemalePercentage
    {
        get => _femalePercentage;
        private set => SetProperty(ref _femalePercentage, value);
    }

    public int MalePercentage
    {
        get => _malePercentage;
        private set => SetProperty(ref _malePercentage, value);
    }

    public string GenderCountsSummary
    {
        get => _genderCountsSummary;
        private set => SetProperty(ref _genderCountsSummary, value);
    }

    public string EnrollmentRateBadge
    {
        get => _enrollmentRateBadge;
        private set => SetProperty(ref _enrollmentRateBadge, value);
    }

    public string UnjoinedSummary
    {
        get => _unjoinedSummary;
        private set => SetProperty(ref _unjoinedSummary, value);
    }

    public string SectionsAverageBadge
    {
        get => _sectionsAverageBadge;
        private set => SetProperty(ref _sectionsAverageBadge, value);
    }

    public string GenderBalanceText
    {
        get => _genderBalanceText;
        private set => SetProperty(ref _genderBalanceText, value);
    }

    public string GenderBalanceSubtext
    {
        get => _genderBalanceSubtext;
        private set => SetProperty(ref _genderBalanceSubtext, value);
    }

    public string MaleBalanceText
    {
        get => _maleBalanceText;
        private set => SetProperty(ref _maleBalanceText, value);
    }

    public string MaleBalanceSubtext
    {
        get => _maleBalanceSubtext;
        private set => SetProperty(ref _maleBalanceSubtext, value);
    }

    public string GenderBalanceStatusText
    {
        get => _genderBalanceStatusText;
        private set => SetProperty(ref _genderBalanceStatusText, value);
    }

    public bool HasGenderData => MalesCount > 0 || FemalesCount > 0;

    public string FemalesLegendText
    {
        get => _femalesLegendText;
        private set => SetProperty(ref _femalesLegendText, value);
    }

    public string MalesLegendText
    {
        get => _malesLegendText;
        private set => SetProperty(ref _malesLegendText, value);
    }

    public string AgeGenderFilter
    {
        get => _ageGenderFilter;
        private set
        {
            if (SetProperty(ref _ageGenderFilter, value))
            {
                OnPropertyChanged(nameof(IsAgeFilterAll));
                OnPropertyChanged(nameof(IsAgeFilterMales));
                OnPropertyChanged(nameof(IsAgeFilterFemales));
            }
        }
    }

    public bool IsAgeFilterAll => AgeGenderFilter == "all";
    public bool IsAgeFilterMales => AgeGenderFilter == "males";
    public bool IsAgeFilterFemales => AgeGenderFilter == "females";

    public bool ShowAgePercentages
    {
        get => _showAgePercentages;
        private set => SetProperty(ref _showAgePercentages, value);
    }

    public string AverageAgeText
    {
        get => _averageAgeText;
        private set => SetProperty(ref _averageAgeText, value);
    }

    public string NormalAgeRangeText
    {
        get => _normalAgeRangeText;
        private set => SetProperty(ref _normalAgeRangeText, value);
    }

    public int OverAgeCount
    {
        get => _overAgeCount;
        private set
        {
            if (SetProperty(ref _overAgeCount, value))
            {
                OnPropertyChanged(nameof(HasOverAgeStudents));
                OnPropertyChanged(nameof(OverAgeBadgeText));
            }
        }
    }

    public bool HasOverAgeStudents => OverAgeCount > 0;
    public string OverAgeBadgeText =>
        $"منطقة يقظة: تجاوز السن المعياري أو تكرار مرصود ({OverAgeCount} تلميذ)";

    public string SubjectCardTitle { get; } = "نسبة الطلاب لكل معلم";

    public string SubjectCardSubtitle { get; } = "توزيع الكثافة الطلابية لكل أستاذ حسب التخصصات التربوية";

    public string SubjectCountSummaryText
    {
        get => _subjectCountSummaryText;
        private set => SetProperty(ref _subjectCountSummaryText, value);
    }

    public BarPair? SelectedAgeBar
    {
        get => _selectedAgeBar;
        set
        {
            if (SetProperty(ref _selectedAgeBar, value))
            {
                OnPropertyChanged(nameof(HasSelectedAgeBar));
            }
        }
    }

    public bool HasSelectedAgeBar => SelectedAgeBar is not null;

    public RiskCohort? AgeRisk => Risks.FirstOrDefault(cohort => cohort.IsAgeRisk);
    public IEnumerable<RiskCohort> MobilityRisks => Risks.Where(cohort => !cohort.IsAgeRisk);
    public string MobilityStatusText => MobilityRisks.Any(cohort => !cohort.IsZero)
        ? "الحالات المسجلة هذا الموسم"
        : "لا توجد حالات مسجلة هذا الموسم";

    public string AgeRiskRateText
    {
        get
        {
            if (_lastSnapshot is not { } snapshot || AgeRisk is not { Value: > 0 } cohort)
            {
                return string.Empty;
            }

            int total = FindSelectedLevel(snapshot)?.TotalStudents ?? snapshot.Summary.Total;
            if (total <= 0)
            {
                return string.Empty;
            }

            double rate = cohort.Value * 100d / total;
            return rate < 0.05
                ? "أقل من 0.1% من التلاميذ المسجلين"
                : $"{rate:0.#}% من التلاميذ المسجلين";
        }
    }

    public bool AreAllRisksZero => Risks.Count > 0 && Risks.All(r => r.Value == 0);

    public bool ExpandZeroRiskCards
    {
        get => _expandZeroRiskCards;
        private set
        {
            if (SetProperty(ref _expandZeroRiskCards, value))
            {
                OnPropertyChanged(nameof(ShowZeroRiskDetails));
                OnPropertyChanged(nameof(ZeroRisksToggleText));
            }
        }
    }

    public bool ShowZeroRiskDetails => AreAllRisksZero && ExpandZeroRiskCards;
    public string ZeroRisksToggleText => ExpandZeroRiskCards ? "إخفاء التفاصيل" : "عرض التفاصيل";

    public int SeasonProgressPercent
    {
        get => _seasonProgressPercent;
        set => SetProperty(ref _seasonProgressPercent, value);
    }

    public string SeasonProgressText
    {
        get => _seasonProgressText;
        set => SetProperty(ref _seasonProgressText, value);
    }

    /// <summary>Called by the shell each time the page is shown.</summary>
    public Task ActivateAsync(CancellationToken ct = default) =>
        IsBusy ? Task.CompletedTask : RefreshAsync(ct);

    private async Task RefreshAsync(CancellationToken ct)
    {
        using IDisposable busy = BeginBusy();
        ErrorMessage = null;
        try
        {
            SchoolYear = await _years.GetActiveAsync(ct).ConfigureAwait(true) ?? string.Empty;
            CycleCode = await _cycles.GetActiveAsync(ct).ConfigureAwait(true) ?? string.Empty;
            if (SchoolYear.Length == 0 || CycleCode.Length == 0)
            {
                throw new BusinessRuleException("الموسم الدراسي أو السلك التعليمي غير محدد.");
            }

            // Local SQLite calls run synchronously, so that path is pushed off the UI thread.
            // Server mode uses the remote summary and does not call the local query.
            string year = SchoolYear;
            string cycle = CycleCode;
            DashboardSnapshot snapshot = _remoteDashboard?.IsRemote == true
                ? await LoadRemoteSummaryAsync(year, cycle, ct).ConfigureAwait(true)
                : await Task.Run(() => _query.GetSnapshotAsync(year, cycle, ct), ct).ConfigureAwait(true);
            Apply(snapshot);
            IsLoaded = true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var error = DescribeError(ex);
            if (error.Kind == ErrorKind.Cancelled)
            {
                return;
            }

            ErrorMessage = error.Kind is ErrorKind.Expected or ErrorKind.Known
                ? error.Message
                : LoadErrorMessage + error.ReferenceSuffix;
            IsLoaded = true;
        }
    }

    private async Task<DashboardSnapshot> LoadRemoteSummaryAsync(string year, string cycle, CancellationToken ct)
    {
        StudentDashboardSummaryResponse summary = await _remoteDashboard!
            .GetSummaryAsync(year, cycle, ct)
            .ConfigureAwait(true);
        if (!string.Equals(summary.CycleCode, cycle, StringComparison.Ordinal)
            || !string.Equals(summary.SchoolYear, year, StringComparison.Ordinal))
        {
            throw new BusinessRuleException("نطاق سنة الجلسة أو السلك التعليمي لا يطابق الطلب.");
        }

        return StudentDashboardSummaryMapper.ToSnapshot(summary);
    }

    private void Apply(DashboardSnapshot snapshot)
    {
        _lastSnapshot = snapshot;
        LevelOptions = [AllLevels, .. snapshot.LevelBreakdowns.Select(level => new DashboardLevelOption(level.LevelCode, level.Name))];
        OnPropertyChanged(nameof(LevelOptions));

        Replace(Milestones, snapshot.Milestones);
        UpdateSeasonProgress();

        ReapplyCurrentSnapshot();
        OnPropertyChanged(nameof(LevelFilter));
    }

    private async Task ExportReportAsync(CancellationToken ct)
    {
        var picker = new Microsoft.Win32.SaveFileDialog
        {
            FileName = $"مسار الطالب {SchoolYear.Replace('/', '-')}.csv",
            Filter = "CSV (*.csv)|*.csv",
            DefaultExt = ".csv",
        };
        if (picker.ShowDialog() == true)
        {
            await File.WriteAllTextAsync(picker.FileName, BuildReportCsv(), new UTF8Encoding(true), ct);
        }
    }

    internal string BuildReportCsv()
    {
        StringBuilder csv = new();
        void Row(params object[] values) => csv.AppendLine(string.Join(",", values.Select(Quote)));

        Row("السنة الدراسية", "السلك", "المستوى", "المسجلون", "المتمدرسون", "الأقسام", "ذكور", "إناث");
        Row(SchoolYear, CycleCode, SelectedLevelLabel, TotalText, ActiveText, SectionsText, MalesCount, FemalesCount);
        Row();
        Row("السن", "ذكور", "إناث", "المجموع");
        foreach (var bar in AgeBars)
        {
            Row(bar.Age, bar.Males, bar.Females, bar.TotalCount);
        }
        Row();
        Row("المادة", "الأساتذة", "التلاميذ لكل أستاذ", "الإناث لكل أستاذ");
        foreach (var subject in SubjectRatios)
        {
            Row(subject.Subject, subject.TeachersLabel, subject.TotalPerTeacherText, subject.FemalesPerTeacherText);
        }
        Row();
        Row("اليقظة وحركة التلاميذ", "العدد");
        foreach (var risk in Risks)
        {
            Row(risk.Label, risk.Value);
        }
        return csv.ToString();

        static string Quote(object value)
        {
            string text = Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
            if (text.TrimStart() is ['=' or '+' or '-' or '@', ..])
            {
                text = "'" + text;
            }
            return '"' + text.Replace("\"", "\"\"") + '"';
        }
    }

    private void UpdateSeasonProgress()
    {
        DateTime today = _clock.GetLocalNow().DateTime.Date;
        int startYear = today.Month >= 8 ? today.Year : today.Year - 1;
        string head = SchoolYear.Split('/', 2)[0].Trim();
        if (int.TryParse(head, out int parsed) && parsed is > 1900 and < 3000)
        {
            startYear = parsed;
        }

        var start = new DateTime(startYear, 8, 1);
        var end = new DateTime(startYear + 1, 7, 31);
        double ratio = (today - start).TotalDays / (end - start).TotalDays;
        int percent = (int)Math.Clamp(Math.Round(ratio * 100d, MidpointRounding.AwayFromZero), 0, 100);
        SeasonProgressPercent = percent;
        SeasonProgressText = $"{percent}%";
    }

    private void ReapplyCurrentSnapshot()
    {
        if (_lastSnapshot is null)
        {
            return;
        }

        DashboardSnapshot snapshot = _lastSnapshot;
        LevelBreakdown? selectedLevel = FindSelectedLevel(snapshot);
        if (IsLevelFiltered && selectedLevel is null)
        {
            SelectedLevel = "all";
        }

        int total = ApplyScopeMetrics(snapshot, selectedLevel);
        RebuildLevelCards(snapshot);
        RebuildSubjectRatios(selectedLevel is null ? snapshot.Ratios : selectedLevel.Ratios ?? [], total);
        RebuildAgeBars();
        RebuildRisks(snapshot);
    }

    private int ApplyScopeMetrics(DashboardSnapshot snapshot, LevelBreakdown? selectedLevel)
    {
        JourneySummary summary = snapshot.Summary;
        int total;
        int active;
        int sections;
        double exactAverage;
        int males;
        int females;

        if (selectedLevel is null)
        {
            SelectedLevelLabel = "جميع المستويات";
            total = summary.Total;
            active = summary.Active;
            sections = summary.Sections;
            int average = summary.AveragePerSection;
            exactAverage = sections > 0 ? Math.Round(total / (double)sections, 1, MidpointRounding.AwayFromZero) : average;
            males = snapshot.Males > 0 || snapshot.Females > 0
                ? snapshot.Males
                : snapshot.Ages.Sum(a => a.Males);
            females = snapshot.Males > 0 || snapshot.Females > 0
                ? snapshot.Females
                : snapshot.Ages.Sum(a => a.Females);

            TotalFoot = total > 0
                ? $"موزعون على {sections} {(sections == 1 ? "قسم" : "أقسام")}"
                : "المسجلون في سنة الجلسة";
            ActiveFoot = total > 0 ? $"معدل {average} تلميذ/قسم" : "المواظبون على الدراسة";
            SectionsFoot = summary.Levels > 0
                ? $"في {summary.Levels} {(summary.Levels == 1 ? "مستوى" : "مستويات")}"
                : "موزعون على المستويات";
        }
        else
        {
            SelectedLevelLabel = selectedLevel.Name;
            total = selectedLevel.TotalStudents;
            active = selectedLevel.ActiveStudents;
            sections = selectedLevel.Classes;
            exactAverage = selectedLevel.AvgPerClass;
            males = selectedLevel.Males;
            females = selectedLevel.Females;

            TotalFoot = total > 0
                ? $"موزعون على {sections} {(sections == 1 ? "قسم" : "أقسام")}"
                : "المسجلون في سنة الجلسة";
            ActiveFoot = total > 0 ? $"معدل {exactAverage:0.#} تلميذ/قسم" : "المواظبون على الدراسة";
            SectionsFoot = $"المستوى: {selectedLevel.Name}";
        }

        TotalText = total.ToString(CultureInfo.CurrentCulture);
        ActiveText = active.ToString(CultureInfo.CurrentCulture);
        SectionsText = sections.ToString(CultureInfo.CurrentCulture);
        SectionsAverageBadge = sections > 0 ? $"المعدل: {exactAverage:0.#} تلميذ/قسم" : string.Empty;
        EnrollmentRateBadge = total > 0 && active == total
            ? "التحاق 100%"
            : total > 0
                ? $"التحاق {(int)Math.Round(active * 100d / total, MidpointRounding.AwayFromZero)}%"
                : "التحاق —";

        int unjoined = selectedLevel?.NotEnrolledStudents ?? summary.NotEnrolled;
        UnjoinedSummary = $"{unjoined} غير ملتحقين";
        ApplyGenderMetrics(males, females);
        return total;
    }

    private void ApplyGenderMetrics(int males, int females)
    {
        MalesCount = males;
        FemalesCount = females;
        int totalGender = males + females;
        if (totalGender > 0)
        {
            MalePercentage = (int)Math.Round(males * 100d / totalGender, MidpointRounding.AwayFromZero);
            FemalePercentage = Math.Max(100 - MalePercentage, 0);
        }
        else
        {
            MalePercentage = 0;
            FemalePercentage = 0;
        }

        GenderCountsSummary = $"{MalesCount} ذكور • {FemalesCount} إناث";
        GenderBalanceText = $"{FemalePercentage}%";
        GenderBalanceSubtext = $"إناث ({FemalesCount})";
        MaleBalanceText = $"{MalePercentage}%";
        MaleBalanceSubtext = $"ذكور ({MalesCount})";
        GenderBalanceStatusText = totalGender == 0
            ? "لا توجد بيانات لحساب التوازن"
            : Math.Abs(MalePercentage - FemalePercentage) <= 12
                ? "مؤشر متوازن ✓"
                : "تفاوت نسبي";
        OnPropertyChanged(nameof(HasGenderData));
        FemalesLegendText = $"● إناث: {FemalesCount} ({FemalePercentage}%)";
        MalesLegendText = $"● ذكور: {MalesCount} ({MalePercentage}%)";
    }

    private void RebuildLevelCards(DashboardSnapshot snapshot)
    {
        var levelItems = snapshot.LevelBreakdowns.Select(BuildLevelBreakdownItem).ToList();
        Replace(Levels, levelItems);
        OnPropertyChanged(nameof(HasLevelsData));
    }

    private LevelBreakdownItem BuildLevelBreakdownItem(LevelBreakdown level)
    {
        bool isSelected = string.Equals(level.LevelCode, SelectedLevel, StringComparison.OrdinalIgnoreCase);
        string classesText = level.Classes == 1 ? "قسم واحد" : $"{level.Classes} أقسام";
        string shareText = $"({level.SharePercent}% من الإجمالي)";
        string avgText = $"معدل {level.AvgPerClass:0.#} تلميذ/قسم";
        string genderText = $"{level.Males} ذكور • {level.Females} إناث";
        (string crowdingBadge, RiskLevel crowdingLevel) = GetCrowdingBadge(level.AvgPerClass);
        int maleShare = level.TotalStudents > 0
            ? (int)Math.Round(level.Males * 100d / level.TotalStudents, MidpointRounding.AwayFromZero)
            : 50;
        return new LevelBreakdownItem(
            level.LevelCode,
            level.Name,
            classesText,
            level.TotalStudents,
            level.SharePercent,
            shareText,
            avgText,
            genderText,
            isSelected)
        {
            CrowdingBadgeText = crowdingBadge,
            CrowdingLevel = crowdingLevel,
            MaleSharePercent = maleShare,
            AverageAgeText = level.AverageAge.HasValue
                ? $"متوسط {level.AverageAge:0.#} سنة · معياري {level.ExpectedAge}"
                : "لا تتوفر أعمار صالحة",
            AgeRiskText = level.OverAgeRiskCount + level.OverAgeCriticalCount > 0
                ? $"{level.OverAgeRiskCount} خطر · {level.OverAgeCriticalCount} حرج · {level.AtRiskWithinCompulsoryAgeCount} ضمن سن الالتزام"
                : "لا توجد حالات خطر سن/تكرار",
            BirthDateCoverageText = level.MissingBirthDateCount > 0
                ? $"{level.MissingBirthDateCount} بتاريخ ازدياد ناقص أو غير صالح"
                : string.Empty,
        };
    }

    private void RebuildRisks(DashboardSnapshot snapshot)
    {
        LevelBreakdown? level = FindSelectedLevel(snapshot);
        string cutoffLabel = snapshot.AgeRiskCohort?.Policy.CompulsorySchoolingMaxAge
            is null or LevelAgePolicy.DefaultCompulsorySchoolingMaxAge
                ? "ضمن السن الإلزامي"
                : "ضمن الحد المبلّغ المضبوط";
        Replace(Risks, snapshot.Risks
            .Where(cohort => !cohort.IsAgeRisk || level is null || level.CanonicalLevelKey is not null)
            .Select(cohort =>
        {
            if (!cohort.IsAgeRisk || level is null)
            {
                return cohort;
            }

            int count = level.OverAgeRiskCount + level.OverAgeCriticalCount;
            int width = level.TotalStudents == 0
                ? 0
                : (int)Math.Round(count * 100d / level.TotalStudents, MidpointRounding.AwayFromZero);
            return cohort with
            {
                Value = count,
                WidthPercent = width,
                WithinCompulsoryAgeCount = level.AtRiskWithinCompulsoryAgeCount,
                Note = $"{level.AtRiskWithinCompulsoryAgeCount} منهم {cutoffLabel}",
            };
        }));
        OnPropertyChanged(nameof(AgeRisk));
        OnPropertyChanged(nameof(AgeRiskRateText));
        OnPropertyChanged(nameof(MobilityRisks));
        OnPropertyChanged(nameof(MobilityStatusText));
        OnPropertyChanged(nameof(AreAllRisksZero));
        OnPropertyChanged(nameof(ShowZeroRiskDetails));
    }

    private void RebuildSubjectRatios(IReadOnlyList<SubjectRatio> currentRatios, int currentScopeTotalStudents)
    {
        Replace(SubjectRatios, BuildSubjectRatios(currentRatios, currentScopeTotalStudents));
        SubjectCountSummaryText = currentRatios.Count > 0
            ? $"إجمالي المواد المدرسة: {currentRatios.Count} مواد"
            : "توزيع المواد الدراسية";
        OnPropertyChanged(nameof(HasRatioData));
    }

    private LevelBreakdown? FindSelectedLevel(DashboardSnapshot snapshot) => IsLevelFiltered
        ? snapshot.LevelBreakdowns.FirstOrDefault(l => string.Equals(l.LevelCode, SelectedLevel, StringComparison.OrdinalIgnoreCase))
        : null;

    private void RebuildAgeBars()
    {
        IReadOnlyList<AgeBucket> ages = GetCurrentAges();
        LevelAgePolicy policy = _lastSnapshot?.AgeRiskCohort?.Policy ?? LevelAgePolicy.Default;
        LevelBreakdown? level = _lastSnapshot is { } snapshot ? FindSelectedLevel(snapshot) : null;
        int? expectedAge = level?.ExpectedAge;
        string cutoffText = policy.CompulsorySchoolingMaxAge == LevelAgePolicy.DefaultCompulsorySchoolingMaxAge
            ? $"السن الإلزامي حتى {policy.CompulsorySchoolingMaxAge} سنة"
            : $"حد الإبلاغ المضبوط: {policy.CompulsorySchoolingMaxAge} سنة";
        NormalAgeRangeText = expectedAge.HasValue
            ? $"العمر المعياري للمستوى: {expectedAge} سنة · {cutoffText}"
            : $"الأعمار مصنفة حسب مستوى كل تلميذ · {cutoffText}";

        List<BarPair> bars = BuildAgeBars(
            ages,
            new AgeBarBuildOptions(
                ShowAgePercentages,
                AgeGenderFilter,
                policy,
                expectedAge,
                _lastSnapshot?.AgeRiskCohort is null));
        Replace(AgeBars, bars);
        OnPropertyChanged(nameof(HasAgeData));

        OverAgeCount = level is not null
            ? level.OverAgeRiskCount + level.OverAgeCriticalCount
            : _lastSnapshot?.AgeRiskCohort?.AtRiskStudents.Count
                ?? ages.Sum(a => a.RiskCount + a.CriticalCount);

        int count = AgeGenderFilter switch
        {
            "males" => ages.Sum(a => a.Males),
            "females" => ages.Sum(a => a.Females),
            _ => ages.Sum(a => a.Males + a.Females),
        };
        double weighted = AgeGenderFilter switch
        {
            "males" => ages.Sum(a => a.Age * (double)a.Males),
            "females" => ages.Sum(a => a.Age * (double)a.Females),
            _ => ages.Sum(a => a.Age * (double)(a.Males + a.Females)),
        };
        AverageAgeText = count > 0
            ? $"متوسط السن: {Math.Round(weighted / count, 1, MidpointRounding.AwayFromZero):0.#} سنة"
            : "متوسط السن: —";

        if (SelectedAgeBar is not null)
        {
            SelectedAgeBar = AgeBars.FirstOrDefault(b => b.Age == SelectedAgeBar.Age);
        }
    }

    private IReadOnlyList<AgeBucket> GetCurrentAges()
    {
        if (_lastSnapshot is null)
        {
            return [];
        }

        return IsLevelFiltered ? FindSelectedLevel(_lastSnapshot)?.Ages ?? [] : _lastSnapshot.Ages;
    }

    private void SetAgeGenderFilter(string? filter)
    {
        string target = string.IsNullOrWhiteSpace(filter) ? "all" : filter.Trim().ToLowerInvariant();
        if (target != "all" && target != "males" && target != "females")
        {
            target = "all";
        }
        if (AgeGenderFilter == target)
        {
            return;
        }
        AgeGenderFilter = target;
        RebuildAgeBars();
    }

    private void ToggleAgePercentages()
    {
        ShowAgePercentages = !ShowAgePercentages;
        RebuildAgeBars();
    }

    private void ToggleExpandZeroRiskCards()
    {
        ExpandZeroRiskCards = !ExpandZeroRiskCards;
    }

    private void SelectAgeBar(BarPair? bar)
    {
        SelectedAgeBar = bar;
    }

    private void ClearSelectedAgeBar()
    {
        SelectedAgeBar = null;
    }

    private void SelectLevel(string? levelCode)
    {
        string target = string.IsNullOrWhiteSpace(levelCode) ? "all" : levelCode.Trim();
        if (string.Equals(SelectedLevel, target, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(target, "all", StringComparison.OrdinalIgnoreCase))
        {
            SelectedLevel = "all";
        }
        else
        {
            SelectedLevel = target;
        }
        ReapplyCurrentSnapshot();
    }

    private void ResetLevelFilter()
    {
        SelectedLevel = "all";
        ReapplyCurrentSnapshot();
    }

    private static (string Label, RiskLevel Level) GetCrowdingBadge(double avgPerClass)
    {
        if (avgPerClass > 36)
        {
            return ($"معدل {avgPerClass:0.#} تلميذ/قسم (اكتظاظ مرتفع)", RiskLevel.Critical);
        }
        if (avgPerClass >= 32)
        {
            return ($"معدل {avgPerClass:0.#} تلميذ/قسم (كثافة متوسطة)", RiskLevel.Warning);
        }
        return ($"معدل {avgPerClass:0.#} تلميذ/قسم (معيار مثالي)", RiskLevel.Stable);
    }

    private sealed record AgeBarBuildOptions(
        bool ShowPercentages,
        string GenderFilter,
        LevelAgePolicy Policy,
        int? ExpectedAge,
        bool UseCompulsoryFallback);

    private static List<BarPair> BuildAgeBars(
        IReadOnlyList<AgeBucket> ages,
        AgeBarBuildOptions options)
    {
        double max = Math.Max(ages.Select(a => Math.Max(a.Males, a.Females)).DefaultIfEmpty(0).Max(), 1);
        int totalStudentsAllAges = ages.Sum(a => a.Males + a.Females);
        int maxTotalInBucket = ages.Select(a => a.Males + a.Females).DefaultIfEmpty(0).Max();

        return ages.Select(bucket =>
            BuildAgeBar(bucket, max, totalStudentsAllAges, maxTotalInBucket, options)).ToList();
    }

    private static BarPair BuildAgeBar(
        AgeBucket bucket,
        double maxGenderCount,
        int totalStudentsAllAges,
        int maxTotalInBucket,
        AgeBarBuildOptions options)
    {
        int totalInBucket = bucket.Males + bucket.Females;
        bool isPeak = totalInBucket > 0 && totalInBucket == maxTotalInBucket;
        bool classified = bucket.RiskCount + bucket.CriticalCount > 0;
        bool isOverAge = classified || (options.UseCompulsoryFallback
            && bucket.Age > options.Policy.CompulsorySchoolingMaxAge
            && bucket.RiskCount == 0
            && bucket.CriticalCount == 0);
        int sharePercent = totalStudentsAllAges > 0
            ? (int)Math.Round(totalInBucket * 100d / totalStudentsAllAges, MidpointRounding.AwayFromZero)
            : 0;
        string percentText = $"{sharePercent}%";

        string valueText = options.ShowPercentages
            ? percentText
            : options.GenderFilter switch
            {
                "males" => bucket.Males.ToString(CultureInfo.CurrentCulture),
                "females" => bucket.Females.ToString(CultureInfo.CurrentCulture),
                _ => $"{bucket.Males} / {bucket.Females}",
            };

        return new BarPair(
            $"{bucket.Age} سنة",
            valueText,
            Height(bucket.Males, maxGenderCount),
            Height(bucket.Females, maxGenderCount),
            $"ذكور: {bucket.Males}",
            $"إناث: {bucket.Females}",
            $"{bucket.Age} سنة: {bucket.Males} ذكور، {bucket.Females} إناث")
        {
            Age = bucket.Age,
            Males = bucket.Males,
            Females = bucket.Females,
            PercentText = percentText,
            IsPeak = isPeak,
            IsOverAge = isOverAge,
            ShowFirst = options.GenderFilter != "females",
            ShowSecond = options.GenderFilter != "males",
            LegalStatus = DescribeAgeBucket(bucket, options.Policy, options.ExpectedAge, isPeak),
        };
    }

    private static string DescribeAgeBucket(
        AgeBucket bucket, LevelAgePolicy policy, int? expectedAge, bool isPeak)
    {
        int compulsoryCutoff = policy.CompulsorySchoolingMaxAge;
        bool configuredCutoff = compulsoryCutoff != LevelAgePolicy.DefaultCompulsorySchoolingMaxAge;
        string withinLabel = configuredCutoff
            ? "ضمن الحد المبلّغ المضبوط"
            : "ضمن السن الإلزامي للتمدرس";
        string pastLabel = configuredCutoff
            ? "فوق الحد المبلّغ المضبوط"
            : "فوق سن التمدرس الإلزامي";
        string statutory = bucket.Age switch
        {
            < LevelAgePolicy.CompulsorySchoolingMinAge => "دون سن بداية التمدرس الإلزامي",
            var age when age <= compulsoryCutoff => $"{withinLabel} (≤ {compulsoryCutoff})",
            _ => $"{pastLabel} (> {compulsoryCutoff})",
        };
        string level = expectedAge.HasValue
            ? (bucket.Age - expectedAge.Value) switch
            {
                var gap when gap >= policy.CriticalGapYears => $"فارق عمري حرج (+{gap})",
                var gap when gap >= policy.RiskGapYears => $"فارق عمري يستدعي المواكبة (+{gap})",
                _ => "ضمن النطاق العمري للمستوى",
            }
            : "مصنف وفق المستوى الفردي";
        if (bucket.RiskCount + bucket.CriticalCount > 0)
        {
            return $"{statutory} · منهم {bucket.RiskCount} خطر و{bucket.CriticalCount} حرج · {level}";
        }

        return isPeak ? $"{statutory} (الذروة) · {level}" : $"{statutory} · {level}";
    }

    private async Task OpenAgeRiskStudentsAsync(RiskCohort? cohort, CancellationToken ct)
    {
        if (_navigation is null || cohort is not { IsAgeRisk: true })
        {
            return;
        }

        string? canonicalLevel = _lastSnapshot is { } snapshot
            ? FindSelectedLevel(snapshot)?.CanonicalLevelKey
            : null;
        await _navigation.NavigateAsync(
            "students-list",
            new StudentsListNavigationRequest(
                SchoolYear, CycleCode, canonicalLevel, "risk_or_critical"),
            ct).ConfigureAwait(true);
    }

    private static List<SubjectRatioItem> BuildSubjectRatios(
        IReadOnlyList<SubjectRatio> ratios,
        int scopeTotalStudents)
    {
        double maxRatio = Math.Max(ratios.Select(r => r.Ratio).DefaultIfEmpty(0).Max(), 1);
        int maxStudents = Math.Max(
            scopeTotalStudents > 0 ? scopeTotalStudents : ratios.Select(r => r.StudentCount).DefaultIfEmpty(0).Max(),
            1);

        return ratios.Select(r =>
        {
            string teachersLabel = r.TeacherCount == 1 ? "أستاذ واحد" : $"{r.TeacherCount} أساتذة";
            string sectionsLabel = r.SectionCount switch
            {
                0 => string.Empty,
                1 => "قسم واحد",
                2 => "قسمان",
                <= 10 => $"{r.SectionCount} أقسام",
                _ => $"{r.SectionCount} قسماً",
            };
            string sectionsAndTeachers = string.IsNullOrEmpty(sectionsLabel)
                ? teachersLabel
                : $"{sectionsLabel} • {teachersLabel}";

            string totalPerTeacherText = $"{r.Ratio} تلميذ/أستاذ";
            string femalesPerTeacherText = $"{r.FemaleRatio} تلميذة/أستاذ";

            int sharePct = r.StudentSharePercent > 0
                ? r.StudentSharePercent
                : (r.StudentCount > 0 ? Math.Min((int)Math.Round(r.StudentCount * 100d / maxStudents, MidpointRounding.AwayFromZero), 100) : 0);

            string studentsShareText = r.StudentCount > 0
                ? $"{sharePct}% ({r.StudentCount} تلميذ)"
                : totalPerTeacherText;
            string genderBreakdownText = r.StudentCount > 0
                ? $"{r.MaleStudents} ذكور • {r.FemaleStudents} إناث"
                : femalesPerTeacherText;

            double totalPercent = Math.Min(Math.Round(r.Ratio * 100d / maxRatio, 1, MidpointRounding.AwayFromZero), 100);
            double femalePercent = Math.Min(Math.Round(r.FemaleRatio * 100d / maxRatio, 1, MidpointRounding.AwayFromZero), 100);
            string primaryMetric = totalPerTeacherText;
            string secondaryMetric = r.StudentCount > 0 ? studentsShareText : femalesPerTeacherText;

            (string statusLabel, RiskLevel loadLevel) = r.Ratio switch
            {
                > 350 => ("كثافة مرتفعة", RiskLevel.Critical),
                >= 240 => ("كثافة متوسطة", RiskLevel.Warning),
                _ => ("تغطية متوازنة", RiskLevel.Stable),
            };

            return new SubjectRatioItem(
                r.Subject,
                teachersLabel,
                totalPerTeacherText,
                femalesPerTeacherText,
                totalPercent,
                femalePercent)
            {
                SectionsAndTeachersLabel = sectionsAndTeachers,
                PrimaryMetricText = primaryMetric,
                SecondaryMetricText = secondaryMetric,
                StudentsShareText = studentsShareText,
                GenderBreakdownText = genderBreakdownText,
                StatusLabel = statusLabel,
                LoadLevel = loadLevel,
            };
        }).ToList();
    }

    private static double Height(int value, double max) =>
        value <= 0 ? 0 : Math.Max(value / max * MaxBarHeight, MinVisibleBarHeight);

    private static void Replace<T>(ObservableCollection<T> target, IEnumerable<T> items)
    {
        target.Clear();
        foreach (T item in items)
        {
            target.Add(item);
        }
    }
}
