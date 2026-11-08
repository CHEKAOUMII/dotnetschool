// Task 14 / D-RF3: WPF implementation of the Infrastructure recovery-key port
// used when a backup cannot be opened with the live key or its DPAPI slot.
using Pencil2.App.Services;
using Pencil2.Infrastructure.Backup;

namespace Pencil2.App.Startup;

public sealed class WpfRecoveryKeyPrompt(ILocalizer localizer) : IRecoveryKeyPrompt
{
    private readonly ILocalizer _localizer = localizer ?? throw new ArgumentNullException(nameof(localizer));

    public Task<string?> PromptAsync(string backupPath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(backupPath);
        cancellationToken.ThrowIfCancellationRequested();

        // Restore may run after an await on a pool thread; WPF windows must be
        // created and shown on the dispatcher that owns the application.
        if (System.Windows.Application.Current?.Dispatcher is { } dispatcher && !dispatcher.CheckAccess())
        {
            return dispatcher.InvokeAsync(ShowDialog).Task;
        }

        return Task.FromResult(ShowDialog());
    }

    private string? ShowDialog()
    {
        var window = new RecoveryKeyWindow(_localizer);
        return window.ShowDialog() == true ? window.RecoveryKey : null;
    }
}
