using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Xunit;

namespace Pencil2.App.Tests.Resources;

/// <summary>M16: the French satellite must cover every key in the neutral file.</summary>
public sealed class LocalizationParityTests
{
    [Fact]
    public void FrenchCoversEveryKeyAndHasNoEmptyValues()
    {
        string resources = Path.Combine(
            Path.GetDirectoryName(ThisFile())!, "..", "..", "..", "src", "Pencil2.App", "Resources");
        Dictionary<string, string> neutral = Read(Path.Combine(resources, "Strings.resx"));
        Dictionary<string, string> french = Read(Path.Combine(resources, "Strings.fr.resx"));

        Assert.Empty(neutral.Keys.Except(french.Keys));
        Assert.Empty(french.Keys.Except(neutral.Keys));
        Assert.All(french, pair => Assert.False(string.IsNullOrWhiteSpace(pair.Value), pair.Key));
    }

    private static Dictionary<string, string> Read(string path) =>
        XDocument.Load(path).Root!
            .Elements("data")
            .ToDictionary(
                e => e.Attribute("name")!.Value,
                e => e.Element("value")?.Value ?? string.Empty);

    private static string ThisFile([CallerFilePath] string path = "") => path;
}
