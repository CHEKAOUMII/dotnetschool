using System.Windows.Input;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Navigation;
using Pencil2.Application.Absences;
using Pencil2.Domain.Absences;

namespace Pencil2.App.Absences;

/// <summary>
/// Absence-analytics page model: totals + ratio buckets (half-open [min,max),
/// with the legacy max−0.01 band ladder available for continuous scales).
/// The cycle is resolved by the service from the session actor.
/// </summary>
public sealed class AbsenceAnalyticsViewModel : PageViewModel, IPageActivation
{
    private readonly AbsenceService _service;
    private readonly ISchoolYearProvider? _schoolYears;

    private string _schoolYear = string.Empty;
    private AbsenceStatsDto? _stats;
    private IReadOnlyList<AnalyticsBand> _ratioBuckets = [];

    public AbsenceAnalyticsViewModel(
        AbsenceService service, ICommandErrorSink errors, ISchoolYearProvider? schoolYears = null)
        : base(errors)
    {
        _service = service;
        _schoolYears = schoolYears;
        RefreshCommand = GuardedCommand(ct => RefreshAsync(ct));
    }

    public ICommand RefreshCommand { get; }

    /// <summary>H2: the page was permanently empty; it now seeds the active year and loads.</summary>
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

        if (string.IsNullOrWhiteSpace(SchoolYear))
        {
            return;
        }

        await RefreshAsync(ct).ConfigureAwait(true);
    }

    public string SchoolYear
    {
        get => _schoolYear;
        set => SetProperty(ref _schoolYear, value);
    }

    public AbsenceStatsDto? Stats
    {
        get => _stats;
        private set
        {
            if (SetProperty(ref _stats, value))
            {
                OnPropertyChanged(nameof(IsEmpty));
            }
        }
    }

    public IReadOnlyList<AnalyticsBand> RatioBuckets
    {
        get => _ratioBuckets;
        private set
        {
            if (SetProperty(ref _ratioBuckets, value))
            {
                OnPropertyChanged(nameof(IsEmpty));
            }
        }
    }

    // RatioBuckets always carries the six default bands, so "no data" means all
    // bands are empty as well as the top-absentee table.
    public bool IsEmpty => Stats is null
        || (Stats.TopAbsentees.Count == 0 && RatioBuckets.All(b => b.Count == 0));

    public async Task RefreshAsync(CancellationToken ct = default)
    {
        using IDisposable busy = BeginBusy();
        AbsenceStatsDto stats = await _service.GetStatsAsync(SchoolYear, ct).ConfigureAwait(true);
        var summary = await _service.GetSummaryByStudentAsync(SchoolYear, ct).ConfigureAwait(true);
        double total = stats.TotalHours;
        IReadOnlyList<AnalyticsBand> buckets = AbsenceAnalytics.BucketRatios(
            summary.Select(s => total > 0 ? s.TotalHours / total * 100.0 : 0));
        Stats = stats;
        RatioBuckets = buckets;
    }

    public double AttendanceRate(double expectedHours) =>
        AbsenceAnalytics.AttendanceRate(Stats?.TotalHours ?? 0, expectedHours);
}
