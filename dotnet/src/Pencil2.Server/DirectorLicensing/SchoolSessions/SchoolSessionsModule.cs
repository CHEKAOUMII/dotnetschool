using Pencil2.Application.Auth;
// Stage 11 web slice: POST /api/v1/director/assignments/{id}/open.
// The parent host mounts this module and supplies the verified director via
// DirectorActor.Id(http) (path-specific session filter + version gate); the
// tenant is taken only from the server-side assignment row, never from the
// request. Issuance enters the resolved tenant's own operation scope, proves
// the linked local directeur account inside that tenant's database, and only
// then mints an assignment-bound opaque session.
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Pencil2.Contracts;
using Pencil2.Contracts.Tenancy;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Identity;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Persistence;
using Pencil2.Server.Reliability;
using Pencil2.Server.Security;
using Pencil2.Server.Tenancy;
using Pencil2.Server.Tenancy.Routing;

namespace Pencil2.Server.DirectorLicensing;

/// <summary>Stage-11 school-session module (assignment open + registry validators).</summary>
internal sealed class SchoolSessionsModule : IDirectorModule
{
    public void Register(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IHttpContextAccessor, HttpContextAccessor>();
        services.TryAddSingleton<ISchoolSessionBindingStore>(sp =>
            new DirectorSchoolSessionBindingStore(sp.GetService<DirectorDatabase>()?.Identity));
        services.TryAddSingleton<ISchoolSessionSnapshotLoader>(sp =>
            new DirectorSchoolSessionSnapshotLoader(sp.GetService<DirectorDatabase>()?.Entitlements));
        services.TryAddSingleton<ISchoolSessionAssignmentValidator>(sp =>
            new DirectorSchoolSessionAssignmentValidator(
                sp.GetService<DirectorDatabase>()?.Entitlements,
                sp.GetService<TimeProvider>() ?? TimeProvider.System,
                sp.GetService<DirectorTrialSessions>()));
        services.TryAddSingleton<ISuccessorOfficeApprovalGuard>(sp =>
            new DirectorSuccessorOfficeApprovalGuard(
                sp.GetService<DirectorDatabase>()?.Entitlements,
                sp.GetService<TimeProvider>() ?? TimeProvider.System));
        services.TryAddSingleton<Pencil2.Server.Tenancy.Invitations.IFirstSetupProgressCutoverGuard>(sp =>
            new DirectorFirstSetupCutoverGuard(
                sp.GetService<DirectorDatabase>()?.Entitlements,
                sp.GetService<TimeProvider>() ?? TimeProvider.System));
        services.TryAddTransient<Pencil2.Application.SettingsMin.ILocalDirectorAdminPolicy>(sp =>
            new TenantLocalDirectorAdminPolicy(
                sp.GetRequiredService<ISchoolSessionAssignmentValidator>(),
                sp.GetRequiredService<IDbContextFactory<Pencil2DbContext>>(),
                sp.GetService<TenantOperationScope>(),
                sp.GetService<IHttpContextAccessor>()));
        services.TryAddSingleton<ISchoolSessionDestinationResolver>(sp =>
            new TenantRouterSchoolSessionDestinationResolver(sp.GetService<TenantRouter>()));
        services.TryAddSingleton<ISchoolSessionIssuer>(sp =>
            new DbOpaqueSchoolSessionIssuer(
                sp.GetRequiredService<DbOpaqueSessionStore>(),
                sp.GetService<OfficeBindingStore>(),
                sp.GetService<IHttpContextAccessor>()));
    }

    public void Map(IEndpointRouteBuilder routes)
    {
        ArgumentNullException.ThrowIfNull(routes);
        routes.MapGet("/api/v1/director/assignments", ListAsync);
        routes.MapPost("/api/v1/director/assignments/{id:guid}/open", OpenAsync);
    }

    private static async Task<IResult> ListAsync(HttpContext http, CancellationToken ct)
    {
        var db = http.RequestServices.GetRequiredService<DirectorDatabase>();
        await using var command = db.Identity.CreateCommand("""
            SELECT a.id, a.status, p.school_code, p.school_name
            FROM director.assignments a JOIN director.school_profiles p ON p.tenant_id=a.tenant_id
            WHERE a.director_id=@actor AND a.status IN ('Verified','Active','Ending')
              AND (a.starts_at IS NULL OR a.starts_at<=@now)
              AND (a.ends_at IS NULL OR a.ends_at>@now)
            ORDER BY a.status='Verified', p.school_code, a.id
            """);
        command.Parameters.AddWithValue("actor", DirectorActor.Id(http));
        command.Parameters.AddWithValue("now", http.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow());
        var items = new List<object>();
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            items.Add(new { id = reader.GetGuid(0), status = reader.GetString(1),
                schoolCode = reader.GetString(2), schoolName = reader.GetString(3) });
        }

        return Results.Ok(new { items });
    }

    private static async Task<IResult> OpenAsync(HttpContext http, Guid id, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        Guid directorId;
        try
        {
            directorId = DirectorActor.Id(http);
        }
        catch (InvalidOperationException)
        {
            return Error(http, StatusCodes.Status401Unauthorized, "UNAUTHENTICATED",
                "A verified personal director session is required.");
        }

        if (id == Guid.Empty)
        {
            return Error(http, StatusCodes.Status400BadRequest, "INVALID_INPUT",
                "Assignment id must not be empty.");
        }

        IServiceProvider services = http.RequestServices;
        ISchoolSessionSnapshotLoader? loader = services.GetService<ISchoolSessionSnapshotLoader>();
        ISchoolSessionDestinationResolver? resolver = services.GetService<ISchoolSessionDestinationResolver>();
        ISchoolSessionIssuer? issuer = services.GetService<ISchoolSessionIssuer>();
        TenantOperationScope? scope = services.GetService<TenantOperationScope>();
        IDbContextFactory<Pencil2DbContext>? schoolFactory = services.GetService<IDbContextFactory<Pencil2DbContext>>();
        if (loader is null || resolver is null || issuer is null || scope is null || schoolFactory is null)
        {
            return Error(http, StatusCodes.Status503ServiceUnavailable, SchoolSessionReasonCodes.Unavailable,
                "School session service is unavailable.");
        }

        TimeProvider clock = services.GetService<TimeProvider>() ?? TimeProvider.System;
        DirectorDatabase? directorDatabase = services.GetService<DirectorDatabase>();
        Guid? deviceId = null;
        try
        {
            deviceId = await DirectorIdentitySessions.ResolveActiveDeviceIdAsync(
                http, directorId, directorDatabase?.Identity, clock, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (IsUnavailable(ex))
        {
            return Error(http, StatusCodes.Status503ServiceUnavailable, SchoolSessionReasonCodes.Unavailable,
                "School session service is unavailable.");
        }

        if (directorDatabase is not null && deviceId is null)
        {
            return Error(http, StatusCodes.Status401Unauthorized, "UNAUTHENTICATED",
                "A verified active personal device session is required.");
        }
        SchoolSessionOpenSnapshot? snapshot;
        try
        {
            snapshot = await loader.LoadForOpenAsync(directorId, id, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (IsUnavailable(ex))
        {
            return Error(http, StatusCodes.Status503ServiceUnavailable, SchoolSessionReasonCodes.Unavailable,
                "School session service is unavailable.");
        }

        SchoolSessionDecision decision = SchoolSessionPolicy.DecideOpen(
            clock.GetUtcNow().ToUniversalTime(), snapshot);
        if (decision.Kind == SchoolSessionDecisionKind.NotFound)
        {
            return Error(http, StatusCodes.Status404NotFound, decision.ReasonCode,
                "Assignment was not found.");
        }

        if (decision.Kind != SchoolSessionDecisionKind.Allowed)
        {
            return Error(http, StatusCodes.Status403Forbidden, decision.ReasonCode,
                "This assignment cannot open a school session right now.");
        }

        SchoolSessionAssignmentSnapshot assignment = snapshot!.Assignment;
        TenantDestination destination;
        try
        {
            destination = await resolver.ResolveAsync(assignment.TenantId, ct).ConfigureAwait(false);
            if (snapshot.Archive?.ReplacementAccessGeneration is long replacement &&
                destination.AccessGeneration < replacement)
            {
                return Error(http, StatusCodes.Status403Forbidden, "SCHOOL_ARCHIVED",
                    "The destination predates the verified replacement.");
            }
        }
        catch (TenantNotFoundException)
        {
            return Error(http, StatusCodes.Status403Forbidden, "TENANT_NOT_ENABLED",
                "This school is not currently enabled.");
        }
        catch (TenantNotActiveException)
        {
            return Error(http, StatusCodes.Status403Forbidden, "TENANT_NOT_ENABLED",
                "This school is not currently enabled.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (IsUnavailable(ex))
        {
            return Error(http, StatusCodes.Status503ServiceUnavailable, SchoolSessionReasonCodes.Unavailable,
                "School session service is unavailable.");
        }

        try
        {
            using var operation = scope.Enter(destination, ct);

            Guid? officeBindingId = null;
            OfficeBindingHeaderParseResult bindingHeader = OfficeBindingRequestGuard.ParseHeader(http.Request.Headers);
            if (!bindingHeader.IsValid)
            {
                return Error(http, StatusCodes.Status401Unauthorized, OfficeBindingErrorCodes.OfficeBindingInvalid,
                    OfficeBindingRequestGuard.InvalidBindingMessage);
            }

            if (bindingHeader.HasToken)
            {
                OfficeBindingStore? offices = services.GetService<OfficeBindingStore>();
                if (offices is null)
                {
                    return Error(http, StatusCodes.Status503ServiceUnavailable, SchoolSessionReasonCodes.Unavailable,
                        "School session service is unavailable.");
                }

                OfficeBindingValidationResult validation;
                try
                {
                    validation = await offices.ValidateBindingAsync(
                        destination.TenantId, bindingHeader.BindingId, bindingHeader.Secret,
                        includeSchoolIdentity: false, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex) when (IsUnavailable(ex))
                {
                    return Error(http, StatusCodes.Status503ServiceUnavailable, SchoolSessionReasonCodes.Unavailable,
                        "School session service is unavailable.");
                }

                if (validation.Status == OfficeBindingValidationStatus.Invalid)
                {
                    return Error(http, StatusCodes.Status401Unauthorized, OfficeBindingErrorCodes.OfficeBindingInvalid,
                        OfficeBindingRequestGuard.InvalidBindingMessage);
                }

                if (validation.Status == OfficeBindingValidationStatus.Revoked)
                {
                    return Error(http, StatusCodes.Status401Unauthorized, OfficeBindingErrorCodes.OfficeBindingRevoked,
                        OfficeBindingRequestGuard.RevokedBindingMessage);
                }

                officeBindingId = validation.BindingId;
            }

            long localUserId = assignment.LocalUserId!.Value;
            UserAccount? localUser;
            string role;
            try
            {
                await using Pencil2DbContext db = await schoolFactory.CreateDbContextAsync(ct)
                    .ConfigureAwait(false);
                localUser = await db.Users.AsNoTracking()
                    .FirstOrDefaultAsync(user => user.Id == localUserId, ct)
                    .ConfigureAwait(false);
                role = localUser is null ? string.Empty : Roles.Normalize(localUser.Role) ?? string.Empty;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (IsUnavailable(ex))
            {
                return Error(http, StatusCodes.Status503ServiceUnavailable, SchoolSessionReasonCodes.Unavailable,
                    "School session service is unavailable.");
            }

            // The linked local account must be this director's own personally
            // managed directeur account in this tenant's database. Same-name
            // accounts in other schools, stale links and unlinked accounts
            // never open a session (stage 11 acceptance, V15).
            if (localUser is null
                || localUser.Disabled
                || !string.Equals(role, Roles.Directeur, StringComparison.Ordinal)
                || localUser.DirectorAccountId != directorId
                || !localUser.IsPersonallyManagedDirector)
            {
                return Error(http, StatusCodes.Status403Forbidden, SchoolSessionReasonCodes.LocalUserNotLinked,
                    "This assignment is not linked to a local director account for this school.");
            }

            var request = new SchoolSessionIssueRequest(
                destination.TenantId, localUser.Id, localUser.Name, localUser.Email, role,
                assignment.Id, assignment.Version, directorId, officeBindingId, deviceId);
            (string RawToken, OpaqueSessionRecord Session) created;
            try
            {
                created = await issuer.IssueAsync(request, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (IsUnavailable(ex))
            {
                return Error(http, StatusCodes.Status503ServiceUnavailable, SchoolSessionReasonCodes.Unavailable,
                    "School session service is unavailable.");
            }

            long configVersion = 0;
            IConfigVersionService? configService = services.GetService<IConfigVersionService>();
            if (configService is not null)
            {
                try
                {
                    configVersion = configService.CurrentVersion;
                }
                catch (Exception ex) when (ex is InvalidOperationException or DbException)
                {
                    configVersion = 0;
                }
            }

            if (configVersion != 0)
            {
                http.Response.Headers[Pencil2HttpHeaders.ConfigVersion] =
                    configVersion.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }

            var response = new SchoolSessionOpenResponse(
                created.RawToken,
                created.RawToken,
                created.Session.AbsoluteExpiresAtUtc,
                destination.TenantId,
                destination.RoutingLoginCode,
                assignment.Id,
                assignment.Version,
                destination.AccessGeneration,
                localUser.Id,
                configVersion);
            return Results.Ok(response);
        }
        finally
        {
            if (!destination.IsSharedSource)
            {
                await destination.DataSource.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    private static bool IsUnavailable(Exception exception) =>
        exception is NpgsqlException
            or TenantRegistryUnavailableException
            or TenantCredentialResolutionException
            or TenantDestinationVerificationException
            or TimeoutException
            or InvalidOperationException
            or DbException;

    private static IResult Error(HttpContext http, int statusCode, string code, string message) =>
        Results.Json(
            new ApiErrorResponse(code, message, "SchoolSession", http.TraceIdentifier),
            statusCode: statusCode);
}

/// <summary>
/// Default issuer: mints the opaque session through
/// <see cref="DbOpaqueSessionStore.CreateForAssignmentAsync"/> inside the
/// already-entered tenant operation (so tenant/access generation bind from
/// the verified destination), records the assignment binding, and pins the
/// session to a validated office binding when one was presented at open.
/// </summary>
internal sealed class DbOpaqueSchoolSessionIssuer(
    DbOpaqueSessionStore store,
    OfficeBindingStore? offices,
    IHttpContextAccessor? httpContextAccessor = null) : ISchoolSessionIssuer
{
    private static readonly string[] FullAccessCycles =
    [
        CycleCodes.Collegial,
        CycleCodes.Qualifiant,
        CycleCodes.Primary,
    ];

    private readonly DbOpaqueSessionStore _store = store ?? throw new ArgumentNullException(nameof(store));
    private readonly OfficeBindingStore? _offices = offices;
    private readonly IHttpContextAccessor? _httpContextAccessor = httpContextAccessor;

    public async Task<(string RawToken, OpaqueSessionRecord Session)> IssueAsync(
        SchoolSessionIssueRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        Guid? effectiveDeviceId = request.DeviceId
            ?? DirectorDeviceContext.TryGetDeviceId(_httpContextAccessor?.HttpContext);
        (string RawToken, OpaqueSessionRecord Session) created = await _store
            .CreateForAssignmentAsync(
                request.LocalUserId, request.UserName, request.Email, request.Role, FullAccessCycles,
                request.AssignmentId, request.AssignmentVersion, request.DirectorId, effectiveDeviceId, ct)
            .ConfigureAwait(false);
        if (_offices is not null && request.OfficeBindingId is { } bindingId)
        {
            await _offices.PinSessionToBindingAsync(
                request.TenantId, created.Session.TokenHash, bindingId, ct).ConfigureAwait(false);
        }

        return created;
    }
}
