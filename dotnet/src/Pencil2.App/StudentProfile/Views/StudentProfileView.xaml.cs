using System.Windows;
using System.Windows.Controls;

namespace Pencil2.App.StudentProfile.Views;

public partial class StudentProfileView : UserControl
{
    private readonly HashSet<ValidationError> _validationErrors = [];
    public StudentProfileView()
    {
        InitializeComponent();
    }

    private void ProfileLayout_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        bool narrow = e.NewSize.Width < 1100;
        SideColumn.Width = narrow ? new GridLength(1, GridUnitType.Star) : new GridLength(300);
        MainColumn.Width = narrow ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        Grid.SetColumn(MainContent, narrow ? 0 : 1);
        Grid.SetRow(MainContent, 0);
        Grid.SetColumn(SideContent, 0);
        Grid.SetRow(SideContent, narrow ? 1 : 0);
        MainContent.Margin = narrow ? new Thickness(0, 0, 0, 12) : new Thickness(0);
        SideContent.Margin = narrow ? new Thickness(0) : new Thickness(0, 0, 12, 0);
    }
    private void MainContent_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        AcademicAverages.Columns = Math.Clamp((int)(e.NewSize.Width / 280), 1, 3);
    }

    private void OnValidationError(object sender, ValidationErrorEventArgs e)
    {
        if (e.Action == ValidationErrorEventAction.Added)
        {
            _validationErrors.Add(e.Error);
        }
        else
        {
            _validationErrors.Remove(e.Error);
        }
        if (DataContext is StudentProfileViewModel viewModel)
        {
            viewModel.HasValidationErrors = _validationErrors.Count > 0;
        }
    }
}
