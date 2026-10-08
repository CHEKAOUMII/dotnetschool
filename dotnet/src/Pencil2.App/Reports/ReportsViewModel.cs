// M12 + H1: reports UI (catalog -> preview -> PDF/print). Validates required
// fields fail-closed before rendering. Spec: reports-forms.html,
// reports-certificates.html, main/reports/**.
using System.Collections.ObjectModel;
using Pencil2.App.Timetable;
using Pencil2.Infrastructure.Reporting;

namespace Pencil2.App.Reports;

public sealed class ReportsViewModel : ObservableObject
{
    private readonly IReportRenderer _renderer;
    private ReportDefinition? _selected;
    private bool _isBusy;
    private string _statusKey = "Reports_SelectDocument";

    public ReportsViewModel(IReportRenderer renderer)
    {
        _renderer = renderer;
        Definitions = new ObservableCollection<ReportDefinition>(ReportCatalog.All);
        RenderCommand = new AsyncRelayCommand(RenderAsync, () => !IsBusy && Selected is not null);
    }

    public ObservableCollection<ReportDefinition> Definitions { get; }

    public ReportDefinition? Selected
    {
        get => _selected;
        set
        {
            if (Set(ref _selected, value))
            {
                RenderCommand.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>Field values keyed by ReportDefinition.RequiredFields entries.</summary>
    public Dictionary<string, object?> FieldValues { get; } = new();

    public string SchoolYear { get; set; } = string.Empty;
    public string? CycleCode { get; set; }

    public byte[]? LastPdf { get; private set; }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (Set(ref _isBusy, value))
            {
                RenderCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string StatusKey
    {
        get => _statusKey;
        private set => Set(ref _statusKey, value);
    }

    public AsyncRelayCommand RenderCommand { get; }

    private async Task RenderAsync(CancellationToken ct)
    {
        if (Selected is null)
        {
            return;
        }

        IsBusy = true;
        try
        {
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
        finally
        {
            IsBusy = false;
        }
    }
}
