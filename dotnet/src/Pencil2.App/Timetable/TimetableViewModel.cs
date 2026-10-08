// M7: timetable views (room/teacher/student) over the DB SSOT. Replaces the
// localStorage `timetableData` truth; FET import lands in the DB via FetXmlParser.
// Spec: timetable.html, timetable-rooms/teachers/students.html, teachers-schedule,
// timetable-redistribution.html.
using System.Collections.ObjectModel;
using Pencil2.Application.Timetable;

namespace Pencil2.App.Timetable;

public enum TimetableViewKind
{
    Teacher,
    Room,
    Class
}

public sealed class TimetableViewModel : ObservableObject
{
    private readonly ITimetableQuery _query;
    private TimetableViewKind _viewKind = TimetableViewKind.Class;
    private string _selectedKey = string.Empty;
    private bool _isBusy;
    private string _statusKey = "Timetable_EmptyState";

    public TimetableViewModel(ITimetableQuery query)
    {
        _query = query;
        LoadCommand = new AsyncRelayCommand(LoadAsync, () => !IsBusy);
    }

    public ObservableCollection<MergedBlock> Blocks { get; } = new();

    public TimetableViewKind ViewKind
    {
        get => _viewKind;
        set => Set(ref _viewKind, value);
    }

    public string SelectedKey
    {
        get => _selectedKey;
        set => Set(ref _selectedKey, value);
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

    public string StatusKey
    {
        get => _statusKey;
        private set => Set(ref _statusKey, value);
    }

    public AsyncRelayCommand LoadCommand { get; }

    private async Task LoadAsync(CancellationToken ct)
    {
        IsBusy = true;
        try
        {
            var lessons = await _query
                .GetLessonsAsync(ViewKind, SelectedKey, ct)
                .ConfigureAwait(true);
            Blocks.Clear();
            foreach (var block in TimetableSlots.MergeConsecutive(lessons))
            {
                Blocks.Add(block);
            }

            StatusKey = Blocks.Count == 0 ? "Timetable_EmptyState" : "Timetable_Loaded";
        }
        finally
        {
            IsBusy = false;
        }
    }

    public static string SlotLabel(string key, DayPeriod period) => TimetableSlots.SlotLabel(key, period);
}

/// <summary>DB-backed timetable read port (EF implementation in Infrastructure).</summary>
public interface ITimetableQuery
{
    Task<IReadOnlyList<LessonCell>> GetLessonsAsync(
        TimetableViewKind view, string key, CancellationToken ct = default);
}
