// M1 Students — files viewmodel (students-files page).
// Per-student document checklist: docs map + present-count, single-cell toggle,
// bulk save. Unknown codes fail loudly; foreign-cycle rows are reported + skipped.

using System.Windows.Input;
using Pencil2.Application.Students;

namespace Pencil2.App.Students;

public sealed class StudentFilesViewModel : ViewModelBase
{
    private readonly StudentQueryService _queries;
    private readonly StudentCommandService _commands;
    private readonly IActorProvider _actor;
    private readonly IUserPrompts _prompts;

    public StudentFilesViewModel(
        StudentQueryService queries, StudentCommandService commands,
        IActorProvider actor, IUserPrompts prompts)
    {
        _queries = queries;
        _commands = commands;
        _actor = actor;
        _prompts = prompts;
        LoadCommand = new AsyncRelayCommand(_ => LoadAsync(_));
    }

    public ICommand LoadCommand { get; }

    private string _schoolYear = string.Empty;
    public string SchoolYear { get => _schoolYear; set => SetProperty(ref _schoolYear, value); }

    private IReadOnlyList<StudentFileRow> _rows = Array.Empty<StudentFileRow>();
    public IReadOnlyList<StudentFileRow> Rows
    {
        get => _rows;
        private set => SetProperty(ref _rows, value);
    }

    public async Task LoadAsync(CancellationToken ct = default)
    {
        IsBusy = true;
        try { Rows = await _queries.ListFilesByYearAsync(SchoolYear, _actor.Current, ct); }
        catch (Exception ex) { _prompts.Toast(ex.Message, isError: true); }
        finally { IsBusy = false; }
    }

    public async Task ToggleDocumentAsync(string studentCode, string docKey, bool isPresent,
        CancellationToken ct = default)
    {
        IsBusy = true;
        try
        {
            await _commands.SetDocumentStatusAsync(
                studentCode, SchoolYear, docKey, isPresent, _actor.Current, ct);
            await LoadAsync(ct);
        }
        catch (Exception ex) { _prompts.Toast(ex.Message, isError: true); }
        finally { IsBusy = false; }
    }

    public async Task SaveBulkAsync(IReadOnlyList<FileUpsertItem> items, CancellationToken ct = default)
    {
        IsBusy = true;
        try
        {
            var result = await _commands.UpsertFilesBulkAsync(items, _actor.Current, ct);
            _prompts.Toast(result.SkippedOtherCycle > 0
                ? $"تم حفظ {result.Applied} — تم تخطي {result.SkippedOtherCycle} من سلك آخر"
                : $"تم حفظ {result.Applied}");
            await LoadAsync(ct);
        }
        catch (Exception ex) { _prompts.Toast(ex.Message, isError: true); }
        finally { IsBusy = false; }
    }
}
