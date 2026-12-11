using System.Collections.ObjectModel;
using Pencil2.Application.ImportCenter;
using Pencil2.Domain.Importing;
using Serilog;

namespace Pencil2.App.ImportCenter;

public sealed record ImportAttemptItem(
    ImportBatchSummary Attempt, string StatusText, string? Reason, bool CanUndo);

public sealed partial class ImportCenterViewModel
{
    public ObservableCollection<ImportAttemptItem> ImportAttempts { get; } = [];

    private string? _attemptHistoryMessage;
    public string? AttemptHistoryMessage
    {
        get => _attemptHistoryMessage;
        private set => SetProperty(ref _attemptHistoryMessage, value);
    }

    public string AttemptHistoryTitle => _localizer.GetString("Import_History_Attempts");
    public string ImportHistoryTitle => _localizer.GetString("Import_History_Title");
    public string AttemptIdHeader => _localizer.GetString("Import_History_AttemptId");
    public string AttemptDateHeader => _localizer.GetString("Import_History_StartedAt");
    public string AttemptStatusHeader => _localizer.GetString("Import_History_Status");
    public string AttemptSourceHeader => _localizer.GetString("Import_History_Source");
    public string AttemptReasonHeader => _localizer.GetString("Import_History_Reason");
    public string PreviewButtonText => _localizer.GetString("Import_Btn_FreshPreview");

    private string LocalizeAttemptStatus(ImportBatchStatus status) =>
        _localizer.GetString($"Import_Attempt_{status}");

    private string LocalizeImportError(string code)
    {
        if (_localizer.TryGetString(ImportErrorCodes.MessageKey(code), out string message)
            || _localizer.TryGetString($"Errors.{code}", out message))
        {
            return message;
        }

        return code;
    }

    private string WithAttemptId(string message, long? id) => id is long attemptId
        ? message + "\n" + _localizer.GetString("Import_Attempt_Reference", attemptId)
        : message;

    private async Task<ImportBatchStatus?> ReadAttemptStatusAsync(ImportFailure failure, CancellationToken ct)
    {
        ImportBatchStatus? reported = failure.OutcomeConfirmed ? null : ImportBatchStatus.Started;
        if (failure.ImportBatchId is not long id || ct.IsCancellationRequested)
        {
            return reported;
        }

        try
        {
            if (IsPilotMode)
            {
                if (_pilotGateway is null || string.IsNullOrWhiteSpace(Context.SchoolYear))
                {
                    return reported;
                }

                Contracts.ImportCenterStateResponse state = await _pilotGateway
                    .GetStateAsync(Context.SchoolYear, ct)
                    .ConfigureAwait(true);
                _lastServerState = state;
                return state.Attempts.FirstOrDefault(a => a.Id == id)?.Status ?? reported;
            }

            ImportBatchSummary? attempt = await _recentHistory.GetAttemptAsync(id, ct).ConfigureAwait(true);
            return attempt?.Status ?? reported;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return reported;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Warning(ex, "Could not verify the latest status of import attempt {ImportAttemptId}", id);
            return reported;
        }
    }

    private string DescribeCommitOutcome(ImportFailure failure, ImportBatchStatus? status) => status switch
    {
        ImportBatchStatus.Started or ImportBatchStatus.Interrupted or ImportBatchStatus.Succeeded
            or ImportBatchStatus.Partial or ImportBatchStatus.NoOp =>
            WithAttemptId(LocalizeAttemptStatus(status.Value), failure.ImportBatchId),
        _ => LocalizeFailure(failure),
    };

    private async Task RefreshAttemptHistoryAfterFailureAsync(ImportContext context, CancellationToken ct)
    {
        if (context != Context || ct.IsCancellationRequested)
        {
            return;
        }

        try
        {
            await RefreshRecentImportsIfVisibleAsync(allowUndo: true, ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not refresh Import Center history after commit");
        }
    }
}
