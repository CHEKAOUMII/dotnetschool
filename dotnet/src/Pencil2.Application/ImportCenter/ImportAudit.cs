// Task 7: one audit event per committed import run. The pipeline owns the
// "commit succeeded" decision; the sink owns persistence (Infrastructure).
namespace Pencil2.Application.ImportCenter;

public interface IImportAuditSink
{
    /// <summary>
    /// Records a single <c>Imported</c> audit event for a committed run.
    /// Preview/dry-run paths never call this.
    /// </summary>
    Task RecordCommittedAsync(
        ImportCommitResult result,
        ImportContext context,
        CancellationToken ct = default);
}
