using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace Pencil2.App.Grades.Views;

public partial class PeriodicGradeSheetsView : UserControl
{
    private const int BaseColumnCount = 3;
    private PeriodicGradeSheetsViewModel? _subscribedViewModel;

    public PeriodicGradeSheetsView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        Detach();
        Attach(e.NewValue as PeriodicGradeSheetsViewModel);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is PeriodicGradeSheetsViewModel vm && !ReferenceEquals(_subscribedViewModel, vm))
        {
            Attach(vm);
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) => Detach();

    private void Attach(PeriodicGradeSheetsViewModel? vm)
    {
        if (vm is null)
        {
            return;
        }

        _subscribedViewModel = vm;
        vm.PropertyChanged += OnViewModelPropertyChanged;
        SyncDynamicColumns();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PeriodicGradeSheetsViewModel.CurrentSheet))
        {
            SyncDynamicColumns();
        }
    }

    private void Detach()
    {
        if (_subscribedViewModel is not null)
        {
            _subscribedViewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _subscribedViewModel = null;
        }
    }

    private void SyncDynamicColumns()
    {
        while (WorksheetGrid.Columns.Count > BaseColumnCount)
        {
            WorksheetGrid.Columns.RemoveAt(WorksheetGrid.Columns.Count - 1);
        }

        if (_subscribedViewModel?.CurrentSheet is not { } sheet)
        {
            return;
        }

        Style? cellStyle = TryFindResource("Ui.Cell.Number") as Style;
        foreach (var col in sheet.Columns)
        {
            var gridColumn = new DataGridTextColumn
            {
                Header = col.Header,
                Binding = new Binding { Source = string.Empty, Mode = BindingMode.OneTime },
                IsReadOnly = true,
                Width = new DataGridLength(col.IsActivityColumn ? 144 : 88),
            };
            if (cellStyle is not null)
            {
                gridColumn.ElementStyle = cellStyle;
            }

            WorksheetGrid.Columns.Add(gridColumn);
        }

        if (sheet.Columns.Count <= 6)
        {
            WorksheetGrid.Columns.Add(new DataGridTextColumn
            {
                Header = "ملاحظات",
                Binding = new Binding { Source = string.Empty, Mode = BindingMode.OneTime },
                IsReadOnly = true,
                Width = new DataGridLength(112),
            });
        }
    }
}
