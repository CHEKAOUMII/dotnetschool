// M1 Students — status viewmodel (students-status page).
// Non-active roster + summary cards + bulk status change + Excel export.
// Export columns: code, full_name, section, status, status_date, status_notes;
// sheet «الوضعية الدراسية», file «الوضعية_الدراسية_<tab>_<yyyy-MM-dd>.xlsx».

using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Services;
using Pencil2.App.Services.Pilot;
using Pencil2.App.Navigation;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.Students;
using Pencil2.Domain.Students;

namespace Pencil2.App.Students;

public sealed class StudentsStatusViewModel : PageViewModel, IPageActivation
{
    private readonly StudentQueryService _queries;
    private readonly StudentCommandService _commands;
    private readonly IStudentStatusExcelExporter _exporter;
    private readonly IUserPrompts _prompts;
    private readonly ISchoolYearProvider? _schoolYears;
    private readonly TimeProvider _clock;
    private readonly IAsyncRelayCommand _exportCommand;
    private readonly IAsyncRelayCommand _applyStatusCommand;
    private readonly IPilotStudentManagementGateway? _pilotGateway;

    public StudentsStatusViewModel(
        StudentQueryService queries, StudentCommandService commands,
        IStudentStatusExcelExporter exporter, IUserPrompts prompts,
        ICommandErrorSink errors, IModuleAvailability availability,
        ISchoolYearProvider? schoolYears = null,
        TimeProvider? clock = null,
        INavigationService? navigation = null,
        IPilotStudentManagementGateway? pilotGateway = null)
        : base(errors)
    {
        _queries = queries;
        _commands = commands;
        _exporter = exporter;
        _prompts = prompts;
        _schoolYears = schoolYears;
        _clock = clock ?? TimeProvider.System;
        _pilotGateway = pilotGateway;
        CanExport = availability.IsAvailable(typeof(IStudentStatusExcelExporter));
        LoadCommand = GuardedCommand(ct => LoadAsync(ct));
        OpenImportCommand = GuardedCommand(
            ct => navigation?.NavigateAsync("settings-imports", ImportKind.StudentStatus, ct) ?? Task.CompletedTask,
            () => navigation is not null);
        _exportCommand = GuardedCommand(ct => ExportAsync(ct), () => CanExport && Rows.Count > 0);
        ExportCommand = _exportCommand;
        _applyStatusCommand = GuardedCommand(ct => ApplyStatusAsync(ct), () => SelectedIds.Count > 0);
        ApplyStatusCommand = _applyStatusCommand;
        BrowseExportPathCommand = GuardedSyncCommand(PickExportPath);
    }

    public async Task ActivateAsync(CancellationToken ct = default)
    {
        if (_schoolYears != null)
        {
            SchoolYear = await _schoolYears.GetActiveAsync(ct).ConfigureAwait(true) ?? string.Empty;
        }

        await LoadAsync(ct).ConfigureAwait(true);
    }

    /// <summary>D-RF1: a partially available page stays visible but the dead action is disabled.</summary>
    public bool CanExport { get; }

    public ICommand LoadCommand { get; }
    public ICommand OpenImportCommand { get; }
    public ICommand ExportCommand { get; }
    public ICommand ApplyStatusCommand { get; }
    public ICommand BrowseExportPathCommand { get; }

    private string _schoolYear = string.Empty;
    public string SchoolYear { get => _schoolYear; set => SetProperty(ref _schoolYear, value); }

    private string _statusFilter = string.Empty;
    public string StatusFilter { get => _statusFilter; set => SetProperty(ref _statusFilter, value); }

    private string _sectionFilter = string.Empty;
    public string SectionFilter { get => _sectionFilter; set => SetProperty(ref _sectionFilter, value); }

    private string _searchTerm = string.Empty;
    public string SearchTerm { get => _searchTerm; set => SetProperty(ref _searchTerm, value); }

    private IReadOnlyList<StudentWithStatus> _rows = Array.Empty<StudentWithStatus>();
    public IReadOnlyList<StudentWithStatus> Rows
    {
        get => _rows;
        internal set
        {
            if (SetProperty(ref _rows, value))
            {
                OnPropertyChanged(nameof(IsEmpty));
                _exportCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public bool IsEmpty => Rows.Count == 0;

    private StatusSummary? _summary;
    public StatusSummary? Summary { get => _summary; internal set => SetProperty(ref _summary, value); }

    private IReadOnlyList<long> _selectedIds = Array.Empty<long>();
    public IReadOnlyList<long> SelectedIds
    {
        get => _selectedIds;
        set
        {
            if (SetProperty(ref _selectedIds, value))
            {
                _applyStatusCommand.NotifyCanExecuteChanged();
            }
        }
    }

    private string _targetStatus = "active";
    public string TargetStatus { get => _targetStatus; set => SetProperty(ref _targetStatus, value); }

    /// <summary>Save-file path chosen via the shell file dialog (F6).</summary>
    private string? _exportPath;
    public string? ExportPath
    {
        get => _exportPath;
        set => SetProperty(ref _exportPath, value);
    }

    /// <summary>
    /// M15: the DataGrid feeds its extended selection here; SelectedIds drives
    /// the bulk command and was previously never populated.
    /// </summary>
    public void SetSelectedRows(IEnumerable<StudentWithStatus> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        SelectedIds = rows.Select(row => row.Student.Id).ToList();
    }

    private void PickExportPath()
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            FileName = DefaultExportFileName("الوضعية الدراسية", _clock),
            Filter = "Excel files (*.xlsx)|*.xlsx",
            DefaultExt = ".xlsx",
            AddExtension = true,
        };
        if (dialog.ShowDialog() == true)
        {
            ExportPath = dialog.FileName;
        }
    }

    public static string DefaultExportFileName(string tabLabel, TimeProvider? clock = null) =>
        $"الوضعية_الدراسية_{tabLabel}_{(clock ?? TimeProvider.System).GetLocalNow():yyyy-MM-dd}.xlsx";

    public async Task LoadAsync(CancellationToken ct = default)
    {
        using IDisposable busy = BeginBusy();
        try
        {
            var result = await _queries.GetByStatusAsync(
                SchoolYear, StatusFilter, SectionFilter, SearchTerm, ct);
            Rows = result.Rows;
            Summary = result.Summary;
            SelectedIds = Array.Empty<long>();
        }
        catch (Exception ex) { ReportError(ex); }
    }

    public async Task ApplyStatusAsync(CancellationToken ct = default)
    {
        if (SelectedIds.Count == 0)
        {
            return;
        }

        bool ok = await _prompts.ConfirmAsync("تأكيد تغيير الوضعية",
            $"سيتم تغيير وضعية {SelectedIds.Count} تلميذ إلى «{TargetStatus}».", ct);
        if (!ok)
        {
            return;
        }

        using IDisposable busy = BeginBusy();
        try
        {
            List<(long id, string TargetStatus)> items = SelectedIds.Select(id => (id, TargetStatus)).ToList();
            int count;
            if (_pilotGateway is not null)
            {
                if (items.Count > Student.MaxStatusBulkBatch)
                {
                    throw new StudentValidationException("حجم الدفعة يتجاوز الحد الأقصى المسموح به (500).");
                }

                count = await _pilotGateway.BulkUpdateStatusAsync(SchoolYear, items, ct).ConfigureAwait(true);
            }
            else
            {
                count = await _commands.UpdateStatusBulkAsync(items, ct);
            }

            _prompts.Toast($"تم تحديث وضعية {count} تلميذ");
            await LoadAsync(ct);
        }
        catch (Exception ex) { ReportError(ex); }
    }

    public async Task ExportAsync(CancellationToken ct = default)
    {
        if (!CanExport || Rows.Count == 0 || Summary is null)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(ExportPath))
        {
            _prompts.Toast("اختر مسار ملف التصدير أولاً", isError: true);
            return;
        }
        using IDisposable busy = BeginBusy();
        try
        {
            _prompts.Toast("جارٍ تصدير ملف Excel...");
            await _exporter.ExportAsync(Rows, Summary, ExportPath, ct);
            _prompts.Toast("تم تصدير ملف Excel");
        }
        catch (Exception ex) { ReportError(ex); }
    }
}
