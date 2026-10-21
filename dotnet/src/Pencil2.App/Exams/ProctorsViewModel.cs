// M8: proctor assignment sub-VM (v3 fair distribution + load summary +
// invitations). Spec: exams-proctors.html (split into sub-VMs),
// js/pages/exams-proctors/*.js, tests/proctor-v3.
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Mvvm;
using Pencil2.Application.Exams;

namespace Pencil2.App.Exams;

public sealed class ProctorsViewModel : PageViewModel
{
    private readonly IAsyncRelayCommand _computeCommand;
    private string _statusKey = "Proctors_NotComputed";

    public ProctorsViewModel(ICommandErrorSink errors)
        : base(errors)
    {
        _computeCommand = GuardedCommand(ct => ComputeAsync(ct), () => !IsBusy);
        ComputeCommand = _computeCommand;
    }

    public List<ProctorNeed> Needs { get; } = new();
    public List<ProctorCandidate> Candidates { get; } = new();
    public ObservableCollection<ProctorAssignment> Rows { get; } = new();
    public ObservableCollection<ProctorLoad> LoadSummary { get; } = new();
    public ObservableCollection<ProctorNeed> Unfilled { get; } = new();

    public ProctorAlgorithmVersion Version { get; set; } = ProctorAssignmentService.CurrentVersion;

    public string StatusKey
    {
        get => _statusKey;
        private set => SetProperty(ref _statusKey, value);
    }

    public ICommand ComputeCommand { get; }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is null or nameof(IsBusy))
        {
            _computeCommand.NotifyCanExecuteChanged();
        }
    }

    private Task ComputeAsync(CancellationToken ct)
    {
        using IDisposable busy = BeginBusy();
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
}
