using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;
using Pencil2.Contracts;
using Pencil2.Contracts.Tenancy;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Server.Tenancy;

/// <summary>
/// Immutable identity pinned to one office-watch subscription at subscribe time:
/// the tenant, its normalized login code, the registry access generation and the
/// physical destination observed then. Every later tick re-resolves the tenant
/// live and must still match this pin; a suspended, restored or re-pointed
/// tenant (new access generation or destination) ends the subscription instead
/// of silently following the new destination (T17/T19/T24).
/// </summary>
public sealed record TenantOfficeWatchPin
{
    /// <summary>Connection-items key carrying the normalized login code accepted by the sync filter.</summary>
    public const string LoginCodeItemKey = "tenantOfficeWatchLoginCode";

    public TenantOfficeWatchPin(
        Guid tenantId,
        string loginCodeNormalized,
        long accessGeneration,
        string clusterId,
        string databaseName)
    {
        TenantId = tenantId != Guid.Empty
            ? tenantId
            : throw new ArgumentException("Tenant id must not be empty.", nameof(tenantId));
        LoginCodeNormalized = !string.IsNullOrWhiteSpace(loginCodeNormalized)
            ? loginCodeNormalized
            : throw new ArgumentException("Login code must not be blank.", nameof(loginCodeNormalized));
        AccessGeneration = accessGeneration >= 0
            ? accessGeneration
            : throw new ArgumentOutOfRangeException(nameof(accessGeneration), accessGeneration, "Access generation must not be negative.");
        ClusterId = !string.IsNullOrWhiteSpace(clusterId)
            ? clusterId
            : throw new ArgumentException("Cluster id must not be blank.", nameof(clusterId));
        DatabaseName = !string.IsNullOrWhiteSpace(databaseName)
            ? databaseName
            : throw new ArgumentException("Database name must not be blank.", nameof(databaseName));
    }

    public Guid TenantId { get; init; }

    public string LoginCodeNormalized { get; init; }

    public long AccessGeneration { get; init; }

    public string ClusterId { get; init; }

    public string DatabaseName { get; init; }

    public static TenantOfficeWatchPin FromDestination(TenantDestination destination, string loginCodeNormalized)
    {
        ArgumentNullException.ThrowIfNull(destination);
        return new TenantOfficeWatchPin(
            destination.TenantId,
            LoginCode.Normalize(loginCodeNormalized),
            destination.AccessGeneration,
            destination.ClusterId,
            destination.DatabaseName);
    }

    /// <summary>True when a freshly resolved destination is still the pinned tenant destination.</summary>
    public bool Matches(TenantDestination destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        return TenantId == destination.TenantId
            && AccessGeneration == destination.AccessGeneration
            && string.Equals(ClusterId, destination.ClusterId, StringComparison.Ordinal)
            && string.Equals(DatabaseName, destination.DatabaseName, StringComparison.Ordinal);
    }

    /// <summary>
    /// Reads the single routing header. Exactly one <c>X-School-Code</c> value is
    /// accepted (duplicates, comma-joined values and malformed codes are refused
    /// before any tenant database is touched, T01/T24); the result is the
    /// normalized login code used as the registry routing key.
    /// </summary>
    public static bool TryParseLoginCode(IHeaderDictionary headers, out string normalizedLoginCode)
    {
        ArgumentNullException.ThrowIfNull(headers);
        normalizedLoginCode = string.Empty;
        if (!headers.TryGetValue(Pencil2HttpHeaders.SchoolCode, out StringValues values) || values.Count != 1)
        {
            return false;
        }

        string? raw = values[0];
        if (string.IsNullOrWhiteSpace(raw) || raw.Contains(',', StringComparison.Ordinal))
        {
            return false;
        }

        try
        {
            normalizedLoginCode = LoginCode.Normalize(raw);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}

/// <summary>
/// Routing seam used by the office-watch gate. The production adapter wraps the
/// live fail-closed tenant router; tests substitute a synthetic router so the
/// revalidation decisions (pin mismatch, suspension, registry outage) can be
/// exercised without a database.
/// </summary>
public interface ITenantOfficeWatchRouter
{
    Task<TenantDestination> ResolveAsync(string loginCode, CancellationToken ct = default);

    Task<TenantDestination> ResolveAsync(Guid tenantId, CancellationToken ct = default);
}
