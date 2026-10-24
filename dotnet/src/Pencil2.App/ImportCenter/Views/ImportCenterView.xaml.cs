using System.Windows;
using System.Windows.Controls;
using Pencil2.UI.Controls;

namespace Pencil2.App.ImportCenter.Views;

public partial class ImportCenterView : UserControl
{
    public ImportCenterView()
    {
        InitializeComponent();
    }

    private void DropZone_DragEnter(object sender, DragEventArgs e)
    {
        if (sender is DependencyObject d)
        {
            Selection.SetIsSelected(d, true);
        }
    }

    private void DropZone_DragLeave(object sender, DragEventArgs e)
    {
        if (sender is DependencyObject d)
        {
            Selection.SetIsSelected(d, false);
        }
    }

    private void DropZone_Drop(object sender, DragEventArgs e)
    {
        if (sender is DependencyObject d)
        {
            Selection.SetIsSelected(d, false);
        }

        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            string[] files = (string[])e.Data.GetData(DataFormats.FileDrop);
            if (DataContext is ImportCenterViewModel vm)
            {
                vm.HandleFileDrop(files);
            }
        }
    }

    private void DropZone_DragOver(object sender, DragEventArgs e)
    {
        if (sender is DependencyObject d)
        {
            Selection.SetIsSelected(d, true);
        }

        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }
        e.Handled = true;
    }
}
