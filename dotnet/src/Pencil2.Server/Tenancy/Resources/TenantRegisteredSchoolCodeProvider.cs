using Pencil2.Application.SettingsMin;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Server.Tenancy.Resources;

/// <summary>
/// Supplies the official school code from the entered tenant operation's
/// registry snapshot (<see cref="TenantDestination.RegisteredSchoolCode"/>),
/// never from the editable school-identity row. Outside an entered tenant
/// operation (single-school hosting, background reads) no code is registered
/// and identity saves keep their ordinary behaviour; school data access
/// itself still fails closed in the tenant factories.
/// </summary>
public sealed class TenantRegisteredSchoolCodeProvider(TenantOperationScope tenantScope) : IRegisteredSchoolCodeProvider
{
    private readonly TenantOperationScope _tenantScope =
        tenantScope ?? throw new ArgumentNullException(nameof(tenantScope));

    public Task<string?> GetRegisteredSchoolCodeAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        string? registered;
        try
        {
            registered = _tenantScope.RequireCurrent().RegisteredSchoolCode;
        }
        catch (InvalidOperationException)
        {
            return Task.FromResult<string?>(null);
        }

        string? trimmed = registered?.Trim();
        return Task.FromResult(string.IsNullOrEmpty(trimmed) ? null : trimmed);
    }
}
