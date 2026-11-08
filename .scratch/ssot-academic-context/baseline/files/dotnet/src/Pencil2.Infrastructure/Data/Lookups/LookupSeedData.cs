// Step 2a: seed rows for the lookup catalogs. The C# catalogs are the seed SOURCE
// (read-only; never edited here); the DB is the runtime source. Bump SeedVersion
// when the catalog content meaningfully changes — the seeder only updates stored
// rows when the incoming version exceeds the stored one.
//
// National structure (Task 1): the six real levels and the fifteen qualifiant
// streams come from the embedded reference-data/levels.csv and streams.csv (the
// single source, edited together with seed_version); the retired 41-code
// QualifiantLevels catalog is no longer seeded into education_levels (the class
// stays for its other consumers).

using Pencil2.Domain.Grading;

namespace Pencil2.Infrastructure.Data.Lookups;

public static class LookupSeedData
{
    public const int SeedVersion = 2;

    public const string WildcardCode = "*";

    public sealed record CycleSeed(string Code, string LabelAr, int SortOrder);

    public sealed record LevelSeed(string LevelCode, string CycleCode, string LabelAr, int SortOrder, bool IsWildcard);

    public sealed record SubjectSeed(string SubjectCode, string LabelAr, int SortOrder);

    public sealed record StreamSeed(string CycleCode, string StreamCode, string LabelAr, bool IsWildcard);

    /// <summary>
    /// Canonical cycles from <see cref="CycleCodes"/>. Arabic labels mirror the
    /// session cycle display names (Pencil2.App Services/Session) and the grading
    /// context labels; sort follows school progression.
    /// </summary>
    public static IReadOnlyList<CycleSeed> Cycles { get; } =
    [
        new(CycleCodes.Primary, "الابتدائي", 1),
        new(CycleCodes.Collegial, "الثانوي الإعدادي", 2),
        new(CycleCodes.Qualifiant, "الثانوي التأهيلي", 3),
    ];

    /// <summary>
    /// National structure levels plus the '*' rule sentinel per cycle, read from
    /// the embedded <c>reference-data/levels.csv</c> (the single source): the
    /// three collegial codes returned by <c>CollegialLevels.MatchFromSection</c>
    /// and the three coarse qualifiant codes resolved by <c>BranchDetection</c>
    /// (TC/1BAC/2BAC). The retired 41-code <c>QualifiantLevels</c> catalog is no
    /// longer seeded as levels.
    /// </summary>
    public static IReadOnlyList<LevelSeed> Levels => LevelsLazy.Value;

    /// <summary>Subjects from <see cref="SubjectCatalog"/> in catalog order. No sentinel.</summary>
    public static IReadOnlyList<SubjectSeed> Subjects { get; } = BuildSubjects();

    /// <summary>
    /// Stream seeds from the embedded <c>reference-data/streams.csv</c> (the single
    /// source): the '*' rule sentinel per cycle plus the real qualifiant streams.
    /// Codes mirror branch detection (TCS, 1BACSM, 2BACSP...); Arabic labels come
    /// from the national reference document (§أ).
    /// </summary>
    public static IReadOnlyList<StreamSeed> Streams => StreamsLazy.Value;

    // Lazy so a malformed embedded CSV surfaces as a ReferenceDataException at the
    // first seeding call (file + line), not as a TypeInitializationException.
    private static readonly Lazy<IReadOnlyList<LevelSeed>> LevelsLazy = new(() =>
        ReferenceDataLoader.Load().Levels
            .Select(row => new LevelSeed(row.LevelCode, row.CycleCode, row.LabelAr, row.SortOrder, row.IsWildcard))
            .ToArray());

    private static readonly Lazy<IReadOnlyList<StreamSeed>> StreamsLazy = new(() =>
        ReferenceDataLoader.Load().Streams
            .Select(row => new StreamSeed(row.CycleCode, row.StreamCode, row.LabelAr, row.IsWildcard))
            .ToArray());

    private static SubjectSeed[] BuildSubjects()
    {
        var seeds = new List<SubjectSeed>(SubjectCatalog.CodeToLabel.Count);
        int order = 1;
        foreach ((string code, string label) in SubjectCatalog.CodeToLabel)
        {
            seeds.Add(new SubjectSeed(code, label, order++));
        }

        return seeds.ToArray();
    }
}
