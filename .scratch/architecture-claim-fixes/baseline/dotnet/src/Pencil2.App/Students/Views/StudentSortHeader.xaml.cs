using System.Windows;
using System.Windows.Controls;

namespace Pencil2.App.Students.Views;

public partial class StudentSortHeader : Button
{
    public static readonly DependencyProperty SortKeyProperty = DependencyProperty.Register(
        nameof(SortKey), typeof(string), typeof(StudentSortHeader), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(
        nameof(Label), typeof(string), typeof(StudentSortHeader), new PropertyMetadata(string.Empty));

    public StudentSortHeader() => InitializeComponent();

    public string SortKey
    {
        get => (string)GetValue(SortKeyProperty);
        set => SetValue(SortKeyProperty, value);
    }

    public string Label
    {
        get => (string)GetValue(LabelProperty);
        set => SetValue(LabelProperty, value);
    }
}
