using System.IO;
using System.Text;
using Microsoft.Win32;
using Pencil2.Application.StageRules.Packages;

namespace Pencil2.App.StageRules;

public interface IRulePackageFiles
{
    Task<string?> OpenAsync(CancellationToken ct = default);
    Task<bool> SaveAsync(string json, CancellationToken ct = default);
}

public sealed class RulePackageFiles : IRulePackageFiles
{
    public async Task<string?> OpenAsync(CancellationToken ct = default)
    {
        var dialog = new OpenFileDialog { Filter = "JSON (*.json)|*.json", CheckFileExists = true };
        if (dialog.ShowDialog() != true)
        {
            return null;
        }

        using var reader = new StreamReader(dialog.FileName, new UTF8Encoding(false, true), true);
        var text = new StringBuilder();
        char[] buffer = new char[4096];
        int read;
        while ((read = await reader.ReadAsync(buffer.AsMemory(), ct)) != 0)
        {
            if (text.Length + read > RulePackageFormat.MaxInputChars)
            {
                throw new RulePackageFileTooLargeException();
            }

            text.Append(buffer, 0, read);
        }

        return text.ToString();
    }

    public async Task<bool> SaveAsync(string json, CancellationToken ct = default)
    {
        var dialog = new SaveFileDialog
        {
            FileName = "stage-rules.json", Filter = "JSON (*.json)|*.json",
            DefaultExt = ".json", AddExtension = true, OverwritePrompt = true,
        };
        if (dialog.ShowDialog() != true)
        {
            return false;
        }

        ct.ThrowIfCancellationRequested();
        await File.WriteAllTextAsync(dialog.FileName, json, new UTF8Encoding(false), ct);
        return true;
    }
}

public sealed class RulePackageFileTooLargeException : IOException;
