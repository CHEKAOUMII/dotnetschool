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
    string FirstTip, string SecondTip, string Description);

public sealed class DashboardViewModel : PageViewModel, IPageActivation
{
    public const double MaxBarHeight = 142;
    private const double MinVisibleBarHeight = 8;
    private const string LoadErrorMessage = "تعذر تحميل بيانات مسار الطالب. حاول مرة أخرى.";

    private readonly IDashboardQuery _query;
    private readonly ISchoolYearProvider _years;
    private readonly ICycleProvider _cycles;
    private readonly IAsyncRelayCommand _refreshCommand;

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
    }

    public ObservableCollection<BarPair> AgeBars { get; } = new();
    public ObservableCollection<BarPair> RatioBars { get; } = new();
    public ObservableCollection<RiskCohort> Risks { get; } = new();
    public ObservableCollection<Milestone> Milestones { get; } = new();

    public ICommand RefreshCommand { get; }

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
    public bool HasRatioData => RatioBars.Count > 0;

    public string TotalText { get => _totalText; private set => SetProperty(ref _totalText, value); }
    public string ActiveText { get => _activeText; private set => SetProperty(ref _activeText, value); }
    public string SectionsText { get => _sectionsText; private set => SetProperty(ref _sectionsText, value); }
    public string TotalFoot { get => _totalFoot; private set => SetProperty(ref _totalFoot, value); }
    public string ActiveFoot { get => _activeFoot; private set => SetProperty(ref _activeFoot, value); }
    public string SectionsFoot { get => _sectionsFoot; private set => SetProperty(ref _sectionsFoot, value); }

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
        JourneySummary s = snapshot.Summary;
        TotalText = s.Total.ToString(CultureInfo.CurrentCulture);
        ActiveText = s.Active.ToString(CultureInfo.CurrentCulture);
        SectionsText = s.Sections.ToString(CultureInfo.CurrentCulture);
        TotalFoot = s.Total > 0
            ? $"موزعون على {s.Sections} {(s.Sections == 1 ? "قسم" : "أقسام")}"
            : "المسجلون في الموسم الحالي";
        ActiveFoot = s.Total > 0 ? $"معدل {s.AveragePerSection} تلميذ/قسم" : "المواظبون على الدراسة";
        SectionsFoot = s.Levels > 0
            ? $"في {s.Levels} {(s.Levels == 1 ? "مستوى" : "مستويات")}"
            : "موزعون على المستويات";

        Replace(AgeBars, BuildAgeBars(snapshot.Ages));
        Replace(RatioBars, BuildRatioBars(snapshot.Ratios));
        Replace(Risks, snapshot.Risks);
        Replace(Milestones, snapshot.Milestones);
        OnPropertyChanged(nameof(HasAgeData));
        OnPropertyChanged(nameof(HasRatioData));
    }

    private static List<BarPair> BuildAgeBars(IReadOnlyList<AgeBucket> ages)
    {
        double max = Math.Max(ages.Select(a => Math.Max(a.Males, a.Females)).DefaultIfEmpty(0).Max(), 1);
        return ages.Select(a => new BarPair(
            $"{a.Age} سنة",
            $"{a.Males} / {a.Females}",
            Height(a.Males, max),
            Height(a.Females, max),
            $"ذكور: {a.Males}",
            $"إناث: {a.Females}",
            $"{a.Age} سنة: {a.Males} ذكور، {a.Females} إناث")).ToList();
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
