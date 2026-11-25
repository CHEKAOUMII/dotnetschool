using System.Collections.Immutable;
using Pencil2.Application.Auth;

namespace Pencil2.Application.SettingsMin;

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

    public bool HasMinistryLogo => !MinistryLogoBytes.IsDefaultOrEmpty && MinistryLogoBytes.Length > 0;
    public bool HasInstitutionLogo => !InstitutionLogoBytes.IsDefaultOrEmpty && InstitutionLogoBytes.Length > 0;
    public bool HasSeal => !SealBytes.IsDefaultOrEmpty && SealBytes.Length > 0;
    public bool HasSignature => !SignatureBytes.IsDefaultOrEmpty && SignatureBytes.Length > 0;

    public static int ResolvePixelSize(int basePx, int scalePercent)
    {
        int clamped = SchoolIdentity.ClampScale(scalePercent);
        return Math.Max(1, (int)Math.Round(basePx * clamped / 100.0, MidpointRounding.AwayFromZero));
    }

    [ReadOnlyOperation]
    public DocumentBrandingSnapshot WithSeal(bool showSeal) =>
        this with { ShowSeal = showSeal };

    [ReadOnlyOperation]
    public DocumentBrandingSnapshot WithDocumentContext(
        string? documentSchoolYear,
        string? documentRef = null,
        bool? showSeal = null) =>
        this with
        {
            DocumentSchoolYear = documentSchoolYear ?? string.Empty,
            DocumentRef = documentRef ?? DocumentRef,
            ShowSeal = showSeal ?? ShowSeal,
        };

    public static DocumentBrandingSnapshot FromIdentity(
        SchoolIdentity identity,
        string? documentSchoolYear = null,
        bool showSeal = false,
        string? documentRef = null)
    {
        ArgumentNullException.ThrowIfNull(identity);

        return new DocumentBrandingSnapshot
        {
            Country = identity.Country ?? string.Empty,
            Ministry = identity.Ministry ?? string.Empty,
            Academy = identity.Academy ?? string.Empty,
            Directorate = identity.Directorate ?? string.Empty,
            SchoolName = identity.SchoolName ?? string.Empty,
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
            MinistryLogoScale = SchoolIdentity.ClampScale(identity.MinistryLogoScale),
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
