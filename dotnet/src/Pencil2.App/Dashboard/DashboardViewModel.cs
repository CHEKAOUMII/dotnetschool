// Home page view-model (index.html "Student Journey"). Exposes ready-to-bind bar
// geometry and summary text; the view stays declarative. Loads asynchronously with
// busy/empty/error states and never touches the DB thread directly. The shell
// re-navigates on school-year / cycle change, so no event subscription is needed.
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Errors;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Navigation;
using Pencil2.Domain.Common;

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
    double FemalePercent);

public sealed record LevelBreakdownItem(
    string LevelCode,
    string Name,
    string ClassesText,
    int TotalStudents,
    int SharePercent,
    string ShareText,
    string AvgPerClassText,
    string GenderBreakdownText,
    bool IsSelected);

public sealed class DashboardViewModel : PageViewModel, IPageActivation
{
    public const double MaxBarHeight = 142;
    private const double MinVisibleBarHeight = 8;
    private const string LoadErrorMessage = "تعذر تحميل بيانات مسار الطالب. حاول مرة أخرى.";

    private readonly IDashboardQuery _query;
    private readonly ISchoolYearProvider _years;
    private readonly ICycleProvider _cycles;
    private readonly IAsyncRelayCommand _refreshCommand;

    private DashboardSnapshot? _lastSnapshot;
    private bool _isLoaded;
    private string _schoolYear = string.Empty;
    private string _cycleCode = string.Empty;
    private string? _errorMessage;

    private string _totalText = "—";
    private string _activeText = "—";
    private string _sectionsText = "—";
    private string _totalFoot = "المسجلون في الموسم الحالي";
    private string _activeFoot = "المواظبون على الدراسة";
    private string _sectionsFoot = "موزعون على المستويات";

    private string _selectedLevel = "all";
    private string _selectedLevelLabel = "جميع المستويات";
    private string _lastUpdatedText = "تم التحديث الآن";

    private int _malesCount;
    private int _femalesCount;
    private int _femalePercentage;
    private int _malePercentage;
    private string _genderCountsSummary = "—";
    private string _enrollmentRateBadge = "التحاق —";
    private string _unjoinedSummary = "0 غير ملتحقين";
    private string _genderBalanceText = "—";
    private string _genderBalanceSubtext = "—";
    private string _femalesLegendText = "● إناث: 0 (0%)";
    private string _malesLegendText = "● ذكور: 0 (0%)";

    private string _ageGenderFilter = "all";
    private bool _showAgePercentages;
    private string _averageAgeText = "متوسط السن: —";
    private string _peakAgeSummaryText = "توزيع الفئات العمرية القانونية ومؤشرات المواكبة";
    private BarPair? _selectedAgeBar;

    private int _seasonProgressPercent = 55;
    private string _seasonProgressText = "55%";

    public DashboardViewModel(
        IDashboardQuery query, ISchoolYearProvider years, ICycleProvider cycles,
        ICommandErrorSink errors)
        : base(errors)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(years);
        ArgumentNullException.ThrowIfNull(cycles);
        _query = query;
        _years = years;
        _cycles = cycles;
        _refreshCommand = GuardedCommand(ct => RefreshAsync(ct), () => !IsBusy);
        RefreshCommand = _refreshCommand;

        SetAgeGenderFilterCommand = new RelayCommand<string?>(SetAgeGenderFilter);
        ToggleAgePercentagesCommand = new RelayCommand(ToggleAgePercentages);
        SelectAgeBarCommand = new RelayCommand<BarPair?>(SelectAgeBar);
        ClearSelectedAgeBarCommand = new RelayCommand(ClearSelectedAgeBar);
        SelectLevelCommand = new RelayCommand<string?>(SelectLevel);
        ResetLevelFilterCommand = new RelayCommand(ResetLevelFilter);
    }

    public ObservableCollection<BarPair> AgeBars { get; } = new();
    public ObservableCollection<BarPair> RatioBars { get; } = new();
    public ObservableCollection<SubjectRatioItem> SubjectRatios { get; } = new();
    public ObservableCollection<RiskCohort> Risks { get; } = new();
    public ObservableCollection<Milestone> Milestones { get; } = new();
    public ObservableCollection<LevelBreakdownItem> Levels { get; } = new();

    public ICommand RefreshCommand { get; }

    public IRelayCommand<string?> SetAgeGenderFilterCommand { get; }
    public IRelayCommand ToggleAgePercentagesCommand { get; }
    public IRelayCommand<BarPair?> SelectAgeBarCommand { get; }
    public IRelayCommand ClearSelectedAgeBarCommand { get; }
    public IRelayCommand<string?> SelectLevelCommand { get; }
    public IRelayCommand ResetLevelFilterCommand { get; }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is null or nameof(IsBusy))
        {
            _refreshCommand.NotifyCanExecuteChanged();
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
    public bool HasRatioData => RatioBars.Count > 0 || SubjectRatios.Count > 0;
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
                OnPropertyChanged(nameof(IsLevelFiltered));
            }
        }
    }

    public string SelectedLevelLabel
    {
        get => _selectedLevelLabel;
        private set => SetProperty(ref _selectedLevelLabel, value);
    }

    public bool IsLevelFiltered => !string.Equals(SelectedLevel, "all", StringComparison.Ordinal);

    public string LastUpdatedText
    {
        get => _lastUpdatedText;
        private set => SetProperty(ref _lastUpdatedText, value);
    }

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

    public string PeakAgeSummaryText
    {
        get => _peakAgeSummaryText;
        private set => SetProperty(ref _peakAgeSummaryText, value);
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

    public bool AreAllRisksZero => Risks.Count > 0 && Risks.All(r => r.Value == 0);

    public string RiskHeaderBadgeText => AreAllRisksZero
        ? "✓ استقرار تام (0 حالات حرجة)"
        : "تنبيهات اليقظة التربوية";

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

            // Microsoft.Data.Sqlite "async" calls run synchronously, so the
            // query is pushed to the thread pool to keep the UI responsive;
            // the continuation returns to the UI thread before Apply().
            string year = SchoolYear;
            string cycle = CycleCode;
            DashboardSnapshot snapshot = await Task.Run(() => _query.GetSnapshotAsync(year, cycle, ct), ct)
                .ConfigureAwait(true);
            Apply(snapshot);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var error = DescribeError(ex);
            ErrorMessage = error.Kind == ErrorKind.Expected ? error.Message : LoadErrorMessage + error.ReferenceSuffix;
        }
        finally
        {
            IsLoaded = true;
        }
    }

    private void Apply(DashboardSnapshot snapshot)
    {
        _lastSnapshot = snapshot;

        Replace(Risks, snapshot.Risks);
        Replace(Milestones, snapshot.Milestones);
        OnPropertyChanged(nameof(AreAllRisksZero));
        OnPropertyChanged(nameof(RiskHeaderBadgeText));

        ReapplyCurrentSnapshot();
    }

    private void ReapplyCurrentSnapshot()
    {
        if (_lastSnapshot is null)
        {
            return;
        }

        DashboardSnapshot snapshot = _lastSnapshot;
        JourneySummary s = snapshot.Summary;

        int total;
        int active;
        int sections;
        int levelsCount;
        int average;
        int males;
        int females;

        if (string.Equals(SelectedLevel, "all", StringComparison.OrdinalIgnoreCase))
        {
            SelectedLevelLabel = "جميع المستويات";
            total = s.Total;
            active = s.Active;
            sections = s.Sections;
            levelsCount = s.Levels;
            average = s.AveragePerSection;
            males = snapshot.Males > 0 || snapshot.Females > 0
                ? snapshot.Males
                : snapshot.Ages.Sum(a => a.Males);
            females = snapshot.Males > 0 || snapshot.Females > 0
                ? snapshot.Females
                : snapshot.Ages.Sum(a => a.Females);

            TotalFoot = total > 0
                ? $"موزعون على {sections} {(sections == 1 ? "قسم" : "أقسام")}"
                : "المسجلون في الموسم الحالي";
            ActiveFoot = total > 0 ? $"معدل {average} تلميذ/قسم" : "المواظبون على الدراسة";
            SectionsFoot = levelsCount > 0
                ? $"في {levelsCount} {(levelsCount == 1 ? "مستوى" : "مستويات")}"
                : "موزعون على المستويات";
        }
        else
        {
            LevelBreakdown? match = snapshot.LevelBreakdowns.FirstOrDefault(l =>
                string.Equals(l.LevelCode, SelectedLevel, StringComparison.OrdinalIgnoreCase));

            if (match is not null)
            {
                SelectedLevelLabel = match.Name;
                total = match.TotalStudents;
                active = match.TotalStudents;
                sections = match.Classes;
                levelsCount = 1;
                average = (int)Math.Round(match.AvgPerClass, MidpointRounding.AwayFromZero);
                males = match.Males;
                females = match.Females;

                TotalFoot = total > 0
                    ? $"موزعون على {sections} {(sections == 1 ? "قسم" : "أقسام")}"
                    : "المسجلون في الموسم الحالي";
                ActiveFoot = total > 0 ? $"معدل {match.AvgPerClass:0.#} تلميذ/قسم" : "المواظبون على الدراسة";
                SectionsFoot = $"المستوى: {match.Name}";
            }
            else
            {
                SelectedLevel = "all";
                ReapplyCurrentSnapshot();
                return;
            }
        }

        TotalText = total.ToString(CultureInfo.CurrentCulture);
        ActiveText = active.ToString(CultureInfo.CurrentCulture);
        SectionsText = sections.ToString(CultureInfo.CurrentCulture);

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
        EnrollmentRateBadge = total > 0 && active == total
            ? "التحاق 100%"
            : total > 0
                ? $"التحاق {(int)Math.Round(active * 100d / total, MidpointRounding.AwayFromZero)}%"
                : "التحاق —";

        int unjoined = snapshot.Risks.FirstOrDefault(r => r.Level == RiskLevel.Warning)?.Value ?? 0;
        UnjoinedSummary = $"{unjoined} غير ملتحقين";

        GenderBalanceText = $"{FemalePercentage}%";
        GenderBalanceSubtext = $"إناث ({FemalesCount})";
        FemalesLegendText = $"● إناث: {FemalesCount} ({FemalePercentage}%)";
        MalesLegendText = $"● ذكور: {MalesCount} ({MalePercentage}%)";

        var levelItems = snapshot.LevelBreakdowns.Select(l =>
        {
            bool isSelected = string.Equals(l.LevelCode, SelectedLevel, StringComparison.OrdinalIgnoreCase);
            string classesText = l.Classes == 1 ? "قسم واحد" : $"{l.Classes} أقسام";
            string shareText = $"{l.SharePercent}% من الإجمالي";
            string avgText = $"معدل {l.AvgPerClass:0.#} تلميذ/قسم";
            string genderText = $"{l.Males} ذكور • {l.Females} إناث";
            return new LevelBreakdownItem(
                l.LevelCode,
                l.Name,
                classesText,
                l.TotalStudents,
                l.SharePercent,
                shareText,
                avgText,
                genderText,
                isSelected);
        }).ToList();
        Replace(Levels, levelItems);
        OnPropertyChanged(nameof(HasLevelsData));

        Replace(RatioBars, BuildRatioBars(snapshot.Ratios));
        Replace(SubjectRatios, BuildSubjectRatios(snapshot.Ratios));
        OnPropertyChanged(nameof(HasRatioData));

        RebuildAgeBars();
    }

    private void RebuildAgeBars()
    {
        IReadOnlyList<AgeBucket> ages = GetCurrentAges();
        Replace(AgeBars, BuildAgeBars(ages, ShowAgePercentages, AgeGenderFilter));
        OnPropertyChanged(nameof(HasAgeData));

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

        if (!string.Equals(SelectedLevel, "all", StringComparison.OrdinalIgnoreCase))
        {
            LevelBreakdown? match = _lastSnapshot.LevelBreakdowns.FirstOrDefault(l =>
                string.Equals(l.LevelCode, SelectedLevel, StringComparison.OrdinalIgnoreCase));
            if (match?.Ages is not null)
            {
                return match.Ages;
            }
        }

        return _lastSnapshot.Ages;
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

    private static List<BarPair> BuildAgeBars(
        IReadOnlyList<AgeBucket> ages,
        bool showAgePercentages = false,
        string ageGenderFilter = "all")
    {
        double max = Math.Max(ages.Select(a => Math.Max(a.Males, a.Females)).DefaultIfEmpty(0).Max(), 1);
        int totalStudentsAllAges = ages.Sum(a => a.Males + a.Females);
        int maxTotalInBucket = ages.Select(a => a.Males + a.Females).DefaultIfEmpty(0).Max();

        bool showFirst = ageGenderFilter != "females";
        bool showSecond = ageGenderFilter != "males";

        return ages.Select(a =>
        {
            int totalInBucket = a.Males + a.Females;
            bool isPeak = totalInBucket > 0 && totalInBucket == maxTotalInBucket;
            int sharePercent = totalStudentsAllAges > 0
                ? (int)Math.Round(totalInBucket * 100d / totalStudentsAllAges, MidpointRounding.AwayFromZero)
                : 0;
            string percentText = $"{sharePercent}%";

            string valueText;
            if (showAgePercentages)
            {
                valueText = percentText;
            }
            else
            {
                valueText = ageGenderFilter switch
                {
                    "males" => a.Males.ToString(CultureInfo.CurrentCulture),
                    "females" => a.Females.ToString(CultureInfo.CurrentCulture),
                    _ => $"{a.Males} / {a.Females}",
                };
            }

            string legalStatus = DetermineLegalStatus(a.Age, isPeak);

            return new BarPair(
                $"{a.Age} سنة",
                valueText,
                Height(a.Males, max),
                Height(a.Females, max),
                $"ذكور: {a.Males}",
                $"إناث: {a.Females}",
                $"{a.Age} سنة: {a.Males} ذكور، {a.Females} إناث")
            {
                Age = a.Age,
                Males = a.Males,
                Females = a.Females,
                PercentText = percentText,
                IsPeak = isPeak,
                ShowFirst = showFirst,
                ShowSecond = showSecond,
                LegalStatus = legalStatus,
            };
        }).ToList();
    }

    private static string DetermineLegalStatus(int age, bool isPeak)
    {
        if (age <= 14)
        {
            return isPeak ? "السن القانوني (الذروة)" : "السن القانوني";
        }
        return age switch
        {
            15 => "تأخر بسنة واحدة",
            16 => "تأخر دراسي",
            17 => "تأخر دراسي ملحوظ",
            _ => "فئة تتطلب مواكبة",
        };
    }

    private static List<BarPair> BuildRatioBars(IReadOnlyList<SubjectRatio> ratios)
    {
        double max = Math.Max(ratios.Select(r => r.Ratio).DefaultIfEmpty(0).Max(), 1);
        return ratios.Select(r => new BarPair(
            r.Subject,
            $"{r.Ratio} / {r.FemaleRatio}",
            Height(r.Ratio, max),
            Height(r.FemaleRatio, max),
            $"المجموع: {r.Ratio} لكل أستاذ",
            $"إناث: {r.FemaleRatio} لكل أستاذ",
            $"{r.Subject}: المجموع {r.Ratio} لكل أستاذ، إناث {r.FemaleRatio} لكل أستاذ — {r.TeacherCount} أستاذ")).ToList();
    }

    private static List<SubjectRatioItem> BuildSubjectRatios(IReadOnlyList<SubjectRatio> ratios)
    {
        double maxRatio = Math.Max(ratios.Select(r => r.Ratio).DefaultIfEmpty(0).Max(), 1);
        return ratios.Select(r =>
        {
            string teachersLabel = r.TeacherCount == 1 ? "أستاذ واحد" : $"{r.TeacherCount} أساتذة";
            string totalPerTeacherText = $"{r.Ratio} تلميذ/أستاذ";
            string femalesPerTeacherText = $"{r.FemaleRatio} تلميذة/أستاذ";
            double totalPercent = Math.Min(Math.Round(r.Ratio * 100d / maxRatio, 1, MidpointRounding.AwayFromZero), 100);
            double femalePercent = Math.Min(Math.Round(r.FemaleRatio * 100d / maxRatio, 1, MidpointRounding.AwayFromZero), 100);
            return new SubjectRatioItem(
                r.Subject,
                teachersLabel,
                totalPerTeacherText,
                femalesPerTeacherText,
                totalPercent,
                femalePercent);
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
