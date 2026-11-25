using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;

namespace Pencil2.App.Councils.Views;

public partial class ClassCouncilView : UserControl
{
    private ClassCouncilViewModel? _boundVm;

    public ClassCouncilView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Loaded += (_, _) => SyncTermColumns();
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_boundVm is not null)
        {
            _boundVm.PropertyChanged -= OnViewModelPropertyChanged;
        }

        _boundVm = e.NewValue as ClassCouncilViewModel;
        if (_boundVm is not null)
        {
            _boundVm.PropertyChanged += OnViewModelPropertyChanged;
        }

        SyncTermColumns();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is null or nameof(ClassCouncilViewModel.IsTerm2View))
        {
            SyncTermColumns();
        }
    }

    private void SyncTermColumns()
    {
        Visibility term2Visibility = _boundVm?.IsTerm2View == true
            ? Visibility.Visible
            : Visibility.Collapsed;
        Term2Column.Visibility = term2Visibility;
        GeneralAverageColumn.Visibility = term2Visibility;
    }
}
