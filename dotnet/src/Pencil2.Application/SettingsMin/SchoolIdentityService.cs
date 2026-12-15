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

    /// <summary>True when the descriptive document school name is saved as temporary/provisional.</summary>
    public bool IsSchoolNameProvisional { get; init; }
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

/// <summary>
/// Supplies the official school code registered outside the editable school
/// identity (the central tenant registry in multi-school hosting). Returns
/// <c>null</c> when no code is registered, in which case identity saves keep
/// their ordinary single-school behaviour. Hosts provide this only where a
/// registry exists; the desktop and single-school compositions pass none.
/// </summary>
public interface IRegisteredSchoolCodeProvider
{
    Task<string?> GetRegisteredSchoolCodeAsync(CancellationToken ct = default);
}

/// <summary>
/// Optional lock state a server-backed identity service can expose so the
/// settings UI can render the official school code read-only. Services that do
/// not implement it (single-school, local store) leave the field editable.
/// </summary>
public interface ISchoolIdentitySchoolCodeLock
{
    bool IsSchoolCodeReadOnly { get; }
    string? RegisteredSchoolCode { get; }
}

/// <summary>
/// Optional server-backed metadata separating the administrative label and
/// provisional-name state from the optional document name and official code.
/// </summary>
public interface ISchoolIdentityMetadata
{
    string? AdministrativeName { get; }
    bool IsSchoolNameProvisional { get; }
}

public sealed class SchoolIdentityService : ISchoolIdentityService
{
    /// <summary>Stable refusal code when a generic identity save tries to change or clear a registered official school code.</summary>
    public const string RegisteredSchoolCodeErrorCode = "SCHOOL_CODE_REGISTERED";

    private readonly ISchoolIdentityStore _store;
    private readonly IActorProvider _actor;
    private readonly ISchoolIdentityImageNormalizer _normalizer;
    private readonly IRegisteredSchoolCodeProvider? _registeredSchoolCodeProvider;

    public SchoolIdentityService(
        ISchoolIdentityStore store,
        IActorProvider actor,
        ISchoolIdentityImageNormalizer normalizer)
        : this(store, actor, normalizer, registeredSchoolCodeProvider: null)
    {
    }

    public SchoolIdentityService(
        ISchoolIdentityStore store,
        IActorProvider actor,
        ISchoolIdentityImageNormalizer normalizer,
        IRegisteredSchoolCodeProvider? registeredSchoolCodeProvider)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(normalizer);
        _store = store;
        _actor = actor;
        _normalizer = normalizer;
        _registeredSchoolCodeProvider = registeredSchoolCodeProvider;
    }

    /// <summary>
    /// Registry-style school-code equality: surrounding whitespace is ignored
    /// and Latin letters compare case-insensitively, matching how the central
    /// registry stores <c>school_code_normalized</c> (trimmed, upper-case).
    /// Blank never equals a non-blank registered code.
    /// </summary>
    public static bool SchoolCodesMatch(string? left, string? right)
    {
        string normalizedLeft = left?.Trim() ?? string.Empty;
        string normalizedRight = right?.Trim() ?? string.Empty;
        return string.Equals(normalizedLeft, normalizedRight, StringComparison.OrdinalIgnoreCase);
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

        // Tenant mode: a registered official school code is owned by the
        // central registry, not by this editable identity row. The generic
        // save may update every other field, but changing or clearing the
        // code is refused before anything is persisted; corrections go
        // through the registry review, never through settings. Without a
        // provider (single-school hosting) the code stays freely editable.
        string? registeredSchoolCode = _registeredSchoolCodeProvider is null
            ? null
            : NullIfBlank(await _registeredSchoolCodeProvider.GetRegisteredSchoolCodeAsync(ct).ConfigureAwait(false));
        if (registeredSchoolCode is not null && !SchoolCodesMatch(command.SchoolCode, registeredSchoolCode))
        {
            throw new ApplicationValidationException(
                "رمز المؤسسة الرسمي مسجّل في سجل المنصة ولا يمكن تغييره أو حذفه من إعدادات الهوية. أي تصحيح للرمز يمر عبر مراجعة سجل المنصة.",
                RegisteredSchoolCodeErrorCode);
        }

        string ministryLogo = NormalizeOrValidateImage(command.MinistryLogoBase64, current.MinistryLogoBase64);
        string institutionLogo = NormalizeOrValidateImage(command.LogoBase64, current.LogoBase64);
        string seal = NormalizeOrValidateImage(command.SealBase64, current.SealBase64);
        string normalizedSchoolName = SchoolIdentity.NormalizeDocumentSchoolName(command.SchoolName);
        SchoolIdentity updated = current with
        {
            Country = command.Country ?? string.Empty,
            Ministry = command.Ministry ?? string.Empty,
            Academy = command.Academy ?? string.Empty,
            Directorate = command.Directorate ?? string.Empty,
            SchoolName = normalizedSchoolName,
            IsSchoolNameProvisional = normalizedSchoolName.Length > 0 && command.IsSchoolNameProvisional,
            // Persist the canonical registered spelling so formatting drift
            // (case or surrounding whitespace) cannot split the identity
            // code from the registry value.
            SchoolCode = registeredSchoolCode ?? command.SchoolCode ?? string.Empty,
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

    private static string? NullIfBlank(string? value)
    {
        string? trimmed = value?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed;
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
