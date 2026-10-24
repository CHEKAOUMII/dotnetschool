// M7: timetable views (room/teacher/student) over the DB SSOT. Replaces the
// localStorage `timetableData` truth; FET import lands in the DB via FetXmlParser.
// Spec: timetable.html, timetable-rooms/teachers/students.html, teachers-schedule,
// timetable-redistribution.html.
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Mvvm;
using Pencil2.Application.Timetable;

namespace Pencil2.App.Timetable;

public enum TimetableViewKind
{
    Teacher,
    Room,
    Class
}

public sealed class TimetableViewModel : PageViewModel
{
    private readonly ITimetableQuery _query;
    private readonly IAsyncRelayCommand _loadCommand;
    private TimetableViewKind _viewKind = TimetableViewKind.Class;
    private string _selectedKey = string.Empty;
    private string _statusKey = "Timetable_EmptyState";

    public TimetableViewModel(ITimetableQuery query, ICommandErrorSink errors)
        : base(errors)
    {
        _query = query;
        _loadCommand = GuardedCommand(ct => LoadAsync(ct), () => !IsBusy);
        LoadCommand = _loadCommand;
    }

    public ObservableCollection<MergedBlock> Blocks { get; } = new();

    public bool IsEmpty => Blocks.Count == 0;

    public TimetableViewKind ViewKind
    {
        get => _viewKind;
        set => SetProperty(ref _viewKind, value);
    }

    public string SelectedKey
    {
        get => _selectedKey;
        set => SetProperty(ref _selectedKey, value);
    }

    public string StatusKey
    {
        get => _statusKey;
        private set => SetProperty(ref _statusKey, value);
    }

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
        var lessons = await _query
            .GetLessonsAsync(ViewKind, SelectedKey, ct)
            .ConfigureAwait(true);
        Blocks.Clear();
        foreach (var block in TimetableSlots.MergeConsecutive(lessons))
        {
            Blocks.Add(block);
        }

        OnPropertyChanged(nameof(IsEmpty));
        StatusKey = Blocks.Count == 0 ? "Timetable_EmptyState" : "Timetable_Loaded";
    }

    public static string SlotLabel(string key, DayPeriod period) => TimetableSlots.SlotLabel(key, period);
}

/// <summary>DB-backed timetable read port (EF implementation in Infrastructure).</summary>
public interface ITimetableQuery
{
    Task<IReadOnlyList<LessonCell>> GetLessonsAsync(
        TimetableViewKind view, string key, CancellationToken ct = default);
}
