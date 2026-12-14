using Pencil2.Application.SettingsMin;
using Pencil2.Contracts;
using Pencil2.Domain.Common;

namespace Pencil2.App.Common.Documents;

/// <summary>
/// Tenant pin checks for prepared documents (wave-3 batch 08, T15/T16/T28).
/// A snapshot captured under one school session must never be printed, previewed
/// or exported under another: when the captured pin is present it must equal the
/// active session's school identity, otherwise the preparation is refused
/// instead of mixing one school's rows with another school's letterhead.
/// Captures without a pin (preserved single-school mode) keep the legacy
/// behavior and always pass.
/// </summary>
public static class DocumentTenantGuard
{
    public const string TenantChangedCode = "DOCUMENT_TENANT_CHANGED";
    public const string TenantChangedMessage = "تغيرت المؤسسة أثناء تجهيز الوثيقة؛ أعد تحضيرها من الشاشة الحالية.";

    /// <summary>Session school identity carried by a branding snapshot, or null in single-school mode.</summary>
    public static SchoolSessionIdentity? ToSessionIdentity(this DocumentBrandingSnapshot? branding) =>
        branding is { HasTenantPin: true }
            ? new SchoolSessionIdentity(branding.TenantId!.Value, branding.LoginCodeNormalized, branding.AccessGeneration)
            : null;

    /// <summary>True when two session identities denote the same tenant pin (code compared case-insensitively).</summary>
    public static bool SameSchool(SchoolSessionIdentity? left, SchoolSessionIdentity? right)
    {
        if (left is null || right is null)
        {
            return left is null && right is null;
        }

        return left.TenantId == right.TenantId
            && left.AccessGeneration == right.AccessGeneration
            && string.Equals(left.LoginCode, right.LoginCode, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// True when a document pinned to <paramref name="pinned"/> (falling back to
    /// the branding pin) may still be produced under <paramref name="current"/>.
    /// An unpinned capture always passes; a pinned capture requires the current
    /// session to be the same tenant, so a signed-out or switched session
    /// refuses it.
    /// </summary>
    public static bool IsCurrent(
        SchoolSessionIdentity? pinned,
        DocumentBrandingSnapshot? branding,
        SchoolSessionIdentity? current)
    {
        SchoolSessionIdentity? effectivePin = pinned ?? branding.ToSessionIdentity();
        return effectivePin is null || SameSchool(effectivePin, current);
    }

    public static bool IsCurrent(PdfDocumentMetadata metadata, SchoolSessionIdentity? current)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        return IsCurrent(metadata.School, metadata.Branding, current);
    }

    /// <summary>Throws when the pinned capture no longer matches the active session (see <see cref="IsCurrent"/>).</summary>
    public static void RequireCurrent(
        SchoolSessionIdentity? pinned,
        DocumentBrandingSnapshot? branding,
        SchoolSessionIdentity? current)
    {
        if (!IsCurrent(pinned, branding, current))
        {
            throw new BusinessRuleException(TenantChangedMessage, TenantChangedCode);
        }
    }
}
