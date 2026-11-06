// M12 + H1: reports UI (catalog -> preview -> PDF/print). Validates required
// fields fail-closed before rendering. Spec: reports-forms.html,
// reports-certificates.html, main/reports/**.
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.Infrastructure.Reporting;

namespace Pencil2.App.Reports;

public sealed class ReportsViewModel : PageViewModel, IPageActivation
{
    private readonly IReportRenderer _renderer;
    private readonly ISchoolYearProvider? _schoolYears;
    private readonly ICycleProvider? _cycles;
    private readonly IAsyncRelayCommand _renderCommand;
    private ReportDefinition? _selected;
    private string _statusKey = "Reports_SelectDocument";

    public ReportsViewModel(
        IReportRenderer renderer,
        ICommandErrorSink errors,
        ISchoolYearProvider? schoolYears = null,
        ICycleProvider? cycles = null)
        : base(errors)
    {
        _renderer = renderer;
        _schoolYears = schoolYears;
        _cycles = cycles;
        Definitions = new ObservableCollection<ReportDefinition>(ReportCatalog.All);
        _renderCommand = GuardedCommand(ct => RenderAsync(ct), () => !IsBusy && Selected is not null);
        RenderCommand = _renderCommand;
    }

    public async Task ActivateAsync(CancellationToken ct = default)
    {
        if (_schoolYears != null)
        {
            SchoolYear = await _schoolYears.GetActiveAsync(ct).ConfigureAwait(true) ?? string.Empty;
        }

        if (_cycles != null)
        {
            CycleCode = await _cycles.GetActiveAsync(ct).ConfigureAwait(true);
        }

        OnPropertyChanged(nameof(SchoolYear));
        OnPropertyChanged(nameof(CycleCode));
    }

    public ObservableCollection<ReportDefinition> Definitions { get; }

    public ReportDefinition? Selected
    {
        get => _selected;
        set => SetProperty(ref _selected, value);
    }

    /// <summary>Field values keyed by ReportDefinition.RequiredFields entries.</summary>
    public Dictionary<string, object?> FieldValues { get; } = new();

    public string SchoolYear { get; set; } = string.Empty;
    public string? CycleCode { get; set; }

    public byte[]? LastPdf { get; private set; }

    public string StatusKey
    {
        get => _statusKey;
        private set => SetProperty(ref _statusKey, value);
    }

    public ICommand RenderCommand { get; }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is null or nameof(IsBusy) or nameof(Selected))
        {
            _renderCommand.NotifyCanExecuteChanged();
        }
    }

    private async Task RenderAsync(CancellationToken ct)
    {
        if (Selected is null)
        {
            return;
        }

        using IDisposable busy = BeginBusy();
        var data = new ReportData(Selected.Id, new Dictionary<string, object?>(FieldValues), SchoolYear, CycleCode);
        var missing = ReportValidation.MissingFields(data);
        if (missing.Count > 0)
        {
            StatusKey = "Reports_MissingFields";
            return;
        }

        LastPdf = await _renderer.RenderPdfAsync(data, ct).ConfigureAwait(true);
        StatusKey = "Reports_Rendered";
    }
}
