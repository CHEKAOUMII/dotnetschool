using System.Globalization;
using System.Xml.Linq;
using Pencil2.App.Tests.TestSupport;
using Xunit;

namespace Pencil2.App.Tests.Theming;

/// <summary>WCAG 2.x contrast guard for the color tokens (design-system.md §1).</summary>
public sealed class ContrastTests
{
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    private readonly record struct Rgba(double R, double G, double B, double A);

    public static TheoryData<string> Themes => new()
    {
        "Light", "Dark", "Standard", "Atlas.Light", "Atlas.Dark",
        "Blue.Light", "Blue.Dark", "Plum.Light", "Plum.Dark",
    };

    private static Dictionary<string, Rgba> Load(string theme) => LoadPalette($"Colors.{theme}.xaml");

    private static Dictionary<string, Rgba> LoadPalette(string file)
    {
        XDocument palette = XDocument.Load(Path.Combine(SolutionPaths.UiThemes, file));
        string? fallback = (string?)palette.Descendants().SingleOrDefault(e => e.Attribute("Source") is not null)
            ?.Attribute("Source");
        Dictionary<string, Rgba> colors = fallback is null ? new(StringComparer.Ordinal) : LoadPalette(fallback);
        foreach (XElement brush in palette.Descendants().Where(e => e.Attribute(X + "Key") is not null && e.Attribute("Color") is not null))
        {
            string key = ((string)brush.Attribute(X + "Key")!).Replace("Pencil.", string.Empty, StringComparison.Ordinal);
            colors[key] = Parse((string)brush.Attribute("Color")!);
        }

        return colors;
    }

    private static Rgba Parse(string hex)
    {
        string h = hex.TrimStart('#');
        int offset = h.Length == 8 ? 2 : 0;
        double a = h.Length == 8 ? Hex(h, 0) : 255;
        return new Rgba(Hex(h, offset), Hex(h, offset + 2), Hex(h, offset + 4), a);
    }

    private static double Hex(string h, int i) => int.Parse(h.AsSpan(i, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);

    private static Rgba Over(Rgba fg, Rgba bg)
    {
        double a = fg.A / 255;
        return new Rgba(fg.R * a + bg.R * (1 - a), fg.G * a + bg.G * (1 - a), fg.B * a + bg.B * (1 - a), 255);
    }

    private static double Channel(double v)
    {
        double c = v / 255;
        return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
    }

    private static double Luminance(Rgba c) => 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);

    private static double Ratio(Rgba a, Rgba b)
    {
        double la = Luminance(a), lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    private static void Pair(Dictionary<string, Rgba> t, string fg, string bg, double min, List<string> failures)
    {
        Rgba surface = Over(t["Surface"], new Rgba(255, 255, 255, 255));
        Rgba back = Over(t[bg], surface);
        Rgba front = Over(t[fg], back);
        double ratio = Ratio(front, back);
        if (ratio < min)
        {
            failures.Add($"{fg} on {bg}: {ratio:0.00} < {min}");
        }
    }

    [Theory]
    [MemberData(nameof(Themes))]
    public void RequiredPairsMeetWcagAa(string theme)
    {
        Dictionary<string, Rgba> t = Load(theme);
        List<string> failures = [];

        foreach (string fg in new[] { "TextMain", "TextMuted", "TextLight" })
        {
            foreach (string bg in new[] { "Surface", "Background", "SurfaceAlt", "Sidebar" })
            {
                Pair(t, fg, bg, 4.5, failures);
            }
        }

        Pair(t, "Primary", "Surface", 4.5, failures);
        foreach (string role in new[] { "Text", "Muted", "Active" })
        {
            Pair(t, "Navigation." + role, "Navigation.Background", 4.5, failures);
            Pair(t, "Navigation." + role, "Navigation.Surface", 4.5, failures);
        }
        Pair(t, "Primary", "Background", 4.5, failures);
        Pair(t, "OnPrimary", "Primary", 4.5, failures);
        Pair(t, "OnPrimary", "PrimaryDark", 4.5, failures);
        Pair(t, "TextMain", "PrimaryMist", 4.5, failures);
        foreach (string semantic in new[] { "Success", "Warning", "Danger", "Info" })
        {
            Pair(t, semantic, "Surface", 4.5, failures);
            Pair(t, semantic, semantic + "Soft", 4.5, failures);
        }

        Pair(t, "Neutral", "Surface", 4.5, failures);
        Pair(t, "Neutral", "SurfaceAlt", 4.5, failures);
        Pair(t, "OnPrimary", "Danger", 4.5, failures);
        foreach (string grade in t.Keys.Where(k => k.StartsWith("Grade", StringComparison.Ordinal)))
        {
            Pair(t, grade, "Surface", 4.5, failures);
        }

        Pair(t, "BorderStrong", "Surface", 3, failures);
        Pair(t, "BorderStrong", "Background", 3, failures);
        Pair(t, "Primary", "Surface", 3, failures);

        Assert.True(
            failures.Count == 0,
            theme + " contrast failures:" + Environment.NewLine + string.Join(Environment.NewLine, failures));
    }

    [Theory]
    [MemberData(nameof(Themes))]
    public void TimetableCategoryPairsMeetAccessibleContrast(string theme)
    {
        Dictionary<string, Rgba> t = Load(theme);
        List<string> failures = [];
        HashSet<string> prefixes =
        [
            .. t.Keys
                .Where(k => k.StartsWith("Timetable.", StringComparison.Ordinal)
                    && k.EndsWith(".Background", StringComparison.Ordinal))
                .Select(k => k[..^".Background".Length])
        ];

        Assert.NotEmpty(prefixes);
        foreach (string prefix in prefixes)
        {
            string background = prefix + ".Background";
            string border = prefix + ".Border";
            string text = prefix + ".Text";
            Assert.True(t.ContainsKey(background) && t.ContainsKey(border) && t.ContainsKey(text),
                $"Incomplete timetable token triplet '{prefix}'.");

            Pair(t, text, background, 4.5, failures);
            Pair(t, border, background, 3, failures);
        }

        Assert.True(
            failures.Count == 0,
            theme + " timetable contrast failures:" + Environment.NewLine + string.Join(Environment.NewLine, failures));
    }
}
