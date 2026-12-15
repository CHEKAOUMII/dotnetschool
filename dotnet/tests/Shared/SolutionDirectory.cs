using System.IO;

namespace Pencil2.TestSupport;

internal static class SolutionDirectory
{
    public static string Root { get; } = Find();

    private static string Find()
    {
        // CI normalizes compile-time source paths. Start from the running test assembly.
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Pencil2.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException($"Could not find Pencil2.sln above {AppContext.BaseDirectory}.");
    }
}
