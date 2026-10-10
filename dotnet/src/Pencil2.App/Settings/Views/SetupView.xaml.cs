using System.Windows;
using System.Windows.Controls;

namespace Pencil2.App.Settings.Views;

public partial class SetupView : UserControl
{
    public SetupView()
    {
        InitializeComponent();
    }

    // PasswordBox cannot data-bind; forward the value to the view-model (no logic here).
    private void AdminPassword_Changed(object sender, RoutedEventArgs e)
    {
        if (DataContext is SetupViewModel vm && sender is PasswordBox box)
        {
            vm.AdminPassword = box.Password;
        }
    }
}
