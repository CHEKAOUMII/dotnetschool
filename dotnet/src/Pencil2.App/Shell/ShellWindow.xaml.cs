// Code-behind stays logic-free (plan DoD): it only forwards sidebar and
// switcher events to ShellViewModel commands, and registers the implicit
// view templates so navigated view-models render their paired views.
using System.Windows;
using System.Windows.Controls;
using Pencil2.App.Navigation;

namespace Pencil2.App.Shell;

public partial class ShellWindow : Window
{
    public ShellWindow()
    {
        InitializeComponent();
        RegisterPageTemplates();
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

    /// <summary>
    /// Implicit DataTemplates mapping every registered view-model type to its
    /// view (read from the PageRegistrations API). Entries without a
    /// constructible FrameworkElement view are skipped: their pages can still
    /// navigate, the shell just renders them with the default template.
    /// </summary>
    private void RegisterPageTemplates()
    {
        foreach (PageViewEntry entry in PageRegistrations.All)
        {
            if (Resources.Contains(entry.ViewModelType))
            {
                continue;
            }

            if (!typeof(FrameworkElement).IsAssignableFrom(entry.ViewType))
            {
                continue;
            }

            if (entry.ViewType.GetConstructor(Type.EmptyTypes) is null)
            {
                continue;
            }

            DataTemplate template = new() { DataType = entry.ViewModelType };
            template.VisualTree = new FrameworkElementFactory(entry.ViewType);
            Resources.Add(entry.ViewModelType, template);
        }
    }
}
