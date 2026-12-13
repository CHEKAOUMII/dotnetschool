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

    private void OnNewPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (DataContext is UsersAdminViewModel viewModel)
        {
            viewModel.NewPassword = NewPasswordBox.Password;
        }
    }

    private void OnResetPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (DataContext is UsersAdminViewModel viewModel)
        {
            viewModel.ResetPassword = ResetPasswordBox.Password;
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // The view model clears each password after an attempt or cancellation;
        // keep the PasswordBoxes in sync so a secret never lingers on screen.
        // Clearing raises PasswordChanged again, which re-assigns the same
        // empty value to the view model and stops there.
        if (e.PropertyName == nameof(UsersAdminViewModel.NewPassword)
            && string.IsNullOrEmpty(_viewModel?.NewPassword))
        {
            NewPasswordBox.Clear();
        }
        else if (e.PropertyName == nameof(UsersAdminViewModel.ResetPassword)
            && string.IsNullOrEmpty(_viewModel?.ResetPassword))
        {
            ResetPasswordBox.Clear();
        }
    }
}
