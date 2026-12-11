using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Services;
using Pencil2.Application.Students;

namespace Pencil2.App.Students;

public sealed partial class RosterArchiveViewModel : PageViewModel
{
    private readonly Func<CancellationToken, Task<RosterArchivePage>> _load;
    private int _refreshGeneration;

    [ObservableProperty] private bool _isShowingArchived;
    [ObservableProperty] private IReadOnlyList<RosterArchiveCandidate> _rows = [];
    [ObservableProperty] private RosterArchiveCandidate? _selected;
    [ObservableProperty] private string _notice = "";

    public RosterArchiveViewModel(
        Func<CancellationToken, Task<RosterArchivePage>> load,
        Func<RosterArchiveCandidate, CancellationToken, Task> open,
        ILocalizer localizer, ICommandErrorSink errors) : base(errors)
    {
        _load = load;
        FilterLabel = localizer.GetString("RosterArchive_Filter");
        OpenLabel = localizer.GetString("RosterArchive_Open");
        DateHeader = localizer.GetString("RosterArchive_DateHeader");
        NameHeader = localizer.GetString("RosterArchive_NameHeader");
        IdentifierHeader = localizer.GetString("RosterArchive_IdentifierHeader");
        EmptyLabel = localizer.GetString("RosterArchive_Empty");
        UnavailableLabel = localizer.GetString("RosterArchive_Unavailable");
        ReloadCommand = GuardedCommand(RefreshAsync);
        OpenCommand = GuardedCommand(open, row => !IsBusy && Rows.Contains(row));
    }

    public string FilterLabel { get; }
    public string OpenLabel { get; }
    public string DateHeader { get; }
    public string NameHeader { get; }
    public string IdentifierHeader { get; }
    private string EmptyLabel { get; }
    private string UnavailableLabel { get; }
    public IAsyncRelayCommand ReloadCommand { get; }
    public IAsyncRelayCommand<RosterArchiveCandidate> OpenCommand { get; }

    public override void Dispose()
    {
        ReloadCommand.Cancel();
        OpenCommand.Cancel();
        base.Dispose();
    }

    partial void OnIsShowingArchivedChanged(bool value)
    {
        if (value)
        {
            ReloadCommand.Execute(null);
        }
        else
        {
            _refreshGeneration++;
            ReloadCommand.Cancel();
            Rows = [];
            Notice = "";
        }
    }

    public async Task RefreshAsync(CancellationToken ct)
    {
        if (!IsShowingArchived)
        {
            return;
        }

        int generation = ++_refreshGeneration;
        using var busy = BeginBusy();
        Rows = [];
        Notice = "";
        RosterArchivePage page = await _load(ct);
        ct.ThrowIfCancellationRequested();
        if (generation != _refreshGeneration)
        {
            return;
        }
        Rows = page.Rows;
        Notice = !page.ArchiveColumnReady ? UnavailableLabel : Rows.Count == 0 ? EmptyLabel : "";
    }
}
