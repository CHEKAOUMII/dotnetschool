// Task 9 / D-RF8: App-level IBackupService decorator. Create and restore run on
// the exclusive side of the database gate; restore ends the process with a
// relaunch because the app must not keep using the swapped file.
using Pencil2.Infrastructure.Backup;

namespace Pencil2.App.Services;

public sealed class GatedBackupService(
    IBackupService inner,
    DatabaseLifecycle lifecycle,
    IAppRestart restart) : IBackupService
{
    private readonly IBackupService _inner = inner ?? throw new ArgumentNullException(nameof(inner));
    private readonly DatabaseLifecycle _lifecycle = lifecycle ?? throw new ArgumentNullException(nameof(lifecycle));
    private readonly IAppRestart _restart = restart ?? throw new ArgumentNullException(nameof(restart));

    public Task<BackupManifest> CreateBackupAsync(CancellationToken cancellationToken = default) =>
        CreateBackupAsync(BackupReason.Routine, cancellationToken);

    public Task<BackupManifest> CreateBackupAsync(
        BackupReason reason = BackupReason.Routine,
        CancellationToken cancellationToken = default) =>
        _lifecycle.RunExclusiveAsync(async ct =>
        {
            _lifecycle.MarkBackingUp();
            try
            {
                return await _inner.CreateBackupAsync(reason, ct).ConfigureAwait(false);
            }
            finally
            {
                _lifecycle.MarkOpen();
            }
        }, cancellationToken);

    public Task<BackupManifest> ExportBackupAsync(
        string destinationDirectory,
        CancellationToken cancellationToken = default) =>
        _lifecycle.RunExclusiveAsync(async ct =>
        {
            _lifecycle.MarkBackingUp();
            try
            {
                return await _inner.ExportBackupAsync(destinationDirectory, ct).ConfigureAwait(false);
            }
            finally
            {
                _lifecycle.MarkOpen();
            }
        }, cancellationToken);

    public Task<BackupValidationResult> ValidateBackupAsync(
        string backupPath,
        CancellationToken cancellationToken = default) =>
        _inner.ValidateBackupAsync(backupPath, cancellationToken);

    public async Task RestoreBackupAsync(string backupPath, CancellationToken cancellationToken = default)
    {
        await _lifecycle.RunExclusiveAsync(async ct =>
        {
            _lifecycle.MarkRestoring();
            try
            {
                await _inner.RestoreBackupAsync(backupPath, ct).ConfigureAwait(false);
            }
            catch
            {
                _lifecycle.MarkOpen();
                throw;
            }

            _lifecycle.MarkClosing();
        }, cancellationToken).ConfigureAwait(false);

        // Only reached after the gate is released and the swapped file is in place.
        _restart.Restart();
    }

    public IReadOnlyList<BackupManifest> ListBackups() => _inner.ListBackups();

    public void SweepStaleRestoreStaging() => _inner.SweepStaleRestoreStaging();
}
