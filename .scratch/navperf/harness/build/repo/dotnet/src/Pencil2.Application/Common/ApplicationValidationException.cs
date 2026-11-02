using Pencil2.Domain.Common;

namespace Pencil2.Application.Common;

/// <summary>
/// Validation refusal raised by an application service. Unlike the student
/// validator's exception, this type carries no student-register semantics.
/// </summary>
public sealed class ApplicationValidationException : UserFacingException
{
    private readonly string? _code;

    public ApplicationValidationException(string message, string? code = null)
        : base(message) => _code = code;

    public override string? Code => _code;
}
