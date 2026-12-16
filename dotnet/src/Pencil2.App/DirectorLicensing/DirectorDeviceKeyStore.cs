using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Pencil2.App.DirectorLicensing;

/// <summary>Only the device key is persisted. Never a director or school session.</summary>
internal sealed class DirectorDeviceKeyStore(string? directory = null)
{
    private readonly string _directory = directory ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Pencil2", "director-devices");

    private static byte[] Scope(Uri server, string contact)
    {
        string normalized = contact.Trim().ToLowerInvariant();
        if (!normalized.Contains('@'))
        {
            normalized = string.Concat(normalized.Where(c => c is not (' ' or '-' or '(' or ')')));
        }
        return SHA256.HashData(Encoding.UTF8.GetBytes(server.AbsoluteUri + "\n" + normalized));
    }

    private string FileName(byte[] scope) => Path.Combine(_directory, Convert.ToHexString(scope) + ".bin");

    internal void Delete(Uri server, string contact)
    {
        try
        {
            File.Delete(FileName(Scope(server, contact)));
        }
        catch (DirectoryNotFoundException)
        {
            // Recovery on a new PC has no local key directory.
        }
    }

    internal string? Read(Uri server, string contact)
    {
        byte[] scope = Scope(server, contact);
        string path = FileName(scope);
        if (!File.Exists(path))
        {
            return null;
        }
        byte[] bytes = ProtectedData.Unprotect(File.ReadAllBytes(path), scope, DataProtectionScope.CurrentUser);
        try { return Encoding.UTF8.GetString(bytes); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    internal void Save(Uri server, string contact, string deviceKey)
    {
        byte[] scope = Scope(server, contact);
        string path = FileName(scope);
        Directory.CreateDirectory(_directory);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        byte[] bytes = Encoding.UTF8.GetBytes(deviceKey);
        try
        {
            File.WriteAllBytes(temp, ProtectedData.Protect(bytes, scope, DataProtectionScope.CurrentUser));
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
            File.Delete(temp);
        }
    }
}
