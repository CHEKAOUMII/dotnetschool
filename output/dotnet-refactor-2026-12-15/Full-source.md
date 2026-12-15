# Full refactored C# source

## dotnet/src/Pencil2.App/Dashboard/DashboardViewModel.cs

```csharp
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
            ErrorSink, _ => ExportReportAsync(), () => !IsBusy && !HasError && _lastSnapshot is not null);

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

    private async Task ExportReportAsync()
    {
        var picker = new Microsoft.Win32.SaveFileDialog
        {
            FileName = $"مسار الطالب {SchoolYear.Replace('/', '-')}.csv",
            Filter = "CSV (*.csv)|*.csv",
            DefaultExt = ".csv",
        };
        if (picker.ShowDialog() == true)
        {
            await File.WriteAllTextAsync(picker.FileName, BuildReportCsv(), new UTF8Encoding(true));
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
```

## dotnet/src/Pencil2.App/Grades/Documents/ExamPaperTrackingPrintService.cs

```csharp
using System.Globalization;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using Pencil2.App.Common.Documents;
using Pencil2.Application.SettingsMin;
using Pencil2.UI.Theming;

namespace Pencil2.App.Grades.Documents;

public interface IExamPaperTrackingPrintService
{
    Task PrintAsync(ExamPaperTrackingDocumentSnapshot snapshot, CancellationToken ct = default);
}

public sealed class FlowDocumentExamPaperTrackingPrintService : IExamPaperTrackingPrintService
{
    private readonly ISchoolIdentityStore? _identityStore;

    public FlowDocumentExamPaperTrackingPrintService(ISchoolIdentityStore? identityStore = null)
    {
        _identityStore = identityStore;
    }

    public async Task PrintAsync(ExamPaperTrackingDocumentSnapshot snapshot, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ct.ThrowIfCancellationRequested();

        DocumentBrandingSnapshot? branding = await FlowDocumentPrintHelper.ResolveBrandingAsync(
            snapshot.ToPdfMetadata(),
            _identityStore,
            ct).ConfigureAwait(true);

        FlowDocument document = BuildDocument(snapshot with { Branding = branding });
        FlowDocumentPrintHelper.PrintWithDialog(document, snapshot.DocumentTitle);
    }

    internal static FlowDocument BuildDocument(ExamPaperTrackingDocumentSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        string date = FlowDocumentPrintHelper.FormatArabicDate(snapshot.CapturedAt);
        FontFamily font = FlowDocumentPrintHelper.ResolveDocumentFont();

        FlowDocument document = FlowDocumentPrintHelper.CreateDocument(font, fontSize: 11, pagePadding: 36);
        FlowDocumentPrintHelper.AddLetterhead(document, snapshot.Branding, snapshot.DocumentSchoolYear);
        AddHeading(document, snapshot, date);
        document.Blocks.Add(BuildTable(snapshot, font));
        FlowDocumentPrintHelper.AddApprovalFooter(
            document, snapshot.Branding, snapshot.CapturedAt, snapshot.ShowSeal, includeBrandingShowSeal: true);
        return document;
    }

    private static void AddHeading(FlowDocument document, ExamPaperTrackingDocumentSnapshot snapshot, string date)
    {
        document.Blocks.Add(FlowDocumentPrintHelper.CenteredParagraph(
            snapshot.DocumentTitle, 18, FontWeights.Bold, 4));
        document.Blocks.Add(FlowDocumentPrintHelper.CenteredParagraph(
            $"سنة الوثيقة: {snapshot.DocumentSchoolYear}   |   السلك: {snapshot.CycleLabel}   |   {snapshot.SemesterLabel}   |   التاريخ: {date}",
            11, FontWeights.Normal, 4));
        document.Blocks.Add(FlowDocumentPrintHelper.CenteredParagraph(
            $"نطاق التصفية: {snapshot.FilterContext}", 10, FontWeights.Normal, 6));
        document.Blocks.Add(FlowDocumentPrintHelper.CenteredParagraph(
            $"المتوقع: {snapshot.Kpis.ExpectedCount}   |   المتوصل به: {snapshot.Kpis.ReceivedCount}   |   في الانتظار: {snapshot.Kpis.PendingCount}   |   الصفوف: {snapshot.Rows.Length}",
            11, FontWeights.SemiBold, 10));
    }

    private static Table BuildTable(ExamPaperTrackingDocumentSnapshot snapshot, FontFamily font)
    {
        int examColumns = snapshot.MaxExamColumns;
        Table table = FlowDocumentPrintHelper.CreateTable(BuildColumnWidths(examColumns));
        FlowDocumentPrintHelper.AddHeaderRow(
            table, ThemeBrushes.Get("Pencil.SurfaceAlt", Colors.WhiteSmoke), BuildHeaderCells(examColumns, font));

        TableRowGroup body = new();
        for (int i = 0; i < snapshot.Rows.Length; i++)
        {
            body.Rows.Add(BuildRow(snapshot.Rows[i], i + 1, examColumns, font));
        }

        table.RowGroups.Add(body);
        return table;
    }

    private static List<GridLength> BuildColumnWidths(int examColumns)
    {
        List<GridLength> widths =
        [
            FlowDocumentPrintHelper.FixedWidth(28),
            FlowDocumentPrintHelper.StarWidth(1.6),
            FlowDocumentPrintHelper.StarWidth(1.2),
            FlowDocumentPrintHelper.FixedWidth(76),
            FlowDocumentPrintHelper.FixedWidth(86),
        ];
        for (int i = 0; i < examColumns; i++)
        {
            widths.Add(FlowDocumentPrintHelper.FixedWidth(64));
        }

        widths.Add(FlowDocumentPrintHelper.StarWidth(1.2));
        return widths;
    }

    private static List<TableCell> BuildHeaderCells(int examColumns, FontFamily font)
    {
        List<TableCell> headerCells =
        [
            FlowDocumentPrintHelper.HeaderCell("#", font),
            FlowDocumentPrintHelper.HeaderCell("الأستاذ", font),
            FlowDocumentPrintHelper.HeaderCell("المادة", font),
            FlowDocumentPrintHelper.HeaderCell("القسم", font),
            FlowDocumentPrintHelper.HeaderCell("المستوى", font),
        ];
        for (int i = 1; i <= examColumns; i++)
        {
            headerCells.Add(FlowDocumentPrintHelper.HeaderCell($"ف{i}", font));
        }

        headerCells.Add(FlowDocumentPrintHelper.HeaderCell("ملاحظات", font));
        return headerCells;
    }

    private static TableRow BuildRow(ExamPaperTrackingReportRow row, int rowNumber, int examColumns, FontFamily font)
    {
        TableRow tableRow = new();
        tableRow.Cells.Add(FlowDocumentPrintHelper.BodyCell(rowNumber.ToString(CultureInfo.InvariantCulture), font, centered: true));
        tableRow.Cells.Add(FlowDocumentPrintHelper.BodyCell(row.TeacherName, font, centered: false));
        tableRow.Cells.Add(FlowDocumentPrintHelper.BodyCell(row.SubjectLabel, font, centered: false));
        tableRow.Cells.Add(FlowDocumentPrintHelper.BodyCell(row.Section, font, centered: true));
        tableRow.Cells.Add(FlowDocumentPrintHelper.BodyCell(row.LevelLabel, font, centered: true));
        for (int column = 0; column < examColumns; column++)
        {
            string status = column < row.ExamStatuses.Length ? row.ExamStatuses[column] : "-";
            tableRow.Cells.Add(FlowDocumentPrintHelper.BodyCell(status, font, centered: true));
        }

        string note = string.IsNullOrWhiteSpace(row.Note) ? "—" : row.Note;
        tableRow.Cells.Add(FlowDocumentPrintHelper.BodyCell(note, font, centered: false));
        return tableRow;
    }
}
```

## dotnet/src/Pencil2.Application/StageRules/Packages/RulePackageValidationContext.cs

```csharp
// Pencil2 — explicit destination/catalog context for package validation (ticket 10).
// The codec never trusts embedded catalogs: the caller supplies the destination
// school year/cycle and the canonical catalog codes allowed for it (typically read
// from the live lookup catalogs). Mismatch fails before any publication.
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Grading;

namespace Pencil2.Application.StageRules.Packages;

/// <summary>One concrete level/stream association in the destination catalog.</summary>
public sealed record RulePackageLevelStreamAssociation(string LevelCode, string StreamCode);

/// <summary>
/// Destination + catalog scope for validating one package. Level/stream codes are
/// matched case-insensitively and re-emitted with the catalog's spelling; '*' is the
/// only sentinel and is never a catalog code. Subjects have no wildcard. Concrete
/// level/stream associations must come from the destination's current catalog rules.
/// </summary>
public sealed record RulePackageValidationContext(
    string SchoolYear,
    string CycleCode,
    IReadOnlyCollection<string> LevelCodes,
    IReadOnlyCollection<string> StreamCodes,
    IReadOnlyCollection<string> SubjectCodes,
    IReadOnlyCollection<RulePackageLevelStreamAssociation> LevelStreams)
{
    /// <summary>Canonical level code from the destination catalog, or null when unknown.</summary>
    public string? CanonicalLevel(string code) => Canonical(LevelCodes, code);

    /// <summary>Canonical stream code from the destination catalog, or null when unknown.</summary>
    public string? CanonicalStream(string code) => Canonical(StreamCodes, code);

    /// <summary>Canonical subject code from the catalog, or null when unknown.</summary>
    public string? CanonicalSubject(string code) => Canonical(SubjectCodes, code);

    internal bool ContainsLevelStream(string level, string stream) =>
        LevelStreams.Any(pair =>
            string.Equals(pair.LevelCode, level, StringComparison.OrdinalIgnoreCase)
            && string.Equals(pair.StreamCode, stream, StringComparison.OrdinalIgnoreCase));

    private static string? Canonical(IReadOnlyCollection<string> catalog, string code)
    {
        foreach (string entry in catalog)
        {
            if (string.Equals(entry, code, StringComparison.OrdinalIgnoreCase))
            {
                return entry;
            }
        }

        return null;
    }
}

/// <summary>Programmer-error checks for caller-supplied contexts; throws ArgumentException.</summary>
internal static class RulePackageContextGuard
{
    public static void Validate(RulePackageValidationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (string.IsNullOrWhiteSpace(context.SchoolYear)
            || !IsWellFormedSchoolYear(context.SchoolYear))
        {
            throw new ArgumentException(
                "The validation destination requires a school year in 'YYYY/YYYY' format with consecutive years (e.g. '2026/2027').",
                nameof(context));
        }

        string cycle = context.CycleCode?.Trim() ?? string.Empty;
        if (!CycleCodes.IsKnown(cycle))
        {
            throw new ArgumentException(
                $"The validation destination requires a known cycle code; '{context.CycleCode}' is not supported.",
                nameof(context));
        }

        CheckCatalog(context.LevelCodes, nameof(context.LevelCodes), nameof(context));
        CheckCatalog(context.StreamCodes, nameof(context.StreamCodes), nameof(context));
        CheckCatalog(context.SubjectCodes, nameof(context.SubjectCodes), nameof(context));
        ArgumentNullException.ThrowIfNull(context.LevelStreams);
        foreach (RulePackageLevelStreamAssociation pair in context.LevelStreams)
        {
            if (context.CanonicalLevel(pair.LevelCode) is null
                || context.CanonicalStream(pair.StreamCode) is null)
            {
                throw new ArgumentException("A level/stream association references an unknown catalog code.", nameof(context));
            }
        }
    }

    internal static bool IsWellFormedSchoolYear(string schoolYear)
    {
        try
        {
            (int startYear, int endYear) = SchoolYearCalendar.ParseYears(schoolYear.Trim());
            return startYear >= 1 && endYear <= 9999;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static void CheckCatalog(IReadOnlyCollection<string>? catalog, string name, string contextParameterName)
    {
        ArgumentNullException.ThrowIfNull(catalog, name);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string? entry in catalog)
        {
            if (string.IsNullOrWhiteSpace(entry))
            {
                throw new ArgumentException($"The '{name}' catalog contains a blank code.", contextParameterName);
            }

            if (entry.Contains(RulePackageFormat.Wildcard, StringComparison.Ordinal))
            {
                throw new ArgumentException(
                    $"The '{name}' catalog contains the '*' sentinel; the codec owns wildcard handling and catalogs carry real codes only.",
                    contextParameterName);
            }

            if (entry != entry.Trim() || !seen.Add(entry))
            {
                throw new ArgumentException($"The '{name}' catalog contains an untrimmed or duplicate code.", contextParameterName);
            }
        }
    }
}
```

## dotnet/src/Pencil2.Application/Timetable/TimetableSlots.cs

```csharp
// M7: slot-to-time maps + consecutive-slot merge. Spec: Electron js/utils.js
// (MORNING_HOUR_MAP, AFTERNOON_HOUR_MAP, CONSECUTIVE_SLOT_MAP) and
// js/shared/timetable-view.js (ttBuildSlotLookup). DB is the SSOT; these maps
// are presentation + merge helpers only.
namespace Pencil2.Application.Timetable;

public enum DayPeriod
{
    Morning,
    Afternoon
}

public static class TimetableSlots
{
    public static readonly IReadOnlyDictionary<string, string> MorningHourMap =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["H1"] = "08:30-09:30",
            ["H2"] = "09:30-10:30",
            ["H3"] = "10:30-11:30",
            ["H4"] = "11:30-12:30",
        };

    public static readonly IReadOnlyDictionary<string, string> AfternoonHourMap =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["H1"] = "14:30-15:30",
            ["H2"] = "15:30-16:30",
            ["H3"] = "16:30-17:30",
            ["H4"] = "17:30-18:30",
        };

    /// <summary>Consecutive-slot chain used for merging (flat h1..h8 form).</summary>
    public static readonly IReadOnlyDictionary<string, string> ConsecutiveSlotMap =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["h1"] = "h2",
            ["h2"] = "h3",
            ["h3"] = "h4",
            ["h5"] = "h6",
            ["h6"] = "h7",
            ["h7"] = "h8",
        };

    /// <summary>
    /// Time label for a slot key. The Electron timetable stores afternoon hours with the
    /// global h5..h8 keys (PERIOD_MAP in js/utils.js), so those map to the afternoon
    /// labels regardless of the passed period; h1..h4 keep the per-period mapping used by
    /// the per-period timetable editor (H1..H4 within morning or afternoon).
    /// </summary>
    public static string SlotLabel(string key, DayPeriod period)
    {
        string slot = key?.Trim() ?? string.Empty;
        if (slot.Length >= 2
            && (slot[0] is 'h' or 'H')
            && char.IsAsciiDigit(slot[1])
            && slot[1] - '0' is >= 5 and <= 8)
        {
            string afternoonKey = string.Concat("H", (char)('0' + (slot[1] - '0' - 4)));
            if (AfternoonHourMap.TryGetValue(afternoonKey, out string? afternoon))
            {
                return afternoon;
            }
        }

        var map = period == DayPeriod.Afternoon ? AfternoonHourMap : MorningHourMap;
        return map.TryGetValue(slot, out string? label) ? label : slot;
    }

    /// <summary>
    /// Merge consecutive lessons with identical (time, section) into single blocks,
    /// preserving the Electron `{time, section}` merge quirk (rules/timetable.md).
    /// </summary>
    public static IReadOnlyList<MergedBlock> MergeConsecutive(IEnumerable<LessonCell> lessons)
    {
        var ordered = lessons
            .OrderBy(l => l.DayIndex)
            .ThenBy(l => l.Period)
            .ThenBy(l => l.SlotOrder);

        List<MergedBlock> merged = [];
        foreach (LessonCell lesson in ordered)
        {
            var last = merged.Count > 0 ? merged[^1] : null;
            if (last is not null && CanExtend(last, lesson))
            {
                last.Extend(lesson.SlotKey);
            }
            else
            {
                merged.Add(new MergedBlock(lesson));
            }
        }

        return merged;
    }

    private static bool CanExtend(MergedBlock block, LessonCell lesson) =>
        block.DayIndex == lesson.DayIndex
        && block.Period == lesson.Period
        && block.Section == lesson.Section
        && block.Subject == lesson.Subject
        && block.TeacherKey == lesson.TeacherKey
        && block.Room == lesson.Room
        && ConsecutiveSlotMap.TryGetValue(block.LastSlotKey, out string? expected)
        && string.Equals(expected, lesson.SlotKey, StringComparison.OrdinalIgnoreCase);
}

public sealed record LessonCell(
    int DayIndex,
    DayPeriod Period,
    string SlotKey,
    int SlotOrder,
    string Section,
    string Subject,
    string TeacherKey,
    string? Room,
    string? CanonicalClassName = null,
    string? Subgroup = null,
    string? OriginalSourceSection = null,
    IReadOnlyList<string>? JointSections = null,
    string? ActivityId = null);

public sealed class MergedBlock
{
    private readonly List<string> _slots = [];

    public MergedBlock(LessonCell first)
    {
        DayIndex = first.DayIndex;
        Period = first.Period;
        Section = first.Section;
        Subject = first.Subject;
        TeacherKey = first.TeacherKey;
        Room = first.Room;
        _slots.Add(first.SlotKey);
    }

    public int DayIndex { get; }
    public DayPeriod Period { get; }
    public string Section { get; }
    public string Subject { get; }
    public string TeacherKey { get; }
    public string? Room { get; }
    public IReadOnlyList<string> SlotKeys => _slots;
    public string LastSlotKey => _slots[^1];
    public int DurationHours => _slots.Count;

    public void Extend(string slotKey) => _slots.Add(slotKey);
}
```

## dotnet/src/Pencil2.Infrastructure/Repositories/EfRosterArchiveStore.cs

```csharp
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Students;
using Pencil2.Domain.Students;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Infrastructure.Repositories;

internal sealed class EfRosterArchiveStore(AmbientDbScope db) : IRosterArchiveStore
{
    public async Task<RosterArchivePage> ListStudentsAsync(
        string schoolYear, string cycleCode, RosterListScope scope, CancellationToken ct)
    {
        await using DbContextLease lease = db.Lease();
        IQueryable<Student> query = lease.Context.Students.AsNoTracking()
            .Where(student => student.SchoolYear == schoolYear && student.CycleCode == cycleCode);
        query = scope == RosterListScope.Archived
            ? query.Where(student => student.ArchivedAt != null)
            : query.Where(student => student.ArchivedAt == null);
        List<RosterArchiveCandidate> students = await ProjectStudents(
                query.OrderBy(student => student.FullName).ThenBy(student => student.Id))
            .ToListAsync(ct).ConfigureAwait(false);
        return new RosterArchivePage(true, students);
    }

    public async Task<RosterArchivePage> ListTeachersAsync(
        string schoolYear, string cycleCode, RosterListScope scope, CancellationToken ct)
    {
        await using DbContextLease lease = db.Lease();
        Pencil2DbContext context = lease.Context;
        IQueryable<int> affiliated = context.TeacherCycleAffiliations
            .Where(row => row.SchoolYear == schoolYear && row.CycleCode == cycleCode)
            .Select(row => row.TeacherId);
        IQueryable<Teacher> query = context.Teachers.AsNoTracking()
            .Where(teacher => teacher.SchoolYear == schoolYear && affiliated.Contains(teacher.Id));
        query = scope == RosterListScope.Archived
            ? query.Where(teacher => teacher.ArchivedAt != null)
            : query.Where(teacher => teacher.ArchivedAt == null);
        List<RosterArchiveCandidate> teachers = await query
            .OrderBy(teacher => teacher.FullName).ThenBy(teacher => teacher.Id)
            .Select(teacher => new RosterArchiveCandidate(
                teacher.Id,
                RosterSubject.Teacher,
                teacher.FullName,
                teacher.Ppr,
                teacher.SchoolYear,
                cycleCode,
                teacher.ArchivedAt,
                teacher.Active))
            .ToListAsync(ct).ConfigureAwait(false);
        return new RosterArchivePage(true, teachers);
    }

    public async Task<RosterArchiveCandidate?> FindStudentByCodeAsync(
        string code, string schoolYear, string cycleCode, CancellationToken ct)
    {
        await using DbContextLease lease = db.Lease();
        IQueryable<Student> query = lease.Context.Students.AsNoTracking()
            .Where(row => row.Code == code
                && row.SchoolYear == schoolYear
                && row.CycleCode == cycleCode
                && row.ArchivedAt != null);
        return await ProjectStudents(query).FirstOrDefaultAsync(ct).ConfigureAwait(false);
    }

    private static IQueryable<RosterArchiveCandidate> ProjectStudents(IQueryable<Student> students) =>
        students.Select(student => new RosterArchiveCandidate(
            student.Id,
            RosterSubject.Student,
            student.FullName,
            student.Code,
            student.SchoolYear,
            student.CycleCode,
            student.ArchivedAt,
            IsActive(student.Status)));

    // The value converter trims legacy stored codes before this comparison.
    private static bool IsActive(StudentStatus status) => status == StudentStatus.Active;

    public Task<RosterArchiveResult> ArchiveStudentAsync(
        RosterArchiveRequest request, DateTime archivedAt, long? actorUserId, CancellationToken ct) =>
        ArchiveAsync(request, archivedAt, student: true, ct);

    public Task<RosterArchiveResult> ArchiveTeacherAsync(
        RosterArchiveRequest request, DateTime archivedAt, long? actorUserId, CancellationToken ct) =>
        ArchiveAsync(request, archivedAt, student: false, ct);

    private async Task<RosterArchiveResult> ArchiveAsync(
        RosterArchiveRequest request, DateTime archivedAt, bool student, CancellationToken ct)
    {
        if (request.Id <= 0 || request.Id > int.MaxValue)
        {
            return new RosterArchiveResult(RosterArchiveStatus.NotFound, request.Id, null, null);
        }

        int id = (int)request.Id;
        await using DbContextLease lease = db.Lease();
        Pencil2DbContext context = lease.Context;
        if (student)
        {
            Student? row = await context.Students.FirstOrDefaultAsync(
                item => item.Id == id && item.SchoolYear == request.SchoolYear && item.CycleCode == request.CycleCode,
                ct).ConfigureAwait(false);
            if (row is null)
            {
                return new RosterArchiveResult(RosterArchiveStatus.NotFound, request.Id, null, null);
            }

            return await StampAsync(context, row, row.ArchivedAt, row.UpdatedAt, archivedAt, request, () => row.ArchivedAt = archivedAt, ct)
                .ConfigureAwait(false);
        }

        Teacher? teacher = await context.Teachers.FirstOrDefaultAsync(
            item => item.Id == id && item.SchoolYear == request.SchoolYear, ct).ConfigureAwait(false);
        if (teacher is null)
        {
            return new RosterArchiveResult(RosterArchiveStatus.NotFound, request.Id, null, null);
        }

        bool affiliated = await context.TeacherCycleAffiliations.AnyAsync(
            row => row.TeacherId == id && row.SchoolYear == request.SchoolYear && row.CycleCode == request.CycleCode,
            ct).ConfigureAwait(false);
        if (!affiliated)
        {
            return new RosterArchiveResult(RosterArchiveStatus.NotFound, request.Id, null, null);
        }

        return await StampAsync(
            context,
            teacher,
            teacher.ArchivedAt,
            teacher.UpdatedAt,
            archivedAt,
            request,
            () => teacher.ArchivedAt = archivedAt,
            ct).ConfigureAwait(false);
    }

    private static async Task<RosterArchiveResult> StampAsync(
        Pencil2DbContext context,
        object row,
        DateTime? alreadyArchived,
        DateTime updatedAt,
        DateTime archivedAt,
        RosterArchiveRequest request,
        Action stamp,
        CancellationToken ct)
    {
        if (alreadyArchived.HasValue)
        {
            return new RosterArchiveResult(RosterArchiveStatus.AlreadyArchived, request.Id, alreadyArchived, updatedAt);
        }

        if (request.ExpectedUpdatedAt is DateTime expected && expected != updatedAt)
        {
            return new RosterArchiveResult(RosterArchiveStatus.Conflict, request.Id, null, updatedAt);
        }

        stamp();
        if (request.ExpectedUpdatedAt is DateTime token)
        {
            context.Entry(row).Property(nameof(Student.UpdatedAt)).OriginalValue = token;
        }

        try
        {
            using (AuditSaveChangesInterceptor.WithReason("أرشفة"))
            using (AuditSaveChangesInterceptor.WithCycle(request.CycleCode))
            {
                await context.SaveChangesAsync(ct).ConfigureAwait(false);
            }
        }
        catch (DbUpdateConcurrencyException)
        {
            return new RosterArchiveResult(RosterArchiveStatus.Conflict, request.Id, null, updatedAt);
        }

        return new RosterArchiveResult(RosterArchiveStatus.Archived, request.Id, archivedAt, archivedAt);
    }
}
```

## dotnet/src/Pencil2.Server/Tenancy/TenantOfficeWatchGate.cs

```csharp
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Contracts;
using Pencil2.Contracts.Tenancy;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Realtime;
using Pencil2.Server.Security;
using Pencil2.Server.Tenancy.Routing;

namespace Pencil2.Server.Tenancy;

/// <summary>Live-authorization seam for one office-watch tick (page capability plus live account state).</summary>
public interface IOfficeWatchLiveAuthorization
{
    Task<bool> IsLiveAsync(OpaqueSessionRecord session, string cycle, string page, CancellationToken ct);
}

/// <summary>
/// One revalidation tick of an office subscription. In tenant mode every tick
/// re-reads the registry live (zero grace, no cached decision): it resolves the
/// pinned tenant by id, refuses a changed access generation or destination,
/// enters that tenant's operation scope, validates the opaque session inside
/// that tenant's own database (so a session issued by another school is simply
/// unknown there, T24), re-checks the live account and page capability, and only
/// then reads the revision fingerprint from the same scoped connection. Any
/// routing, suspension, credential or verification failure ends the stream with
/// the generic watch denial; the client must subscribe anew after re-login
/// (T17/T19). Without a tenant router the gate preserves the original
/// single-school behavior exactly (no school header required, no fallback
/// destination involved).
/// </summary>
public sealed class OfficeWatchGate
{
    private const string DeniedMessage = "Office watch access expired.";

    private readonly IOpaqueSessionStore _sessions;
    private readonly IDbContextFactory<Pencil2DbContext> _database;
    private readonly OfficeRevisionReader _revisions;
    private readonly ITenantOfficeWatchRouter? _tenantRouter;
    private readonly TenantOperationScope? _tenantScope;
    private readonly IOfficeWatchLiveAuthorization? _liveAuthorization;
    private readonly Func<OfficeWatch, string, string, CancellationToken, Task<string>>? _revisionReader;

    public OfficeWatchGate(
        IOpaqueSessionStore sessions,
        IDbContextFactory<Pencil2DbContext> database,
        OfficeRevisionReader revisions,
        ITenantOfficeWatchRouter? tenantRouter = null,
        TenantOperationScope? tenantScope = null,
        IOfficeWatchLiveAuthorization? liveAuthorization = null,
        Func<OfficeWatch, string, string, CancellationToken, Task<string>>? revisionReader = null)
    {
        _sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));
        _database = database ?? throw new ArgumentNullException(nameof(database));
        _revisions = revisions ?? throw new ArgumentNullException(nameof(revisions));
        _tenantRouter = tenantRouter;
        _tenantScope = tenantScope;
        _liveAuthorization = liveAuthorization;
        _revisionReader = revisionReader;
    }

    /// <summary>
    /// Validates the pinned tenant (tenant mode) or the single school (single
    /// mode) and returns the current revision fingerprint plus the pin to carry
    /// into the next tick. Throws a generic <see cref="HubException"/> whenever
    /// access is no longer live; cancellation of the stream itself propagates.
    /// </summary>
    public async Task<(string Revision, TenantOfficeWatchPin? Pin)> TickAsync(
        OfficeWatch target,
        string token,
        string cycle,
        string page,
        string year,
        string? loginCodeNormalized,
        TenantOfficeWatchPin? pinned,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentException.ThrowIfNullOrWhiteSpace(token);
        ArgumentException.ThrowIfNullOrWhiteSpace(cycle);
        ArgumentException.ThrowIfNullOrWhiteSpace(page);
        ArgumentException.ThrowIfNullOrWhiteSpace(year);

        if (_tenantRouter is null)
        {
            await RequireLiveAsync(token, cycle, page, ct).ConfigureAwait(false);
            return (await ReadRevisionAsync(target, year, cycle, ct).ConfigureAwait(false), null);
        }

        // Budget for an in-flight tick and the next registry check within the
        // synthetic five-second closure target. Bound the wait even if a driver
        // takes longer to unwind cancellation. Never publish a late revision.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            var result = await TenantTickAsync(_tenantRouter, target, token, cycle, page, year,
                loginCodeNormalized, pinned, deadline.Token).WaitAsync(deadline.Token).ConfigureAwait(false);
            deadline.Token.ThrowIfCancellationRequested();
            return result;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && deadline.IsCancellationRequested)
        {
            throw new HubException(DeniedMessage);
        }
    }

    private async Task<(string Revision, TenantOfficeWatchPin Pin)> TenantTickAsync(
        ITenantOfficeWatchRouter router, OfficeWatch target, string token, string cycle,
        string page, string year, string? loginCodeNormalized, TenantOfficeWatchPin? pinned,
        CancellationToken ct)
    {
        // Fail closed on a miscomposed tenant host: routing without the operation
        // scope must never fall back to the single-school factories (T01/T19).
        TenantOperationScope tenantScope = _tenantScope
            ?? throw new HubException(DeniedMessage);

        TenantDestination destination;
        TenantOfficeWatchPin pin;
        try
        {
            if (pinned is null)
            {
                string normalizedLoginCode = RequireLoginCode(loginCodeNormalized);
                destination = await router.ResolveAsync(normalizedLoginCode, ct).ConfigureAwait(false);
                pin = TenantOfficeWatchPin.FromDestination(destination, normalizedLoginCode);
            }
            else
            {
                destination = await router.ResolveAsync(pinned.TenantId, ct).ConfigureAwait(false);
                pin = pinned;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (IsRoutingFailure(ex))
        {
            throw new HubException(DeniedMessage);
        }

        if (pinned is not null && !pinned.Matches(destination))
        {
            if (!destination.IsSharedSource)
            {
                await DisposeQuietlyAsync(destination.DataSource).ConfigureAwait(false);
            }

            throw new HubException(DeniedMessage);
        }

        try
        {
            using var operation = tenantScope.Enter(destination, ct);
            await RequireLiveAsync(token, cycle, page, ct).ConfigureAwait(false);
            string revision = await ReadRevisionAsync(target, year, cycle, ct).ConfigureAwait(false);
            return (revision, pin);
        }
        catch (HubException)
        {
            throw;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // Registry/scope/session-store failures inside a tenant tick end the
            // stream generically; details (which may name another tenant's
            // infrastructure) never reach the subscribing client.
            throw new HubException(DeniedMessage);
        }
        finally
        {
            if (!destination.IsSharedSource)
            {
                await DisposeQuietlyAsync(destination.DataSource).ConfigureAwait(false);
            }
        }
    }

    private async Task RequireLiveAsync(string token, string cycle, string page, CancellationToken ct)
    {
        OpaqueSessionRecord? session = await _sessions.ValidateWithoutTouchAsync(token, ct).ConfigureAwait(false);
        if (session is null)
        {
            throw new HubException(DeniedMessage);
        }

        bool live = _liveAuthorization is not null
            ? await _liveAuthorization.IsLiveAsync(session, cycle, page, ct).ConfigureAwait(false)
            : await IsLiveAsync(session, cycle, page, ct).ConfigureAwait(false);
        if (!live)
        {
            throw new HubException(DeniedMessage);
        }
    }

    private async Task<bool> IsLiveAsync(OpaqueSessionRecord session, string cycle, string page, CancellationToken ct)
    {
        ServerContextMiddleware.LiveAuthorization live =
            await ServerContextMiddleware.RefreshLiveAuthorizationAsync(_database, session, ct).ConfigureAwait(false);
        return live.Session is { } user
            && user.AllowedCycles.Contains(cycle, StringComparer.Ordinal)
            && RoleCapabilities.CanViewPage(user.Role, page);
    }

    private Task<string> ReadRevisionAsync(OfficeWatch target, string year, string cycle, CancellationToken ct) =>
        _revisionReader is not null
            ? _revisionReader(target, year, cycle, ct)
            : _revisions.ReadAsync(target, year, cycle, ct);

    private static string RequireLoginCode(string? loginCodeNormalized)
    {
        if (string.IsNullOrWhiteSpace(loginCodeNormalized))
        {
            throw new HubException(DeniedMessage);
        }

        try
        {
            return LoginCode.Normalize(loginCodeNormalized);
        }
        catch (ArgumentException)
        {
            throw new HubException(DeniedMessage);
        }
    }

    private static bool IsRoutingFailure(Exception exception) =>
        exception is TenantNotFoundException
            or TenantNotActiveException
            or TenantRegistryUnavailableException
            or TenantCredentialResolutionException
            or TenantDestinationVerificationException;

    private static async Task DisposeQuietlyAsync(Npgsql.NpgsqlDataSource dataSource)
    {
        try
        {
            await dataSource.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Disposal on a denial path must never mask the denial itself.
        }
    }

    /// <summary>Production adapter over the live fail-closed tenant router.</summary>
    internal sealed class TenantRouterAdapter(TenantRouter router) : ITenantOfficeWatchRouter
    {
        public Task<TenantDestination> ResolveAsync(string loginCode, CancellationToken ct = default) =>
            router.ResolveAsync(loginCode, ct);

        public Task<TenantDestination> ResolveAsync(Guid tenantId, CancellationToken ct = default) =>
            router.ResolveAsync(tenantId, ct);
    }
}
```

## dotnet/tests/Pencil2.Infrastructure.Tests/Students/RosterArchiveAndLetterCorrectionTests.cs

```csharp
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Students;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Repositories;
using Pencil2.Infrastructure.Tests.ImportCenter;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Students;

public sealed class RosterArchiveAndLetterCorrectionTests
{
    private const string Year = "2026/2027";
    private const string Cycle = "qualifiant";
    private static readonly DateOnly WrittenOn = new(2026, 9, 8);

    [Fact]
    public async Task Neon03ArchivedStudentLookupCannotCrossEducationCycle()
    {
        await using ImportBatchTestDatabase db = await ImportBatchTestDatabase.CreateAsync();
        var student = new Student
        {
            Code = "NEON-ARCHIVED-SYNTHETIC",
            FullName = "تلميذ مؤرشف اصطناعي",
            SchoolYear = Year,
            CycleCode = Cycle,
            BirthPlace = "فاس",
            ArchivedAt = new DateTime(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc),
        };
        var currentStudent = new Student
        {
            Code = "NEON-CURRENT-SYNTHETIC",
            FullName = "تلميذ حالي اصطناعي",
            SchoolYear = Year,
            CycleCode = Cycle,
            BirthPlace = "مكناس",
        };
        await using (Pencil2DbContext seed = db.Open())
        {
            seed.Students.AddRange(student, currentStudent);
            await seed.SaveChangesAsync();
            await seed.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE students SET status = {" active "} WHERE id = {student.Id}");
        }

        RosterArchiveService archive = ArchiveService(db);

        RosterArchiveCandidate? sameCycle = await archive.FindStudentByCodeAsync(
            student.Code, Year, Cycle);
        RosterArchiveCandidate? otherCycle = await archive.FindStudentByCodeAsync(
            student.Code, Year, CycleCodes.Collegial);
        RosterArchiveCandidate? current = await archive.FindStudentByCodeAsync(
            currentStudent.Code, Year, Cycle);

        Assert.NotNull(sameCycle);
        Assert.Equal(student.Id, sameCycle!.Id);
        Assert.True(sameCycle.Active);
        Assert.Equal(sameCycle, Assert.Single((await archive.ListStudentsAsync(Year, Cycle, RosterListScope.Archived)).Rows));
        Assert.Null(otherCycle);
        Assert.Null(current);
    }

    [Fact]
    public async Task ArchivingHidesTheCurrentRosterAndKeepsHistoryAndIdentity()
    {
        await using ImportBatchTestDatabase db = await ImportBatchTestDatabase.CreateAsync();
        int studentId;
        int teacherId;
        await using (Pencil2DbContext seed = db.Open())
        {
            var student = new Student
            {
                Code = "A100", FullName = "تلميذ محفوظ", SchoolYear = Year, CycleCode = Cycle, BirthPlace = "فاس",
            };
            var teacher = new Teacher
            {
                FullName = "أستاذ محفوظ", Ppr = "123456", SchoolYear = Year, Active = true,
            };
            seed.Students.Add(student);
            seed.Teachers.Add(teacher);
            await seed.SaveChangesAsync();
            studentId = student.Id;
            teacherId = teacher.Id;
            seed.StudentMovements.Add(new StudentMovement
            {
                StudentId = studentId, SchoolYear = Year, CycleCode = Cycle,
                MovementType = MovementType.Arrival, MovementDate = WrittenOn,
            });
            await seed.SaveChangesAsync();
            seed.Absences.Add(new Absence
            {
                StudentId = studentId, StudentCode = "A100", SchoolYear = Year, CycleCode = Cycle,
                Month = "2026-10", AbsenceType = AbsenceType.Unjustified, Days = 2,
            });
            await seed.SaveChangesAsync();
            seed.Set<EducationSubject>().Add(new EducationSubject { SubjectCode = "MATH", LabelAr = "رياضيات", IsActive = true });
            await seed.SaveChangesAsync();
            seed.Set<GradeRecord>().Add(new GradeRecord
            {
                SchoolYear = Year, CycleCode = Cycle, StudentId = studentId, StudentCode = "A100",
                Subject = "MATH", Grade = 12, Semester = "1",
            });
            await seed.SaveChangesAsync();
            seed.TeacherCycleAffiliations.Add(new TeacherCycleAffiliation
            {
                TeacherId = teacherId, SchoolYear = Year, CycleCode = Cycle,
                Source = AffiliationSource.Manual, IsActive = true,
            });
            await seed.SaveChangesAsync();
            seed.Set<TeacherTeachingAssignment>().Add(new TeacherTeachingAssignment
            {
                TeacherId = teacherId, SchoolYear = Year, CycleCode = Cycle, Source = "manual",
                IsActive = true, Confidence = AssignmentConfidence.Confirmed,
                DecisionSource = AssignmentDecisionSource.ManualAssignment,
            });
            await seed.SaveChangesAsync();
        }

        RosterArchiveService archive = ArchiveService(db);
        RosterArchiveResult studentResult = await archive.ArchiveStudentAsync(new RosterArchiveRequest(studentId, Year, Cycle, null));
        RosterArchiveResult again = await archive.ArchiveStudentAsync(new RosterArchiveRequest(studentId, Year, Cycle, null));
        RosterArchiveResult teacherResult = await archive.ArchiveTeacherAsync(new RosterArchiveRequest(teacherId, Year, Cycle, null));

        Assert.Equal(RosterArchiveStatus.Archived, studentResult.Status);
        Assert.Equal(RosterArchiveStatus.AlreadyArchived, again.Status);
        Assert.Equal(RosterArchiveStatus.Archived, teacherResult.Status);
        Assert.Equal(RosterArchiveStatus.NotFound, (await archive.ArchiveStudentAsync(
            new RosterArchiveRequest(studentId, Year, "college", null))).Status);

        RosterArchiveCandidate archivedTeacher = Assert.Single(
            (await archive.ListTeachersAsync(Year, Cycle, RosterListScope.Archived)).Rows);
        Assert.Equal(teacherId, archivedTeacher.Id);
        Assert.Equal("123456", archivedTeacher.Identifier);
        Assert.True(archivedTeacher.Active);
        Assert.Empty((await archive.ListTeachersAsync(Year, Cycle, RosterListScope.Current)).Rows);
        Assert.Empty((await archive.ListTeachersAsync(Year, CycleCodes.Collegial, RosterListScope.Archived)).Rows);

        var students = new EfStudentRepository(db.Factory, ambient: db.Scope);
        Assert.DoesNotContain(await students.ListByYearAsync(Year, Cycle), row => row.Id == studentId);
        Student? stored = await students.GetByIdAsync(studentId, Cycle);
        Assert.NotNull(stored);
        Assert.Null(stored.DeletedAt);
        Assert.NotNull(stored.ArchivedAt);
        Assert.Equal("تلميذ محفوظ", stored.FullName);

        BulkUpsertResult skipped = await students.UpsertBulkAsync(
            [new StudentBulkUpsert(new Student
            {
                Code = "A100", FullName = "اسم جديد", SchoolYear = Year, CycleCode = Cycle,
            }, null)],
            Cycle);
        Assert.Equal(RosterArchiveCodes.IdentityConflict, Assert.Single(skipped.Skipped).Reason);
        Assert.Equal(studentId, Assert.Single(skipped.Skipped).MatchId);
        await Assert.ThrowsAsync<RosterArchiveException>(() => students.UpdateFieldsAsync(
            studentId, Cycle, new Dictionary<string, object?> { ["full_name"] = "صامت" }));
        await Assert.ThrowsAsync<RosterArchiveException>(() => new EfGradeStore(db.Factory, db.Scope).SaveManyAsync(
            [new GradeRecord
            {
                SchoolYear = Year, CycleCode = Cycle, StudentCode = "A100", Subject = "MATH", Grade = 15, Semester = "1",
            }],
            null));

        var teachers = new EfTeacherRepository(db.Factory, db.Scope);
        Assert.Empty(teachers.ListActiveForCycle(Year, Cycle));
        Teacher? teacherRow = teachers.Find(teacherId);
        Assert.NotNull(teacherRow);
        Assert.True(teacherRow.Active);
        Assert.Null(teacherRow.DeletedAt);
        Assert.NotNull(teacherRow.ArchivedAt);
        Assert.Equal("أستاذ محفوظ", Assert.Single(await new EfAssignmentReviewRepository(db.Factory, db.Scope)
            .ListForTeacherAsync(teacherId, Year)).TeacherName);
        var duplicate = new Teacher { FullName = "آخر", Ppr = "123456", SchoolYear = Year, Active = true };
        var conflict = Assert.Throws<RosterArchiveException>(() => teachers.Add(duplicate));
        Assert.Equal(teacherId, conflict.MatchId);
        Assert.NotNull(conflict.ArchivedAt);

        var imports = new EfTeacherImportStore(db.Factory, db.Scope);
        duplicate.Ppr = " 123456 ";
        var importConflict = await Assert.ThrowsAsync<RosterArchiveException>(() => imports.AddAsync(duplicate));
        Assert.Equal(conflict.MatchId, importConflict.MatchId);
        Assert.Equal(conflict.ArchivedAt, importConflict.ArchivedAt);
        Assert.Equal(conflict.Message, importConflict.Message);

        var archived = new Teacher { Id = teacherId, SchoolYear = Year, FullName = "Archived", Ppr = null };
        Assert.Throws<RosterArchiveException>(() => teachers.Update(archived));
        await Assert.ThrowsAsync<RosterArchiveException>(() => imports.UpdateAsync(archived));

        await using Pencil2DbContext read = db.Open();
        Assert.Null((await read.StudentMovements.SingleAsync()).DeletedAt);
        Assert.Equal(2, (await read.Absences.SingleAsync()).Days);
        Assert.Equal(12, (await read.Set<GradeRecord>().SingleAsync()).Grade);
        Assert.Equal("تلميذ محفوظ", (await read.Students.SingleAsync(row => row.Id == studentId)).FullName);
        var audit = await read.AuditLog.SingleAsync(row =>
            row.Action == AuditAction.Archived
            && row.EntityType == nameof(Student)
            && row.EntityId == studentId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(nameof(Student), audit.EntityType);
        Assert.Equal(Cycle, audit.CycleCode);
        Assert.DoesNotContain("تلميذ محفوظ", audit.AfterJson);
    }

    [Fact]
    public async Task CorrectionReplacesAuthorityAndKeepsTheOriginalDispatch()
    {
        await using ImportBatchTestDatabase db = await ImportBatchTestDatabase.CreateAsync();
        StudentTransfer transfer = LetterTransfer(MovementType.Arrival, "T000000001");
        await using (Pencil2DbContext seed = db.Open())
        {
            seed.StudentTransfers.Add(transfer);
            await seed.SaveChangesAsync();
        }

        SchoolFileCorrespondenceService service = Letters(db);
        Guid batch = await service.PrepareAsync(new SchoolFileLetterRequest(
            Year, MovementType.Arrival, [transfer.Id], "REQ-01", WrittenOn, false));
        DateOnly sent = WrittenOn.AddDays(1);
        await service.RecordDispatchAsync(Year, MovementType.Arrival, batch, "OUT-01", sent);
        SchoolFileLetter original = Assert.Single((await service.ListAsync(Year, MovementType.Arrival)).Letters);

        SchoolFileCorrectionResult corrected = await service.CorrectAsync(new SchoolFileCorrectionRequest(
            Year, MovementType.Arrival, original.Id, original.UpdatedAt, "REQ-02", WrittenOn.AddDays(2)));
        Assert.Equal(SchoolFileCorrectionStatus.Saved, corrected.Status);
        Assert.Equal(original.Id, corrected.SupersedesLetterId);

        SchoolFileCorrespondenceRegister register = await service.ListAsync(Year, MovementType.Arrival);
        SchoolFileLetter previous = Assert.Single(register.Letters, letter => letter.Id == original.Id);
        SchoolFileLetter successor = Assert.Single(register.Letters, letter => letter.Id == corrected.LetterId);
        Assert.False(previous.IsAuthoritative);
        Assert.Equal(sent, previous.DispatchedOn);
        Assert.Equal("OUT-01", previous.DispatchReference);
        Assert.Equal("REQ-01", previous.Reference);
        Assert.True(successor.IsAuthoritative);
        Assert.Equal(SchoolFileLetterIssuanceKind.Correction, successor.IssuanceKind);
        Assert.Equal(original.Id, successor.SupersedesLetterId);
        Assert.Equal("REQ-02", successor.Reference);
        Assert.Null(successor.DispatchedOn);
        Assert.Null(successor.ReceivedOn);
        Assert.Equal(SchoolFileLetterEdition.Correction, register.Versions.Single(version => version.LetterId == successor.Id).Edition);
        await Assert.ThrowsAsync<StudentValidationException>(() => service.RecordDispatchAsync(
            Year, MovementType.Arrival, batch, "OUT-02", sent.AddDays(1)));
        await Assert.ThrowsAsync<StudentValidationException>(() => service.RecordReceiptAsync(
            Year, original.Id, "IN-01", sent.AddDays(1)));

        await service.RecordDispatchAsync(Year, MovementType.Arrival, successor.BatchId, "OUT-02", WrittenOn.AddDays(3));
        Guid renewed = await service.PrepareAsync(new SchoolFileLetterRequest(
            Year, MovementType.Arrival, [transfer.Id], "REQ-03", WrittenOn.AddDays(4), true));
        SchoolFileLetter renewal = Assert.Single((await service.ListAsync(Year, MovementType.Arrival)).Letters, letter => letter.BatchId == renewed);
        Assert.True(renewal.IsAuthoritative);
        Assert.Equal(SchoolFileLetterIssuanceKind.Renewal, renewal.IssuanceKind);
        Assert.Equal(successor.Id, renewal.SupersedesLetterId);
        SchoolFileCorrespondenceRegister afterRenewal = await service.ListAsync(Year, MovementType.Arrival);
        Assert.False(afterRenewal.Letters.Single(letter => letter.Id == successor.Id).IsAuthoritative);
        Assert.Equal(sent, afterRenewal.Letters.Single(letter => letter.Id == original.Id).DispatchedOn);
        Assert.Equal("OUT-01", afterRenewal.Letters.Single(letter => letter.Id == original.Id).DispatchReference);
    }

    [Fact]
    public async Task RepeatedCorrectionConflictsAndAFailedInsertRestoresAuthority()
    {
        await using ImportBatchTestDatabase db = await ImportBatchTestDatabase.CreateAsync();
        StudentTransfer transfer = LetterTransfer(MovementType.Departure, "T000000009");
        await using (Pencil2DbContext seed = db.Open())
        {
            seed.StudentTransfers.Add(transfer);
            await seed.SaveChangesAsync();
        }

        SchoolFileCorrespondenceService first = Letters(db, new AmbientDbScope(db.Factory));
        Guid batch = await first.PrepareAsync(new SchoolFileLetterRequest(
            Year, MovementType.Departure, [transfer.Id], "SEND-01", WrittenOn, false, "EXT-01", WrittenOn.AddDays(-1)));
        int letterId = Assert.Single((await first.ListAsync(Year, MovementType.Departure)).Letters).Id;
        SchoolFileCorrespondenceService second = Letters(db, new AmbientDbScope(db.Factory));
        Task<SchoolFileCorrectionResult>[] races =
        [
            first.CorrectAsync(new SchoolFileCorrectionRequest(Year, MovementType.Departure, letterId, null, "SEND-02", WrittenOn.AddDays(1), "EXT-01", WrittenOn.AddDays(-1))),
            second.CorrectAsync(new SchoolFileCorrectionRequest(Year, MovementType.Departure, letterId, null, "SEND-03", WrittenOn.AddDays(1), "EXT-01", WrittenOn.AddDays(-1))),
        ];
        SchoolFileCorrectionResult[] results = await Task.WhenAll(races);
        Assert.Equal(1, results.Count(result => result.Status == SchoolFileCorrectionStatus.Saved));
        Assert.Equal(1, results.Count(result => result.Status == SchoolFileCorrectionStatus.Conflict));
        await using (Pencil2DbContext read = db.Open())
        {
            Assert.Equal(1, await read.SchoolFileLetters.CountAsync(letter => letter.TransferId == transfer.Id && letter.IsAuthoritative));
        }

        await using ImportBatchTestDatabase failed = await ImportBatchTestDatabase.CreateAsync();
        StudentTransfer other = LetterTransfer(MovementType.Arrival, "T000000010");
        await using (Pencil2DbContext seed = failed.Open())
        {
            seed.StudentTransfers.Add(other);
            await seed.SaveChangesAsync();
            await seed.Database.ExecuteSqlRawAsync("""
                CREATE TRIGGER fail_correction_insert BEFORE INSERT ON school_file_letters
                WHEN NEW.reference = 'FAIL-INSERT'
                BEGIN
                    SELECT RAISE(ABORT, 'forced insert failure');
                END;
                """);
        }

        SchoolFileCorrespondenceService service = Letters(failed);
        await service.PrepareAsync(new SchoolFileLetterRequest(
            Year, MovementType.Arrival, [other.Id], "KEEP-01", WrittenOn, false));
        await service.RecordDispatchAsync(Year, MovementType.Arrival,
            Assert.Single((await service.ListAsync(Year, MovementType.Arrival)).Letters).BatchId, "OUT-09", WrittenOn.AddDays(1));
        SchoolFileLetter kept = Assert.Single((await service.ListAsync(Year, MovementType.Arrival)).Letters);
        await Assert.ThrowsAnyAsync<DbUpdateException>(() => service.CorrectAsync(new SchoolFileCorrectionRequest(
            Year, MovementType.Arrival, kept.Id, kept.UpdatedAt, "FAIL-INSERT", WrittenOn.AddDays(2))));
        await using Pencil2DbContext after = failed.Open();
        SchoolFileLetter restored = await after.SchoolFileLetters.SingleAsync();
        Assert.True(restored.IsAuthoritative);
        Assert.Equal("KEEP-01", restored.Reference);
        Assert.Equal("OUT-09", restored.DispatchReference);
        Assert.Equal(WrittenOn.AddDays(1), restored.DispatchedOn);
    }

    [Fact]
    public async Task RenewalUsesTheAuthoritativeArrivalAndUnresolvedLettersStayUncorrected()
    {
        await using ImportBatchTestDatabase db = await ImportBatchTestDatabase.CreateAsync();
        StudentTransfer transfer = LetterTransfer(MovementType.Arrival, "T000000011");
        await using (Pencil2DbContext seed = db.Open())
        {
            seed.StudentTransfers.Add(transfer);
            await seed.SaveChangesAsync();
        }

        SchoolFileCorrespondenceService service = Letters(db);
        Guid batch = await service.PrepareAsync(new SchoolFileLetterRequest(
            Year, MovementType.Arrival, [transfer.Id], "ARR-01", WrittenOn, false));
        DateOnly sent = WrittenOn.AddDays(1);
        await service.RecordDispatchAsync(Year, MovementType.Arrival, batch, "OUT-11", sent);
        Guid renewed = await service.PrepareAsync(new SchoolFileLetterRequest(
            Year, MovementType.Arrival, [transfer.Id], "ARR-02", sent.AddDays(1), true));
        SchoolFileCorrespondenceRegister register = await service.ListAsync(Year, MovementType.Arrival);
        SchoolFileLetter current = Assert.Single(register.Letters, letter => letter.BatchId == renewed);
        SchoolFileLetter previous = Assert.Single(register.Letters, letter => letter.BatchId == batch);
        Assert.True(current.IsAuthoritative);
        Assert.Null(current.ReceivedOn);
        Assert.False(previous.IsAuthoritative);
        Assert.Equal(sent, previous.DispatchedOn);
        Assert.Empty((await service.ListUnresolvedAsync(Year, MovementType.Arrival)).Transfers);

        await using (Pencil2DbContext edit = db.Open())
        {
            SchoolFileLetter row = await edit.SchoolFileLetters.SingleAsync(letter => letter.Id == current.Id);
            row.IsAuthoritative = false;
            // Ambiguous legacy copies have no inferred predecessor.
            row.SupersedesLetterId = null;
            row.IssuanceKind = SchoolFileLetterIssuanceKind.Initial;
            await edit.SaveChangesAsync();
        }

        SchoolFileCorrectionResult unresolved = await service.CorrectAsync(new SchoolFileCorrectionRequest(
            Year, MovementType.Arrival, current.Id, null, "ARR-03", sent.AddDays(2)));
        Assert.Equal(SchoolFileCorrectionStatus.Unresolved, unresolved.Status);
        Assert.Equal(transfer.Id, Assert.Single((await service.ListUnresolvedAsync(Year, MovementType.Arrival)).Transfers).TransferId);
        Assert.False(await service.AdoptUnresolvedAsync(Year, MovementType.Departure, previous.Id, previous.UpdatedAt));
        Assert.False(await service.AdoptUnresolvedAsync(Year, MovementType.Arrival, previous.Id, previous.UpdatedAt.AddDays(-1)));
        Assert.True(await service.AdoptUnresolvedAsync(Year, MovementType.Arrival, previous.Id, previous.UpdatedAt));
        Assert.Empty((await service.ListUnresolvedAsync(Year, MovementType.Arrival)).Transfers);
        Assert.False(await service.AdoptUnresolvedAsync(Year, MovementType.Arrival, current.Id, current.UpdatedAt));
        Guid manualRenewal = await service.PrepareAsync(new SchoolFileLetterRequest(
            Year, MovementType.Arrival, [transfer.Id], "ARR-04", sent.AddDays(3), true));
        var updated = await service.ListAsync(Year, MovementType.Arrival);
        Assert.Equal(previous.Id, Assert.Single(updated.Letters, letter => letter.BatchId == manualRenewal).SupersedesLetterId);
    }

    private static RosterArchiveService ArchiveService(ImportBatchTestDatabase db)
    {
        var actor = new PrincipalActor();
        var guard = new AcademicWriteGuard(actor, () => PermissiveSchoolYearCalendarSnapshot.Instance, new FixedClock());
        return new RosterArchiveService(new EfRosterArchiveStore(db.Scope), db.Unit, actor, guard, new FixedClock());
    }

    private static SchoolFileCorrespondenceService Letters(ImportBatchTestDatabase db, AmbientDbScope? scope = null)
    {
        AmbientDbScope ambient = scope ?? db.Scope;
        var actor = new PrincipalActor();
        var guard = new AcademicWriteGuard(actor, () => PermissiveSchoolYearCalendarSnapshot.Instance, new FixedClock());
        return new SchoolFileCorrespondenceService(
            new EfSchoolFileLetterStore(ambient), new EfStudentTransferStore(ambient, new EfUnitOfWork(ambient)),
            new EfUnitOfWork(ambient), actor, guard);
    }

    private static StudentTransfer LetterTransfer(MovementType direction, string code) => new()
    {
        StudentCode = code, GivenName = "تلميذ", FamilyName = "تجريبي", CycleCode = Cycle, SchoolYear = Year,
        Direction = direction, TransferDate = WrittenOn.AddDays(-3), TransferType = "تحويل فردي",
        OriginSchool = direction == MovementType.Arrival ? "المؤسسة الأولى" : "مدرسة الاختبار",
        ReceivingSchool = direction == MovementType.Departure ? "مؤسسة الاستقبال" : "مدرسة الاختبار",
    };

    private sealed class PrincipalActor : IActorProvider
    {
        public ActorContext Current { get; } = new(7, Cycle, new HashSet<string> { Roles.Directeur });
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);
    }
}
```
