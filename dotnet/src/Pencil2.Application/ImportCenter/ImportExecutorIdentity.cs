namespace Pencil2.Application.ImportCenter;

/// <summary>
/// Identity of this process as an import executor. A new process receives a new id.
/// Recovery uses it so an attempt this process may still be running stays <c>Started</c>.
/// </summary>
public static class ImportExecutorIdentity
{
    public static string Current { get; } = Guid.NewGuid().ToString("N");
}
