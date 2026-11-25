using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Shapes;
using Pencil2.App.Tests.TestSupport;
using Pencil2.UI.Theming;
using Pencil2.UI.Controls;
using Xunit;

namespace Pencil2.App.Tests.Theming;

/// <summary>
/// Behavior-oriented UI tests for pupil profile styles (Ui.Profile.Radio, Ui.Profile.Toggle,
/// Ui.Profile.ScaleItem, and scoped ProfileForms.xaml).
/// </summary>
[Collection(WpfUiCollectionDefinition.Name)]
public sealed class ProfileStyleTests
{
    [Theory]
    [InlineData(AppTheme.Light)]
    [InlineData(AppTheme.Dark)]
    public void RadioSelectionShowsAndClearsItsIndicator(AppTheme theme)
    {
        InTheme(theme, () =>
        {
            var style = (Style)System.Windows.Application.Current.FindResource("Ui.Profile.Radio");
            Assert.NotNull(style);

            var radio = new RadioButton
            {
                Style = style,
                Content = "نعم",
            };

            var window = new Window { Content = radio, ShowInTaskbar = false };
            window.Show();
            try
            {
                radio.ApplyTemplate();

                var circle = (Border)radio.Template.FindName("Circle", radio);
                var dot = (Ellipse)radio.Template.FindName("Dot", radio);

                Assert.NotNull(circle);
                Assert.NotNull(dot);
                Assert.Equal(18, circle.Width);
                Assert.Equal(18, circle.Height);
                Assert.Equal(Visibility.Collapsed, dot.Visibility);

                radio.IsChecked = true;
                radio.UpdateLayout();
                Assert.Equal(Visibility.Visible, dot.Visibility);

                radio.IsChecked = false;
                radio.UpdateLayout();
                Assert.Equal(Visibility.Collapsed, dot.Visibility);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Theory]
    [InlineData(AppTheme.Light)]
    [InlineData(AppTheme.Dark)]
    public void SelectedOptionKeepsItsCheckmarkSpaceWhenCleared(AppTheme theme)
    {
        InTheme(theme, () =>
        {
            var style = (Style)System.Windows.Application.Current.FindResource("Ui.Profile.Toggle");
            Assert.NotNull(style);

            var toggle = new ToggleButton
            {
                Style = style,
                Content = "نظارات طبية",
            };

            var window = new Window { Content = toggle, SizeToContent = SizeToContent.WidthAndHeight, ShowInTaskbar = false };
            window.Show();
            try
            {
                toggle.ApplyTemplate();
                window.UpdateLayout();
                double unselectedWidth = toggle.ActualWidth;

                var glyph = (TextBlock)toggle.Template.FindName("CheckGlyph", toggle);
                Assert.NotNull(glyph);
                Assert.Equal(Visibility.Hidden, glyph.Visibility);

                toggle.IsChecked = true;
                window.UpdateLayout();
                Assert.Equal(Visibility.Visible, glyph.Visibility);
                Assert.Equal(unselectedWidth, toggle.ActualWidth);

                toggle.IsChecked = false;
                toggle.UpdateLayout();
                Assert.Equal(Visibility.Hidden, glyph.Visibility);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Theory]
    [InlineData(AppTheme.Light)]
    [InlineData(AppTheme.Dark)]
    public void SelectedScaleKeepsItsIndicatorWithoutKeyboardFocus(AppTheme theme)
    {
        InTheme(theme, () =>
        {
            var style = (Style)System.Windows.Application.Current.FindResource("Ui.Profile.ScaleItem");
            Assert.NotNull(style);

            var scaleItem = new ListBoxItem
            {
                Style = style,
                Content = "4",
            };

            var window = new Window { Content = scaleItem, ShowInTaskbar = false };
            window.Show();
            try
            {
                scaleItem.ApplyTemplate();

                var selectionBar = (Border)scaleItem.Template.FindName("SelectionBar", scaleItem);
                Assert.NotNull(selectionBar);
                Assert.Equal(Visibility.Hidden, selectionBar.Visibility);

                scaleItem.IsSelected = true;
                scaleItem.UpdateLayout();
                Assert.Equal(Visibility.Visible, selectionBar.Visibility);
                Assert.Equal(FontWeights.SemiBold, scaleItem.FontWeight);

                scaleItem.IsSelected = false;
                scaleItem.UpdateLayout();
                Assert.Equal(Visibility.Hidden, selectionBar.Visibility);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Theory]
    [InlineData(AppTheme.Light)]
    [InlineData(AppTheme.Dark)]
    public void ProfileLabelsUseBodySizeWithinTheirScopedDictionary(AppTheme theme)
    {
        InTheme(theme, () =>
        {
            var formsDict = new ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/Pencil2.UI;component/Themes/ProfileForms.xaml"),
            };

            var field = new FormField
            {
                Style = (Style)formsDict["Ui.Profile.FormField"],
                Label = "الحالة الصحية",
                Content = new TextBox(),
            };
            var ordinaryField = new FormField { Label = "حقل عادي" };
            var fields = new StackPanel();
            fields.Children.Add(field);
            fields.Children.Add(ordinaryField);

            var window = new Window
            {
                ShowInTaskbar = false,
                Resources = { MergedDictionaries = { formsDict } },
                Content = fields,
            };
            window.Show();
            try
            {
                window.UpdateLayout();
                var profileLabel = (TextBlock)field.Template.FindName("FieldLabel", field);
                var ordinaryLabel = (TextBlock)ordinaryField.Template.FindName("FieldLabel", ordinaryField);
                Assert.Equal(FontWeights.SemiBold, profileLabel.FontWeight);
                Assert.Equal((double)System.Windows.Application.Current.FindResource("Pencil.FontSize.Body"), profileLabel.FontSize);
                Assert.Equal((double)System.Windows.Application.Current.FindResource("Pencil.FontSize.Caption"), ordinaryLabel.FontSize);
            }
            finally
            {
                window.Close();
            }
        });
    }

    private static void InTheme(AppTheme theme, Action test)
    {
        string settingsPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "profile-style-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            WpfTestApp.Run(() =>
            {
                var themes = new ThemeManager(settingsPath);
                try
                {
                    themes.SetTheme(theme);
                    test();
                }
                finally
                {
                    themes.SetTheme(AppTheme.Light);
                }
            });
        }
        finally
        {
            File.Delete(settingsPath);
        }
    }
}
