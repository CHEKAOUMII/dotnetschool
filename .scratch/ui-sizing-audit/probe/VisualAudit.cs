using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Pencil2.App.Tests.Theming;
using Pencil2.UI.Controls;
using Pencil2.UI.Theming;

internal static class VisualAudit
{
    public static int Run()
    {
        Type appType = typeof(ViewSmokeTests).Assembly.GetType("Pencil2.App.Tests.TestSupport.WpfTestApp", true)!;
        appType.GetMethod("Run", new[] { typeof(Action) })!.Invoke(null, new object[] { (Action)Capture });
        return 0;
    }

    private static void Capture()
    {
        var app = Application.Current;
        var fonts = ((FontFamily)app.FindResource("Pencil.FontIcons")).Source.Split(',')
            .Select(source => new Typeface(new FontFamily(source.Trim()), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal))
            .Select(type => type.TryGetGlyphTypeface(out GlyphTypeface glyph) ? glyph : null).Where(font => font is not null).ToArray();
        int[] points = JsonSerializer.Deserialize<int[]>(File.ReadAllText(".scratch/ui-sizing-audit/private-use-codepoints.json"))!;
        var glyphs = points.Select(point => new { CodePoint = $"U+{point:X4}", Supported = fonts.Any(font => font!.CharacterToGlyphMap.ContainsKey(point)) }).ToArray();
        File.WriteAllText(".scratch/ui-sizing-audit/runtime-private-use-glyphs.json", JsonSerializer.Serialize(glyphs, new JsonSerializerOptions { WriteIndented = true }));
        if (glyphs.Any(glyph => !glyph.Supported)) throw new Exception("Missing private-use glyphs");
        Console.WriteLine($"PASS all {points.Length} distinct private-use glyphs in XAML and icon/navigation C# sources");

        var themes = new ThemeManager(Path.GetFullPath(".scratch/ui-sizing-audit/temp/visual-theme.json"));
        foreach (AppTheme theme in Enum.GetValues<AppTheme>())
        {
            themes.SetTheme(theme);
            var rows = new StackPanel { FlowDirection = FlowDirection.RightToLeft };
            var title = new TextBlock { Text = "أحجام الأيقونات والأزرار والحقول", Margin = new Thickness(0, 0, 0, 24) };
            title.SetResourceReference(FrameworkElement.StyleProperty, "Ui.Text.Subtitle");
            rows.Children.Add(title);
            var row = new WrapPanel();
            Control[] controls =
            {
                new TextBox { Text = "حقل عادي", Width = 180 },
                new SearchBox { Text = "بحث التلاميذ", Width = 220 },
                new DatePicker { SelectedDate = new DateTime(2026, 11, 15), Width = 170 },
                new Button { Content = "تحديث" },
                new Button { Content = "جميع المستويات" },
            };
            controls[3].SetResourceReference(FrameworkElement.StyleProperty, "Ui.Button.Toolbar");
            controls[4].SetResourceReference(FrameworkElement.StyleProperty, "Ui.Button.FilterPill");
            foreach (Control control in controls)
            {
                control.Margin = new Thickness(0, 0, 12, 0);
                control.VerticalAlignment = VerticalAlignment.Center;
                row.Children.Add(control);
            }
            var chips = new WrapPanel();
            foreach (string caption in new[] { "الحصص المبرمجة: 18 س / أسبوع", "الأنشطة: 18 حصة", "التعارضات: 18" })
            {
                var text = new TextBlock { Text = caption };
                text.SetResourceReference(FrameworkElement.StyleProperty, "Ui.Chip.FilterSummary.Text");
                var chip = new Border { Child = text, Margin = new Thickness(0, 12, 12, 0) };
                chip.SetResourceReference(FrameworkElement.StyleProperty, "Ui.Chip.FilterSummary");
                chips.Children.Add(chip);
            }
            rows.Children.Add(chips);
            rows.Children.Insert(1, row);
            var surface = new Border { Child = rows, Padding = new Thickness(24) };
            surface.SetResourceReference(Border.BackgroundProperty, "Pencil.Background");
            var window = new Window { Content = surface, Width = 1200, Height = 300, ShowInTaskbar = false, ShowActivated = false, Left = -10000, Top = -10000, WindowStartupLocation = WindowStartupLocation.Manual };
            window.SetResourceReference(FrameworkElement.StyleProperty, "Ui.Window");
            try
            {
                window.Show();
                window.UpdateLayout();
                var bitmap = new RenderTargetBitmap((int)surface.ActualWidth, (int)surface.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(surface);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var output = File.Create($".scratch/ui-sizing-audit/controls-{theme.ToString().ToLowerInvariant()}.png");
                encoder.Save(output);
            }
            finally { window.Close(); }
        }
        themes.SetTheme(AppTheme.Light);
    }
}
