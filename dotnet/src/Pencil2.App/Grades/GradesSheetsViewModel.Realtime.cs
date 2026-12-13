using CommunityToolkit.Mvvm.Input;
using System.Windows.Controls;
using Pencil2.App.Services;
using Pencil2.Contracts;

namespace Pencil2.App.Grades;

public sealed partial class GradesSheetsViewModel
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

    private bool BlocksRealtime() => IsBusy || IsDirty || _saving || _loadingSheet || _pendingGrades is not null
        || _draft is { BlocksRealtime: true } || CorrectionEditor is not null || TeacherCorrectionEditor is not null
        || OfficeWatchGrid.IsEditing(_realtimeGrid);

    private void StartRealtime(GradesSheetScope scope)
    {
        _realtime ??= OfficeWatchSubscription.Start(_pilotSession,
            new(OfficeScreen.Grades, scope.ClassName, Subject: scope.Subject, Semester: scope.Semester),
            scope.SchoolYear, scope.CycleCode, () => CaptureScope() == scope,
            BlocksRealtime, ReconcileRealtimeAsync,
            status => RealtimeStatus = status, PageToken);
    }

    private IAsyncRelayCommand? _reviewRealtimeCommand;
    public IAsyncRelayCommand ReviewRealtimeCommand => _reviewRealtimeCommand ??= GuardedCommand(ReviewRealtimeAsync);

    private async Task ReviewRealtimeAsync(CancellationToken ct)
    {
        if (IsBusy || OfficeWatchGrid.IsEditing(_realtimeGrid) || _saving || _loadingSheet || CorrectionEditor is not null || TeacherCorrectionEditor is not null || (_pendingGrades is not null && !IsDirty))
        {
            messages?.Toast("أكمل التحرير أو تحقّق من نتيجة الحفظ قبل مراجعة التحديث.", MessageSeverity.Info);
            return;
        }

        if (LoadCommand.CanExecute(null)) { await LoadAsync(ct); }
    }

    internal Task<bool> ReconcileRealtimeAsync(Func<bool> current, CancellationToken ct)
    {
        bool Guard() => current() && !BlocksRealtime();
        return Guard() ? LoadSheetAsync(ct, Guard) : Task.FromResult(false);
    }

    private void OnRealtimeSheetScopeChanged()
    {
        loadGeneration++;
        loadCts?.Cancel();
        StopRealtime();
        if (loadedScope is { } scope && scope == CaptureScope() && !_loadingSheet) { StartRealtime(scope); }
    }

    private void StopRealtime()
    {
        _realtime?.Dispose();
        _realtime = null;
        RealtimeStatus = null;
    }
}
