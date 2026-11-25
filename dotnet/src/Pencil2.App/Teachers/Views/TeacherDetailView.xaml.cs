using System.Windows;
using System.Windows.Controls;

namespace Pencil2.App.Teachers.Views;

public partial class TeacherDetailView : UserControl
{
    public static readonly DependencyProperty IsEmbeddedProperty = DependencyProperty.Register(
        nameof(IsEmbedded),
        typeof(bool),
        typeof(TeacherDetailView),
        new PropertyMetadata(false));

    public bool IsEmbedded
    {
        get => (bool)GetValue(IsEmbeddedProperty);
        set => SetValue(IsEmbeddedProperty, value);
    }

    public TeacherDetailView()
    {
        InitializeComponent();
    }
}
