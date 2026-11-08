// Shared App-level file sink for CSV exports (performance page now, reports later).
// Kept behind an interface so the view-model stays testable: the WPF implementation
// shows a SaveFileDialog and writes the service-produced content verbatim (the
// performance CSV already starts with the legacy UTF-8 BOM).

using System.IO;
using System.Text;
using Microsoft.Win32;

namespace Pencil2.App.Services;

public interface ICsvExportSink
{
    /// <summary>Prompts for a destination and writes the content. False = user cancelled.</summary>
    Task<bool> SaveAsync(string suggestedFileName, string content, CancellationToken ct = default);
}

public sealed class SaveFileDialogCsvExportSink : ICsvExportSink
{
    public async Task<bool> SaveAsync(
        string suggestedFileName, string content, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(suggestedFileName);
        ArgumentNullException.ThrowIfNull(content);

        SaveFileDialog dialog = new()
        {
            FileName = suggestedFileName,
            DefaultExt = ".csv",
            Filter = "CSV (*.csv)|*.csv|كل الملفات (*.*)|*.*",
            AddExtension = true,
            OverwritePrompt = true,
        };
        if (dialog.ShowDialog() != true)
        {
            return false;
        }

        // The content already carries the BOM; keep the encoder BOM-free to avoid two.
        await File.WriteAllTextAsync(
            dialog.FileName, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), ct)
            .ConfigureAwait(true);
        return true;
    }
}
