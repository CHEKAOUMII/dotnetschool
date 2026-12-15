// Wave-8 track 1 (security S1, enumeration half): ONE generic routing-failure
// response for callers whose identity has not been proven yet. Tenant routing
// runs before session validation (the session fingerprint lives in the routed
// school database), so at the routing boundary every caller is unauthenticated
// in the proven sense — including one presenting a well-shaped fake token.
// Differentiated 404/503 codes there let anyone holding a login code enumerate
// tenant existence and status. Credential paths are unchanged: they already
// answer with the uniform invalid-credentials response plus timing padding.
// This component is NOT wired in TenantAuthentication.cs by this track
// (coordinator-owned file); the exact replacement is documented in the
// wave-8 agent-1 report. Authenticated mapping is preserved for callers the
// coordinator has already proven (e.g. a downstream re-check after session
// validation), so legitimately diagnosed failures keep their detail there.
using Pencil2.Contracts;
using Pencil2.Server.Tenancy.Routing;

namespace Pencil2.Server.Tenancy.Support;

/// <summary>One HTTP error mapping for a tenant routing failure.</summary>
public sealed record TenantRoutingFailureResponse(int StatusCode, string Code, string Message, string FailureKind);

/// <summary>
/// Maps tenant routing exceptions to HTTP responses. For unauthenticated
/// callers every routing failure — unknown tenant, non-active tenant,
/// registry unavailable, credential unavailable, destination unverified, and
/// even an unexpected exception type — maps to the identical generic
/// response (401 UNAUTHENTICATED "Invalid session."), matching the existing
/// malformed-token response at the same boundary. No tenant id, status,
/// login code, cluster, database or credential material can appear in it.
/// </summary>
public static class TenantRoutingFailureMasking
{
    /// <summary>The single response every unauthenticated routing failure collapses to.</summary>
    public static TenantRoutingFailureResponse GenericUnauthenticated { get; } =
        new(StatusCodes.Status401Unauthorized, "UNAUTHENTICATED", "Invalid session.", "Authentication");

    /// <summary>True for the five live routing exception types (and only those).</summary>
    public static bool IsRoutingFailure(Exception exception) =>
        exception is TenantNotFoundException
            or TenantNotActiveException
            or TenantRegistryUnavailableException
            or TenantCredentialResolutionException
            or TenantDestinationVerificationException;

    /// <summary>Generic mapping for a caller with no proven identity.</summary>
    public static TenantRoutingFailureResponse ForUnauthenticated(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return GenericUnauthenticated;
    }

    /// <summary>
    /// Pre-existing differentiated mapping, for callers whose identity was
    /// already proven by the coordinator downstream of session validation.
    /// Unknown exception types fail closed as a generic registry failure.
    /// </summary>
    public static TenantRoutingFailureResponse ForAuthenticated(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return exception switch
        {
            TenantNotFoundException => new(
                StatusCodes.Status404NotFound,
                TenantNotFoundException.DefaultErrorCode,
                "Tenant was not found.",
                "Routing"),
            TenantNotActiveException => new(
                StatusCodes.Status503ServiceUnavailable,
                TenantNotActiveException.DefaultErrorCode,
                "Tenant is not active.",
                "Routing"),
            TenantCredentialResolutionException => new(
                TenantCredentialResolutionException.HttpStatusCode,
                TenantCredentialResolutionException.DefaultErrorCode,
                "Tenant credentials are unavailable.",
                "Routing"),
            TenantDestinationVerificationException => new(
                TenantDestinationVerificationException.HttpStatusCode,
                TenantDestinationVerificationException.DefaultErrorCode,
                "Tenant destination could not be verified.",
                "Routing"),
            _ => new(
                TenantRegistryUnavailableException.HttpStatusCode,
                TenantRegistryUnavailableException.DefaultErrorCode,
                "Tenant registry is unavailable.",
                "Routing"),
        };
    }

    /// <summary>Writes the masked (default) or authenticated response as the shared ApiErrorResponse JSON.</summary>
    public static async Task WriteAsync(HttpContext context, Exception exception, bool callerAuthenticated)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(exception);
        TenantRoutingFailureResponse response = callerAuthenticated
            ? ForAuthenticated(exception)
            : ForUnauthenticated(exception);
        context.Response.StatusCode = response.StatusCode;
        ApiErrorResponse error = new(response.Code, response.Message, response.FailureKind, context.TraceIdentifier);
        await context.Response.WriteAsJsonAsync(error, context.RequestAborted).ConfigureAwait(false);
    }
}
