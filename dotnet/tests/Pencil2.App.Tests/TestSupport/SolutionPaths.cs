using Pencil2.TestSupport;

namespace Pencil2.App.Tests.TestSupport;

internal static class SolutionPaths
{
    public static string Root => SolutionDirectory.Root;

    public static string UiThemes => Path.Combine(Root, "src", "Pencil2.UI", "Themes");
}
