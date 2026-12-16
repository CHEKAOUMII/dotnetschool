using Npgsql;

namespace Pencil2.Server.DirectorLicensing;

/// <summary>Only mounted by the opted-in multi-school host.</summary>
internal interface IDirectorModule
{
    void Register(IServiceCollection services, IConfiguration configuration);
    void Map(IEndpointRouteBuilder routes);
}

internal sealed record DirectorDatabase(
    NpgsqlDataSource Identity,
    NpgsqlDataSource Owner,
    NpgsqlDataSource Entitlements,
    NpgsqlDataSource Reports);

internal interface IDirectorSessions
{
    Task<Guid?> AuthenticateAsync(HttpContext context, CancellationToken ct);
}

internal interface IOwnerSessions
{
    Task<Guid?> AuthenticateAsync(HttpContext context, CancellationToken ct);

    Task<bool> ConsumeAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        Guid ownerId, string sessionToken, Guid challengeId, string proof,
        string resource, Guid resourceId, long revision, string action, string payload,
        CancellationToken ct);
}

internal static class DirectorActor
{
    internal const string OwnerCookie = "__Host-nibras-owner";
    internal static Guid Id(HttpContext context) => context.Items[typeof(DirectorActor)] is Guid id
        ? id : throw new InvalidOperationException("Missing verified actor.");
}
