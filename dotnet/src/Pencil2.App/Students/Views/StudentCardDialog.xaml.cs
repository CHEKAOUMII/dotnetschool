using System.Windows;

namespace Pencil2.App.Students.Views;

public partial class StudentCardDialog : Window
{
    private StudentCardViewModel? _viewModel;

    public StudentCardDialog()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private async void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_viewModel is not null)
        {
            _viewModel.CloseRequested -= OnCloseRequested;
            _viewModel.FullProfileRequested -= OnFullProfileRequested;
            _viewModel = null;
        }

        if (e.NewValue is StudentCardViewModel viewModel)
        {
            _viewModel = viewModel;
            _viewModel.CloseRequested += OnCloseRequested;
            _viewModel.FullProfileRequested += OnFullProfileRequested;
            await _viewModel.LoadCommand.ExecuteAsync(null);
        }
    }

    private void OnCloseRequested() => Close();
    private void OnFullProfileRequested(string _) => Close();
}
