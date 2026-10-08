// M8: exam schedule sub-VM (split out of the 5.7k-LOC exams-proctors page).
// Spec: exams-schedule.html + exams-schedule.js + main/ipc/exams.js.
using System.Collections.ObjectModel;
using Pencil2.App.Timetable;
using Pencil2.Application.Exams;

namespace Pencil2.App.Exams;

public sealed class ExamsScheduleViewModel : ObservableObject
{
    private readonly IExamScheduleService _schedule;
    private bool _isBusy;

    public ExamsScheduleViewModel(IExamScheduleService schedule)
    {
        _schedule = schedule;
        LoadCommand = new AsyncRelayCommand(LoadAsync, () => !IsBusy);
    }

    public ObservableCollection<ExamSession> Sessions { get; } = new();

    public string CycleCode { get; set; } = string.Empty;
    public string SchoolYear { get; set; } = string.Empty;

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (Set(ref _isBusy, value))
            {
                LoadCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public AsyncRelayCommand LoadCommand { get; }

    private async Task LoadAsync(CancellationToken ct)
    {
        IsBusy = true;
        try
        {
            var sessions = await _schedule.GetSessionsAsync(CycleCode, SchoolYear, ct).ConfigureAwait(true);
            Sessions.Clear();
            foreach (var s in sessions.OrderBy(s => s.Date).ThenBy(s => s.StartsAt))
            {
                Sessions.Add(s);
            }
        }
        finally
        {
            IsBusy = false;
        }
    }
}
