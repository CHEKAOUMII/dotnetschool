// Design-system ratchet: hardcoded visual values must not grow in App XAML and
// must shrink phase by phase. Count-exact allowlist with stale-entry detection,
// modeled on MvvmArchitectureTests. Decisions start with D-UI and name the phase
// that removes the entry (design-system-plan.md, section 6).

using System.Text.RegularExpressions;
using System.Xml.Linq;
using Pencil2.App.Tests.TestSupport;
using Xunit;

namespace Pencil2.App.Tests.Architecture;

public sealed partial class XamlDesignRulesTests
{
    private static readonly HashSet<string> SpacingScale = new(StringComparer.Ordinal) { "0", "4", "8", "12", "16", "24", "32" };

    private static readonly Regex Comments = new(@"<!--.*?-->", RegexOptions.Singleline | RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex HexColor = new(@"""#[0-9A-Fa-f]{3,8}""", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex NamedColor = new(
        @"(?:\b(?:Foreground|Background|BorderBrush|Fill|Stroke)=""|Property=""(?:Foreground|Background|BorderBrush|Fill|Stroke)""\s+Value="")(?!\{)(?!Transparent"")[A-Za-z]+""",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex FontSizeLiteral = new(
        @"(?:\bFontSize=""|Property=""FontSize""\s+Value="")\d",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex StaticToken = new(@"StaticResource\s+Pencil\.", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex FontFamilyLiteral = new(
        @"(?:\bFontFamily=""|Property=""FontFamily""\s+Value="")(?!\{)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex SpacingAttribute = new(
        @"(?:\b(?:Margin|Padding)=""|Property=""(?:Margin|Padding)""\s+Value="")([-\d.,\s]+)""",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex KeyedStyle = new(@"<Style\b[^>]*\bx:Key=", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex LocalBoolToVisibility = new(@"<BooleanToVisibilityConverter", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex UiResourceReference = new(
        @"\{(?:StaticResource|DynamicResource)\s+(?:ResourceKey=)?(Ui\.[A-Za-z0-9_.]+)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex ThemeDictionaryMerge = new(
        @"Pencil2\.UI;component/Themes/([A-Za-z0-9_.]+\.xaml)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly (string Id, string Label, Func<string, int> Count)[] Rules =
    [
        ("R1", "hex color", text => HexColor.Count(text)),
        ("R2", "named color on a brush property", text => NamedColor.Count(text)),
        ("R3", "FontSize literal", text => FontSizeLiteral.Count(text)),
        ("R4", "StaticResource Pencil.* token", text => StaticToken.Count(text)),
        ("R5", "literal FontFamily", text => FontFamilyLiteral.Count(text)),
        ("R6", "Margin/Padding off the spacing scale", CountOffScaleSpacing),
        ("R7", "keyed style inside a view", text => KeyedStyle.Count(text)),
        ("R8", "local BooleanToVisibilityConverter", text => LocalBoolToVisibility.Count(text)),
        ("R9", "Window without Ui.Window style", CountWindowWithoutStyle),
    ];

    [Fact]
    public void AppXamlStaysWithinTheDesignRuleAllowlist()
    {
        Dictionary<string, Dictionary<string, int>> counts = CountApp();
        List<string> problems = [];
        foreach ((string id, string label, _) in Rules)
        {
            Dictionary<string, int> actual = counts[id];
            foreach ((string file, int count) in actual.OrderBy(e => e.Key, StringComparer.Ordinal))
            {
                if (!Allowlist.TryGetValue(id + "|" + file, out Allowance? allowance))
                {
                    problems.Add($"{id} {file}: {count} unapproved {label}(s) (use tokens/styles from Pencil2.UI)");
                }
                else if (allowance.Count != count)
                {
                    problems.Add($"{id} {file}: {count} {label}(s), allowlist expects {allowance.Count}" +
                        (count < allowance.Count ? " (shrunk: lower the allowance)" : string.Empty));
                }
            }
        }

        foreach ((string key, Allowance _) in Allowlist.OrderBy(e => e.Key, StringComparer.Ordinal))
        {
            string[] parts = key.Split('|');
            if (!counts[parts[0]].TryGetValue(parts[1], out int count) || count == 0)
            {
                problems.Add($"{key}: stale allowlist entry (remove it)");
            }
        }

        Assert.True(problems.Count == 0, Environment.NewLine + string.Join(Environment.NewLine, problems));
    }

    [Fact]
    public void UiLibraryNeverUsesStaticResourceTokens()
    {
        string uiRoot = Path.Combine(SolutionPaths.Root, "src", "Pencil2.UI");
        List<string> offenders = [];
        foreach (string file in XamlFiles(uiRoot))
        {
            int count = StaticToken.Count(ReadStripped(file));
            if (count > 0)
            {
                offenders.Add($"{Path.GetRelativePath(SolutionPaths.Root, file)}: {count} (Pencil.* tokens must be DynamicResource)");
            }
        }

        Assert.True(offenders.Count == 0, Environment.NewLine + string.Join(Environment.NewLine, offenders));
    }

    [Fact]
    public void EveryAllowanceNamesADesignDecision() =>
        Assert.All(Allowlist, e => Assert.StartsWith("D-UI", e.Value.Decision, StringComparison.Ordinal));

    [Fact]
    public void AppContainsExpectedNumberOfXamlFiles()
    {
        List<string> files = [.. XamlFiles(Path.Combine(SolutionPaths.Root, "src", "Pencil2.App"))];
        Assert.True(files.Count >= 33, $"Expected at least 33 App XAML files to be scanned, but found {files.Count}");
    }

    [Fact]
    public void RulesCatchSyntheticViolations()
    {
        (string Id, string Snippet)[] cases =
        [
            ("R1", "<Border Background=\"#FFFFFF\" />"),
            ("R2", "<TextBlock Foreground=\"Red\" />"),
            ("R3", "<TextBlock FontSize=\"16\" />"),
            ("R4", "<Border Background=\"{StaticResource Pencil.Primary}\" />"),
            ("R5", "<TextBlock FontFamily=\"Arial\" />"),
            ("R6", "<Border Margin=\"10\" />"),
            ("R7", "<Style x:Key=\"Foo\" TargetType=\"Button\" />"),
            ("R8", "<BooleanToVisibilityConverter x:Key=\"Converter\" />"),
            ("R9", "<Window xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" Style=\"{x:Null}\" />"),
        ];

        foreach (var (id, snippet) in cases)
        {
            var rule = Rules.Single(r => r.Id == id);
            int count = rule.Count(snippet);
            Assert.True(count > 0, $"Rule {id} ({rule.Label}) should detect synthetic violation: {snippet}");
        }
    }

    [Fact]
    public void StudentListPrintServiceDoesNotContainHardcodedColorsOrFonts()
    {
        string file = Path.Combine(SolutionPaths.Root, "src", "Pencil2.App", "Students", "StudentListPrintService.cs");
        string text = File.ReadAllText(file);
        Assert.DoesNotContain("#F3F1EC", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("#DEDBD3", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("0xF3, 0xF1, 0xEC", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("0xDE, 0xDB, 0xD3", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\"Segoe UI\"", text, StringComparison.Ordinal);
    }

    [Fact]
    public void UiLibraryHexColorsAndFontSizeLiteralsStayWithinRules()
    {
        string uiRoot = Path.Combine(SolutionPaths.Root, "src", "Pencil2.UI");
        List<string> offenders = [];
        foreach (string file in XamlFiles(uiRoot))
        {
            string fileName = Path.GetFileName(file);
            if (fileName is "Tokens.xaml" or "GalleryWindow.xaml" or "Colors.Light.xaml" or "Colors.Dark.xaml")
            {
                continue;
            }

            string rel = Path.GetRelativePath(SolutionPaths.Root, file).Replace('\\', '/');
            string text = ReadStripped(file);

            int hex = HexColor.Count(text);
            if (hex > 0)
            {
                offenders.Add($"{rel}: {hex} hex color(s)");
            }

            if (!file.Contains(Path.DirectorySeparatorChar + "Themes" + Path.DirectorySeparatorChar))
            {
                int fs = FontSizeLiteral.Count(text);
                if (fs > 0)
                {
                    offenders.Add($"{rel}: {fs} FontSize literal(s)");
                }
            }
        }

        Assert.True(offenders.Count == 0, Environment.NewLine + string.Join(Environment.NewLine, offenders));
    }

    [Fact]
    public void EveryAppUiResourceReferenceExistsInUiLibrary()
    {
        HashSet<string> globalKeys = CollectAppUiGlobalKeys();
        List<string> missing = [];

        foreach (string file in XamlFiles(Path.Combine(SolutionPaths.Root, "src", "Pencil2.App")))
        {
            string relative = Path.GetRelativePath(SolutionPaths.Root, file).Replace('\\', '/');
            string text = ReadStripped(file);
            foreach (string key in FindMissingUiKeys(text, globalKeys))
            {
                missing.Add($"{relative}: missing Ui resource key '{key}'");
            }
        }

        Assert.True(missing.Count == 0, Environment.NewLine + string.Join(Environment.NewLine, missing));
    }

    [Fact]
    public void UiResourceReferenceValidationFlagsMissingKeys()
    {
        HashSet<string> globalKeys = CollectAppUiGlobalKeys();
        const string sample = """
            <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
              <ComboBox IsEnabled="{Binding Flag, Converter={StaticResource Ui.NotBoolConverter}}" />
              <Button Style="{StaticResource Ui.Button.Default}" />
              <Button Style="{StaticResource Ui.Button.Secondary}" />
            </Grid>
            """;

        List<string> missing = [.. FindMissingUiKeys(sample, globalKeys)];
        Assert.Contains("Ui.NotBoolConverter", missing);
        Assert.Contains("Ui.Button.Default", missing);
        Assert.DoesNotContain("Ui.Button.Secondary", missing);
    }

    private static IEnumerable<string> FindMissingUiKeys(string xamlText, HashSet<string> globalKeys)
    {
        HashSet<string> availableKeys = new(globalKeys, StringComparer.Ordinal);
        string themesRoot = SolutionPaths.UiThemes;

        foreach (Match merge in ThemeDictionaryMerge.Matches(xamlText))
        {
            HashSet<string> visited = new(StringComparer.OrdinalIgnoreCase);
            CollectThemeDictionaryKeys(Path.Combine(themesRoot, merge.Groups[1].Value), themesRoot, availableKeys, visited);
        }

        CollectDeclaredKeys(XDocument.Parse(xamlText), availableKeys);

        HashSet<string> reported = new(StringComparer.Ordinal);
        foreach (Match reference in UiResourceReference.Matches(xamlText))
        {
            string key = reference.Groups[1].Value;
            if (!availableKeys.Contains(key) && reported.Add(key))
            {
                yield return key;
            }
        }
    }

    private static HashSet<string> CollectAppUiGlobalKeys()
    {
        string themesRoot = SolutionPaths.UiThemes;
        HashSet<string> keys = new(StringComparer.Ordinal);
        HashSet<string> visited = new(StringComparer.OrdinalIgnoreCase);
        CollectThemeDictionaryKeys(Path.Combine(themesRoot, "Pencil.xaml"), themesRoot, keys, visited);
        CollectThemeDictionaryKeys(Path.Combine(themesRoot, "Colors.Light.xaml"), themesRoot, keys, visited);
        return keys;
    }

    private static void CollectThemeDictionaryKeys(
        string dictionaryPath,
        string themesRoot,
        HashSet<string> keys,
        HashSet<string> visited)
    {
        string fullPath = Path.GetFullPath(dictionaryPath);
        if (!visited.Add(fullPath) || !File.Exists(fullPath))
        {
            return;
        }

        XDocument doc = XDocument.Parse(ReadStripped(fullPath));
        CollectDeclaredKeys(doc, keys);

        string currentDir = Path.GetDirectoryName(fullPath)!;
        foreach (XElement rd in doc.Descendants().Where(e => e.Name.LocalName == "ResourceDictionary"))
        {
            string? source = (string?)rd.Attribute("Source");
            if (string.IsNullOrWhiteSpace(source))
            {
                continue;
            }

            string childPath = source.Contains("Themes/", StringComparison.OrdinalIgnoreCase)
                ? Path.Combine(themesRoot, Path.GetFileName(source))
                : Path.Combine(currentDir, source);
            CollectThemeDictionaryKeys(childPath, themesRoot, keys, visited);
        }
    }

    private static void CollectDeclaredKeys(XDocument doc, HashSet<string> keys)
    {
        foreach (XElement element in doc.Descendants())
        {
            foreach (XAttribute attribute in element.Attributes())
            {
                if (attribute.Name.LocalName == "Key" && !string.IsNullOrWhiteSpace(attribute.Value))
                {
                    keys.Add(attribute.Value);
                }
            }
        }
    }

    private static Dictionary<string, Dictionary<string, int>> CountApp()
    {
        Dictionary<string, Dictionary<string, int>> result = Rules.ToDictionary(r => r.Id, _ => new Dictionary<string, int>(StringComparer.Ordinal));
        List<string> files = [.. XamlFiles(Path.Combine(SolutionPaths.Root, "src", "Pencil2.App"))];
        Assert.True(files.Count >= 33, $"Expected at least 33 App XAML files to be scanned, but found {files.Count}");
        foreach (string file in files)
        {
            string relative = Path.GetRelativePath(SolutionPaths.Root, file).Replace('\\', '/');
            string text = ReadStripped(file);
            foreach ((string id, _, Func<string, int> count) in Rules)
            {
                int n = count(text);
                if (n > 0)
                {
                    result[id][relative] = n;
                }
            }
        }

        return result;
    }

    private static IEnumerable<string> XamlFiles(string root) =>
        Directory.EnumerateFiles(root, "*.xaml", SearchOption.AllDirectories)
            .Where(f =>
            {
                string rel = Path.GetRelativePath(root, f);
                return !rel.StartsWith("bin" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                    && !rel.StartsWith("obj" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
            });

    private static string ReadStripped(string file) => Comments.Replace(File.ReadAllText(file), string.Empty);

    private static int CountOffScaleSpacing(string text) =>
        SpacingAttribute.Matches(text)
            .Count(m => m.Groups[1].Value
                .Split([',', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                .Any(n => !SpacingScale.Contains(n)));

    private static int CountWindowWithoutStyle(string text)
    {
        XElement root = XDocument.Parse(text).Root!;
        if (root.Name.LocalName != "Window")
        {
            return 0;
        }

        string? style = (string?)root.Attribute("Style");
        return style is not null && style.Contains("Ui.Window", StringComparison.Ordinal) ? 0 : 1;
    }

    private sealed record Allowance(int Count, string Decision);
}
