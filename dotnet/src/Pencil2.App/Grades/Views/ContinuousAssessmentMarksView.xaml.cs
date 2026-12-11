using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using Pencil2.Application.Grades;

namespace Pencil2.App.Grades.Views;

public partial class ContinuousAssessmentMarksView : UserControl
{
    private ContinuousAssessmentMarksViewModel? _bound;

    public ContinuousAssessmentMarksView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Bind(DataContext as ContinuousAssessmentMarksViewModel);
        Loaded += (_, _) => Bind(DataContext as ContinuousAssessmentMarksViewModel);
        Unloaded += (_, _) => Bind(null);
    }

    private void Bind(ContinuousAssessmentMarksViewModel? viewModel)
    {
        if (ReferenceEquals(_bound, viewModel))
        {
            Rebuild();
            return;
        }

        if (_bound is not null)
        {
            _bound.PropertyChanged -= OnViewModelPropertyChanged;
        }

        _bound = viewModel;
        if (_bound is not null)
        {
            _bound.PropertyChanged += OnViewModelPropertyChanged;
        }

        Rebuild();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ContinuousAssessmentMarksViewModel.Columns))
        {
            Rebuild();
        }
    }

    private void Rebuild()
    {
        if (MarksGrid is null)
        {
            return;
        }

        MarksGrid.Columns.Clear();
        if (_bound is null)
        {
            return;
        }

        AddColumn("رمز مسار", ContinuousAssessmentMarkOrdering.StudentCodeColumnKey, nameof(ContinuousAssessmentMarksRowViewModel.StudentCode), 112);
        AddColumn("الاسم", ContinuousAssessmentMarkOrdering.StudentNameColumnKey, nameof(ContinuousAssessmentMarksRowViewModel.StudentName), 180, numeric: false);
        foreach (ContinuousAssessmentColumn column in _bound.Columns)
        {
            AddColumn(column.Header, column.Key, "[" + column.Key + "]", 104);
        }

        AddAverageColumn();
    }

    private void AddColumn(string header, string sortKey, string bindingPath, double width, bool numeric = true)
    {
        var title = new TextBlock { Text = header };
        AutomationProperties.SetName(title, header);
        MarksGrid.Columns.Add(new DataGridTextColumn
        {
            Header = title,
            HeaderStyle = (Style)FindResource(numeric ? "Ui.Results.KeyboardCenteredHeader" : "Ui.Results.KeyboardHeader"),
            ElementStyle = (Style)FindResource(numeric ? "Ui.Results.Number" : "Ui.Results.Cell"),
            Binding = new Binding(bindingPath),
            SortMemberPath = sortKey,
            Width = new DataGridLength(width),
            MinWidth = width,
        });
    }

    private void AddAverageColumn()
    {
        var title = new TextBlock { Text = "معدل المادة" };
        AutomationProperties.SetName(title, "معدل المادة");
        MarksGrid.Columns.Add(new DataGridTemplateColumn
        {
            Header = title,
            HeaderStyle = (Style)FindResource("Ui.Results.KeyboardCenteredHeader"),
            CellTemplate = (DataTemplate)FindResource("Ui.Results.SubjectAverageCell"),
            SortMemberPath = ContinuousAssessmentMarkOrdering.AverageColumnKey,
            Width = new DataGridLength(148),
            MinWidth = 148,
        });
    }

    private void OnPageKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && e.OriginalSource is DataGridColumnHeader { Column: { } column })
        {
            SortColumn(column);
            e.Handled = true;
        }
    }

    private void OnMarksSorting(object sender, DataGridSortingEventArgs e)
    {
        e.Handled = true;
        SortColumn(e.Column);
    }

    private void SortColumn(DataGridColumn selected)
    {
        if (_bound is null)
        {
            return;
        }

        bool descending = selected.SortDirection == ListSortDirection.Ascending;
        ListSortDirection direction = descending ? ListSortDirection.Descending : ListSortDirection.Ascending;
        foreach (DataGridColumn column in MarksGrid.Columns)
        {
            column.SortDirection = ReferenceEquals(column, selected) ? direction : null;
        }

        _bound.ApplySort(selected.SortMemberPath, descending);
    }
}
