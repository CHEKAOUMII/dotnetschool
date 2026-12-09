using Microsoft.Win32;

namespace Pencil2.App.Staff;

public interface IStaffSaveFileDialog
{
    string? ShowSaveDialog(string filter, string defaultExtension, string suggestedFileName);
}

internal sealed class WpfStaffSaveFileDialog : IStaffSaveFileDialog
{
    public string? ShowSaveDialog(string filter, string defaultExtension, string suggestedFileName)
    {
        var dialog = new SaveFileDialog
        {
            Filter = filter,
            DefaultExt = defaultExtension,
            AddExtension = true,
            FileName = suggestedFileName,
        };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }
}
