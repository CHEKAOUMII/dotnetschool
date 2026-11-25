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

public sealed record ReportCatalogItem(
    ReportDefinition Definition,
    string Title,
    string PageSizeLabel)
{
    public string Id => Definition.Id;
    public string TitleKey => Definition.TitleKey;
    public ReportPageSize PageSize => Definition.PageSize;
    public bool UsesLetterhead => Definition.UsesLetterhead;
    public override string ToString() => Title;
}

public sealed class ReportsViewModel : PageViewModel, IPageActivation
{
    private readonly IReportRenderer _renderer;
    private readonly ISchoolYearProvider? _schoolYears;
    private readonly ICycleProvider? _cycles;
    private readonly ILocalizer _localizer;
    private readonly IAsyncRelayCommand _renderCommand;
    private ReportDefinition? _selected;
    private string _statusKey = "Reports_SelectDocument";

    public ReportsViewModel(
        IReportRenderer renderer,
        ICommandErrorSink errors,
        ISchoolYearProvider? schoolYears = null,
        ICycleProvider? cycles = null,
        ILocalizer? localizer = null)
        : base(errors)
    {
        _renderer = renderer;
        _schoolYears = schoolYears;
        _cycles = cycles;
        _localizer = localizer ?? new ResxLocalizer();
        Definitions = new ObservableCollection<ReportDefinition>(ReportCatalog.All);
        LocalizedDefinitions = new ObservableCollection<ReportCatalogItem>(
            ReportCatalog.All.Select(d => new ReportCatalogItem(
                d,
                ResolveLocalizedKey(d.TitleKey),
                FormatPageSize(d.PageSize))));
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
    public ObservableCollection<ReportCatalogItem> LocalizedDefinitions { get; }

    public ReportDefinition? Selected
    {
        get => _selected;
        set
        {
            if (SetProperty(ref _selected, value))
            {
                OnPropertyChanged(nameof(SelectedItem));
            }
        }
    }

    public ReportCatalogItem? SelectedItem
    {
        get => _selected is null
            ? null
            : LocalizedDefinitions.FirstOrDefault(item =>
                ReferenceEquals(item.Definition, _selected)
                || string.Equals(item.Id, _selected.Id, StringComparison.OrdinalIgnoreCase));
        set => Selected = value?.Definition;
    }

    /// <summary>Field values keyed by ReportDefinition.RequiredFields entries.</summary>
    public Dictionary<string, object?> FieldValues { get; } = new();

    public string SchoolYear { get; set; } = string.Empty;
    public string? CycleCode { get; set; }

    public byte[]? LastPdf { get; private set; }

    public string StatusKey
    {
        get => _statusKey;
        private set
        {
            if (SetProperty(ref _statusKey, value))
            {
                OnPropertyChanged(nameof(StatusText));
            }
        }
    }

    public string StatusText => ResolveLocalizedKey(_statusKey);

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

    private string ResolveLocalizedKey(string key) =>
        _localizer.TryGetString(key, out string localized)
            ? localized
            : FallbackArabic(key) ?? _localizer.GetString(key);

    private static string FormatPageSize(ReportPageSize pageSize) => pageSize switch
    {
        ReportPageSize.A4Landscape => "A4 أفقي",
        _ => "A4 عمودي",
    };

    private static string? FallbackArabic(string key) => key switch
    {
        "Reports_SelectDocument" => "اختر وثيقة من القائمة لإنشاء التقرير.",
        "Reports_MissingFields" => "بعض المعطيات المطلوبة لإصدار هذه الوثيقة غير مكتملة.",
        "Reports_Rendered" => "تم إنشاء التقرير بنجاح.",
        "Report_Semester" => "بيان نقط الدورة",
        "Report_Transcript" => "بيان النقط العام",
        "Report_AttendanceCertificate" => "شهادة مدرسية",
        "Report_AbsenceNotice" => "إشعار بالغياب",
        "Report_CorrespondenceOut" => "مراسلة صادرة",
        "Report_ExamInvitation" => "استدعاء للحراسة",
        "Report_ExamAttendance" => "ورقة الحضور للامتحان",
        "Report_ClassList" => "لائحة القسم",
        "Report_TimetableTeacher" => "استعمال زمن الأستاذ",
        "Report_TimetableClass" => "استعمال زمن القسم",
        _ => null,
    };
}
