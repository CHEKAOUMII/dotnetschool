// Task 7: mark secret columns so the audit interceptor writes "***" instead of
// their values. Lives in Infrastructure (an EF annotation) so Domain stays clean.

using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Pencil2.Infrastructure.Audit;

public static class AuditRedaction
{
    /// <summary>EF annotation name carried by redacted properties.</summary>
    public const string AnnotationName = "Audit:Redacted";

    /// <summary>Redacted value written to BeforeJson/AfterJson.</summary>
    public const string Mask = "***";

    public static PropertyBuilder<TProperty> IsAuditRedacted<TProperty>(this PropertyBuilder<TProperty> property)
    {
        ArgumentNullException.ThrowIfNull(property);
        return property.HasAnnotation(AnnotationName, true);
    }

    public static bool IsAuditRedacted(this IReadOnlyProperty property)
    {
        ArgumentNullException.ThrowIfNull(property);
        return property.FindAnnotation(AnnotationName)?.Value is true;
    }
}
