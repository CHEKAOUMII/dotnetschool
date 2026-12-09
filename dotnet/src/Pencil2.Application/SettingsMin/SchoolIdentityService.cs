using Pencil2.Application.Auth;
using Pencil2.Application.Common;

namespace Pencil2.Application.SettingsMin;

public sealed record SchoolIdentityImageResult(
    bool Succeeded,
    string NormalizedBase64,
    byte[] PngBytes,
    int Width,
    int Height,
    string? ErrorMessage);

public interface ISchoolIdentityImageNormalizer
{
    SchoolIdentityImageResult ValidateAndNormalizeToPng(ReadOnlySpan<byte> rawBytes);
}

public sealed record SchoolIdentitySaveCommand
{
    public required string Country { get; init; }
    public required string Ministry { get; init; }
    public required string Academy { get; init; }
    public required string Directorate { get; init; }
    public required string SchoolName { get; init; }
    public required string SchoolCode { get; init; }
    public required string DirectorName { get; init; }
    public required string DirectorTitle { get; init; }
    public required string City { get; init; }
    public required string Commune { get; init; }
    public required string FooterText { get; init; }
    public required string MinistryLogoBase64 { get; init; }
    public required int MinistryLogoScale { get; init; }
    public required string LogoBase64 { get; init; }
    public required int LogoScale { get; init; }
    public required string SealBase64 { get; init; }
    public required int SealScale { get; init; }
}

public interface ISchoolIdentityService
{
    Task<SchoolIdentity> GetAsync(CancellationToken ct = default);
    Task<SchoolIdentity> SaveAsync(SchoolIdentitySaveCommand command, CancellationToken ct = default);
    Task<DocumentBrandingSnapshot> CaptureBrandingAsync(
        string? documentSchoolYear = null,
        bool showSeal = false,
        string? documentRef = null,
        CancellationToken ct = default);
}

public sealed class SchoolIdentityService : ISchoolIdentityService
{
    private readonly ISchoolIdentityStore _store;
    private readonly IActorProvider _actor;
    private readonly ISchoolIdentityImageNormalizer _normalizer;

    public SchoolIdentityService(
        ISchoolIdentityStore store,
        IActorProvider actor,
        ISchoolIdentityImageNormalizer normalizer)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(normalizer);
        _store = store;
        _actor = actor;
        _normalizer = normalizer;
    }

    public Task<SchoolIdentity> GetAsync(CancellationToken ct = default) =>
        _store.GetAsync(ct);

    [ReadOnlyOperation]
    public async Task<DocumentBrandingSnapshot> CaptureBrandingAsync(
        string? documentSchoolYear = null,
        bool showSeal = false,
        string? documentRef = null,
        CancellationToken ct = default)
    {
        SchoolIdentity identity = await _store.GetAsync(ct).ConfigureAwait(false);
        return DocumentBrandingSnapshot.FromIdentity(identity, documentSchoolYear, showSeal, documentRef);
    }

    public async Task<SchoolIdentity> SaveAsync(SchoolIdentitySaveCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        AccessPolicy.Require(_actor.Current, Capability.SchoolSettingsWrite);

        SchoolIdentity current = await _store.GetAsync(ct).ConfigureAwait(false);
        string ministryLogo = NormalizeOrValidateImage(command.MinistryLogoBase64, current.MinistryLogoBase64);
        string institutionLogo = NormalizeOrValidateImage(command.LogoBase64, current.LogoBase64);
        string seal = NormalizeOrValidateImage(command.SealBase64, current.SealBase64);
        SchoolIdentity updated = current with
        {
            Country = command.Country ?? string.Empty,
            Ministry = command.Ministry ?? string.Empty,
            Academy = command.Academy ?? string.Empty,
            Directorate = command.Directorate ?? string.Empty,
            SchoolName = command.SchoolName ?? string.Empty,
            SchoolCode = command.SchoolCode ?? string.Empty,
            DirectorName = command.DirectorName ?? string.Empty,
            DirectorTitle = command.DirectorTitle ?? string.Empty,
            City = command.City ?? string.Empty,
            Commune = command.Commune ?? string.Empty,
            FooterText = command.FooterText ?? string.Empty,
            MinistryLogoBase64 = ministryLogo,
            MinistryLogoScale = SchoolIdentity.ClampMinistryLogoScale(command.MinistryLogoScale),
            LogoBase64 = institutionLogo,
            LogoScale = SchoolIdentity.ClampScale(command.LogoScale),
            SealBase64 = seal,
            SealScale = SchoolIdentity.ClampScale(command.SealScale),
        };

        await _store.SaveAsync(updated, ct).ConfigureAwait(false);
        return updated;
    }

    private string NormalizeOrValidateImage(string? base64OrDataUri, string storedImage)
    {
        // An unrelated text edit must preserve legacy assets, including ones that need repair.
        if (string.Equals(base64OrDataUri, storedImage, StringComparison.Ordinal))
        {
            return storedImage;
        }

        if (string.IsNullOrWhiteSpace(base64OrDataUri))
        {
            return string.Empty;
        }

        if (!SchoolIdentityImageInspector.TryDecodeBase64(base64OrDataUri, out byte[] decoded))
        {
            throw new ApplicationValidationException(
                "بيانات الصورة غير صالحة. يرجى اختيار ملف PNG أو JPEG ضمن الحدود المسموح بها (2 ميجابايت و4096 بكسل).",
                "INVALID_SCHOOL_IDENTITY_IMAGE");
        }

        SchoolIdentityImageResult normalized = _normalizer.ValidateAndNormalizeToPng(decoded);
        if (!normalized.Succeeded)
        {
            throw new ApplicationValidationException(
                normalized.ErrorMessage ?? "تعذر معالجة ملف الصورة المحدد.",
                "INVALID_SCHOOL_IDENTITY_IMAGE");
        }

        return normalized.NormalizedBase64;
    }
}
