namespace Pencil2.Server.Reliability;

public interface IConfigVersionService
{
    long CurrentVersion { get; }

    long Bump();
}

public sealed class InMemoryConfigVersionService : IConfigVersionService
{
    private long _version = 1L;

    public long CurrentVersion => Interlocked.Read(ref _version);

    public long Bump()
    {
        return Interlocked.Increment(ref _version);
    }
}
