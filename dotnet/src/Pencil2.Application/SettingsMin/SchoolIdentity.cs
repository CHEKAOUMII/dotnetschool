// M0 minimum settings — school identity model.
// Electron sources: settings-school page, main/reports/identity.js defaults,
// school_identity table (key/value). Keys and Arabic defaults preserved verbatim.

using System.Globalization;

namespace Pencil2.Application.SettingsMin;

public static class SchoolIdentityKeys
{
    public const string Country = "country";
    public const string Ministry = "ministry";
    public const string Academy = "academy";
    public const string Directorate = "directorate";
    public const string SchoolName = "school_name";
    public const string SchoolNameProvisional = "school_name_provisional";
    public const string SchoolCode = "school_code";
    public const string DirectorName = "director_name";
    public const string DirectorTitle = "director_title";
    public const string City = "city";
    public const string Commune = "commune";
    public const string SchoolYear = "school_year";
    public const string LogoScale = "logo_scale";
    public const string SealScale = "seal_scale";
    public const string SignatureScale = "signature_scale";
    public const string MinistryLogoScale = "ministry_logo_scale";
    public const string MinistryLogoBase64 = "ministry_logo_base64";
    public const string LogoBase64 = "logo_base64";
    public const string SealBase64 = "seal_base64";
    public const string SignatureBase64 = "signature_base64";
    public const string FooterText = "footer_text";

    public static readonly IReadOnlyList<string> All = new[]
    {
        Country, Ministry, Academy, Directorate, SchoolName, SchoolNameProvisional, SchoolCode,
        DirectorName, DirectorTitle, City, Commune, SchoolYear,
        LogoScale, SealScale, SignatureScale, MinistryLogoScale,
        MinistryLogoBase64, LogoBase64, SealBase64, SignatureBase64,
        FooterText,
    };
}

/// <summary>School identity (letterhead/footer/report header source of truth).</summary>
public sealed record SchoolIdentity(
    string Country,
    string Ministry,
    string Academy,
    string Directorate,
    string SchoolName,
    string SchoolCode,
    string DirectorName,
    string DirectorTitle,
    string City,
    string Commune,
    string SchoolYear,
    int LogoScale,
    int SealScale,
    int SignatureScale,
    string FooterText)
{
    public const int DefaultScale = 100;
    public const int MinScale = 30;
    public const int MaxScale = 250;
    public const int MaxMinistryLogoScale = 400;

    /// <summary>UI-only label shown when no optional document school name has been set. Never persisted or printed.</summary>
    public const string UnsetDisplayLabel = "اسم المؤسسة غير محدد";

    /// <summary>True when the current document school name is temporary/provisional pending confirmation.</summary>
    public bool IsSchoolNameProvisional { get; init; }

    public int MinistryLogoScale { get; init; } = DefaultScale;
    public string MinistryLogoBase64 { get; init; } = string.Empty;
    public string LogoBase64 { get; init; } = string.Empty;
    public string SealBase64 { get; init; } = string.Empty;
    public string SignatureBase64 { get; init; } = string.Empty;

    public static int ClampScale(int scale) =>
        scale <= 0 ? DefaultScale : Math.Clamp(scale, MinScale, MaxScale);

    public static int ClampMinistryLogoScale(int scale) =>
        scale <= 0 ? DefaultScale : Math.Clamp(scale, MinScale, MaxMinistryLogoScale);

    public static bool IsPlaceholderSchoolName(string? value) =>
        string.Equals(value?.Trim(), UnsetDisplayLabel, StringComparison.Ordinal);

    public static string NormalizeDocumentSchoolName(string? value)
    {
        string trimmed = value?.Trim() ?? string.Empty;
        return trimmed.Length == 0 || IsPlaceholderSchoolName(trimmed) ? string.Empty : trimmed;
    }

    // Session-only provenance. It cannot be set by a settings payload or persisted.
    [System.Text.Json.Serialization.JsonIgnore]
    public DocumentSchoolPin? DocumentPin { get; init; }

    public static SchoolIdentity Defaults { get; } = new(
        Country: "المملكة المغربية",
        Ministry: "وزارة التربية الوطنية والتعليم الأولي والرياضة",
        Academy: string.Empty,
        Directorate: string.Empty,
        SchoolName: string.Empty,
        SchoolCode: string.Empty,
        DirectorName: string.Empty,
        DirectorTitle: "مدير(ة) المؤسسة",
        City: string.Empty,
        Commune: string.Empty,
        SchoolYear: string.Empty,
        LogoScale: DefaultScale,
        SealScale: DefaultScale,
        SignatureScale: DefaultScale,
        FooterText: "سلمت هذه الوثيقة للمعني(ة) بالأمر قصد الاستعمال فيما يقتضيه.");

    public IReadOnlyDictionary<string, string> ToMap() => new Dictionary<string, string>
    {
        [SchoolIdentityKeys.Country] = Country,
        [SchoolIdentityKeys.Ministry] = Ministry,
        [SchoolIdentityKeys.Academy] = Academy,
        [SchoolIdentityKeys.Directorate] = Directorate,
        [SchoolIdentityKeys.SchoolName] = NormalizeDocumentSchoolName(SchoolName),
        [SchoolIdentityKeys.SchoolNameProvisional] = IsSchoolNameProvisional && !string.IsNullOrEmpty(NormalizeDocumentSchoolName(SchoolName)) ? "true" : "false",
        [SchoolIdentityKeys.SchoolCode] = SchoolCode,
        [SchoolIdentityKeys.DirectorName] = DirectorName,
        [SchoolIdentityKeys.DirectorTitle] = DirectorTitle,
        [SchoolIdentityKeys.City] = City,
        [SchoolIdentityKeys.Commune] = Commune,
        [SchoolIdentityKeys.SchoolYear] = SchoolYear,
        [SchoolIdentityKeys.LogoScale] = ClampScale(LogoScale).ToString(CultureInfo.InvariantCulture),
        [SchoolIdentityKeys.SealScale] = ClampScale(SealScale).ToString(CultureInfo.InvariantCulture),
        [SchoolIdentityKeys.SignatureScale] = ClampScale(SignatureScale).ToString(CultureInfo.InvariantCulture),
        [SchoolIdentityKeys.MinistryLogoScale] = ClampMinistryLogoScale(MinistryLogoScale).ToString(CultureInfo.InvariantCulture),
        [SchoolIdentityKeys.MinistryLogoBase64] = MinistryLogoBase64 ?? string.Empty,
        [SchoolIdentityKeys.LogoBase64] = LogoBase64 ?? string.Empty,
        [SchoolIdentityKeys.SealBase64] = SealBase64 ?? string.Empty,
        [SchoolIdentityKeys.SignatureBase64] = SignatureBase64 ?? string.Empty,
        [SchoolIdentityKeys.FooterText] = FooterText,
    };

    public static SchoolIdentity FromMap(IReadOnlyDictionary<string, string> map)
    {
        var d = Defaults;
        string Get(string key, string fallback) =>
            map.TryGetValue(key, out string? v) && v is not null ? v : fallback;
        int GetScale(string key, int maximum = MaxScale)
        {
            if (map.TryGetValue(key, out string? v)
                && int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n)
                && n > 0)
            {
                return Math.Clamp(n, MinScale, maximum);
            }

            return DefaultScale;
        }

        string normalizedSchoolName = NormalizeDocumentSchoolName(Get(SchoolIdentityKeys.SchoolName, d.SchoolName));
        bool isProvisional = normalizedSchoolName.Length > 0
            && map.TryGetValue(SchoolIdentityKeys.SchoolNameProvisional, out string? provisionalRaw)
            && string.Equals(provisionalRaw?.Trim(), "true", StringComparison.OrdinalIgnoreCase);

        return new SchoolIdentity(
            Get(SchoolIdentityKeys.Country, d.Country),
            Get(SchoolIdentityKeys.Ministry, d.Ministry),
            Get(SchoolIdentityKeys.Academy, d.Academy),
            Get(SchoolIdentityKeys.Directorate, d.Directorate),
            normalizedSchoolName,
            Get(SchoolIdentityKeys.SchoolCode, d.SchoolCode),
            Get(SchoolIdentityKeys.DirectorName, d.DirectorName),
            Get(SchoolIdentityKeys.DirectorTitle, d.DirectorTitle),
            Get(SchoolIdentityKeys.City, d.City),
            Get(SchoolIdentityKeys.Commune, d.Commune),
            Get(SchoolIdentityKeys.SchoolYear, d.SchoolYear),
            GetScale(SchoolIdentityKeys.LogoScale),
            GetScale(SchoolIdentityKeys.SealScale),
            GetScale(SchoolIdentityKeys.SignatureScale),
            Get(SchoolIdentityKeys.FooterText, d.FooterText))
        {
            IsSchoolNameProvisional = isProvisional,
            MinistryLogoScale = GetScale(SchoolIdentityKeys.MinistryLogoScale, MaxMinistryLogoScale),
            MinistryLogoBase64 = Get(SchoolIdentityKeys.MinistryLogoBase64, string.Empty),
            LogoBase64 = Get(SchoolIdentityKeys.LogoBase64, string.Empty),
            SealBase64 = Get(SchoolIdentityKeys.SealBase64, string.Empty),
            SignatureBase64 = Get(SchoolIdentityKeys.SignatureBase64, string.Empty),
        };
    }
}
