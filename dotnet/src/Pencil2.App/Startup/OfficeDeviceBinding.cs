using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Pencil2.App.Services;
using Pencil2.Contracts.Tenancy;

namespace Pencil2.App.Startup;

/// <summary>
/// Non-secret workstation binding metadata stored in <c>office-binding.json</c>
/// (strictly separated from the convenience <c>pilot-login.json</c> file).
/// </summary>
public sealed record OfficeDeviceBinding(
    string ServerOrigin,
    Guid TenantId,
    string SchoolCode,
    string? SchoolDisplayName,
    string? LogoBase64,
    Guid BindingId,
    string OfficeLabel,
    DateTimeOffset BoundAtUtc);

/// <summary>
/// Active workstation binding together with its unprotected 256-bit binding secret.
/// Never logged or serialized to JSON in plaintext.
/// </summary>
public sealed record OfficeDeviceBindingWithSecret(
    OfficeDeviceBinding Binding,
    string BindingSecret)
{
    public string HeaderValue => OfficeBindingToken.Format(Binding.BindingId, BindingSecret);

    public override string ToString() =>
        $"OfficeDeviceBindingWithSecret(TenantId={Binding.TenantId:D}, SchoolCode={Binding.SchoolCode}, BindingId={Binding.BindingId:D}, BindingSecret=<redacted>)";
}

/// <summary>At-rest protection abstraction for the local workstation binding secret.</summary>
public interface IOfficeSecretProtector
{
    byte[] Protect(byte[] plaintext, byte[] entropy);
    byte[] Unprotect(byte[] protectedData, byte[] entropy);
}

/// <summary>Windows DPAPI CurrentUser protector bound to tenant+binding entropy.</summary>
public sealed class DpapiOfficeSecretProtector : IOfficeSecretProtector
{
    public static DpapiOfficeSecretProtector Instance { get; } = new();

    public byte[] Protect(byte[] plaintext, byte[] entropy) =>
        ProtectedData.Protect(plaintext, entropy, DataProtectionScope.CurrentUser);

    public byte[] Unprotect(byte[] protectedData, byte[] entropy) =>
        ProtectedData.Unprotect(protectedData, entropy, DataProtectionScope.CurrentUser);
}

/// <summary>Durable per-workstation store for the bound office credential.</summary>
public interface IOfficeDeviceBindingStore
{
    OfficeDeviceBindingWithSecret? Load(string? expectedServerOrigin = null);
    void Save(OfficeDeviceBindingWithSecret binding);
    void UpdateMetadata(Guid bindingId, string? schoolDisplayName, string? logoBase64);
    void Clear();
}

/// <summary>
/// Persists the workstation's office binding separately from <see cref="RememberedPilotLogin"/>,
/// protecting the 256-bit binding secret with DPAPI (<see cref="DataProtectionScope.CurrentUser"/>)
/// and tenant/binding entropy. Fails closed (returns <c>null</c>) on missing, corrupt,
/// origin-mismatched, or undecryptable files — never falls back to a default school or
/// to <c>pilot-login.json</c>.
/// </summary>
public sealed class OfficeDeviceBindingStore : IOfficeDeviceBindingStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly string _path;
    private readonly IOfficeSecretProtector _protector;
    private readonly Lock _sync = new();

    public OfficeDeviceBindingStore(string path, IOfficeSecretProtector? protector = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = path;
        _protector = protector ?? DpapiOfficeSecretProtector.Instance;
    }

    public OfficeDeviceBindingWithSecret? Load(string? expectedServerOrigin = null)
    {
        lock (_sync)
        {
            return LoadLocked(expectedServerOrigin);
        }
    }

    public void Save(OfficeDeviceBindingWithSecret binding)
    {
        ArgumentNullException.ThrowIfNull(binding);
        if (binding.Binding.TenantId == Guid.Empty || binding.Binding.BindingId == Guid.Empty)
        {
            throw new ArgumentException("Binding tenant and binding id must not be empty.", nameof(binding));
        }

        if (!ServerPilotOptions.TryNormalizeOrigin(binding.Binding.ServerOrigin, out string normalizedOrigin))
        {
            throw new ArgumentException("Server origin is invalid.", nameof(binding));
        }

        string normalizedCode = LoginCode.Normalize(binding.Binding.SchoolCode);
        if (!OfficeBindingToken.IsValidSecretShape(binding.BindingSecret))
        {
            throw new ArgumentException("Binding secret shape is invalid.", nameof(binding));
        }

        string label = string.IsNullOrWhiteSpace(binding.Binding.OfficeLabel)
            ? throw new ArgumentException("Office label is required.", nameof(binding))
            : binding.Binding.OfficeLabel.Trim();

        byte[] secretBytes = Encoding.UTF8.GetBytes(binding.BindingSecret.Trim());
        byte[] entropy = BuildEntropy(binding.Binding.TenantId, binding.Binding.BindingId);
        byte[] protectedBytes = _protector.Protect(secretBytes, entropy);

        StoredBindingFile payload = new(
            ServerOrigin: normalizedOrigin,
            TenantId: binding.Binding.TenantId,
            SchoolCode: normalizedCode,
            SchoolDisplayName: NullIfWhiteSpace(binding.Binding.SchoolDisplayName),
            LogoBase64: NullIfWhiteSpace(binding.Binding.LogoBase64),
            BindingId: binding.Binding.BindingId,
            OfficeLabel: label,
            BoundAtUtc: binding.Binding.BoundAtUtc,
            ProtectedSecretBase64: Convert.ToBase64String(protectedBytes));

        lock (_sync)
        {
            string? dir = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            File.WriteAllText(_path, JsonSerializer.Serialize(payload, JsonOptions));
        }
    }

    public void UpdateMetadata(Guid bindingId, string? schoolDisplayName, string? logoBase64)
    {
        if (bindingId == Guid.Empty)
        {
            return;
        }

        lock (_sync)
        {
            OfficeDeviceBindingWithSecret? current = LoadLocked(expectedServerOrigin: null);
            if (current is null || current.Binding.BindingId != bindingId)
            {
                return;
            }

            OfficeDeviceBinding updated = current.Binding with
            {
                SchoolDisplayName = NullIfWhiteSpace(schoolDisplayName),
                LogoBase64 = NullIfWhiteSpace(logoBase64),
            };
            Save(current with { Binding = updated });
        }
    }

    public void Clear()
    {
        lock (_sync)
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
                // Best-effort clear.
            }
        }
    }

    private OfficeDeviceBindingWithSecret? LoadLocked(string? expectedServerOrigin)
    {
        try
        {
            if (!File.Exists(_path))
            {
                return null;
            }

            string raw = File.ReadAllText(_path);
            if (string.IsNullOrWhiteSpace(raw))
            {
                return null;
            }

            StoredBindingFile? file = JsonSerializer.Deserialize<StoredBindingFile>(raw, JsonOptions);
            if (file is null
                || file.TenantId == Guid.Empty
                || file.BindingId == Guid.Empty
                || string.IsNullOrWhiteSpace(file.OfficeLabel)
                || string.IsNullOrWhiteSpace(file.ProtectedSecretBase64)
                || !ServerPilotOptions.TryNormalizeOrigin(file.ServerOrigin, out string normalizedOrigin))
            {
                return null;
            }

            if (!string.IsNullOrWhiteSpace(expectedServerOrigin))
            {
                if (!ServerPilotOptions.TryNormalizeOrigin(expectedServerOrigin, out string expectedOrigin)
                    || !string.Equals(normalizedOrigin, expectedOrigin, StringComparison.OrdinalIgnoreCase))
                {
                    return null;
                }
            }

            string normalizedCode = LoginCode.Normalize(file.SchoolCode);
            byte[] protectedBytes = Convert.FromBase64String(file.ProtectedSecretBase64);
            byte[] entropy = BuildEntropy(file.TenantId, file.BindingId);
            byte[] secretBytes = _protector.Unprotect(protectedBytes, entropy);
            string secret = Encoding.UTF8.GetString(secretBytes);
            if (!OfficeBindingToken.IsValidSecretShape(secret))
            {
                return null;
            }

            return new OfficeDeviceBindingWithSecret(
                new OfficeDeviceBinding(
                    normalizedOrigin,
                    file.TenantId,
                    normalizedCode,
                    NullIfWhiteSpace(file.SchoolDisplayName),
                    NullIfWhiteSpace(file.LogoBase64),
                    file.BindingId,
                    file.OfficeLabel.Trim(),
                    file.BoundAtUtc),
                secret);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static byte[] BuildEntropy(Guid tenantId, Guid bindingId) =>
        Encoding.UTF8.GetBytes($"Pencil2.OfficeBinding:{tenantId:D}:{bindingId:N}");

    private static string? NullIfWhiteSpace(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private sealed record StoredBindingFile(
        string ServerOrigin,
        Guid TenantId,
        string SchoolCode,
        string? SchoolDisplayName,
        string? LogoBase64,
        Guid BindingId,
        string OfficeLabel,
        DateTimeOffset BoundAtUtc,
        string ProtectedSecretBase64);
}
