namespace Pencil2.Server.Reliability;

public interface IConfigVersionService
{
    long CurrentVersion { get; }

    long Bump();
}
