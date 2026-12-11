using System.Globalization;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Services;
using Pencil2.Application.Auth;
using Pencil2.Application.ImportCenter;
using Pencil2.Infrastructure.Audit;

namespace Pencil2.App.ImportCenter;

internal sealed record RecentImportSnapshot(
    IReadOnlyList<AuditLogEntry> Logs, HashSet<int> Undoable,
    IReadOnlyList<ImportBatchSummary> Attempts, string? AttemptHistoryMessage);

internal sealed class RecentImportHistoryLoader
{
    private readonly IAuditReader _auditReader;
    private readonly ImportBatchHistoryService? _attemptHistory;
    private readonly IGradeImportUndo? _gradeUndo;
    private readonly ILocalizer _localizer;
    private readonly ICommandErrorSink _errors;

    public RecentImportHistoryLoader(
        IAuditReader auditReader,
        ImportBatchHistoryService? attemptHistory,
        IGradeImportUndo? gradeUndo,
        ILocalizer localizer,
        ICommandErrorSink errors)
    {
        ArgumentNullException.ThrowIfNull(auditReader);
        ArgumentNullException.ThrowIfNull(localizer);
        ArgumentNullException.ThrowIfNull(errors);
        _auditReader = auditReader;
        _attemptHistory = attemptHistory;
        _gradeUndo = gradeUndo;
        _localizer = localizer;
        _errors = errors;
    }

    public Task<ImportBatchSummary?> GetAttemptAsync(long id, CancellationToken ct) =>
        _attemptHistory is { } history
            ? Task.Run(() => history.GetAsync(id, ct), ct)
            : Task.FromResult<ImportBatchSummary?>(null);

    public async Task<RecentImportSnapshot> LoadAsync(
        ImportContext context, bool allowUndo, CancellationToken ct)
    {
        ImportBatchSummary[] attempts = [];
        string? historyMessage = null;
        if (_attemptHistory is not null && context.SchoolYear.Length > 0 && context.CycleCode.Length > 0)
        {
            try
            {
                attempts = (await _attemptHistory.ListAsync(ct: ct).ConfigureAwait(false))
                    .Where(attempt => attempt.SchoolYear == context.SchoolYear && attempt.CycleCode == context.CycleCode)
                    .ToArray();
                if (attempts.Length == 0)
                {
                    historyMessage = _localizer.GetString("Import_History_NoAttempts");
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                historyMessage = _localizer.GetString("Import_History_ReadFailed") + _errors.Describe(ex).ReferenceSuffix;
            }
        }
        IReadOnlyList<AuditLogEntry> logs = await _auditReader.ListAsync(
                ["Student", "Grade", "Absence", "ImportRun"], pageSize: 15, cancellationToken: ct)
            .ConfigureAwait(false);

        var gradeBatchIds = attempts.Where(attempt => attempt.GradeBatchId.HasValue)
            .Select(attempt => attempt.GradeBatchId!.Value).ToHashSet();
        foreach (AuditLogEntry log in logs)
        {
            if (string.Equals(log.EntityType, "Grade", StringComparison.Ordinal)
                && int.TryParse(log.EntityId, NumberStyles.Integer, CultureInfo.InvariantCulture, out int batchId))
            {
                gradeBatchIds.Add(batchId);
            }
        }

        HashSet<int> undoable = [];
        if (allowUndo
            && _gradeUndo is not null
            && gradeBatchIds.Count > 0
            && context.SchoolYear.Length > 0
            && context.CycleCode.Length > 0)
        {
            try
            {
                undoable = [.. await _gradeUndo
                    .ListUndoableAsync(context.SchoolYear, gradeBatchIds, ct)
                    .ConfigureAwait(false)];
            }
            catch (AuthorizationException)
            {
                // Read-only users can still see history; they just get no undo button.
            }
        }

        return new RecentImportSnapshot(logs, undoable, attempts, historyMessage);
    }
}
