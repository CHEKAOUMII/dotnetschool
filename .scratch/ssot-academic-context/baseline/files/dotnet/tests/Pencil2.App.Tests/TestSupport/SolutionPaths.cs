using System.Runtime.CompilerServices;

namespace Pencil2.App.Tests.TestSupport;

internal static class SolutionPaths
{
    public static string Root { get; } = Find();

    public static string UiThemes => Path.Combine(Root, "src", "Pencil2.UI", "Themes");

    private static string Find([CallerFilePath] string callerFile = "")
    {
        DirectoryInfo? directory = new(Path.GetDirectoryName(callerFile)!);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Pencil2.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException($"Could not find Pencil2.sln above {callerFile}.");
    }
}
