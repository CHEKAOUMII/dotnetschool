using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using Pencil2.App.Tests.Architecture;
using Pencil2.App.Tests.Students;
using Pencil2.App.Tests.Theming;
using Pencil2.UI;
using Xunit;

if (args.Contains("--visual")) return VisualAudit.Run();

var failures = new List<string>();
int passed = 0;
async Task Check(string label, Func<object?> invoke)
{
    try
    {
        if (invoke() is Task task) await task;
        Console.WriteLine("PASS " + label);
        passed++;
    }
    catch (Exception error)
    {
        Exception cause = error is TargetInvocationException { InnerException: { } inner } ? inner : error;
        failures.Add(label + ": " + cause);
        Console.WriteLine("FAIL " + label + ": " + cause.Message);
    }
}

var smoke = new ViewSmokeTests();
foreach (MethodInfo method in typeof(ViewSmokeTests).GetMethods().Where(method => method.GetParameters().Length == 0 && method.GetCustomAttribute<FactAttribute>() is not null))
    await Check(method.Name, () => method.Invoke(smoke, null));
foreach (double width in new[] { 1280d, 2000d })
{
    foreach (int index in new[] { 0, 1, 2 })
        await Check($"timetable summaries {index}/{width}, both themes", () => { smoke.TimetableFilterSummariesMatchTheAdjacentInputs(index, width); return null; });
    await Check($"shell icons {width}, both themes", () => { smoke.ShellIconButtonsMatchTheAdjacentInputHeight(width); return null; });
}
foreach (string page in ViewSmokeTests.PageIds)
{
    await Check($"page {page}, both themes", () => { smoke.PageViewLoadsAndLaysOutInBothThemes(page); return null; });
    await Check($"bound page {page}", () => { smoke.PageViewBindsToItsViewModel(page); return null; });
}
foreach (object suite in new object[] { new XamlDesignRulesTests(), new TokenParityTests(), new ThemeManagerTests() })
    foreach (MethodInfo method in suite.GetType().GetMethods().Where(method => method.GetParameters().Length == 0 && method.GetCustomAttribute<FactAttribute>() is not null))
        await Check(suite.GetType().Name + "." + method.Name, () => method.Invoke(suite, null));
var dictionaries = new ResourceDictionaryLoadTests();
foreach (string file in ResourceDictionaryLoadTests.Files)
{
    await Check("dictionary pack URI " + file, () => { dictionaries.EveryThemeDictionaryLoadsThroughItsPackUri(file); return null; });
    await Check("dictionary isolated " + file, () => { dictionaries.EveryThemeDictionaryLoadsInIsolationWithoutAmbientResources(file); return null; });
}
await Check("student sort header interactions", () => new StudentSortHeaderTests().ClickingDifferentHeadersKeepsSortKeyAndDirectionIndicatorInAgreement());

await Check("runtime glyph support", () =>
{
    Type appType = typeof(ViewSmokeTests).Assembly.GetType("Pencil2.App.Tests.TestSupport.WpfTestApp", true)!;
    appType.GetMethod("Run", new[] { typeof(Action) })!.Invoke(null, new object[] { (Action)(() =>
    {
        FontFamily family = (FontFamily)Application.Current.FindResource("Pencil.FontIcons");
        var fonts = new List<GlyphTypeface>();
        foreach (string source in family.Source.Split(','))
            if (new Typeface(new FontFamily(source.Trim()), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal).TryGetGlyphTypeface(out GlyphTypeface glyph))
                fonts.Add(glyph);
        var rows = typeof(Icons).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field.FieldType == typeof(string))
            .Select(field => new { Name = field.Name, Glyph = (string)field.GetValue(null)!, Supported = ((string)field.GetValue(null)!).All(character => fonts.Any(font => font.CharacterToGlyphMap.ContainsKey(character))) }).ToArray();
        File.WriteAllText(".scratch/ui-sizing-audit/runtime-glyphs.json", JsonSerializer.Serialize(rows, new JsonSerializerOptions { WriteIndented = true }));
        if (rows.Any(row => !row.Supported)) throw new Exception("Unsupported glyphs: " + string.Join(", ", rows.Where(row => !row.Supported).Select(row => row.Name)));
        Console.WriteLine($"Glyph support: {rows.Length}/{rows.Length} semantic icon names, {fonts.Count} installed icon fonts");
    }) });
    return null;
});

File.WriteAllText(".scratch/ui-sizing-audit/validation.json", JsonSerializer.Serialize(new { Passed = passed, Failed = failures.Count, Failures = failures }, new JsonSerializerOptions { WriteIndented = true }));
foreach (string failure in failures) Console.Error.WriteLine(failure);
Console.WriteLine($"Checks: {passed} passed, {failures.Count} failed (direct compiled xUnit method invocation)");
return failures.Count == 0 ? 0 : 1;
