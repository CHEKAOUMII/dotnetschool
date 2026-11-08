using System.Windows;
using Pencil2.App.Tests.TestSupport;
using Xunit;

namespace Pencil2.App.Tests.Theming;

[Collection(WpfUiCollectionDefinition.Name)]
public sealed class ResourceDictionaryLoadTests
{
    public static TheoryData<string> Files
    {
        get
        {
            TheoryData<string> data = [];
            foreach (string file in Directory.EnumerateFiles(SolutionPaths.UiThemes, "*.xaml").Order(StringComparer.Ordinal))
            {
                data.Add(Path.GetFileName(file));
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(Files))]
    public void EveryThemeDictionaryLoadsThroughItsPackUri(string file)
    {
        WpfTestApp.Run(() =>
        {
            var dictionary = new ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/Pencil2.UI;component/Themes/" + file),
            };
            Assert.NotEmpty(dictionary.Keys.Cast<object>().Concat(dictionary.MergedDictionaries));
        });
    }

    [Theory]
    [MemberData(nameof(Files))]
    public void EveryThemeDictionaryLoadsInIsolationWithoutAmbientResources(string file)
    {
        WpfTestApp.Run(() =>
        {
            var app = global::System.Windows.Application.Current;
            var savedMerged = app.Resources.MergedDictionaries.ToList();
            try
            {
                app.Resources.MergedDictionaries.Clear();
                var dictionary = new ResourceDictionary
                {
                    Source = new Uri("pack://application:,,,/Pencil2.UI;component/Themes/" + file),
                };
                Assert.NotEmpty(dictionary.Keys.Cast<object>().Concat(dictionary.MergedDictionaries));
            }
            finally
            {
                app.Resources.MergedDictionaries.Clear();
                foreach (var d in savedMerged)
                {
                    app.Resources.MergedDictionaries.Add(d);
                }
            }
        });
    }

    [Fact]
    public void LayoutTemplatesLoadsInIsolation()
    {
        WpfTestApp.Run(() =>
        {
            var app = global::System.Windows.Application.Current;
            var savedMerged = app.Resources.MergedDictionaries.ToList();
            try
            {
                app.Resources.MergedDictionaries.Clear();
                var dictionary = new ResourceDictionary
                {
                    Source = new Uri("pack://application:,,,/Pencil2.UI;component/Themes/Templates.Layout.xaml"),
                };
                Assert.NotEmpty(dictionary.Keys.Cast<object>().Concat(dictionary.MergedDictionaries));
            }
            finally
            {
                app.Resources.MergedDictionaries.Clear();
                foreach (var d in savedMerged)
                {
                    app.Resources.MergedDictionaries.Add(d);
                }
            }
        });
    }
}
