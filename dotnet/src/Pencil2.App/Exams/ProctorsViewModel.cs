// M8: proctor assignment sub-VM (v3 fair distribution + load summary +
// invitations). Spec: exams-proctors.html (split into sub-VMs),
// js/pages/exams-proctors/*.js, tests/proctor-v3.
using System.Collections.ObjectModel;
using Pencil2.App.Timetable;
using Pencil2.Application.Exams;

namespace Pencil2.App.Exams;

public sealed class ProctorsViewModel : ObservableObject
{
    private bool _isBusy;
    private string _statusKey = "Proctors_NotComputed";

    public ProctorsViewModel()
    {
        ComputeCommand = new AsyncRelayCommand(ComputeAsync, () => !IsBusy);
    }

    public List<ProctorNeed> Needs { get; } = new();
    public List<ProctorCandidate> Candidates { get; } = new();
    public ObservableCollection<ProctorAssignment> Rows { get; } = new();
    public ObservableCollection<ProctorLoad> LoadSummary { get; } = new();
    public ObservableCollection<ProctorNeed> Unfilled { get; } = new();

    public ProctorAlgorithmVersion Version { get; set; } = ProctorAssignmentService.CurrentVersion;

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (Set(ref _isBusy, value))
            {
                ComputeCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string StatusKey
    {
        get => _statusKey;
        private set => Set(ref _statusKey, value);
    }

    public AsyncRelayCommand ComputeCommand { get; }

    private Task ComputeAsync(CancellationToken ct)
    {
        IsBusy = true;
        try
        {
            ct.ThrowIfCancellationRequested();
            var plan = ProctorAssignmentService.Assign(Needs, Candidates, version: Version);
            Rows.Clear();
            foreach (var row in plan.Rows)
            {
                Rows.Add(row);
            }

            LoadSummary.Clear();
            foreach (var load in ProctorAssignmentService.SummarizeLoad(Candidates, plan))
            {
                LoadSummary.Add(load);
            }

            Unfilled.Clear();
            foreach (var need in plan.Unfilled)
            {
                Unfilled.Add(need);
            }

            StatusKey = Unfilled.Count == 0 ? "Proctors_Complete" : "Proctors_Partial";
            return Task.CompletedTask;
        }
        finally
        {
            IsBusy = false;
        }
    }
}
