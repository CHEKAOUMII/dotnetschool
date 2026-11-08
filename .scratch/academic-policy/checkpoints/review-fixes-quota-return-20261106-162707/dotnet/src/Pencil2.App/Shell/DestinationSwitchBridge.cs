// The shell view-model is created by App.xaml.cs after the DI container, so the
// import center cannot depend on it directly. This singleton is the seam: App
// attaches the shell once it exists, and SwitchAsync is false until then.

using Pencil2.App.Common.Session;

namespace Pencil2.App.Shell;

public sealed class DestinationSwitchBridge : IDestinationSwitcher
{
    private ShellViewModel? _shell;

    /// <summary>Attaches the live shell view-model. Called once from App.xaml.cs.</summary>
    public void Attach(ShellViewModel shell)
    {
        ArgumentNullException.ThrowIfNull(shell);
        _shell = shell;
    }

    public Task<bool> SwitchAsync(
        string? schoolYear, string? cycleCode, CancellationToken ct = default) =>
        _shell is null
            ? Task.FromResult(false)
            : _shell.SwitchDestinationAsync(schoolYear, cycleCode, ct);
}
