using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using Pencil2.App.Settings;

namespace Pencil2.App.Settings.Views;

public partial class UsersAdminView : UserControl
{
    private UsersAdminViewModel? _viewModel;

    public UsersAdminView()
    {
        InitializeComponent();
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        }

        _viewModel = DataContext as UsersAdminViewModel;
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        }
    }

    private void OnPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (DataContext is UsersAdminViewModel viewModel)
        {
            viewModel.NewPassword = NewPasswordBox.Password;
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // M17: the view model clears the password after a create attempt; keep
        // the PasswordBox in sync so the secret does not linger on screen.
        if (e.PropertyName == nameof(UsersAdminViewModel.NewPassword)
            && string.IsNullOrEmpty(_viewModel?.NewPassword))
        {
            NewPasswordBox.Clear();
        }
    }
}
