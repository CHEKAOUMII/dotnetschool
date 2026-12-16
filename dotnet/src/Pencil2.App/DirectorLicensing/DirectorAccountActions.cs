using System.Collections.ObjectModel;
using Pencil2.App.Services;
using Pencil2.Contracts.Client;

namespace Pencil2.App.DirectorLicensing;

public sealed record DirectorPersonalDevice(Guid Id, string DisplayName, string Status, DateTimeOffset CreatedAtUtc)
{
    public string Label => $"{DisplayName} · {CreatedAtUtc.ToLocalTime():yyyy-MM-dd HH:mm} · {Id.ToString("N")[..6]}";
}

public sealed partial class DirectorLicensingViewModel
{
    private readonly ILocalizer _labels;
    private Guid? _currentDeviceId;
    public string this[string key] => _labels.GetString($"Director.Account.{key}");
    public ObservableCollection<DirectorPersonalDevice> PersonalDevices { get; } = [];

    public Task<bool> RequestRecoveryAsync(bool manual, CancellationToken ct = default) =>
        AccountActionAsync(false, async (uri, _, contact) =>
        {
            await _client.RequestRecoveryAsync(uri, contact, manual, ct).ConfigureAwait(true);
            return manual ? "ManualRequested" : "CodeRequested";
        });

    public Task<bool> CompleteRecoveryAsync(string code, string password, CancellationToken ct = default) =>
        AccountActionAsync(false, async (uri, _, contact) =>
        {
            if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(password))
            {
                ErrorMessage = this["MissingProof"];
                return null;
            }
            await _client.CompleteRecoveryAsync(uri, contact, code.Trim(), password, ct).ConfigureAwait(true);
            return "Recovered";
        });

    public Task<bool> LoadDevicesAsync(CancellationToken ct = default) =>
        AccountActionAsync(true, async (uri, token, _) =>
        {
            PersonalDevices.Clear();
            IReadOnlyList<DirectorPersonalDevice> items = await _client.ListDevicesAsync(uri, token!, ct).ConfigureAwait(true);
            if (token != _directorToken)
            {
                return null;
            }
            foreach (DirectorPersonalDevice item in items.Where(item => item.Status == "Active" && item.Id != Guid.Empty))
            {
                PersonalDevices.Add(item);
            }
            return PersonalDevices.Count == 0 ? "NoDevices" : "DevicesLoaded";
        });

    public Task<bool> RevokeDeviceAsync(DirectorPersonalDevice device, CancellationToken ct = default) =>
        AccountActionAsync(true, async (uri, token, _) =>
        {
            if (!PersonalDevices.Contains(device))
            {
                return null;
            }
            await _client.RevokeDeviceAsync(uri, token!, device.Id, ct).ConfigureAwait(true);
            if (token != _directorToken)
            {
                return null;
            }
            PersonalDevices.Remove(device);
            if (_currentDeviceId == device.Id)
            {
                ClearDirectorSession();
            }
            return "Revoked";
        });

    public Task<bool> RequestClosureAsync(string password, CancellationToken ct = default) =>
        AccountActionAsync(true, async (uri, token, _) =>
        {
            if (string.IsNullOrWhiteSpace(password))
            {
                ErrorMessage = this["Password"];
                return null;
            }
            await _client.RequestClosureAsync(uri, token!, password, ct).ConfigureAwait(true);
            return "ClosureRequested";
        });

    private async Task<bool> AccountActionAsync(bool signedIn, Func<Uri, string?, string, Task<string?>> execute)
    {
        ClearMessages();
        if (signedIn != IsSignedIn || !TryRequireCapabilityConfirmed() || !TryResolveServerUri(out Uri? uri)
            || (signedIn && !TryRequireDirectorToken()))
        {
            return false;
        }
        if (!signedIn && string.IsNullOrWhiteSpace(Contact))
        {
            ErrorMessage = this["MissingContact"];
            return false;
        }
        try
        {
            string? result = await execute(uri!, _directorToken, Contact.Trim()).ConfigureAwait(true);
            if (result is null)
            {
                return false;
            }
            StatusMessage = this[result];
            return true;
        }
        catch (Pencil2ApiException ex)
        {
            ClearDirectorSessionIfUnauthorized(ex);
            ErrorMessage = DescribeApiError(ex);
            return false;
        }
        catch (Exception ex) when (ex is not OperationCanceledException && HandleClientError(ex))
        {
            return false;
        }
    }
}
