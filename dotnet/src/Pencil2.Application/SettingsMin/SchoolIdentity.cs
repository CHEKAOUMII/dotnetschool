// M0 minimum settings — school identity model.
// Electron sources: settings-school page, main/reports/identity.js defaults,
// school_identity table (key/value). Keys and Arabic defaults preserved verbatim.

namespace Pencil2.Application.SettingsMin;

public static class SchoolIdentityKeys
{
    public const string Country = "country";
    public const string Ministry = "ministry";
    public const string Academy = "academy";
    public const string Directorate = "directorate";
    public const string SchoolName = "school_name";
    public const string SchoolCode = "school_code";
    public const string DirectorName = "director_name";
    public const string DirectorTitle = "director_title";
    public const string City = "city";
    public const string Commune = "commune";
    public const string SchoolYear = "school_year";
    public const string LogoScale = "logo_scale";
    public const string SealScale = "seal_scale";
    public const string SignatureScale = "signature_scale";
    public const string FooterText = "footer_text";

    public static readonly IReadOnlyList<string> All = new[]
    {
        Country, Ministry, Academy, Directorate, SchoolName, SchoolCode,
        DirectorName, DirectorTitle, City, Commune, SchoolYear,
        LogoScale, SealScale, SignatureScale, FooterText,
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
        LogoScale: 100,
        SealScale: 100,
        SignatureScale: 100,
        FooterText: "سلمت هذه الوثيقة للمعني(ة) بالأمر قصد الاستعمال فيما يقتضيه.");

    public IReadOnlyDictionary<string, string> ToMap() => new Dictionary<string, string>
    {
        [SchoolIdentityKeys.Country] = Country,
        [SchoolIdentityKeys.Ministry] = Ministry,
        [SchoolIdentityKeys.Academy] = Academy,
        [SchoolIdentityKeys.Directorate] = Directorate,
        [SchoolIdentityKeys.SchoolName] = SchoolName,
        [SchoolIdentityKeys.SchoolCode] = SchoolCode,
        [SchoolIdentityKeys.DirectorName] = DirectorName,
        [SchoolIdentityKeys.DirectorTitle] = DirectorTitle,
        [SchoolIdentityKeys.City] = City,
        [SchoolIdentityKeys.Commune] = Commune,
        [SchoolIdentityKeys.SchoolYear] = SchoolYear,
        [SchoolIdentityKeys.LogoScale] = LogoScale.ToString(System.Globalization.CultureInfo.InvariantCulture),
        [SchoolIdentityKeys.SealScale] = SealScale.ToString(System.Globalization.CultureInfo.InvariantCulture),
        [SchoolIdentityKeys.SignatureScale] = SignatureScale.ToString(System.Globalization.CultureInfo.InvariantCulture),
        [SchoolIdentityKeys.FooterText] = FooterText,
    };

    public static SchoolIdentity FromMap(IReadOnlyDictionary<string, string> map)
    {
        var d = Defaults;
        string Get(string key, string fallback) =>
            map.TryGetValue(key, out string? v) && v is not null ? v : fallback;
        int GetScale(string key)
        {
            if (map.TryGetValue(key, out string? v) && int.TryParse(v, out int n) && n > 0)
            {
                return n;
            }

            return 100;
        }

        return new SchoolIdentity(
            Get(SchoolIdentityKeys.Country, d.Country),
            Get(SchoolIdentityKeys.Ministry, d.Ministry),
            Get(SchoolIdentityKeys.Academy, d.Academy),
            Get(SchoolIdentityKeys.Directorate, d.Directorate),
            Get(SchoolIdentityKeys.SchoolName, d.SchoolName),
            Get(SchoolIdentityKeys.SchoolCode, d.SchoolCode),
            Get(SchoolIdentityKeys.DirectorName, d.DirectorName),
            Get(SchoolIdentityKeys.DirectorTitle, d.DirectorTitle),
            Get(SchoolIdentityKeys.City, d.City),
            Get(SchoolIdentityKeys.Commune, d.Commune),
            Get(SchoolIdentityKeys.SchoolYear, d.SchoolYear),
            GetScale(SchoolIdentityKeys.LogoScale),
            GetScale(SchoolIdentityKeys.SealScale),
            GetScale(SchoolIdentityKeys.SignatureScale),
            Get(SchoolIdentityKeys.FooterText, d.FooterText));
    }
}

/// <summary>Key/value persistence for the school_identity table.</summary>
public interface ISchoolIdentityStore
{
    Task<SchoolIdentity> GetAsync(CancellationToken ct = default);
    Task SaveAsync(SchoolIdentity identity, CancellationToken ct = default);
}
