using System.Diagnostics;
using System.Text.Json;
using Microsoft.AspNetCore.Diagnostics;
using Pencil2.Application.Auth;
using Pencil2.Contracts;
using Pencil2.Domain.Common;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Server.Reliability;

public sealed class ApiExceptionHandler(ILogger<ApiExceptionHandler> logger) : IExceptionHandler
{
    private static readonly Action<ILogger, int, string, string?, Exception?> LogClientError =
        LoggerMessage.Define<int, string, string?>(
            LogLevel.Warning,
            new EventId(1, nameof(ApiExceptionHandler)),
            "Handled API exception mapped to HTTP {StatusCode} ({Code}) for trace {TraceId}");

    private static readonly Action<ILogger, int, string, string?, Exception?> LogServerError =
        LoggerMessage.Define<int, string, string?>(
            LogLevel.Error,
            new EventId(2, nameof(ApiExceptionHandler)),
            "Handled server exception mapped to HTTP {StatusCode} ({Code}) for trace {TraceId}");

    private readonly ILogger<ApiExceptionHandler> _logger = logger ?? throw new ArgumentNullException(nameof(logger));

    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        ArgumentNullException.ThrowIfNull(exception);

        string traceId = Activity.Current?.Id ?? httpContext.TraceIdentifier;
        (int statusCode, ApiErrorResponse response) = MapException(exception, traceId);

        if (statusCode >= StatusCodes.Status500InternalServerError)
        {
            LogServerError(_logger, statusCode, response.Code, traceId, exception);
        }
        else
        {
            LogClientError(_logger, statusCode, response.Code, traceId, exception);
        }

        if (httpContext.Response.HasStarted)
        {
            return false;
        }

        httpContext.Response.StatusCode = statusCode;
        await httpContext.Response.WriteAsJsonAsync(response, JsonSerializerOptions.Web, cancellationToken)
            .ConfigureAwait(false);

        return true;
    }

    private static (int StatusCode, ApiErrorResponse Response) MapException(Exception exception, string traceId)
    {
        switch (exception)
        {
            case AuthorizationException authEx:
            {
                if (string.Equals(authEx.Code, AuthorizationErrorCodes.AuthRequired, StringComparison.OrdinalIgnoreCase))
                {
                    return (
                        StatusCodes.Status401Unauthorized,
                        new ApiErrorResponse(
                            AuthorizationErrorCodes.AuthRequired,
                            FallbackMessage(authEx.Message, "Authentication is required."),
                            "Authentication",
                            traceId));
                }

                return (
                    StatusCodes.Status403Forbidden,
                    new ApiErrorResponse(
                        FallbackCode(authEx.Code, AuthorizationErrorCodes.Forbidden),
                        FallbackMessage(authEx.Message, "You do not have permission to perform this operation."),
                        "Authorization",
                        traceId));
            }

            case CycleAccess.CycleAccessException cycleEx:
            {
                bool isForbidden = string.Equals(cycleEx.Code, CycleAccess.ErrorCodes.Forbidden, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(cycleEx.Code, CycleAccess.ErrorCodes.CycleNotInInstitution, StringComparison.OrdinalIgnoreCase);

                return isForbidden
                    ? (
                        StatusCodes.Status403Forbidden,
                        new ApiErrorResponse(
                            FallbackCode(cycleEx.Code, AuthorizationErrorCodes.Forbidden),
                            FallbackMessage(cycleEx.Message, "Access to the requested education cycle is denied."),
                            "Authorization",
                            traceId))
                    : (
                        StatusCodes.Status422UnprocessableEntity,
                        new ApiErrorResponse(
                            FallbackCode(cycleEx.Code, "CYCLE_ACCESS_DENIED"),
                            FallbackMessage(cycleEx.Message, "The requested cycle operation is not allowed."),
                            "BusinessRule",
                            traceId));
            }

            case BusinessRuleException bre:
                return MapBusinessRuleException(bre, traceId);

            case UserFacingException ufe:
                return (
                    StatusCodes.Status422UnprocessableEntity,
                    new ApiErrorResponse(
                        FallbackCode(ufe.Code, "VALIDATION_FAILED"),
                        FallbackMessage(ufe.Message, "The request failed validation."),
                        "Validation",
                        traceId));

            case UnauthorizedAccessException:
                return (
                    StatusCodes.Status403Forbidden,
                    new ApiErrorResponse(
                        AuthorizationErrorCodes.Forbidden,
                        "You do not have permission to perform this operation.",
                        "Authorization",
                        traceId));

            case ArgumentException or FormatException:
                return (
                    StatusCodes.Status400BadRequest,
                    new ApiErrorResponse(
                        "INVALID_INPUT",
                        "The request contains invalid input.",
                        "Validation",
                        traceId));

            default:
                break;
        }

        DbFailure dbFailure = DbFailureClassifier.ClassifyChain(exception);
        if (dbFailure is not DbFailure.None)
        {
            return MapDbFailure(dbFailure, traceId);
        }

        return (
            StatusCodes.Status500InternalServerError,
            new ApiErrorResponse(
                "INTERNAL_ERROR",
                "An unexpected error occurred.",
                "Unexpected",
                traceId));
    }

    private static (int StatusCode, ApiErrorResponse Response) MapBusinessRuleException(
        BusinessRuleException bre,
        string traceId)
    {
        string code = FallbackCode(bre.Code, "BUSINESS_RULE_VIOLATION");
        string message = FallbackMessage(bre.Message, "The operation violates a business rule.");

        if (string.Equals(code, AuthorizationErrorCodes.AuthRequired, StringComparison.OrdinalIgnoreCase))
        {
            return (
                StatusCodes.Status401Unauthorized,
                new ApiErrorResponse(code, message, "Authentication", traceId));
        }

        if (IsForbiddenBusinessCode(code))
        {
            return (
                StatusCodes.Status403Forbidden,
                new ApiErrorResponse(code, message, "Authorization", traceId));
        }

        if (IsConflictBusinessCode(code))
        {
            return (
                StatusCodes.Status409Conflict,
                new ApiErrorResponse(code, message, "Conflict", traceId));
        }

        return (
            StatusCodes.Status422UnprocessableEntity,
            new ApiErrorResponse(code, message, "BusinessRule", traceId));
    }

    private static (int StatusCode, ApiErrorResponse Response) MapDbFailure(DbFailure failure, string traceId)
    {
        return failure switch
        {
            DbFailure.Duplicate => (
                StatusCodes.Status409Conflict,
                new ApiErrorResponse(
                    "DB_DUPLICATE",
                    "A conflicting record already exists.",
                    nameof(DbFailure.Duplicate),
                    traceId)),

            DbFailure.RelatedRecord => (
                StatusCodes.Status409Conflict,
                new ApiErrorResponse(
                    "DB_RELATED_RECORD",
                    "The record cannot be modified because it is referenced by other records.",
                    nameof(DbFailure.RelatedRecord),
                    traceId)),

            DbFailure.ConcurrentChange => (
                StatusCodes.Status409Conflict,
                new ApiErrorResponse(
                    "DB_CONCURRENT_CHANGE",
                    "The record was modified by another operation. Please reload and retry.",
                    nameof(DbFailure.ConcurrentChange),
                    traceId)),

            DbFailure.InvalidData => (
                StatusCodes.Status400BadRequest,
                new ApiErrorResponse(
                    "DB_INVALID_DATA",
                    "The submitted data violates database constraints.",
                    nameof(DbFailure.InvalidData),
                    traceId)),

            DbFailure.Busy => (
                StatusCodes.Status503ServiceUnavailable,
                new ApiErrorResponse(
                    "DB_BUSY",
                    "The database is temporarily busy. Please retry shortly.",
                    nameof(DbFailure.Busy),
                    traceId)),

            DbFailure.ReadOnly => (
                StatusCodes.Status403Forbidden,
                new ApiErrorResponse(
                    "DB_READ_ONLY",
                    "The database is currently read-only.",
                    nameof(DbFailure.ReadOnly),
                    traceId)),

            DbFailure.DiskFull => (
                StatusCodes.Status500InternalServerError,
                new ApiErrorResponse(
                    "DB_DISK_FULL",
                    "A server storage error occurred.",
                    nameof(DbFailure.DiskFull),
                    traceId)),

            DbFailure.Damaged => (
                StatusCodes.Status500InternalServerError,
                new ApiErrorResponse(
                    "DB_DAMAGED",
                    "A server database integrity error occurred.",
                    nameof(DbFailure.Damaged),
                    traceId)),

            _ => (
                StatusCodes.Status500InternalServerError,
                new ApiErrorResponse(
                    "INTERNAL_ERROR",
                    "An unexpected error occurred.",
                    "Unexpected",
                    traceId)),
        };
    }

    private static bool IsForbiddenBusinessCode(string code)
    {
        return string.Equals(code, AuthorizationErrorCodes.Forbidden, StringComparison.OrdinalIgnoreCase)
            || string.Equals(code, AuthorizationErrorCodes.CycleRequired, StringComparison.OrdinalIgnoreCase)
            || string.Equals(code, AcademicWriteGuardErrorCodes.NotAssigned, StringComparison.OrdinalIgnoreCase)
            || code.Contains("FORBIDDEN", StringComparison.OrdinalIgnoreCase)
            || code.Contains("UNAUTHORIZED", StringComparison.OrdinalIgnoreCase)
            || code.Contains("CYCLE_REQUIRED", StringComparison.OrdinalIgnoreCase)
            || code.Contains("ROLE_DENIED", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsConflictBusinessCode(string code)
    {
        return string.Equals(code, AcademicWriteGuardErrorCodes.YearClosed, StringComparison.OrdinalIgnoreCase)
            || string.Equals(code, AcademicWriteGuardErrorCodes.TermClosed, StringComparison.OrdinalIgnoreCase)
            || string.Equals(code, AcademicWriteGuardErrorCodes.NonCurrentYear, StringComparison.OrdinalIgnoreCase)
            || string.Equals(code, AcademicWriteGuardErrorCodes.DestinationSwitching, StringComparison.OrdinalIgnoreCase)
            || code.Contains("CONFLICT", StringComparison.OrdinalIgnoreCase)
            || code.Contains("CLOSED", StringComparison.OrdinalIgnoreCase)
            || code.Contains("ALREADY_", StringComparison.OrdinalIgnoreCase)
            || code.Contains("LOCKED", StringComparison.OrdinalIgnoreCase);
    }

    private static string FallbackCode(string? code, string fallback)
    {
        return string.IsNullOrWhiteSpace(code) ? fallback : code;
    }

    private static string FallbackMessage(string? message, string fallback)
    {
        return string.IsNullOrWhiteSpace(message) ? fallback : message;
    }
}
