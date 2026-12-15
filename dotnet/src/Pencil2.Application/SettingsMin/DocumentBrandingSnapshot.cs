using System.Collections.Immutable;
using Pencil2.Application.Auth;

namespace Pencil2.Application.SettingsMin;

public sealed record DocumentSchoolPin(Guid TenantId, string LoginCode, long AccessGeneration, string Mark);

/// <summary>
/// Immutable, copy-only institutional branding snapshot captured when a preview or print document is prepared.
/// </summary>
public sealed record DocumentBrandingSnapshot
{
    public const int DefaultLogoBasePx = 80;
    public const int DefaultSealBasePx = 72;
    public const int DefaultSignatureMaxWidthPx = 100;
    public const int DefaultSignatureMaxHeightPx = 48;

    public static DocumentBrandingSnapshot Empty { get; } = new();

    public string Country { get; init; } = SchoolIdentity.Defaults.Country;
    public string Ministry { get; init; } = SchoolIdentity.Defaults.Ministry;
    public string Academy { get; init; } = string.Empty;
    public string Directorate { get; init; } = string.Empty;
    public string SchoolName { get; init; } = string.Empty;
    public string SchoolCode { get; init; } = string.Empty;
    public string DirectorName { get; init; } = string.Empty;
    public string DirectorTitle { get; init; } = SchoolIdentity.Defaults.DirectorTitle;
    public string City { get; init; } = string.Empty;
    public string Commune { get; init; } = string.Empty;
    public string FooterText { get; init; } = SchoolIdentity.Defaults.FooterText;

    public ImmutableArray<byte> MinistryLogoBytes { get; init; } = ImmutableArray<byte>.Empty;
    public ImmutableArray<byte> InstitutionLogoBytes { get; init; } = ImmutableArray<byte>.Empty;
    public ImmutableArray<byte> SealBytes { get; init; } = ImmutableArray<byte>.Empty;
    public ImmutableArray<byte> SignatureBytes { get; init; } = ImmutableArray<byte>.Empty;

    public int MinistryLogoScale { get; init; } = SchoolIdentity.DefaultScale;
    public int InstitutionLogoScale { get; init; } = SchoolIdentity.DefaultScale;
    public int SealScale { get; init; } = SchoolIdentity.DefaultScale;
    public int SignatureScale { get; init; } = SchoolIdentity.DefaultScale;

    public bool ShowSeal { get; init; }
    public string DocumentSchoolYear { get; init; } = string.Empty;
    public string DocumentRef { get; init; } = string.Empty;

    /// <summary>
    /// Tenant (school) identity this snapshot was captured for, when the capture
    /// happened inside a tenant session. All members stay empty/default in
    /// preserved single-school mode. The pin travels with the immutable copy, so
    /// a late print preparation can be refused when the active session has
    /// meanwhile switched schools instead of mixing one school's rows with
    /// another school's letterhead (T15/T16, wave-3 batch 08).
    /// </summary>
    public Guid? TenantId { get; init; }
    public string LoginCodeNormalized { get; init; } = string.Empty;
    public long AccessGeneration { get; init; }

    /// <summary>
    /// Visible non-production mark (for example training/demo) that must stay on
    /// every document produced from this snapshot (T28). Empty for production
    /// and single-school captures.
    /// </summary>
    public string TenantMark { get; init; } = string.Empty;

    public bool HasTenantPin => TenantId is { } tenantId && tenantId != Guid.Empty;

    /// <summary>True when this snapshot carries the given tenant pin (login code compared case-insensitively).</summary>
    public bool MatchesTenantPin(Guid tenantId, string? loginCodeNormalized, long accessGeneration) =>
        TenantId == tenantId
        && AccessGeneration == accessGeneration
        && string.Equals(LoginCodeNormalized, loginCodeNormalized, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Returns a copy stamped with the tenant pin (and optional visible mark) of
    /// the session that captured the rows. Callers pass the already-normalized
    /// login code from the active session snapshot.
    /// </summary>
    [ReadOnlyOperation]
    public DocumentBrandingSnapshot WithTenantPin(
        Guid tenantId,
        string loginCodeNormalized,
        long accessGeneration,
        string? tenantMark = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(loginCodeNormalized);
        if (tenantId == Guid.Empty)
        {
            throw new ArgumentException("Tenant id must not be empty.", nameof(tenantId));
        }

        return this with
        {
            TenantId = tenantId,
            LoginCodeNormalized = loginCodeNormalized.Trim(),
            AccessGeneration = accessGeneration,
            TenantMark = tenantMark?.Trim() ?? TenantMark,
        };
    }

    public bool HasMinistryLogo => !MinistryLogoBytes.IsDefaultOrEmpty;
    public bool HasInstitutionLogo => !InstitutionLogoBytes.IsDefaultOrEmpty;
    public bool HasLetterheadLogos => HasMinistryLogo || HasInstitutionLogo;
    public bool HasSeal => !SealBytes.IsDefaultOrEmpty;
    public bool HasSignature => !SignatureBytes.IsDefaultOrEmpty;

    public static int ResolvePixelSize(int basePx, int scalePercent) =>
        ScalePixels(basePx, SchoolIdentity.ClampScale(scalePercent));

    public static int ResolveMinistryLogoPixelSize(int scalePercent) =>
        ScalePixels(DefaultLogoBasePx, SchoolIdentity.ClampMinistryLogoScale(scalePercent));

    private static int ScalePixels(int basePx, int scale) =>
        Math.Max(1, (int)Math.Round(basePx * scale / 100.0, MidpointRounding.AwayFromZero));

    [ReadOnlyOperation]
    public DocumentBrandingSnapshot WithSeal(bool showSeal) =>
        this with { ShowSeal = showSeal };

    public static DocumentBrandingSnapshot FromIdentity(
        SchoolIdentity identity,
        string? documentSchoolYear = null,
        bool showSeal = false,
        string? documentRef = null)
    {
        ArgumentNullException.ThrowIfNull(identity);

        return new DocumentBrandingSnapshot
        {
            TenantId = identity.DocumentPin?.TenantId,
            LoginCodeNormalized = identity.DocumentPin?.LoginCode ?? string.Empty,
            AccessGeneration = identity.DocumentPin?.AccessGeneration ?? 0,
            TenantMark = identity.DocumentPin?.Mark ?? string.Empty,
            Country = identity.Country ?? string.Empty,
            Ministry = identity.Ministry ?? string.Empty,
            Academy = identity.Academy ?? string.Empty,
            Directorate = identity.Directorate ?? string.Empty,
            SchoolName = SchoolIdentity.NormalizeDocumentSchoolName(identity.SchoolName),
            SchoolCode = identity.SchoolCode ?? string.Empty,
            DirectorName = identity.DirectorName ?? string.Empty,
            DirectorTitle = identity.DirectorTitle ?? string.Empty,
            City = identity.City ?? string.Empty,
            Commune = identity.Commune ?? string.Empty,
            FooterText = identity.FooterText ?? string.Empty,
            MinistryLogoBytes = DecodeImmutable(identity.MinistryLogoBase64),
            InstitutionLogoBytes = DecodeImmutable(identity.LogoBase64),
            SealBytes = DecodeImmutable(identity.SealBase64),
            SignatureBytes = DecodeImmutable(identity.SignatureBase64),
            MinistryLogoScale = SchoolIdentity.ClampMinistryLogoScale(identity.MinistryLogoScale),
            InstitutionLogoScale = SchoolIdentity.ClampScale(identity.LogoScale),
            SealScale = SchoolIdentity.ClampScale(identity.SealScale),
            SignatureScale = SchoolIdentity.ClampScale(identity.SignatureScale),
            ShowSeal = showSeal,
            DocumentSchoolYear = documentSchoolYear ?? string.Empty,
            DocumentRef = documentRef ?? string.Empty,
        };
    }

    private static ImmutableArray<byte> DecodeImmutable(string? base64) =>
        SchoolIdentityImageInspector.TryDecodeBase64(base64, out byte[] bytes)
            ? ImmutableArray.Create(bytes)
            : ImmutableArray<byte>.Empty;
}
