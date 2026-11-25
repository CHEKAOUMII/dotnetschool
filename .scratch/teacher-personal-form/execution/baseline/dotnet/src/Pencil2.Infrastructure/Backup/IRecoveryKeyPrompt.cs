// Task 14 / D-RF3: a backup sidecar carries the recovery slot as well as DPAPI,
// so a restore on another PC/profile needs the recovery key that was valid when
// the backup was made.

namespace Pencil2.Infrastructure.Backup;

/// <summary>
/// Asks the operator for the recovery key that was valid when a backup was made.
/// Returns null when the prompt is cancelled; restore then fails without touching
/// the live database. Infrastructure defines the port so the restore service stays
/// UI-agnostic; the App supplies the WPF implementation.
/// </summary>
public interface IRecoveryKeyPrompt
{
    Task<string?> PromptAsync(string backupPath, CancellationToken cancellationToken = default);
}
