using System.Windows;
using System.Windows.Controls;

namespace Pencil2.App.Absences.Views;

public partial class DailyAbsencesView : UserControl
{
    public DailyAbsencesView()
    {
        InitializeComponent();
    }

    private void OnDateValidationError(object? sender, DatePickerDateValidationErrorEventArgs e)
    {
        e.ThrowException = false;
        (DataContext as DailyAbsencesViewModel)?.RejectUnparseableDate();
    }

    private void ResizeNotesColumn(object sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged)
        {
            return;
        }

        // Keep frozen columns at fixed widths while the notes fill any surplus viewport space.
        double remaining = e.NewSize.Width - SystemParameters.VerticalScrollBarWidth - 2
            - DailyAbsenceGrid.Columns.Where(column => column != NotesColumn).Sum(column => column.Width.Value);
        NotesColumn.Width = Math.Max(NotesColumn.MinWidth, Math.Floor(remaining));
    }
}
