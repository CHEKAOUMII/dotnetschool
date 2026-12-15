using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Pencil2.UI.Controls;

namespace Pencil2.App.ImportCenter.Views;

public partial class ImportCenterView : UserControl
{
    public ImportCenterView()
    {
        InitializeComponent();
    }

    private void ImportOverlay_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (ImportOverlay.IsVisible)
        {
            ImportScroll.ScrollToTop();
            Dispatcher.InvokeAsync(() =>
            {
                if (ImportOverlay.IsVisible)
                {
                    ImportOverlay.MoveFocus(new System.Windows.Input.TraversalRequest(
                        System.Windows.Input.FocusNavigationDirection.First));
                }
            }, DispatcherPriority.Input);
        }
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

        try
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop)
                && e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files
                && DataContext is ImportCenterViewModel vm)
            {
                vm.HandleFileDrop(files);
            }
        }
        catch (System.Runtime.InteropServices.COMException ex)
        {
            Serilog.Log.Warning(ex, "OLE drag-and-drop payload could not be read in Import Center");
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
