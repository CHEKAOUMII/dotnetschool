using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using Pencil2.Application.Auth;
using Pencil2.Contracts;
using Pencil2.Domain.Identity;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Reliability;

namespace Pencil2.Server.Security;

/// <summary>
/// Stamps client/config version headers on every response, enforces minimum client version,
/// authenticates opaque session tokens, validates requested cycle access, and binds ambient request identity.
/// </summary>
public sealed class ServerContextMiddleware(RequestDelegate next)
{
    private readonly RequestDelegate _next = next ?? throw new ArgumentNullException(nameof(next));

    public async Task InvokeAsync(
        HttpContext context,
        IOpaqueSessionStore sessionStore,
        IDbContextFactory<Pencil2DbContext> dbContextFactory,
        ServerRequestContextAccessor requestContextAccessor,
        AmbientCurrentUser ambientCurrentUser,
        IConfigVersionService configVersion,
        IOptions<ServerOptions> options)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(sessionStore);
        ArgumentNullException.ThrowIfNull(dbContextFactory);
        ArgumentNullException.ThrowIfNull(requestContextAccessor);
        ArgumentNullException.ThrowIfNull(ambientCurrentUser);
        ArgumentNullException.ThrowIfNull(configVersion);
        ArgumentNullException.ThrowIfNull(options);

        ServerOptions serverOptions = options.Value;
        bool isExempt = IsExemptRoute(context.Request.Path);
        TryStampVersionHeaders(context.Response, serverOptions, configVersion, tolerateDbFailure: isExempt);

        context.Response.OnStarting(() =>
        {
            TryStampVersionHeaders(context.Response, serverOptions, configVersion, tolerateDbFailure: isExempt);
            return Task.CompletedTask;
        });

        string? rawAppVersion = ReadOptionalHeader(context.Request.Headers, Pencil2HttpHeaders.AppVersion);
        if (rawAppVersion is not null)
        {
            if (!Version.TryParse(rawAppVersion, out Version? clientVersion))
            {
                await WriteErrorAsync(
                    context,
                    StatusCodes.Status400BadRequest,
                    "APP_VERSION_INVALID",
                    $"Header '{Pencil2HttpHeaders.AppVersion}' value '{rawAppVersion}' is not a valid version.")
                    .ConfigureAwait(false);
                return;
            }

            if (Version.TryParse(serverOptions.MinClientVersion, out Version? minVersion)
                && clientVersion < minVersion)
            {
                await WriteErrorAsync(
                    context,
                    StatusCodes.Status426UpgradeRequired,
                    "APP_VERSION_OUTDATED",
                    $"Client version '{clientVersion}' is below the minimum supported version '{serverOptions.MinClientVersion}'.")
                    .ConfigureAwait(false);
                return;
            }
        }

        if (IsExemptRoute(context.Request.Path))
        {
            await _next(context).ConfigureAwait(false);
            return;
        }

        string? rawToken = ReadOptionalHeader(context.Request.Headers, Pencil2HttpHeaders.SessionToken);
        if (rawToken is null)
        {
            await WriteErrorAsync(
                context,
                StatusCodes.Status401Unauthorized,
                "UNAUTHENTICATED",
                "Authentication session token is required.")
                .ConfigureAwait(false);
            return;
        }

        OpaqueSessionRecord? session = await sessionStore
            .ValidateAndTouchAsync(rawToken, context.RequestAborted)
            .ConfigureAwait(false);
        if (session is null)
        {
            await WriteErrorAsync(
                context,
                StatusCodes.Status401Unauthorized,
                "UNAUTHENTICATED",
                "Session token is invalid or expired.")
                .ConfigureAwait(false);
            return;
        }

        // Validate live account state (disabled, role changes, and cycle grants) on every request
        // so revoking a user or removing cycle access takes effect immediately on active tokens.
        OpaqueSessionRecord? liveSession = await RefreshLiveAuthorizationAsync(
            dbContextFactory, session, context.RequestAborted).ConfigureAwait(false);
        if (liveSession is null)
        {
            await sessionStore.RevokeAsync(rawToken, context.RequestAborted).ConfigureAwait(false);
            await WriteErrorAsync(
                context,
                StatusCodes.Status401Unauthorized,
                "ACCOUNT_DISABLED",
                "User account is disabled or no longer active.")
                .ConfigureAwait(false);
            return;
        }

        session = liveSession;

        string? requestedCycle = ReadOptionalHeader(context.Request.Headers, Pencil2HttpHeaders.CycleCode);
        string? activeCycleCode;
        if (requestedCycle is not null)
        {
            if (!IsCycleAuthorized(session, requestedCycle))
            {
                await WriteErrorAsync(
                    context,
                    StatusCodes.Status403Forbidden,
                    "CYCLE_FORBIDDEN",
                    "The active session is not authorized for the requested education cycle.")
                    .ConfigureAwait(false);
                return;
            }

            activeCycleCode = requestedCycle;
        }
        else if (session.AllowedCycles.Count == 1)
        {
            activeCycleCode = session.AllowedCycles[0];
        }
        else
        {
            activeCycleCode = null;
        }

        string? selectedSchoolYear = ReadOptionalHeader(context.Request.Headers, Pencil2HttpHeaders.SchoolYear);
        string? operationId = ReadOptionalHeader(context.Request.Headers, Pencil2HttpHeaders.OperationId);

        ServerRequestContext requestContext = new(session, activeCycleCode, selectedSchoolYear, operationId);
        using IDisposable userScope = ambientCurrentUser.BeginScope(new RequestCurrentUser(session.UserId, session.UserName));
        using IDisposable requestScope = requestContextAccessor.BeginScope(requestContext);

        await _next(context).ConfigureAwait(false);
    }

    private static async Task<OpaqueSessionRecord?> RefreshLiveAuthorizationAsync(
        IDbContextFactory<Pencil2DbContext> dbContextFactory,
        OpaqueSessionRecord session,
        CancellationToken ct)
    {
        await using Pencil2DbContext db = await dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        UserAccount? user = await db.Users.AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == session.UserId, ct)
            .ConfigureAwait(false);
        if (user is null || user.Disabled)
        {
            return null;
        }

        string liveRole = Roles.ResolveRole(user.Role);
        IReadOnlyList<string> liveCycles;
        if (CycleAccess.HasFullCycleAccess(liveRole))
        {
            liveCycles =
            [
                Pencil2.Domain.Grading.CycleCodes.Primary,
                Pencil2.Domain.Grading.CycleCodes.Collegial,
                Pencil2.Domain.Grading.CycleCodes.Qualifiant,
            ];
        }
        else
        {
            List<string> granted = await db.UserCycleAccess.AsNoTracking()
                .Where(a => a.UserId == user.Id)
                .Select(a => a.CycleCode)
                .ToListAsync(ct)
                .ConfigureAwait(false);
            liveCycles = granted
                .Where(static c => !string.IsNullOrWhiteSpace(c))
                .Select(static c => c.Trim())
                .Distinct(StringComparer.Ordinal)
                .OrderBy(static c => c, StringComparer.Ordinal)
                .ToArray();
        }

        return session with
        {
            UserName = user.Name,
            Email = user.Email,
            Role = liveRole,
            AllowedCycles = liveCycles,
        };
    }

    private static bool IsExemptRoute(PathString path) =>
        path.Equals("/healthz", StringComparison.OrdinalIgnoreCase)
        || path.Equals("/readyz", StringComparison.OrdinalIgnoreCase)
        || path.Equals("/api/v1/auth/login", StringComparison.OrdinalIgnoreCase);

    private static bool IsCycleAuthorized(OpaqueSessionRecord session, string cycleCode) =>
        CycleAccess.HasFullCycleAccess(session.Role)
        || session.AllowedCycles.Contains(cycleCode, StringComparer.Ordinal);

    private static string? ReadOptionalHeader(IHeaderDictionary headers, string headerName)
    {
        if (!headers.TryGetValue(headerName, out StringValues values))
        {
            return null;
        }

        for (int i = 0; i < values.Count; i++)
        {
            string? value = values[i];
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value.Trim();
            }
        }

        return null;
    }

    private static void TryStampVersionHeaders(
        HttpResponse response,
        ServerOptions serverOptions,
        IConfigVersionService configVersion,
        bool tolerateDbFailure)
    {
        response.Headers[Pencil2HttpHeaders.AppMinVersion] = serverOptions.MinClientVersion;
        try
        {
            response.Headers[Pencil2HttpHeaders.ConfigVersion] =
                configVersion.CurrentVersion.ToString(CultureInfo.InvariantCulture);
        }
        catch (Exception) when (tolerateDbFailure)
        {
            // Keep liveness/exempt probes independent of database availability or unprovisioned schema.
        }
    }

    private static async Task WriteErrorAsync(
        HttpContext context,
        int statusCode,
        string code,
        string message)
    {
        context.Response.StatusCode = statusCode;
        ApiErrorResponse error = new(code, message, TraceId: context.TraceIdentifier);
        await context.Response
            .WriteAsJsonAsync(error, cancellationToken: context.RequestAborted)
            .ConfigureAwait(false);
    }
}
