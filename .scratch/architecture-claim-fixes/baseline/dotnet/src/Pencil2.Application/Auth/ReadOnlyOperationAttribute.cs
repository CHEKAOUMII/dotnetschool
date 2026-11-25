namespace Pencil2.Application.Auth;

/// <summary>
/// Marks a public method on an application service as a read-only operation when its name
/// does not start with one of the standard read prefixes (Get, List, Count, Find, Load, Preview, Validate, Search).
/// The authorization architecture scan exempts marked methods from the write-by-default guard requirement.
/// </summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false, AllowMultiple = false)]
public sealed class ReadOnlyOperationAttribute : Attribute
{
    public ReadOnlyOperationAttribute(string? justification = null)
    {
        Justification = justification;
    }

    public string? Justification { get; }
}
