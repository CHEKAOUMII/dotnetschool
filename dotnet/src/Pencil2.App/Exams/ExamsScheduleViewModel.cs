// M8: exam schedule sub-VM (split out of the 5.7k-LOC exams-proctors page).
// Spec: exams-schedule.html + exams-schedule.js + main/ipc/exams.js.
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Mvvm;
using Pencil2.Application.Exams;

namespace Pencil2.App.Exams;

public sealed class ExamsScheduleViewModel : PageViewModel
{
    private readonly IExamScheduleService _schedule;
    private readonly IAsyncRelayCommand _loadCommand;

    public ExamsScheduleViewModel(IExamScheduleService schedule, ICommandErrorSink errors)
        : base(errors)
    {
        _schedule = schedule;
        _loadCommand = GuardedCommand(ct => LoadAsync(ct), () => !IsBusy);
        LoadCommand = _loadCommand;
    }

    public ObservableCollection<ExamSession> Sessions { get; } = new();

    public string CycleCode { get; set; } = string.Empty;
    public string SchoolYear { get; set; } = string.Empty;

    public bool IsEmpty => Sessions.Count == 0;

    public ICommand LoadCommand { get; }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is null or nameof(IsBusy))
        {
            _loadCommand.NotifyCanExecuteChanged();
        }
    }

    private async Task LoadAsync(CancellationToken ct)
    {
        using IDisposable busy = BeginBusy();
        var sessions = await _schedule.GetSessionsAsync(CycleCode, SchoolYear, ct).ConfigureAwait(true);
        Sessions.Clear();
        foreach (var s in sessions.OrderBy(s => s.Date).ThenBy(s => s.StartsAt))
        {
            Sessions.Add(s);
        }

        OnPropertyChanged(nameof(IsEmpty));
    }
}
