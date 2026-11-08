using System.Windows;
using System.Windows.Media;
using Pencil2.App.Tests.TestSupport;
using Xunit;

namespace Pencil2.App.Tests.Theming;

[Collection(WpfUiCollectionDefinition.Name)]
public sealed class FontResourceTests
{
    private static readonly Uri FontsUri = new("pack://application:,,,/Pencil2.UI;component/Fonts/");

    [Fact]
    public void BundledFontFamiliesAreDiscoverable()
    {
        string fontsDir = Path.Combine(SolutionPaths.Root, "src", "Pencil2.UI", "Fonts");
        Assert.True(
            Directory.GetFiles(fontsDir, "*.ttf").Length >= 5,
            "Drop the IBM Plex Sans Arabic and Noto Kufi Arabic TTFs into src/Pencil2.UI/Fonts (see design-system.md).");

        string[] names = WpfTestApp.Run(() =>
            Fonts.GetFontFamilies(FontsUri)
                .SelectMany(f => f.FamilyNames.Values)
                .ToArray());

        Assert.Contains(names, n => n.StartsWith("IBM Plex Sans Arabic", StringComparison.Ordinal));
        Assert.Contains(names, n => n.StartsWith("Noto Kufi Arabic", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Pencil.FontMain", 400)]
    [InlineData("Pencil.FontMain", 600)]
    [InlineData("Pencil.FontMain", 700)]
    [InlineData("Pencil.FontDisplay", 600)]
    [InlineData("Pencil.FontDisplay", 700)]
    public void TokenFontsResolveToTheBundledFaces(string key, int weight)
    {
        WpfTestApp.Run(() =>
        {
            var family = (FontFamily)System.Windows.Application.Current.Resources[key];
            var typeface = new Typeface(family, FontStyles.Normal, FontWeight.FromOpenTypeWeight(weight), FontStretches.Normal);
            Assert.True(typeface.TryGetGlyphTypeface(out GlyphTypeface? glyphs));
            string face = glyphs!.FamilyNames.Values.First();
            Assert.DoesNotContain("Segoe", face, StringComparison.Ordinal);
            Assert.Equal(weight, glyphs.Weight.ToOpenTypeWeight());
        });
    }
}
