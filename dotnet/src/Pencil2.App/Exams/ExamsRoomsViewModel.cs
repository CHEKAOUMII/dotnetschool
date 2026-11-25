// M8: exam rooms sub-VM (capacity, availability, per-room student assignment).
// Spec: exams-rooms.html + exams-rooms.js.
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Common.Session;
using Pencil2.App.Navigation;
using Pencil2.Application.Exams;

namespace Pencil2.App.Exams;

public sealed class ExamsRoomsViewModel : PageViewModel, IPageActivation
{
    private readonly IExamScheduleService _schedule;
    private readonly ISchoolYearProvider? _schoolYears;
    private readonly IAsyncRelayCommand _loadCommand;
    private ExamSession? _selectedSession;
    private string _schoolYear = string.Empty;

    public ExamsRoomsViewModel(
        IExamScheduleService schedule,
        ICommandErrorSink errors,
        ISchoolYearProvider? schoolYears = null)
        : base(errors)
    {
        _schedule = schedule;
        _schoolYears = schoolYears;
        _loadCommand = GuardedCommand(ct => LoadAsync(ct), () => !IsBusy && SelectedSession is not null);
        LoadCommand = _loadCommand;
    }

    public async Task ActivateAsync(CancellationToken ct = default)
    {
        if (_schoolYears is not null)
        {
            SchoolYear = await _schoolYears.GetActiveAsync(ct).ConfigureAwait(true) ?? string.Empty;
        }
    }

    public ObservableCollection<ProctorInvitation> Invitations { get; } = new();

    public bool IsEmpty => Invitations.Count == 0;

    public string SchoolYear
    {
        get => _schoolYear;
        set => SetProperty(ref _schoolYear, value);
    }

    public ExamSession? SelectedSession
    {
        get => _selectedSession;
        set => SetProperty(ref _selectedSession, value);
    }

    public ICommand LoadCommand { get; }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is null or nameof(IsBusy) or nameof(SelectedSession))
        {
            _loadCommand.NotifyCanExecuteChanged();
        }
    }

    private async Task LoadAsync(CancellationToken ct)
    {
        if (SelectedSession is null)
        {
            return;
        }

        using IDisposable busy = BeginBusy();
        var invitations = await _schedule.GetInvitationsAsync(SelectedSession.Id, ct).ConfigureAwait(true);
        Invitations.Clear();
        foreach (var i in invitations.OrderBy(i => i.RoomId).ThenBy(i => i.TeacherName))
        {
            Invitations.Add(i);
        }

        OnPropertyChanged(nameof(IsEmpty));
    }
}
