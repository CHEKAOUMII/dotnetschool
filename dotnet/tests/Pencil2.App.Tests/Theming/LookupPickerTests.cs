using System.Windows;
using System.Collections.ObjectModel;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Pencil2.App.Tests.TestSupport;
using Pencil2.UI.Controls;
using Pencil2.UI.Text;
using Xunit;

namespace Pencil2.App.Tests.Theming;

[Collection(WpfUiCollectionDefinition.Name)]
public sealed class LookupPickerTests
{
    [Fact]
    public void PickerUsesVirtualizedListAndArabicFrenchCodeMatching()
    {
        WpfTestApp.Run(() =>
        {
            var first = new LookupTestItem("القسم الأول", "Premiere section", "SEC-1");
            var second = new LookupTestItem("الرياضيات", "École secondaire", "MATH");
            var picker = CreatePicker(first, second);
            picker.ApplyTemplate();

            var list = Assert.IsType<ListBox>(picker.Template.FindName("PART_Matches", picker));
            Assert.True(VirtualizingPanel.GetIsVirtualizing(list));
            Assert.Equal(VirtualizationMode.Recycling, VirtualizingPanel.GetVirtualizationMode(list));
            Assert.True(picker.Items.Count >= 2);

            picker.Text = "ecole";
            picker.RefreshMatches();

            Assert.Single(picker.Matches);
            Assert.Equal("MATH", picker.Matches[0].Identifier);

            picker.Text = "MATH";
            picker.RefreshMatches();
            Assert.Single(picker.Matches);
            Assert.Equal(MatchKind.ExactIdentifier, picker.Matches[0].Kind);
        });
    }

    [Fact]
    public void EscapeDismissesAndPreservesPriorSelection()
    {
        WpfTestApp.Run(() =>
        {
            var first = new LookupTestItem("القسم الأول", "Premiere section", "SEC-1");
            var second = new LookupTestItem("الرياضيات", "École secondaire", "MATH");
            var picker = CreatePicker(first, second);
            picker.ApplyTemplate();
            picker.SelectedItem = first;
            picker.SelectedValue = "SEC-1";

            using HwndSource source = new(new HwndSourceParameters("LookupPicker Escape")
            {
                Width = 300,
                Height = 220,
                WindowStyle = unchecked((int)0x80000000),
            })
            {
                RootVisual = picker,
            };

            picker.Open();
            picker.Text = "ecole";
            picker.RefreshMatches();
            Assert.Equal(second, picker.HighlightedMatch?.Item);

            ToggleButton trigger =
                Assert.IsType<ToggleButton>(picker.Template.FindName("PART_Trigger", picker));
            var escape = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Escape)
            {
                RoutedEvent = UIElement.PreviewKeyDownEvent,
            };
            trigger.RaiseEvent(escape);

            Assert.True(escape.Handled);
            Assert.False(picker.IsDropDownOpen);
            Assert.Same(first, picker.SelectedItem);
            Assert.Equal("SEC-1", picker.SelectedValue);
        });
    }

    [Fact]
    public void EnterCommitsOnlyAHighlightedMatchAndNoMatchDoesNothing()
    {
        WpfTestApp.Run(() =>
        {
            var first = new LookupTestItem("القسم الأول", "Premiere section", "SEC-1");
            var second = new LookupTestItem("الرياضيات", "École secondaire", "MATH");
            var picker = CreatePicker(first, second);
            picker.ApplyTemplate();
            picker.SelectedItem = first;
            picker.SelectedValue = "SEC-1";

            using HwndSource source = new(new HwndSourceParameters("LookupPicker Enter")
            {
                Width = 300,
                Height = 220,
                WindowStyle = unchecked((int)0x80000000),
            })
            {
                RootVisual = picker,
            };

            picker.Open();
            picker.Text = "zzz";
            picker.RefreshMatches();
            Assert.Empty(picker.Matches);
            Assert.False(picker.CommitHighlightedMatch());
            Assert.Same(first, picker.SelectedItem);

            picker.Open();
            picker.Text = "MATH";
            picker.RefreshMatches();
            Assert.Single(picker.Matches);
            Assert.NotNull(picker.HighlightedMatch);

            TextBox search =
                Assert.IsType<TextBox>(picker.Template.FindName("PART_SearchInput", picker));
            var enter = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Enter)
            {
                RoutedEvent = UIElement.PreviewKeyDownEvent,
            };
            search.RaiseEvent(enter);

            Assert.True(enter.Handled);
            Assert.False(picker.IsDropDownOpen);
            Assert.Same(second, picker.SelectedItem);
            Assert.Equal("MATH", picker.SelectedValue);
        });
    }

    [Fact]
    public void UpAndDownMoveHighlightWithoutMutatingSelection()
    {
        WpfTestApp.Run(() =>
        {
            var first = new LookupTestItem("القسم الأول", "Premiere section", "SEC-1");
            var second = new LookupTestItem("الرياضيات", "École secondaire", "MATH");
            var picker = CreatePicker(first, second);
            picker.ApplyTemplate();
            picker.SelectedItem = first;
            picker.SelectedValue = "SEC-1";

            picker.Open();
            Assert.Same(first, picker.HighlightedMatch?.Item);

            picker.MoveHighlight(1);
            Assert.Same(second, picker.HighlightedMatch?.Item);
            Assert.Same(first, picker.SelectedItem);

            picker.MoveHighlight(-1);
            Assert.Same(first, picker.HighlightedMatch?.Item);
            Assert.Same(first, picker.SelectedItem);
        });
    }

    [Fact]
    public void ClearRemovesSelectedItemAndValueAndReturnsFocusContract()
    {
        WpfTestApp.Run(() =>
        {
            var first = new LookupTestItem("القسم الأول", "Premiere section", "SEC-1");
            var second = new LookupTestItem("الرياضيات", "École secondaire", "MATH");
            var picker = CreatePicker(first, second);
            picker.ApplyTemplate();
            picker.SelectedItem = first;
            picker.SelectedValue = "SEC-1";

            picker.ClearSelection();

            Assert.Null(picker.SelectedItem);
            Assert.Null(picker.SelectedValue);
            Assert.Equal(string.Empty, picker.Text);
            Assert.Equal(Visibility.Collapsed, picker.ClearVisibility);
        });
    }

    [Fact]
    public void ExternalValueWithoutAMatchDoesNotDisplayAStaleItem()
    {
        WpfTestApp.Run(() =>
        {
            var first = new LookupTestItem("القسم الأول", "Premiere section", "SEC-1");
            var picker = CreatePicker(first);
            picker.ApplyTemplate();
            picker.SelectedItem = first;
            picker.SelectedValue = "SEC-1";

            picker.SelectedValue = "MISSING";

            Assert.Null(picker.SelectedItem);
            Assert.Equal(string.Empty, picker.SelectedText);
            Assert.Null(picker.SelectedValue);
        });
    }

    [Fact]
    public void SelectedValueWaitsForAnInitiallyEmptyObservableSource()
    {
        WpfTestApp.Run(() =>
        {
            var options = new ObservableCollection<LookupTestItem>();
            var picker = CreatePicker(options);
            picker.ApplyTemplate();
            picker.SelectedValue = "SEC-1";

            Assert.Null(picker.SelectedItem);
            options.Add(new LookupTestItem("القسم الأول", "Premiere section", "SEC-1"));
            picker.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);

            Assert.Equal("SEC-1", picker.SelectedItem is LookupTestItem item ? item.Code : null);
            Assert.Equal("القسم الأول", picker.SelectedText);
        });
    }

    private static LookupPicker CreatePicker(params LookupTestItem[] items)
        => CreatePickerCore(items);

    private static LookupPicker CreatePicker(ObservableCollection<LookupTestItem> items)
        => CreatePickerCore(items);

    private static LookupPicker CreatePickerCore(System.Collections.IEnumerable items)
    {
        var picker = new LookupPicker
        {
            DisplayMemberPath = "LabelAr",
            SecondaryMemberPath = "LabelFr",
            IdentifierMemberPath = "Code",
            SelectedValuePath = "Code",
            Placeholder = "اختر عنصراً",
            ItemsSource = items,
            Style = (Style)System.Windows.Application.Current.FindResource(typeof(LookupPicker)),
        };
        picker.RefreshMatches();
        return picker;
    }

    private sealed record LookupTestItem(
        string LabelAr,
        string LabelFr,
        string Code);
}
