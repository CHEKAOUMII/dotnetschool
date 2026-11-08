using Pencil2.App.Services;

namespace Pencil2.App.Common.Errors;

public sealed record UserError(
    ErrorKind Kind,
    string Message,
    MessageSeverity Severity,
    string? ErrorId,
    string ReferenceSuffix);
