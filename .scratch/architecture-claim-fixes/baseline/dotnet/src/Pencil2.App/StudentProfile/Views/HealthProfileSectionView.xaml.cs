using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace Pencil2.App.StudentProfile.Views;

public partial class HealthProfileSectionView : UserControl
{
    private const double ReflowBreakpoint = 640;
    private const double ScaleReflowBreakpoint = 800;

    public HealthProfileSectionView()
    {
        InitializeComponent();
    }

    private void HealthFormContainer_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        bool narrow = e.NewSize.Width < ReflowBreakpoint;
        ReflowTwoColumnGrid(SleepNutritionCol1, SleepField, NutritionField, narrow);
        ReflowTwoColumnGrid(TreatmentChronicCol1, TreatmentField, ChronicField, narrow);
        ReflowTwoColumnGrid(PsychSupportReferralCol1, PsychSupportField, PsychReferralField, narrow);
        ReflowScalesGrid(e.NewSize.Width);
    }

    private static void ReflowTwoColumnGrid(
        ColumnDefinition secondColumn,
        FrameworkElement firstField,
        FrameworkElement secondField,
        bool narrow)
    {
        secondColumn.Width = narrow ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        Grid.SetRow(firstField, 0);
        Grid.SetColumn(firstField, 0);
        firstField.Margin = narrow ? new Thickness(0, 0, 0, 8) : new Thickness(0, 0, 8, 0);
        Grid.SetRow(secondField, narrow ? 1 : 0);
        Grid.SetColumn(secondField, narrow ? 0 : 1);
        secondField.Margin = narrow ? new Thickness(0) : new Thickness(8, 0, 0, 0);
    }

    private void ReflowScalesGrid(double width)
    {
        bool narrow = width < ScaleReflowBreakpoint;
        ScalesCol1.Width = narrow ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        ScalesCol2.Width = ScalesCol1.Width;
        FrameworkElement[] fields = [MoodField, MotivationField, ConfidenceField];
        for (int index = 0; index < fields.Length; index++)
        {
            Grid.SetRow(fields[index], narrow ? index : 0);
            Grid.SetColumn(fields[index], narrow ? 0 : index);
            fields[index].Margin = new Thickness(0, 0, narrow ? 0 : 8, narrow ? 8 : 0);
        }
    }

    private void ClearScale_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: ListBox scale }
            && DataContext is StudentProfileViewModel { CanWriteProfile: true })
        {
            scale.SetCurrentValue(Selector.SelectedValueProperty, null);
        }
    }

    private void OnScaleListBoxKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is ListBox scale
            && DataContext is StudentProfileViewModel { CanWriteProfile: true }
            && e.Key is Key.Delete or Key.Back)
        {
            scale.SetCurrentValue(Selector.SelectedValueProperty, null);
            e.Handled = true;
        }
    }
}
