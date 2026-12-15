using System.Windows;
using System.Windows.Controls;

namespace Pencil2.App.Settings.Views;

public partial class SchoolIdentityView : UserControl
{
    public SchoolIdentityView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is SchoolIdentityViewModel oldVm)
        {
            oldVm.FocusSchoolNameRequested -= OnFocusSchoolNameRequested;
        }

        if (e.NewValue is SchoolIdentityViewModel newVm)
        {
            newVm.FocusSchoolNameRequested += OnFocusSchoolNameRequested;
        }
    }

    private void OnFocusSchoolNameRequested(object? sender, EventArgs e)
    {
        SchoolNameTextBox.Focus();
        SchoolNameTextBox.SelectAll();
    }
}
