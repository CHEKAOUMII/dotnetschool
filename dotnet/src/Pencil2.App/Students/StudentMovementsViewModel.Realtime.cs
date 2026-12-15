using CommunityToolkit.Mvvm.Input;
using System.Windows.Controls;
using Pencil2.App.Services;
using Pencil2.Contracts;

namespace Pencil2.App.Students;

public sealed partial class StudentMovementsViewModel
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

    private int _movementLoadGeneration;

    private bool BlocksRealtime() => IsBusy || IsDirty || IsCorrecting || Editor is not null
        || _movementDraft is { BlocksRealtime: true } || OfficeWatchGrid.IsEditing(_realtimeGrid);

    private void StartRealtime(string year)
    {
        _realtime ??= OfficeWatchSubscription.Start(_draftPilot, new(OfficeScreen.StudentMovements), year, null,
            () => SchoolYear == year,
            BlocksRealtime, ReconcileRealtimeAsync,
            status => RealtimeStatus = status, PageToken);
    }

    private IAsyncRelayCommand? _reviewRealtimeCommand;
    public IAsyncRelayCommand ReviewRealtimeCommand => _reviewRealtimeCommand ??= GuardedCommand(ReviewRealtimeAsync);

    private async Task ReviewRealtimeAsync(CancellationToken ct)
    {
        if (IsBusy || OfficeWatchGrid.IsEditing(_realtimeGrid) || IsCorrecting || Editor is not null)
        {
            _messages?.Toast("أكمل التحرير أو تحقّق من نتيجة الحفظ قبل مراجعة التحديث.", MessageSeverity.Info);
            return;
        }

        if (LoadCommand.CanExecute(null)) { await LoadAsync(ct); }
    }

    internal Task<bool> ReconcileRealtimeAsync(Func<bool> current, CancellationToken ct)
    {
        bool Guard() => current() && !BlocksRealtime();
        return Guard() ? LoadMovementsAsync(ct, Guard) : Task.FromResult(false);
    }

    private void StopRealtime()
    {
        _realtime?.Dispose();
        _realtime = null;
        RealtimeStatus = null;
    }
}
