using CommunityToolkit.Mvvm.Input;
using System.Windows.Controls;
using Pencil2.App.Services;
using Pencil2.Contracts;

namespace Pencil2.App.Absences;

public sealed partial class DailyAbsencesViewModel
{
    private OfficeWatchSubscription? _realtime;
    private DataGrid? _realtimeGrid;
    private string? _realtimeStatus;

    DataGrid? IOfficeWatchGrid.RealtimeGrid { get => _realtimeGrid; set => _realtimeGrid = value; }

    public string? RealtimeStatus
    {
        get => _realtimeStatus;
        private set => SetProperty(ref _realtimeStatus, value);
    }

    private bool BlocksRealtime() => IsBusy || IsDirty || _sending || _pendingPilotSave is not null
        || _draft is { BlocksRealtime: true } || _correctionCts is not null || OfficeWatchGrid.IsEditing(_realtimeGrid);

    private void StartRealtime(string year, string section, DateOnly date)
    {
        _realtime ??= OfficeWatchSubscription.Start(_pilotSession,
            new(OfficeScreen.DailyAbsences, section, date), year, _cycleCode,
            () => SchoolYear == year && SelectedSection == section && Date == date,
            BlocksRealtime, ReconcileRealtimeAsync,
            status => RealtimeStatus = status, PageToken);
    }

    private void NotifyRemovedSelection() => _realtime?.SelectedRowRemoved();

    private IAsyncRelayCommand? _reviewRealtimeCommand;
    public IAsyncRelayCommand ReviewRealtimeCommand => _reviewRealtimeCommand ??= GuardedCommand(ReviewRealtimeAsync);

    private async Task ReviewRealtimeAsync(CancellationToken ct)
    {
        if (IsBusy || OfficeWatchGrid.IsEditing(_realtimeGrid) || _sending || _correctionCts is not null || (_pendingPilotSave is not null && !IsDirty))
        {
            _messages?.Toast("أكمل التحرير أو تحقّق من نتيجة الحفظ قبل مراجعة التحديث.", MessageSeverity.Info);
            return;
        }

        if (RefreshCommand.CanExecute(null)) { await RefreshWithDirtyGuardAsync(ct); }
    }

    internal Task<bool> ReconcileRealtimeAsync(Func<bool> current, CancellationToken ct)
    {
        bool Guard() => current() && !BlocksRealtime();
        return Guard() ? LoadRosterCoreAsync(ct, Guard) : Task.FromResult(false);
    }

    private void StopRealtime()
    {
        _realtime?.Dispose();
        _realtime = null;
        RealtimeStatus = null;
    }
}
