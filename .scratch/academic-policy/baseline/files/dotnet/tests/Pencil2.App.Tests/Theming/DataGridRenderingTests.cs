using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Pencil2.App.Tests.TestSupport;
using Xunit;

namespace Pencil2.App.Tests.Theming;

[Collection(WpfUiCollectionDefinition.Name)]
public sealed class DataGridRenderingTests
{
    [Fact]
    public void PopulatedGridRendersVisibleContent()
    {
        WpfTestApp.Run(() =>
        {
            var grid = new DataGrid { ItemsSource = new List<string> { "Teacher" }, Width = 300, Height = 150 };
            var window = new Window { Content = grid, Width = 320, Height = 200, ShowInTaskbar = false };
            window.Show();
            grid.Measure(new Size(300, 150));
            grid.Arrange(new Rect(0, 0, 300, 150));
            grid.UpdateLayout();

            var bitmap = new RenderTargetBitmap(300, 150, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(grid);
            byte[] pixels = new byte[300 * 150 * 4];
            bitmap.CopyPixels(pixels, 300 * 4, 0);
            window.Close();
            Assert.Contains(pixels.Where((_, index) => index % 4 == 3), alpha => alpha > 0);
        });
    }
}
