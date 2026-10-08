// M13: dashboard KPIs + charts data (index.html). Chart rendering is the view's
// job (LiveCharts2 per §9.2 default); this VM exposes async-loaded series with
// busy/empty states and never touches the DB thread directly.
using System.Collections.ObjectModel;
using Pencil2.App.Timetable;

namespace Pencil2.App.Dashboard;

public sealed record KpiTile(string TitleKey, double Value, string? DeltaKey);
public sealed record ChartSeries(string TitleKey, IReadOnlyList<double> Values, IReadOnlyList<string> Labels);

public sealed class DashboardViewModel : ObservableObject
{
    private readonly IDashboardQuery _query;
    private bool _isBusy;

    public DashboardViewModel(IDashboardQuery query)
    {
        _query = query;
        RefreshCommand = new AsyncRelayCommand(RefreshAsync, () => !IsBusy);
    }

    public ObservableCollection<KpiTile> Kpis { get; } = new();
    public ObservableCollection<ChartSeries> Series { get; } = new();

    public string SchoolYear { get; set; } = string.Empty;
    public string? CycleCode { get; set; }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (Set(ref _isBusy, value))
            {
                RefreshCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public AsyncRelayCommand RefreshCommand { get; }

    private async Task RefreshAsync(CancellationToken ct)
    {
        IsBusy = true;
        try
        {
            var snapshot = await _query.GetSnapshotAsync(SchoolYear, CycleCode, ct).ConfigureAwait(true);
            Kpis.Clear();
            foreach (var kpi in snapshot.Kpis)
            {
                Kpis.Add(kpi);
            }

            Series.Clear();
            foreach (var series in snapshot.Series)
            {
                Series.Add(series);
            }
        }
        finally
        {
            IsBusy = false;
        }
    }
}

public sealed record DashboardSnapshot(
    IReadOnlyList<KpiTile> Kpis,
    IReadOnlyList<ChartSeries> Series);

public interface IDashboardQuery
{
    Task<DashboardSnapshot> GetSnapshotAsync(
        string schoolYear, string? cycleCode, CancellationToken ct = default);
}
