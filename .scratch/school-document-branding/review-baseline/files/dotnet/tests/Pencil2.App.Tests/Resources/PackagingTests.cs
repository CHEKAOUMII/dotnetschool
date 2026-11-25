using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Pencil2.App.Services;
using Xunit;

namespace Pencil2.App.Tests.Resources;

/// <summary>M9: the app ships with a version, a manifest, a publish profile and CI.</summary>
public sealed class PackagingTests
{
    [Fact]
    public void AssemblyVersionIsStamped()
    {
        Version version = typeof(AppHostFactory).Assembly.GetName().Version!;
        Assert.Equal(new Version(0, 1, 0, 0), version);
    }

    [Fact]
    public void ManifestPublishProfileAndCiWorkflowExist()
    {
        string appDir = Path.Combine(RepoRoot(), "src", "Pencil2.App");
        Assert.True(File.Exists(Path.Combine(appDir, "app.manifest")));

        XDocument project = XDocument.Load(Path.Combine(appDir, "Pencil2.App.csproj"));
        Assert.Contains(
            project.Descendants(),
            e => e.Name.LocalName == "ApplicationManifest" && e.Value == "app.manifest");

        Assert.True(File.Exists(Path.Combine(
            appDir, "Properties", "PublishProfiles", "win-x64.pubxml")));
        Assert.True(File.Exists(Path.Combine(
            RepoRoot(), "..", ".github", "workflows", "dotnet.yml")));
    }

    private static string RepoRoot([CallerFilePath] string path = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, "..", "..", "..", "..", "dotnet"));
}
