using System.Windows;

namespace Pencil2.App.StudentProfile.Views;

public partial class StudentProfileIssuanceHistoryDialog : Window
{
    private StudentProfileIssuanceHistoryViewModel? _viewModel;

    public StudentProfileIssuanceHistoryDialog()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private async void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_viewModel is not null)
        {
            _viewModel.CloseRequested -= OnCloseRequested;
            _viewModel = null;
        }

        if (e.NewValue is StudentProfileIssuanceHistoryViewModel viewModel)
        {
            _viewModel = viewModel;
            _viewModel.CloseRequested += OnCloseRequested;
            await _viewModel.LoadCommand.ExecuteAsync(null);
        }
    }

    private void OnCloseRequested() => Close();
}
