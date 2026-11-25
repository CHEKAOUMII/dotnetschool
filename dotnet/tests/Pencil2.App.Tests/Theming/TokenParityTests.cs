using System.Xml.Linq;
using Pencil2.App.Tests.TestSupport;
using Xunit;

namespace Pencil2.App.Tests.Theming;

public sealed class TokenParityTests
{
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    internal static List<string> Keys(string file) =>
        [.. XDocument.Load(Path.Combine(SolutionPaths.UiThemes, file))
            .Descendants()
            .Select(e => (string?)e.Attribute(X + "Key"))
            .Where(k => k is not null)
            .Select(k => k!)];

    [Fact]
    public void LightAndDarkDefineTheSameKeys()
    {
        List<string> light = Keys("Colors.Light.xaml");
        List<string> dark = Keys("Colors.Dark.xaml");

        Assert.Empty(light.Except(dark));
        Assert.Empty(dark.Except(light));
        Assert.Equal(light.Count, light.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(dark.Count, dark.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void EveryKeyIsDefinedInExactlyOnePlace()
    {
        // Colors.Light/Dark are alternatives for the same keys, so count the light file only.
        IEnumerable<string> files = Directory.EnumerateFiles(SolutionPaths.UiThemes, "*.xaml")
            .Select(Path.GetFileName)
            .Where(f => f is not null && !f.Equals("Colors.Dark.xaml", StringComparison.OrdinalIgnoreCase))!;
        List<string> all = [.. files.SelectMany(Keys)];
        string[] duplicates = [.. all.GroupBy(k => k, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => g.Key)];

        Assert.True(duplicates.Length == 0, "Duplicate resource keys: " + string.Join(", ", duplicates));
        Assert.All(Keys("Tokens.xaml"), k => Assert.StartsWith("Pencil.", k, StringComparison.Ordinal));
    }

    [Fact]
    public void TimetableThemeTokensAreCompleteTriplets()
    {
        List<string> light = Keys("Colors.Light.xaml");
        HashSet<string> prefixes =
        [
            .. light
                .Where(k => k.StartsWith("Pencil.Timetable.", StringComparison.Ordinal)
                    && k.EndsWith(".Background", StringComparison.Ordinal))
                .Select(k => k[..^".Background".Length])
        ];

        Assert.NotEmpty(prefixes);
        foreach (string prefix in prefixes)
        {
            Assert.Contains(prefix + ".Background", light);
            Assert.Contains(prefix + ".Border", light);
            Assert.Contains(prefix + ".Text", light);
        }
    }
}
