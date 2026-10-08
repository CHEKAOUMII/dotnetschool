// Code-behind stays logic-free (plan DoD): it only forwards sidebar and
// switcher events to ShellViewModel commands.
using System.Windows;
using System.Windows.Controls;
using Pencil2.App.Navigation;

namespace Pencil2.App.Shell;

public partial class ShellWindow : Window
{
    public ShellWindow()
    {
        InitializeComponent();
    }

    private ShellViewModel? ViewModel => DataContext as ShellViewModel;

    private void Sidebar_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is ListBox list && list.SelectedItem is SidebarItem item &&
            ViewModel?.NavigateCommand.CanExecute(item.PageId) == true)
        {
            ViewModel.NavigateCommand.Execute(item.PageId);
        }
    }

    private async void CycleSwitch_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is ComboBox box && box.SelectedItem is CycleOption option &&
            !option.IsDisabled && ViewModel is not null)
        {
            await ViewModel.SwitchCycleAsync(option.CycleCode);
        }
    }
}
