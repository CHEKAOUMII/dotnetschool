using System.Windows;

namespace Pencil2.App.Timetable.Views;

public partial class TimetableTeacherEditDialog : Window
{
    private TimetableTeacherEditViewModel? _viewModel;

    public TimetableTeacherEditDialog()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_viewModel is not null)
        {
            _viewModel.RequestClose -= OnRequestClose;
            _viewModel = null;
        }

        if (e.NewValue is TimetableTeacherEditViewModel vm)
        {
            _viewModel = vm;
            _viewModel.RequestClose += OnRequestClose;
        }
    }

    private void OnRequestClose(bool confirmed)
    {
        DialogResult = confirmed;
        Close();
    }
}
