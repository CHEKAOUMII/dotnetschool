using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using Pencil2.Application.Grades;
using Pencil2.Domain.Grading;

namespace Pencil2.App.Grades.Views;

public partial class GradesResultsView : UserControl
{
    private readonly List<DataGridColumn> subjectColumns = [];
    private readonly List<DataGridColumn> massarSubjectColumns = [];
    private GradesResultsViewModel? boundViewModel;

    public GradesResultsView()
    {
        InitializeComponent();
        DataContextChanged += (_, args) => Bind(args.NewValue as GradesResultsViewModel);
        Loaded += (_, _) => Bind(DataContext as GradesResultsViewModel);
        Unloaded += (_, _) => Bind(null);
    }

    private void Bind(GradesResultsViewModel? viewModel)
    {
        if (ReferenceEquals(boundViewModel, viewModel))
        {
            return;
        }

        if (boundViewModel is not null)
        {
            boundViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        }

        boundViewModel = viewModel;
        if (boundViewModel is not null)
        {
            boundViewModel.PropertyChanged += OnViewModelPropertyChanged;
        }

        RebuildSubjectColumns();
        RebuildMassarSubjectColumns();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(GradesResultsViewModel.SubjectColumns))
        {
            RebuildSubjectColumns();
        }
        else if (e.PropertyName == nameof(GradesResultsViewModel.MassarComparisonSubjectColumns))
        {
            RebuildMassarSubjectColumns();
        }
    }

    private void RebuildMassarSubjectColumns()
    {
        foreach (DataGridColumn column in massarSubjectColumns)
        {
            MassarComparisonGrid.Columns.Remove(column);
        }
        massarSubjectColumns.Clear();

        if (boundViewModel is null || boundViewModel.MassarComparisonSubjectColumns.Count == 0)
        {
            return;
        }

        var headerTemplate = (DataTemplate)Resources["MassarSubjectHeader"];
        var cellTemplate = (DataTemplate)Resources["MassarSubjectCell"];
        var headerStyle = new Style(typeof(DataGridColumnHeader), MassarComparisonGrid.ColumnHeaderStyle);
        headerStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
        headerStyle.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
        var cellStyle = new Style(typeof(DataGridCell), (Style)FindResource(typeof(DataGridCell)));
        cellStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
        cellStyle.Setters.Add(new Setter(Control.VerticalContentAlignmentProperty, VerticalAlignment.Stretch));
        int insertionIndex = MassarComparisonGrid.Columns.IndexOf(MassarPublishedTermColumn) + 1;
        foreach (string subject in boundViewModel.MassarComparisonSubjectColumns)
        {
            var column = new MassarSubjectColumn(massarSubjectColumns.Count, cellTemplate)
            {
                Header = subject,
                HeaderTemplate = headerTemplate,
                HeaderStyle = headerStyle,
                CellStyle = cellStyle,
                CanUserSort = false,
                Width = 128,
            };
            MassarComparisonGrid.Columns.Insert(insertionIndex++, column);
            massarSubjectColumns.Add(column);
        }
    }

    private sealed class MassarSubjectColumn(int index, DataTemplate template) : DataGridTemplateColumn
    {
        protected override FrameworkElement GenerateElement(DataGridCell cell, object dataItem)
        {
            var presenter = new ContentPresenter { ContentTemplate = template };
            presenter.SetBinding(ContentPresenter.ContentProperty,
                new Binding($"DataContext.SubjectCells[{index.ToString(CultureInfo.InvariantCulture)}]")
                {
                    Mode = BindingMode.OneWay,
                    RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(DataGridCell), 1),
                });
            return presenter;
        }
    }

    private void RebuildSubjectColumns()
    {
        foreach (DataGridColumn column in subjectColumns)
        {
            ResultsGrid.Columns.Remove(column);
        }
        subjectColumns.Clear();

        if (boundViewModel is null)
        {
            return;
        }

        Style? numberStyle = TryFindResource("Ui.Results.Number") as Style;
        string format = boundViewModel.CycleCode == CycleCodes.Primary ? "{0:F2}/10" : "{0:F2}";
        int insertionIndex = ResultsGrid.Columns.IndexOf(AverageColumn) + 1;
        for (int index = 0; index < boundViewModel.SubjectColumns.Count; index++)
        {
            string subject = boundViewModel.SubjectColumns[index];
            string bindingPath = $"[{index.ToString(CultureInfo.InvariantCulture)}]";
            var column = new DataGridTextColumn
            {
                Header = new TextBlock { Text = subject, ToolTip = $"المعدل السنوي في {subject}" },
                Binding = new Binding(bindingPath)
                {
                    Mode = BindingMode.OneWay,
                    ConverterCulture = CultureInfo.InvariantCulture,
                    StringFormat = format,
                    TargetNullValue = GradeValues.AveragePlaceholder,
                },
                SortMemberPath = bindingPath,
                Width = DataGridLength.SizeToHeader,
                MinWidth = 96,
            };
            if (numberStyle is not null)
            {
                column.ElementStyle = numberStyle;
            }

            ResultsGrid.Columns.Insert(insertionIndex + index, column);
            subjectColumns.Add(column);
        }

        ResizeResultsColumns(ResultsGrid.ActualWidth);
    }

    internal void SortSubjectColumn(object sender, DataGridSortingEventArgs e)
    {
        int subjectIndex = subjectColumns.IndexOf(e.Column);
        if (subjectIndex < 0 || ResultsGrid.ItemsSource is null
            || CollectionViewSource.GetDefaultView(ResultsGrid.ItemsSource) is not ListCollectionView view)
        {
            return;
        }

        e.Handled = true;
        bool descending = e.Column.SortDirection == ListSortDirection.Ascending;
        view.CustomSort = Comparer<StudentResultRow>.Create((left, right) =>
        {
            double? leftAverage = left?[subjectIndex];
            double? rightAverage = right?[subjectIndex];
            return ContinuousAssessmentMarkOrdering.Compare(
                leftAverage.HasValue ? ContinuousAssessmentCellKind.Mark : ContinuousAssessmentCellKind.Empty,
                leftAverage,
                rightAverage.HasValue ? ContinuousAssessmentCellKind.Mark : ContinuousAssessmentCellKind.Empty,
                rightAverage, descending);
        });
        e.Column.SortDirection = descending ? ListSortDirection.Descending : ListSortDirection.Ascending;
    }

    private void ResizeResultsColumns(object sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged || sender is not DataGrid table)
        {
            return;
        }

        ResizeResultsColumns(table.ActualWidth);
    }

    private void ResizeResultsColumns(double availableWidth)
    {
        var flexibleColumns = new (DataGridColumn Column, double Share)[]
        {
            (StudentNameColumn, 0.31),
            (AverageColumn, 0.25),
            (ZeroAssessmentsColumn, 0.44),
        };
        double fixedWidth = ResultsGrid.Columns
            .Except(flexibleColumns.Select(entry => entry.Column))
            .Sum(column => column.Width.IsAbsolute ? column.Width.Value : Math.Max(column.MinWidth, column.ActualWidth));
        double minimumWidth = flexibleColumns.Sum(entry => entry.Column.MinWidth);
        double frameWidth = ResultsGrid.BorderThickness.Left + ResultsGrid.BorderThickness.Right;
        double extraWidth = Math.Max(0,
            availableWidth - frameWidth - SystemParameters.VerticalScrollBarWidth - fixedWidth - minimumWidth);

        foreach (var (column, share) in flexibleColumns)
        {
            column.Width = column.MinWidth + share * extraWidth;
        }
    }
}
