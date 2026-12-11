namespace Pencil2.Contracts;

/// <summary>Standard error payload returned by Pencil2 HTTP endpoints.</summary>
public sealed record ApiErrorResponse(
    string Code,
    string Message,
    string? FailureKind = null,
    string? TraceId = null);
