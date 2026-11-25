namespace Pencil2.Domain.Common;

/// <summary>
/// Expected failure whose Message is written for the user and is safe to show as-is.
/// Anything else that reaches the UI is unexpected: logged with a reference id and shown generically.
/// </summary>
public abstract class UserFacingException : Exception
{
    protected UserFacingException(string message) : base(message) { }

    protected UserFacingException(string message, Exception? innerException) : base(message, innerException) { }

    /// <summary>Stable machine code for logs and tests; null when the failure has none.</summary>
    public virtual string? Code => null;

    /// <summary>Optional values formatted into the localized <c>Errors.{Code}</c> message.</summary>
    public virtual IReadOnlyList<object?> Arguments => Array.Empty<object?>();
}

/// <summary>Business-rule refusal when no more specific user-facing type fits.</summary>
public sealed class BusinessRuleException : UserFacingException
{
    private readonly string? _code;

    public BusinessRuleException(string message, string? code = null, Exception? innerException = null)
        : base(message, innerException) => _code = code;

    public override string? Code => _code;
}
