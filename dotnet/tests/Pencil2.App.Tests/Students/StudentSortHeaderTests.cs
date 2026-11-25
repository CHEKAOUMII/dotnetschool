using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.App.Students;
using Pencil2.App.Students.Views;
using Pencil2.App.Tests.TestSupport;
using Pencil2.UI;
using Xunit;

namespace Pencil2.App.Tests.Students;

[Collection(WpfUiCollectionDefinition.Name)]
public sealed class StudentSortHeaderTests
{
    [Fact]
    public async Task ClickingDifferentHeadersKeepsSortKeyAndDirectionIndicatorInAgreement()
    {
        using TestHost host = new();
        await WpfTestApp.Run(async () =>
        {
            using var viewModel = ActivatorUtilities.GetServiceOrCreateInstance<StudentsListViewModel>(host.Services);
            var massar = new StudentSortHeader { SortKey = "massar_code", Label = "رمز مسار" };
            var name = new StudentSortHeader { SortKey = "full_name", Label = "الاسم الكامل" };
            var view = new UserControl
            {
                DataContext = viewModel,
                Content = new StackPanel { Children = { massar, name } },
            };
            view.Measure(new Size(1280, 800));
            view.Arrange(new Rect(0, 0, 1280, 800));
            view.UpdateLayout();
            await view.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Loaded);
            try
            {
                await SortAsync(massar);
                Assert.Equal("massar_code", viewModel.SortColumn);
                Assert.Equal(Icons.ChevronUp, Glyph(massar));
                Assert.Empty(Glyph(name));

                await SortAsync(massar);
                Assert.True(viewModel.SortDescending);
                Assert.Equal(Icons.ChevronDown, Glyph(massar));

                await SortAsync(name);
                Assert.Equal("full_name", viewModel.SortColumn);
                Assert.Equal(Icons.ChevronUp, Glyph(name));
                Assert.Empty(Glyph(massar));
            }
            finally
            {
                view.DataContext = null;
            }
        });
    }

    private static async Task SortAsync(StudentSortHeader header)
    {
        await Assert.IsAssignableFrom<IAsyncRelayCommand>(header.Command).ExecuteAsync(header.CommandParameter);
        await header.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.DataBind);
    }

    private static string Glyph(StudentSortHeader header) =>
        ((StackPanel)header.Content).Children.OfType<TextBlock>().Last().Text;
}
