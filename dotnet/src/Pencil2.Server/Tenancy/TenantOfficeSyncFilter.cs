using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.SignalR;
using Pencil2.Server.Tenancy.Routing;

namespace Pencil2.Server.Tenancy;

/// <summary>
/// Early tenant pin for office-watch connections (registered by
/// <see cref="TenantSyncServiceCollectionExtensions.AddTenantSync"/>). When the
/// composition root carries tenant hosting, the connection must present exactly
/// one well-formed <c>X-School-Code</c> routing header; the normalized code is
/// stored in the connection items for the hub's first tick. No tenant database
/// is touched here: registry resolution and session validation happen per tick
/// inside the gate, so a suspended or unverifiable tenant still ends the stream
/// instead of being decided once at connect time (T17/T19/T24). In preserved
/// single-school mode (no <see cref="TenantRouter"/> registered) the filter is a
/// pass-through and no school header is required.
/// </summary>
internal sealed class TenantOfficeSyncFilter(IServiceProvider services) : IHubFilter
{
    /// <summary>
    /// Validates the single routing header and stores its normalized login code
    /// in the connection items for the hub's first tick. False when the header
    /// is missing, duplicated or malformed.
    /// </summary>
    internal static bool TryPinLoginCode(IHeaderDictionary headers, IDictionary<object, object?> items)
    {
        if (!TenantOfficeWatchPin.TryParseLoginCode(headers, out string normalizedLoginCode))
        {
            return false;
        }

        items[TenantOfficeWatchPin.LoginCodeItemKey] = normalizedLoginCode;
        return true;
    }

    public async Task OnConnectedAsync(HubLifetimeContext context, Func<HubLifetimeContext, Task> next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);

        if (services.GetService<TenantRouter>() is not null)
        {
            HttpRequest? request = context.Context.GetHttpContext()?.Request;
            if (request is null || !TryPinLoginCode(request.Headers, context.Context.Items))
            {
                throw new HubException("Office watch access expired.");
            }
        }

        await next(context).ConfigureAwait(false);
    }
}
