// M1 Students — files viewmodel (students-files page).
// Per-student document checklist: docs map + present-count, single-cell toggle,
// bulk save. Unknown codes fail loudly; foreign-cycle rows are reported + skipped.

using System.Windows.Input;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.Application.Students;

namespace Pencil2.App.Students;

public sealed class StudentFilesViewModel : PageViewModel, IPageActivation
{
    private readonly StudentQueryService _queries;
    private readonly StudentCommandService _commands;
    private readonly IUserPrompts _prompts;
    private readonly ISchoolYearProvider? _schoolYears;

    public StudentFilesViewModel(
        StudentQueryService queries, StudentCommandService commands, IUserPrompts prompts,
        ICommandErrorSink errors, ISchoolYearProvider? schoolYears = null)
        : base(errors)
    {
        _queries = queries;
        _commands = commands;
        _prompts = prompts;
        _schoolYears = schoolYears;
        LoadCommand = GuardedCommand(ct => LoadAsync(ct));
    }

    public async Task ActivateAsync(CancellationToken ct = default)
    {
        if (_schoolYears != null)
        {
            SchoolYear = await _schoolYears.GetActiveAsync(ct).ConfigureAwait(true) ?? string.Empty;
        }

        await LoadAsync(ct).ConfigureAwait(true);
    }

    public ICommand LoadCommand { get; }

    private string _schoolYear = string.Empty;
    public string SchoolYear { get => _schoolYear; set => SetProperty(ref _schoolYear, value); }

    private IReadOnlyList<StudentFileRow> _rows = Array.Empty<StudentFileRow>();
    public IReadOnlyList<StudentFileRow> Rows
    {
        get => _rows;
        private set
        {
            if (SetProperty(ref _rows, value))
            {
                OnPropertyChanged(nameof(IsEmpty));
            }
        }
    }

    public bool IsEmpty => Rows.Count == 0;

    public async Task LoadAsync(CancellationToken ct = default)
    {
        using IDisposable busy = BeginBusy();
        try { Rows = await _queries.ListFilesByYearAsync(SchoolYear, ct); }
        catch (Exception ex) { ReportError(ex); }
    }

    public async Task ToggleDocumentAsync(string studentCode, string docKey, bool isPresent,
        CancellationToken ct = default)
    {
        using IDisposable busy = BeginBusy();
        try
        {
            await _commands.SetDocumentStatusAsync(
                studentCode, SchoolYear, docKey, isPresent, ct);
            await LoadAsync(ct);
        }
        catch (Exception ex) { ReportError(ex); }
    }

    public async Task SaveBulkAsync(IReadOnlyList<FileUpsertItem> items, CancellationToken ct = default)
    {
        using IDisposable busy = BeginBusy();
        try
        {
            var result = await _commands.UpsertFilesBulkAsync(items, ct);
            _prompts.Toast(result.SkippedOtherCycle > 0
                ? $"تم حفظ {result.Applied} — تم تخطي {result.SkippedOtherCycle} من سلك آخر"
                : $"تم حفظ {result.Applied}");
            await LoadAsync(ct);
        }
        catch (Exception ex) { ReportError(ex); }
    }
}
