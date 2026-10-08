// M8: exam rooms sub-VM (capacity, availability, per-room student assignment).
// Spec: exams-rooms.html + exams-rooms.js.
using System.Collections.ObjectModel;
using Pencil2.App.Timetable;
using Pencil2.Application.Exams;

namespace Pencil2.App.Exams;

public sealed class ExamsRoomsViewModel : ObservableObject
{
    private readonly IExamScheduleService _schedule;
    private ExamSession? _selectedSession;
    private bool _isBusy;

    public ExamsRoomsViewModel(IExamScheduleService schedule)
    {
        _schedule = schedule;
        LoadCommand = new AsyncRelayCommand(LoadAsync, () => !IsBusy && SelectedSession is not null);
    }

    public ObservableCollection<ProctorInvitation> Invitations { get; } = new();

    public ExamSession? SelectedSession
    {
        get => _selectedSession;
        set
        {
            if (Set(ref _selectedSession, value))
            {
                LoadCommand.RaiseCanExecuteChanged();
            }
        }
    }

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
        if (SelectedSession is null)
        {
            return;
        }

        IsBusy = true;
        try
        {
            var invitations = await _schedule.GetInvitationsAsync(SelectedSession.Id, ct).ConfigureAwait(true);
            Invitations.Clear();
            foreach (var i in invitations.OrderBy(i => i.RoomId).ThenBy(i => i.TeacherName))
            {
                Invitations.Add(i);
            }
        }
        finally
        {
            IsBusy = false;
        }
    }
}
