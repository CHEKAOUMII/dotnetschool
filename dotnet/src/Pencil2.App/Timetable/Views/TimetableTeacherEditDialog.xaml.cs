using System.Windows;

namespace Pencil2.App.Timetable.Views;

public partial class TimetableTeacherEditDialog : Window
{
    private TimetableTeacherEditViewModel? _viewModel;

    public TimetableTeacherEditDialog()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Closed += OnClosed;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        DetachViewModel();

        if (e.NewValue is TimetableTeacherEditViewModel vm)
        {
            _viewModel = vm;
            _viewModel.RequestClose += OnRequestClose;
        }
    }

    private void OnClosed(object? sender, EventArgs e) => DetachViewModel();

    private void DetachViewModel()
    {
        if (_viewModel is { } viewModel)
        {
            viewModel.RequestClose -= OnRequestClose;
            _viewModel = null;
            viewModel.OnDialogClosed();
        }
    }

    private void OnRequestClose(bool confirmed)
    {
        DialogResult = confirmed;
        Close();
    }
}
