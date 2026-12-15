// "Remember me" for server-pilot login: persists ONLY server URL, user name and
// the tenant login (routing) code (never passwords, opaque session tokens, or
// correction tokens). Legacy files without a school code load with a null code;
// the login screen then asks for the code (wave 3, §1.5).
using System.Text.Json;
using Pencil2.Contracts.Tenancy;

namespace Pencil2.App.Startup;

public sealed record RememberedPilotCredentials(string? ServerUrl, string? UserName, string? SchoolCode = null);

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
                string? code = doc.RootElement.TryGetProperty("schoolCode", out JsonElement codeEl)
                    ? codeEl.GetString()?.Trim()
                    : null;
                return new RememberedPilotCredentials(
                    string.IsNullOrEmpty(url) ? null : url,
                    string.IsNullOrEmpty(name) ? null : name,
                    string.IsNullOrEmpty(code) ? null : NormalizeOrNull(code));
            }
        }
        catch (Exception)
        {
            // Corrupt convenience file never blocks login.
        }

        return new RememberedPilotCredentials(null, null);
    }

    public void Save(string? serverUrl, string? userName, string? schoolCode = null)
    {
        try
        {
            string url = serverUrl?.Trim() ?? string.Empty;
            string name = userName?.Trim() ?? string.Empty;
            string code = NormalizeOrNull(schoolCode) ?? string.Empty;
            if (url.Length == 0 && name.Length == 0 && code.Length == 0)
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

            File.WriteAllText(_path, JsonSerializer.Serialize(new { serverUrl = url, userName = name, schoolCode = code }));
        }
        catch (Exception)
        {
            // Best-effort convenience feature.
        }
    }

    /// <summary>
    /// Saves only the server origin and last username for an already-bound office device.
    /// Deliberately strips <c>schoolCode</c> so <c>pilot-login.json</c> never grants or remembers school binding.
    /// </summary>
    public void SaveForBoundOffice(string? serverUrl, string? userName)
        => Save(serverUrl, userName, schoolCode: null);

    public void Clear()
    {
        try
        {
            if (File.Exists(_path))
            {
                File.Delete(_path);
            }
        }
        catch (Exception)
        {
            // Best-effort convenience feature.
        }
    }

    private static string? NormalizeOrNull(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        try
        {
            return LoginCode.Normalize(raw);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}
