using Microsoft.Extensions.DependencyInjection.Extensions;
using Pencil2.Application.Auth;
using Pencil2.Contracts;
using Pencil2.Infrastructure.Auth;

namespace Pencil2.Server.DirectorLicensing;

/// <summary>
/// Stage 03 web slice: personal director accounts, verification, login, recovery (contact-code
/// and manual-request), personal sessions, devices and account-closure requests. The parent host
/// wires this module, protects the authenticated routes with
/// <see cref="IDirectorSessions"/> (storing the verified id via <see cref="DirectorActor.Id"/>),
/// and leaves the session-free routes public exactly as listed in integration.md.
/// </summary>
internal sealed class DirectorIdentityModule : IDirectorModule
{
    public void Register(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.TryAddSingleton<TimeProvider>(TimeProvider.System);
        services.TryAddSingleton<IPasswordHasher, PasswordHasher>();

        DirectorIdentityOptions options = new()
        {
            CodeLifetimeMinutes = ReadInt(configuration, "CodeLifetimeMinutes", 10),
            MaxCodeAttempts = ReadInt(configuration, "MaxCodeAttempts", 5),
            SessionLifetimeDays = ReadInt(configuration, "SessionLifetimeDays", 30),
            MaxActiveDevices = ReadInt(configuration, "MaxActiveDevices", 2),
            RegisterMaxPerHour = ReadInt(configuration, "RegisterMaxPerHour", 5),
            VerifyMaxPerHour = ReadInt(configuration, "VerifyMaxPerHour", 20),
            LoginMaxPerWindow = ReadInt(configuration, "LoginMaxPerWindow", 10),
            LoginWindowMinutes = ReadInt(configuration, "LoginWindowMinutes", 15),
            RecoveryStartMaxPerHour = ReadInt(configuration, "RecoveryStartMaxPerHour", 5),
            RecoveryCompleteMaxPerHour = ReadInt(configuration, "RecoveryCompleteMaxPerHour", 10),
            ManualRecoveryMaxPerHour = ReadInt(configuration, "ManualRecoveryMaxPerHour", 5),
            CodeSendMaxPerHour = ReadInt(configuration, "CodeSendMaxPerHour", 5),
            DeviceRegisterMaxPerHour = ReadInt(configuration, "DeviceRegisterMaxPerHour", 20),
        };
        services.TryAddSingleton(options);

        string? deliveryMode = configuration["DirectorLicensing:Identity:Delivery"];
        if (string.Equals(deliveryMode, "Synthetic", StringComparison.OrdinalIgnoreCase))
        {
            IHostEnvironment? hostEnvironment = services
                .LastOrDefault(d => d.ServiceType == typeof(IHostEnvironment))
                ?.ImplementationInstance as IHostEnvironment;
            if (hostEnvironment is not null && !IsSyntheticHostEnvironmentAllowed(hostEnvironment))
            {
                throw new InvalidOperationException(
                    "Synthetic director contact delivery is forbidden outside Testing or Development host environments.");
            }

            services.TryAddSingleton<IDirectorContactDelivery>(sp =>
            {
                IHostEnvironment? resolvedEnv = sp.GetService<IHostEnvironment>();
                if (resolvedEnv is null || !IsSyntheticHostEnvironmentAllowed(resolvedEnv))
                {
                    throw new InvalidOperationException(
                        "Synthetic director contact delivery is forbidden outside Testing or Development host environments.");
                }

                return new DirectorIdentitySyntheticDelivery();
            });
        }
        else
        {
            // Fail closed until the parent host wires the approved provider.
            services.TryAddSingleton<IDirectorContactDelivery, DirectorIdentityFailClosedDelivery>();
        }

        services.TryAddSingleton(sp => new DirectorIdentityService(
            sp.GetRequiredService<DirectorDatabase>().Identity,
            sp.GetRequiredService<IPasswordHasher>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<IDirectorContactDelivery>(),
            sp.GetRequiredService<DirectorIdentityOptions>(),
            sp.GetService<ILogger<DirectorIdentityService>>()));
        services.TryAddSingleton<IDirectorSessions>(sp => new DirectorIdentitySessions(
            sp.GetRequiredService<DirectorDatabase>().Identity,
            sp.GetRequiredService<TimeProvider>(),
            sp.GetService<ILogger<DirectorIdentitySessions>>()));
    }

    public void Map(IEndpointRouteBuilder routes)
    {
        ArgumentNullException.ThrowIfNull(routes);
        routes.MapPost("/api/v1/director/accounts", DirectorIdentityEndpoints.RegisterAsync);
        routes.MapPost("/api/v1/director/verify", DirectorIdentityEndpoints.VerifyAsync);
        routes.MapPost("/api/v1/director/login", DirectorIdentityEndpoints.LoginAsync);
        routes.MapPost("/api/v1/director/recovery/start", DirectorIdentityEndpoints.RecoveryStartAsync);
        routes.MapPost("/api/v1/director/recovery/complete", DirectorIdentityEndpoints.RecoveryCompleteAsync);
        routes.MapPost("/api/v1/director/recovery/manual", DirectorIdentityEndpoints.ManualRecoveryAsync);
        routes.MapGet("/api/v1/director/me", DirectorIdentityEndpoints.MeAsync);
        routes.MapPost("/api/v1/director/logout", DirectorIdentityEndpoints.LogoutAsync);
        routes.MapGet("/api/v1/director/devices", DirectorIdentityEndpoints.ListDevicesAsync);
        routes.MapPost("/api/v1/director/devices", DirectorIdentityEndpoints.RegisterDeviceAsync);
        routes.MapPost("/api/v1/director/devices/step-up/start", DirectorIdentityEndpoints.DeviceStepUpStartAsync);
        routes.MapPost("/api/v1/director/devices/{deviceId:guid}/revoke", DirectorIdentityEndpoints.RevokeDeviceAsync);
        routes.MapPost("/api/v1/director/account/close", DirectorIdentityEndpoints.CloseAccountAsync);
        routes.MapGet("/api/v1/director/account/closure", DirectorIdentityEndpoints.GetClosureAsync);
    }

    private static bool IsSyntheticHostEnvironmentAllowed(IHostEnvironment environment) =>
        environment.IsEnvironment("Testing") || environment.IsDevelopment();

    private static int ReadInt(IConfiguration configuration, string name, int fallback)
    {
        string? raw = configuration["DirectorLicensing:Identity:" + name];
        return int.TryParse(raw, System.Globalization.NumberStyles.Integer,
            System.Globalization.CultureInfo.InvariantCulture, out int value) && value > 0
            ? value
            : fallback;
    }
}

/// <summary>Thin HTTP handlers: all policy lives in <see cref="DirectorIdentityService"/>.</summary>
internal static class DirectorIdentityEndpoints
{
    public static async Task<IResult> RegisterAsync(
        HttpContext http, DirectorIdentityRegisterRequest? request, DirectorIdentityService service, CancellationToken ct)
    {
        try
        {
            DirectorIdentityRegisterResult result = await service.RegisterAsync(
                request?.FullName, request?.Contact, request?.Password, SourceKey(http), ct).ConfigureAwait(false);
            return Results.Accepted(null, result);
        }
        catch (DirectorIdentityHttpException ex)
        {
            return MapError(http, ex);
        }
        catch (DirectorIdentityDeliveryUnavailableException)
        {
            return DeliveryUnavailable(http);
        }
    }

    public static async Task<IResult> VerifyAsync(
        HttpContext http, DirectorIdentityVerifyRequest? request, DirectorIdentityService service, CancellationToken ct)
    {
        try
        {
            DirectorIdentityVerifyResult result = await service.VerifyAsync(
                request?.Contact, request?.Code, SourceKey(http), ct).ConfigureAwait(false);
            return Results.Ok(result);
        }
        catch (DirectorIdentityHttpException ex)
        {
            return MapError(http, ex);
        }
    }

    public static async Task<IResult> LoginAsync(
        HttpContext http, DirectorIdentityLoginRequest? request, DirectorIdentityService service, CancellationToken ct)
    {
        try
        {
            DirectorIdentityLoginResult result = await service.LoginAsync(
                request?.Contact, request?.Password, request?.DeviceKey, request?.DisplayName, SourceKey(http), ct)
                .ConfigureAwait(false);
            return Results.Ok(new DirectorIdentityLoginResponse(
                result.Token, result.Token, result.DirectorId, result.ExpiresAtUtc,
                Verified: true, result.Status, result.DeviceId, result.DeviceKey));
        }
        catch (DirectorIdentityHttpException ex)
        {
            return MapError(http, ex);
        }
    }

    public static async Task<IResult> RecoveryStartAsync(
        HttpContext http, DirectorIdentityRecoveryStartRequest? request, DirectorIdentityService service, CancellationToken ct)
    {
        try
        {
            await service.StartRecoveryAsync(request?.Contact, SourceKey(http), ct).ConfigureAwait(false);
            return Results.Accepted(null, new { Accepted = true });
        }
        catch (DirectorIdentityHttpException ex)
        {
            return MapError(http, ex);
        }
    }

    public static async Task<IResult> RecoveryCompleteAsync(
        HttpContext http, DirectorIdentityRecoveryCompleteRequest? request, DirectorIdentityService service, CancellationToken ct)
    {
        try
        {
            long version = await service.CompleteRecoveryAsync(
                request?.Contact, request?.Code, request?.NewPassword, SourceKey(http), ct).ConfigureAwait(false);
            return Results.Ok(new { Accepted = true, SecurityVersion = version });
        }
        catch (DirectorIdentityHttpException ex)
        {
            return MapError(http, ex);
        }
    }

    public static async Task<IResult> ManualRecoveryAsync(
        HttpContext http, DirectorIdentityRecoveryStartRequest? request, DirectorIdentityService service, CancellationToken ct)
    {
        try
        {
            await service.RequestManualRecoveryAsync(request?.Contact, SourceKey(http), ct).ConfigureAwait(false);
            return Results.Accepted(null, new { Accepted = true });
        }
        catch (DirectorIdentityHttpException ex)
        {
            return MapError(http, ex);
        }
    }

    public static async Task<IResult> MeAsync(
        HttpContext http, DirectorIdentityService service, CancellationToken ct)
    {
        try
        {
            DirectorIdentityMeResponse me = await service.GetMeAsync(DirectorActor.Id(http), ct).ConfigureAwait(false);
            return Results.Ok(me);
        }
        catch (DirectorIdentityHttpException ex)
        {
            return MapError(http, ex);
        }
    }

    public static async Task<IResult> LogoutAsync(
        HttpContext http, DirectorIdentityService service, CancellationToken ct)
    {
        string? token = DirectorIdentitySessions.ExtractToken(http);
        if (!string.IsNullOrWhiteSpace(token))
        {
            await service.RevokeSessionTokenAsync(token, ct).ConfigureAwait(false);
        }

        return Results.NoContent();
    }

    public static async Task<IResult> ListDevicesAsync(
        HttpContext http, DirectorIdentityService service, CancellationToken ct)
    {
        IReadOnlyList<DirectorIdentityDeviceResponse> devices =
            await service.ListDevicesAsync(DirectorActor.Id(http), ct).ConfigureAwait(false);
        return Results.Ok(devices);
    }

    public static async Task<IResult> RegisterDeviceAsync(
        HttpContext http, DirectorIdentityDeviceRegisterRequest? request, DirectorIdentityService service, CancellationToken ct)
    {
        try
        {
            DirectorIdentityDeviceRegistration result = await service.RegisterDeviceAsync(
                DirectorActor.Id(http), request?.DisplayName, request?.StepUpCode, request?.RevokeDeviceId,
                SourceKey(http), ct).ConfigureAwait(false);
            return Results.Created(
                "/api/v1/director/devices/" + result.DeviceId.ToString("D", System.Globalization.CultureInfo.InvariantCulture),
                new DirectorIdentityDeviceRegisteredResponse(
                    result.DeviceId, result.DisplayName, result.Status, result.DeviceKey, result.CreatedAtUtc));
        }
        catch (DirectorIdentityHttpException ex)
        {
            return MapError(http, ex);
        }
    }

    public static async Task<IResult> DeviceStepUpStartAsync(
        HttpContext http, DirectorIdentityService service, CancellationToken ct)
    {
        try
        {
            await service.StartDeviceStepUpAsync(DirectorActor.Id(http), SourceKey(http), ct).ConfigureAwait(false);
            return Results.Accepted(null, new { Accepted = true });
        }
        catch (DirectorIdentityHttpException ex)
        {
            return MapError(http, ex);
        }
        catch (DirectorIdentityDeliveryUnavailableException)
        {
            return DeliveryUnavailable(http);
        }
    }

    public static async Task<IResult> RevokeDeviceAsync(
        HttpContext http, Guid deviceId, DirectorIdentityService service, CancellationToken ct)
    {
        try
        {
            DirectorIdentityDeviceResponse result =
                await service.RevokeDeviceAsync(DirectorActor.Id(http), deviceId, ct).ConfigureAwait(false);
            return Results.Ok(result);
        }
        catch (DirectorIdentityHttpException ex)
        {
            return MapError(http, ex);
        }
    }

    public static async Task<IResult> CloseAccountAsync(
        HttpContext http, DirectorIdentityCloseRequest? request, DirectorIdentityService service, CancellationToken ct)
    {
        try
        {
            DirectorIdentityClosureResult result = await service.RequestClosureAsync(
                DirectorActor.Id(http), request?.Password, ct).ConfigureAwait(false);
            return Results.Accepted(null, result);
        }
        catch (DirectorIdentityHttpException ex)
        {
            return MapError(http, ex);
        }
    }

    public static async Task<IResult> GetClosureAsync(
        HttpContext http, DirectorIdentityService service, CancellationToken ct)
    {
        try
        {
            DirectorIdentityClosureResult result =
                await service.GetClosureAsync(DirectorActor.Id(http), ct).ConfigureAwait(false);
            return Results.Ok(result);
        }
        catch (DirectorIdentityHttpException ex)
        {
            return MapError(http, ex);
        }
    }

    private static string SourceKey(HttpContext http)
    {
        string? ip = http.Connection.RemoteIpAddress?.ToString();
        return string.IsNullOrWhiteSpace(ip) ? "unknown" : ip;
    }

    private static IResult MapError(HttpContext http, DirectorIdentityHttpException ex)
    {
        if (ex.RetryAfter is TimeSpan retryAfter)
        {
            int seconds = (int)Math.Ceiling(retryAfter.TotalSeconds);
            http.Response.Headers.RetryAfter = seconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        return Results.Json(
            new ApiErrorResponse(ex.Code, ex.Message, "DirectorIdentity", http.TraceIdentifier),
            statusCode: ex.StatusCode);
    }

    private static IResult DeliveryUnavailable(HttpContext http) =>
        Results.Json(
            new ApiErrorResponse(
                "DELIVERY_UNAVAILABLE", "Contact verification delivery is unavailable.", "DirectorIdentity", http.TraceIdentifier),
            statusCode: StatusCodes.Status503ServiceUnavailable);
}
