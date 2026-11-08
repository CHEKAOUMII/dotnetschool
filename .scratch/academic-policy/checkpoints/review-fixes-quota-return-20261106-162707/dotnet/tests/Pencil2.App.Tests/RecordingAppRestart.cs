using Pencil2.App.Services;

namespace Pencil2.App.Tests;

/// <summary>Test double for the restore relaunch hook; never starts a process.</summary>
internal sealed class RecordingAppRestart : IAppRestart
{
    private int _calls;

    public int Calls => Volatile.Read(ref _calls);

    public void Restart() => Interlocked.Increment(ref _calls);
}
