// "Remember me" for server-pilot login: persists ONLY server URL and user name
// (never passwords, opaque session tokens, or correction tokens).
using System.Text.Json;

namespace Pencil2.App.Startup;

public sealed record RememberedPilotCredentials(string? ServerUrl, string? UserName);

public sealed class RememberedPilotLogin(string path)
{
    private readonly string _path = path;

    public RememberedPilotCredentials Load()
    {
        try
        {
            if (File.Exists(_path))
            {
                using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(_path));
                string? url = doc.RootElement.TryGetProperty("serverUrl", out JsonElement urlEl)
                    ? urlEl.GetString()?.Trim()
                    : null;
                string? name = doc.RootElement.TryGetProperty("userName", out JsonElement nameEl)
                    ? nameEl.GetString()?.Trim()
                    : null;
                return new RememberedPilotCredentials(
                    string.IsNullOrEmpty(url) ? null : url,
                    string.IsNullOrEmpty(name) ? null : name);
            }
        }
        catch (Exception)
        {
            // Corrupt convenience file never blocks login.
        }

        return new RememberedPilotCredentials(null, null);
    }

    public void Save(string? serverUrl, string? userName)
    {
        try
        {
            string url = serverUrl?.Trim() ?? string.Empty;
            string name = userName?.Trim() ?? string.Empty;
            if (url.Length == 0 && name.Length == 0)
            {
                if (File.Exists(_path))
                {
                    File.Delete(_path);
                }

                return;
            }

            string? dir = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            File.WriteAllText(_path, JsonSerializer.Serialize(new { serverUrl = url, userName = name }));
        }
        catch (Exception)
        {
            // Best-effort convenience feature.
        }
    }
}
