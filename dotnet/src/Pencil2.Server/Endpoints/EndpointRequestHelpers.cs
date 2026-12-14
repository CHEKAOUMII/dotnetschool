using System.Diagnostics;
using Pencil2.Application.Auth;
using Pencil2.Contracts;
using Pencil2.Server.Security;

namespace Pencil2.Server.Endpoints;

/// <summary>
/// Shared endpoint request helpers. The two BadRequest variants preserve the
/// trace-id source each endpoint family already used: the HTTP trace
/// identifier, or the current activity id when one is present.
/// </summary>
internal static class EndpointRequestHelpers
{
    internal static ServerRequestContext RequireActiveContext(ServerRequestContextAccessor accessor)
    {
        ServerRequestContext? context = accessor.Current;
        if (context is null)
        {
            throw new AuthorizationException(AuthorizationErrorCodes.AuthRequired, "Authentication is required.");
        }

        if (string.IsNullOrWhiteSpace(context.ActiveCycleCode))
        {
            throw new AuthorizationException(AuthorizationErrorCodes.CycleRequired, "An active education cycle is required.");
        }

        return context;
    }

    internal static IResult BadRequest(HttpContext httpContext, string code, string message) =>
        Results.BadRequest(new ApiErrorResponse(code, message, "Validation", httpContext.TraceIdentifier));

    internal static IResult BadRequestWithActivityTraceId(HttpContext httpContext, string code, string message) =>
        Results.BadRequest(new ApiErrorResponse(
            code,
            message,
            "Validation",
            Activity.Current?.Id ?? httpContext.TraceIdentifier));
}
