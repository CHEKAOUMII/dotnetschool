using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;

namespace Pencil2.App.Grades.Views;

public partial class ExamPaperTrackingView : UserControl
{
    private readonly DataGridColumn[] _examColumns;
    private ExamPaperTrackingViewModel? _boundVm;

    public ExamPaperTrackingView()
    {
        InitializeComponent();
        _examColumns =
        [
            Exam1Column, Exam2Column, Exam3Column, Exam4Column, Exam5Column, Exam6Column,
            Exam7Column, Exam8Column, Exam9Column, Exam10Column, Exam11Column, Exam12Column,
        ];
        DataContextChanged += (_, _) =>
        {
            if (IsLoaded)
            {
                BindViewModel(DataContext as ExamPaperTrackingViewModel);
            }
        };
        Loaded += (_, _) => BindViewModel(DataContext as ExamPaperTrackingViewModel);
        Unloaded += (_, _) => BindViewModel(null);
    }

    private void BindViewModel(ExamPaperTrackingViewModel? viewModel)
    {
        if (_boundVm is not null)
        {
            _boundVm.PropertyChanged -= OnViewModelPropertyChanged;
        }

        _boundVm = viewModel;
        if (_boundVm is not null)
        {
            _boundVm.PropertyChanged += OnViewModelPropertyChanged;
        }

        SyncExamColumns();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is null or nameof(ExamPaperTrackingViewModel.ShowExamColumns)
            or nameof(ExamPaperTrackingViewModel.MaxExamColumns))
        {
            SyncExamColumns();
        }
    }

    private void SyncExamColumns()
    {
        int visibleColumns = _boundVm is { ShowExamColumns: true } ? _boundVm.MaxExamColumns : 0;
        for (int index = 0; index < _examColumns.Length; index++)
        {
            _examColumns[index].Visibility = index < visibleColumns ? Visibility.Visible : Visibility.Collapsed;
        }
    }
}
