using Microsoft.Extensions.DependencyInjection;
using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Contracts;
using Pencil2.Domain.Common;
using Pencil2.Server.Reliability;
using Pencil2.Server.Security;

namespace Pencil2.Server.Endpoints;

/// <summary>
/// Shared student-management request checks. Permission checks stay at each handler.
/// Confirmed-correction rollback stays in <see cref="InCorrectionTransactionAsync"/>.
/// </summary>
internal static class StudentManagementEndpointSupport
{
    internal static long CurrentConfigVersion(IServiceProvider services) =>
        services.GetService<IConfigVersionService>()?.CurrentVersion ?? 0;

    internal static Func<IResult, CancellationToken, Task> RequireIdempotencyClaim(
        ServerRequestContext requestContext,
        string missingClaimMessage) =>
        requestContext.WriteIdempotencyOutcome
            ?? throw new InvalidOperationException(missingClaimMessage);

    internal static IResult BadRequest(HttpContext httpContext, string code, string message) =>
        Results.BadRequest(new ApiErrorResponse(code, message, "Validation", httpContext.TraceIdentifier));

    internal static IResult? MissingConfirmedCorrection(
        HttpContext httpContext,
        ConfirmedCorrectionEnvelope? envelope)
    {
        if (envelope is null)
        {
            return BadRequest(httpContext, "CORRECTION_CONFIRMATION_REQUIRED", "A confirmed correction envelope is required.");
        }

        return MissingCorrectionReason(httpContext, envelope.Reason);
    }

    internal static IResult? MissingCorrectionReason(HttpContext httpContext, string? reason)
    {
        if (string.IsNullOrWhiteSpace(reason))
        {
            return BadRequest(httpContext, "CORRECTION_REASON_REQUIRED", "A non-empty correction reason is required.");
        }

        return null;
    }

    internal static void RejectDifferentCycleWhenSpecified(string? requestedCycle, string activeCycle)
    {
        if (!string.IsNullOrWhiteSpace(requestedCycle))
        {
            RequireRequestedCycle(requestedCycle, activeCycle);
        }
    }

    internal static void RequireRequestedCycle(string? requestedCycle, string activeCycle)
    {
        if (!string.Equals(requestedCycle?.Trim(), activeCycle, StringComparison.Ordinal))
        {
            throw new AuthorizationException(
                AuthorizationErrorCodes.Forbidden,
                "The requested cycle differs from the active session cycle.");
        }
    }

    internal static void RequireRecordInSessionYear(string? recordYear, string sessionYear, string message)
    {
        if (!string.Equals(recordYear, sessionYear, StringComparison.Ordinal))
        {
            throw new BusinessRuleException(message, "SESSION_SCHOOL_YEAR_MISMATCH");
        }
    }

    internal static void PreventResponseCaching(HttpResponse response) =>
        response.Headers.CacheControl = "no-store";

    /// <summary>
    /// Runs one confirmed correction inside the data transaction and restores the
    /// single-use token when that transaction rolls back.
    /// </summary>
    internal static async Task<IResult> InCorrectionTransactionAsync(
        IUnitOfWork unitOfWork,
        ServerRequestContext requestContext,
        Func<CancellationToken, Task<IResult>> write,
        CancellationToken cancellationToken)
    {
        try
        {
            return await unitOfWork.ExecuteAsync(write, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            if (unitOfWork is IDataTransactionObservation { LastDataTransactionRolledBack: true })
            {
                requestContext.RestoreCorrectionOnRollback?.Invoke();
            }

            throw;
        }
        finally
        {
            requestContext.RestoreCorrectionOnRollback = null;
        }
    }
}
