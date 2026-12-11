using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Pencil2.Application.Staff;

namespace Pencil2.App.Staff;

public sealed partial class StaffMinutesColumnOption(StaffMinutesColumn column, bool included) : ObservableObject
{
    public StaffMinutesColumn Column { get; } = column;
    public string Label => StaffDocumentContent.ColumnLabel(Column);
    public bool IsOptional => Column != StaffMinutesColumn.Name;
    [ObservableProperty] private bool _included = included;
}

public sealed class StaffMinutesLayoutEditorViewModel : ObservableObject, IDisposable
{
    private bool _isOpen;
    private bool _blankAddresses;
    private StaffMinutesColumnOption? _selectedColumn;

    public ObservableCollection<StaffMinutesColumnOption> Columns { get; } = [];

    public bool IsOpen
    {
        get => _isOpen;
        private set => SetProperty(ref _isOpen, value);
    }

    public bool BlankAddresses
    {
        get => _blankAddresses;
        set
        {
            if (SetProperty(ref _blankAddresses, value) && IsOpen)
            {
                Modified?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    public StaffMinutesColumnOption? SelectedColumn
    {
        get => _selectedColumn;
        set => SetProperty(ref _selectedColumn, value);
    }

    public event EventHandler? Modified;

    public void Open(StaffMinutesLayout layout)
    {
        SetDraft(layout);
        IsOpen = true;
    }

    public void Close() => IsOpen = false;

    public void Restore(StaffMinutesLayout layout) => SetDraft(layout);

    public bool CanMove(int direction, bool isBusy) =>
        IsOpen && !isBusy && SelectedColumn is { } column
        && Columns.IndexOf(column) + direction >= 0
        && Columns.IndexOf(column) + direction < Columns.Count;

    public void Move(int direction)
    {
        StaffMinutesColumnOption column = SelectedColumn!;
        int oldIndex = Columns.IndexOf(column);
        Columns.Move(oldIndex, oldIndex + direction);
        SelectedColumn = column;
        Modified?.Invoke(this, EventArgs.Empty);
    }

    public StaffMinutesLayout BuildLayout() =>
        new(Columns.Where(option => option.Included).Select(option => option.Column).ToArray(), BlankAddresses);

    private void SetDraft(StaffMinutesLayout layout)
    {
        UnsubscribeColumns();
        Columns.Clear();
        foreach (StaffMinutesColumn column in layout.Columns.Concat(Enum.GetValues<StaffMinutesColumn>().Except(layout.Columns)))
        {
            var option = new StaffMinutesColumnOption(column, layout.Columns.Contains(column));
            option.PropertyChanged += ColumnChanged;
            Columns.Add(option);
        }
        BlankAddresses = layout.BlankAddresses;
        SelectedColumn = Columns[0];
        if (IsOpen)
        {
            Modified?.Invoke(this, EventArgs.Empty);
        }
    }

    private void ColumnChanged(object? sender, PropertyChangedEventArgs e) =>
        Modified?.Invoke(this, EventArgs.Empty);

    private void UnsubscribeColumns()
    {
        foreach (StaffMinutesColumnOption option in Columns)
        {
            option.PropertyChanged -= ColumnChanged;
        }
    }

    public void Dispose() => UnsubscribeColumns();
}
