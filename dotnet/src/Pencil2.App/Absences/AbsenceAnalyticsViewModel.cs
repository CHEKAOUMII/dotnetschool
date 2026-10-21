using System.ComponentModel;
using System.Runtime.CompilerServices;
using Pencil2.App.Navigation;
using Pencil2.Application.Absences;
using Pencil2.Domain.Absences;

namespace Pencil2.App.Absences;

/// <summary>
/// Absence-analytics page model: totals + ratio buckets (half-open [min,max),
/// with the legacy max−0.01 band ladder available for continuous scales).
/// The cycle is resolved by the service from the session actor.
/// </summary>
public sealed class AbsenceAnalyticsViewModel : INotifyPropertyChanged, IPageActivation
{
    private readonly AbsenceService _service;
    private readonly ISchoolYearProvider? _schoolYears;

    private string _schoolYear = string.Empty;
    private AbsenceStatsDto? _stats;
    private IReadOnlyList<AnalyticsBand> _ratioBuckets = [];

    public AbsenceAnalyticsViewModel(AbsenceService service, ISchoolYearProvider? schoolYears = null)
    {
        _service = service;
        _schoolYears = schoolYears;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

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
        set { _schoolYear = value; OnPropertyChanged(); }
    }

    public AbsenceStatsDto? Stats
    {
        get => _stats;
        private set { _stats = value; OnPropertyChanged(); }
    }

    public IReadOnlyList<AnalyticsBand> RatioBuckets
    {
        get => _ratioBuckets;
        private set { _ratioBuckets = value; OnPropertyChanged(); }
    }

    public async Task RefreshAsync(CancellationToken ct = default)
    {
        Stats = await _service.GetStatsAsync(SchoolYear, ct).ConfigureAwait(true);
        var summary = await _service.GetSummaryByStudentAsync(SchoolYear, ct).ConfigureAwait(true);
        double total = Stats.TotalHours;
        RatioBuckets = AbsenceAnalytics.BucketRatios(
            summary.Select(s => total > 0 ? s.TotalHours / total * 100.0 : 0));
    }

    public double AttendanceRate(double expectedHours) =>
        AbsenceAnalytics.AttendanceRate(Stats?.TotalHours ?? 0, expectedHours);

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
