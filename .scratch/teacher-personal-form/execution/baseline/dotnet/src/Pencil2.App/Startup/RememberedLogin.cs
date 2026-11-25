// "Remember me" for the login window: persists ONLY the user name
// (%LOCALAPPDATA%\Pencil2\login.json). Passwords are never stored.
using System.Text.Json;

namespace Pencil2.App.Startup;

public sealed class RememberedLogin
{
    private readonly string _path;

    public RememberedLogin()
        : this(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Pencil2", "login.json"))
    {
    }

    public RememberedLogin(string path)
    {
        _path = path;
    }

    /// <summary>The remembered user name, or null when none is saved.</summary>
    public string? Load()
    {
        try
        {
            if (File.Exists(_path))
            {
                using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(_path));
                if (doc.RootElement.TryGetProperty("userName", out JsonElement value))
                {
                    string? name = value.GetString()?.Trim();
                    return string.IsNullOrEmpty(name) ? null : name;
                }
            }
        }
        catch (Exception)
        {
            // Corrupt file: behave as if nothing was remembered; never block login.
        }

        return null;
    }

    /// <summary>Saves the user name, or forgets it when <paramref name="userName"/> is null/blank.</summary>
    public void Save(string? userName)
    {
        try
        {
            string name = userName?.Trim() ?? string.Empty;
            if (name.Length == 0)
            {
                if (File.Exists(_path))
                {
                    File.Delete(_path);
                }

                return;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path, JsonSerializer.Serialize(new { userName = name }));
        }
        catch (Exception)
        {
            // Best-effort convenience feature.
        }
    }
}
