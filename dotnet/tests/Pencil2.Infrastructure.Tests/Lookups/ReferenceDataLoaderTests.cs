// Task 2 tests: the embedded reference-data CSVs parse into typed rows, validate
// loudly, and agree with the lookup seed catalogs. Pure Parse/Load calls only —
// no database is involved.

using Pencil2.Domain.Grading;
using Pencil2.Infrastructure.Data.Lookups;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Lookups;

public sealed class ReferenceDataLoaderTests
{
    private const string LevelsHeader = "cycle_code,level_code,label_ar,sort_order,is_wildcard";
    private const string StreamsHeader = "cycle_code,stream_code,label_ar,is_wildcard";
    private const string CoefficientsHeader =
        "cycle_code,level_code,stream_code,subject_code,coefficient,provenance";
    private const string WeightsHeader =
        "cycle_code,level_code,subject_code,exam_weight_bps,activity_weight_bps,provenance";
    private const string ExamCountsHeader = "cycle_code,level_code,subject_code,exam_count,provenance";

    [Theory]
    [InlineData(CycleCodes.Primary, "1AP", "*", 8)]
    [InlineData(CycleCodes.Primary, "2AP", "*", 8)]
    [InlineData(CycleCodes.Primary, "3AP", "*", 8)]
    [InlineData(CycleCodes.Primary, "4AP", "*", 9)]
    [InlineData(CycleCodes.Primary, "5AP", "*", 9)]
    [InlineData(CycleCodes.Primary, "6AP", "*", 9)]
    [InlineData(CycleCodes.Collegial, "1APIC", "*", 29)]
    [InlineData(CycleCodes.Collegial, "2APIC", "*", 29)]
    [InlineData(CycleCodes.Collegial, "3APIC", "*", 10)]
    [InlineData(CycleCodes.Qualifiant, "TC", "TCS", 31)]
    [InlineData(CycleCodes.Qualifiant, "TC", "TCLSH", 28)]
    [InlineData(CycleCodes.Qualifiant, "1BAC", "1BACSM", 35)]
    [InlineData(CycleCodes.Qualifiant, "1BAC", "1BACSE", 37)]
    [InlineData(CycleCodes.Qualifiant, "1BAC", "1BACSEG", 35)]
    [InlineData(CycleCodes.Qualifiant, "1BAC", "1BACSH", 26)]
    [InlineData(CycleCodes.Qualifiant, "2BAC", "2BACSP", 36)]
    [InlineData(CycleCodes.Qualifiant, "2BAC", "2BACSVT", 36)]
    [InlineData(CycleCodes.Qualifiant, "2BAC", "2BACSMA", 36)]
    [InlineData(CycleCodes.Qualifiant, "2BAC", "2BACSMB", 36)]
    [InlineData(CycleCodes.Qualifiant, "2BAC", "2BACSEC", 41)]
    [InlineData(CycleCodes.Qualifiant, "2BAC", "2BACSGC", 43)]
    [InlineData(CycleCodes.Qualifiant, "2BAC", "2BACAO", 33)]
    [InlineData(CycleCodes.Qualifiant, "2BAC", "2BACSH", 26)]
    [InlineData(CycleCodes.Qualifiant, "2BAC", "2BACLET", 26)]
    public void CoefficientSumMatchesTheReferenceBulletin(
        string cycleCode, string levelCode, string streamCode, int expectedSum)
    {
        ReferenceDataSnapshot snapshot = ReferenceDataLoader.Load();

        int actualSum = snapshot.Coefficients
            .Where(row => row.CycleCode == cycleCode
                && row.LevelCode == levelCode
                && row.StreamCode == streamCode)
            .Sum(row => row.Coefficient);

        Assert.Equal(expectedSum, actualSum);
    }

    [Fact]
    public void EveryRowRespectsTheDocumentedRanges()
    {
        ReferenceDataSnapshot snapshot = ReferenceDataLoader.Load();

        Assert.All(snapshot.Coefficients, row =>
        {
            Assert.InRange(row.Coefficient, 1, 20);
            Assert.False(string.IsNullOrWhiteSpace(row.Provenance));
        });
        Assert.All(snapshot.Weights, row =>
        {
            Assert.InRange(row.ExamWeightBps, 0, 10000);
            Assert.InRange(row.ActivityWeightBps, 0, 10000);
            Assert.Equal(10000, row.ExamWeightBps + row.ActivityWeightBps);
            Assert.False(string.IsNullOrWhiteSpace(row.Provenance));
        });
        Assert.All(snapshot.ExamCounts, row =>
        {
            Assert.InRange(row.ExamCount, 1, 12);
            Assert.False(string.IsNullOrWhiteSpace(row.Provenance));
        });
    }

    [Fact]
    public void EveryCodeExistsInTheLookupSeeds()
    {
        ReferenceDataSnapshot snapshot = ReferenceDataLoader.Load();
        HashSet<string> cycles = LookupSeedData.Cycles.Select(cycle => cycle.Code).ToHashSet(StringComparer.Ordinal);
        HashSet<(string CycleCode, string LevelCode)> levels = LookupSeedData.Levels
            .Select(level => (level.CycleCode, level.LevelCode))
            .ToHashSet();
        HashSet<(string CycleCode, string StreamCode)> streams = LookupSeedData.Streams
            .Select(stream => (stream.CycleCode, stream.StreamCode))
            .ToHashSet();
        HashSet<string> subjects = LookupSeedData.Subjects
            .Select(subject => subject.SubjectCode)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        Assert.All(snapshot.Levels, row => Assert.Contains(row.CycleCode, cycles));
        Assert.All(snapshot.Streams, row => Assert.Contains(row.CycleCode, cycles));
        Assert.All(snapshot.Coefficients, row =>
        {
            Assert.Contains(row.CycleCode, cycles);
            Assert.Contains((row.CycleCode, row.LevelCode), levels);
            Assert.Contains((row.CycleCode, row.StreamCode), streams);
            Assert.Contains(row.SubjectCode, subjects);
        });
        Assert.All(snapshot.Weights, row =>
        {
            Assert.Contains(row.CycleCode, cycles);
            Assert.Contains((row.CycleCode, row.LevelCode), levels);
            Assert.Contains(row.SubjectCode, subjects);
        });
        Assert.All(snapshot.ExamCounts, row =>
        {
            Assert.Contains(row.CycleCode, cycles);
            Assert.Contains((row.CycleCode, row.LevelCode), levels);
            Assert.Contains(row.SubjectCode, subjects);
        });
    }

    [Fact]
    public void LookupSeedStructureIsProjectedFromTheCsvFiles()
    {
        ReferenceDataSnapshot snapshot = ReferenceDataLoader.Load();

        Assert.Equal(
            snapshot.Levels.Select(row => (row.CycleCode, row.LevelCode, row.LabelAr, row.SortOrder, row.IsWildcard)),
            LookupSeedData.Levels.Select(seed => (seed.CycleCode, seed.LevelCode, seed.LabelAr, seed.SortOrder, seed.IsWildcard)));
        Assert.Equal(
            snapshot.Streams.Select(row => (row.CycleCode, row.StreamCode, row.LabelAr, row.IsWildcard)),
            LookupSeedData.Streams.Select(seed => (seed.CycleCode, seed.StreamCode, seed.LabelAr, seed.IsWildcard)));
    }

    [Fact]
    public void WildcardFlagMustMatchTheSentinelCode()
    {
        List<(string Name, string Text)> sources = ReplaceFile(
            ValidSources(),
            "levels.csv",
            Csv(LevelsHeader, $"{CycleCodes.Collegial},*,*,9999,true", $"{CycleCodes.Collegial},1APIC,الأولى إعدادي,1,true"));

        ReferenceDataException error = Assert.Throws<ReferenceDataException>(
            () => ReferenceDataLoader.Parse(sources));

        Assert.Equal("levels.csv", error.SourceName);
        Assert.Equal(3, error.LineNumber);
        Assert.Contains("is_wildcard must be false", error.Message);
    }

    [Fact]
    public void QualifiantStreamWithoutALevelPrefixIsRejected()
    {
        List<(string Name, string Text)> sources = ReplaceFile(
            ValidSources(),
            "levels.csv",
            Csv(
                LevelsHeader,
                $"{CycleCodes.Collegial},*,*,9999,true",
                $"{CycleCodes.Qualifiant},TC,الجذع المشترك,1,false"));
        sources = ReplaceFile(
            sources,
            "streams.csv",
            Csv(
                StreamsHeader,
                $"{CycleCodes.Collegial},*,*,true",
                $"{CycleCodes.Qualifiant},3BACX,مسلك مجهول,false"));

        ReferenceDataException error = Assert.Throws<ReferenceDataException>(
            () => ReferenceDataLoader.Parse(sources));

        Assert.Equal("streams.csv", error.SourceName);
        Assert.Equal(3, error.LineNumber);
        Assert.Contains("3BACX", error.Message);
    }

    [Fact]
    public void DocumentedEdgeCasesAreExplicit()
    {
        ReferenceDataSnapshot snapshot = ReferenceDataLoader.Load();

        // TECHNOLOGY is seeded for 3APIC in v3 (closes the collegial weight gap).
        SubjectWeightSeed technology = Assert.Single(
            snapshot.Weights,
            row => row.CycleCode == CycleCodes.Collegial && row.LevelCode == "3APIC" && row.SubjectCode == "TECHNOLOGY");
        Assert.Equal(7500, technology.ExamWeightBps);
        Assert.Equal(2500, technology.ActivityWeightBps);

        // CONDUCT: qualifiant 10000/0 per level (TC, 1BAC, 2BAC); no collegial weight.
        List<SubjectWeightSeed> conductRows = snapshot.Weights
            .Where(row => row.SubjectCode == "CONDUCT")
            .ToList();
        Assert.Equal(3, conductRows.Count);
        Assert.All(conductRows, conduct =>
        {
            Assert.Equal(CycleCodes.Qualifiant, conduct.CycleCode);
            Assert.Equal(10000, conduct.ExamWeightBps);
            Assert.Equal(0, conduct.ActivityWeightBps);
        });

        // Bulletin value: physical education in TCLSH carries coefficient 2; 2BACSP carries 4 in v3.
        CoefficientSeed physicalEducation = Assert.Single(
            snapshot.Coefficients,
            row => row.CycleCode == CycleCodes.Qualifiant
                && row.LevelCode == "TC"
                && row.StreamCode == "TCLSH"
                && row.SubjectCode == "PHYSICAL_EDUCATION");
        Assert.Equal(2, physicalEducation.Coefficient);

        // All 15 qualifiant streams carry coefficients in v3.
        foreach (string streamCode in new[] { "2BACSVT", "2BACSMA", "2BACSMB", "1BACSEG", "2BACSEC", "2BACSGC", "2BACAO" })
        {
            Assert.Contains(snapshot.Coefficients, row => row.StreamCode == streamCode);
        }
    }

    [Fact]
    public void LoadIsStableAcrossCalls()
    {
        ReferenceDataSnapshot first = ReferenceDataLoader.Load();
        ReferenceDataSnapshot second = ReferenceDataLoader.Load();

        Assert.Equal(LookupSeedData.SeedVersion, ReferenceDataLoader.SeedVersion);
        Assert.Equal(ReferenceDataLoader.SeedVersion, first.SeedVersion);
        Assert.Equal(first.SeedVersion, second.SeedVersion);
        Assert.Equal(first.Levels.Count, second.Levels.Count);
        Assert.Equal(first.Streams.Count, second.Streams.Count);
        Assert.Equal(first.Coefficients, second.Coefficients);
        Assert.Equal(first.Weights, second.Weights);
        Assert.Equal(first.ExamCounts, second.ExamCounts);
        Assert.Equal(first.ProvenanceDocuments, second.ProvenanceDocuments);
    }

    [Fact]
    public void EmbeddedFilesExposeTheDocumentedRowCounts()
    {
        ReferenceDataSnapshot snapshot = ReferenceDataLoader.Load();

        Assert.Equal(3, snapshot.SeedVersion);
        Assert.Equal(15, snapshot.Levels.Count);
        Assert.Equal(18, snapshot.Streams.Count);
        Assert.Equal(245, snapshot.Coefficients.Count);
        Assert.Equal(135, snapshot.Weights.Count);
        Assert.Equal(132, snapshot.ExamCounts.Count);
        Assert.Equal(27, snapshot.ProvenanceDocuments.Count);
        Assert.Contains("bulletin-2025-26:1APIC", snapshot.ProvenanceDocuments);
        Assert.Contains("electron:subject-weights.js", snapshot.ProvenanceDocuments);
        // CONDUCT 100/0 comes from the CC_SUBJECT_WEIGHTS fallback, adopted as official.
        Assert.All(
            snapshot.Weights.Where(row => row.CycleCode == "secondary_qualifiant" && row.SubjectCode == "CONDUCT"),
            row => Assert.Equal("electron:cc-rules.js#CC_SUBJECT_WEIGHTS", row.Provenance));
        Assert.Contains("electron:exam-count-defaults.js", snapshot.ProvenanceDocuments);
        Assert.Contains("men-circular-179:primary", snapshot.ProvenanceDocuments);
    }

    [Fact]
    public void BadCoefficientIsRejectedWithFileAndLine()
    {
        List<(string Name, string Text)> sources = ReplaceFile(
            ValidSources(),
            "coefficients.csv",
            Csv(
                CoefficientsHeader,
                $"{CycleCodes.Collegial},*,*,MATH,21,bulletin-2025-26:1APIC"));

        ReferenceDataException error = Assert.Throws<ReferenceDataException>(
            () => ReferenceDataLoader.Parse(sources));

        Assert.Equal("coefficients.csv", error.SourceName);
        Assert.Equal(2, error.LineNumber);
        Assert.Contains("coefficients.csv", error.Message);
        Assert.Contains("between 1 and 20", error.Message);
        Assert.Contains("21", error.Message);
    }

    [Fact]
    public void QualifiantStreamOfAnotherLevelIsRejectedWithFileAndLine()
    {
        List<(string Name, string Text)> sources = ReplaceFile(
            ValidSources(),
            "levels.csv",
            Csv(
                LevelsHeader,
                $"{CycleCodes.Collegial},*,*,9999,true",
                $"{CycleCodes.Qualifiant},TC,الجذع المشترك,1,false",
                $"{CycleCodes.Qualifiant},2BAC,الثانية باكالوريا,3,false"));
        sources = ReplaceFile(
            sources,
            "streams.csv",
            Csv(
                StreamsHeader,
                $"{CycleCodes.Collegial},*,*,true",
                $"{CycleCodes.Qualifiant},2BACSP,الثانية باكالوريا علوم فيزيائية,false"));
        sources = ReplaceFile(
            sources,
            "coefficients.csv",
            Csv(
                CoefficientsHeader,
                $"{CycleCodes.Qualifiant},TC,2BACSP,MATH,4,bulletin-2025-26:TCSF"));

        ReferenceDataException error = Assert.Throws<ReferenceDataException>(
            () => ReferenceDataLoader.Parse(sources));

        Assert.Equal("coefficients.csv", error.SourceName);
        Assert.Equal(2, error.LineNumber);
        Assert.Contains("2BACSP", error.Message);
        Assert.Contains("does not belong", error.Message);
    }

    [Fact]
    public void BadWeightSumIsRejectedWithFileAndLine()
    {
        List<(string Name, string Text)> sources = ReplaceFile(
            ValidSources(),
            "weights.csv",
            Csv(
                WeightsHeader,
                $"{CycleCodes.Collegial},*,MATH,8000,1000,electron:collegial-rules.js"));

        ReferenceDataException error = Assert.Throws<ReferenceDataException>(
            () => ReferenceDataLoader.Parse(sources));

        Assert.Equal("weights.csv", error.SourceName);
        Assert.Equal(2, error.LineNumber);
        Assert.Contains("weights.csv", error.Message);
        Assert.Contains("10000", error.Message);
        Assert.Contains("9000", error.Message);
    }

    [Fact]
    public void UnknownWeightLevelIsRejectedWithFileAndLine()
    {
        List<(string Name, string Text)> sources = ReplaceFile(
            ValidSources(),
            "weights.csv",
            Csv(
                WeightsHeader,
                $"{CycleCodes.Collegial},9XYZ,MATH,10000,0,electron:collegial-rules.js"));

        ReferenceDataException error = Assert.Throws<ReferenceDataException>(
            () => ReferenceDataLoader.Parse(sources));

        Assert.Equal("weights.csv", error.SourceName);
        Assert.Equal(2, error.LineNumber);
        Assert.Contains("9XYZ", error.Message);
    }

    [Fact]
    public void UnknownSubjectIsRejectedWithFileAndLine()
    {
        List<(string Name, string Text)> sources = ReplaceFile(
            ValidSources(),
            "coefficients.csv",
            Csv(
                CoefficientsHeader,
                $"{CycleCodes.Collegial},*,*,NOPE,5,bulletin-2025-26:1APIC"));

        ReferenceDataException error = Assert.Throws<ReferenceDataException>(
            () => ReferenceDataLoader.Parse(sources));

        Assert.Equal("coefficients.csv", error.SourceName);
        Assert.Equal(2, error.LineNumber);
        Assert.Contains("coefficients.csv", error.Message);
        Assert.Contains("NOPE", error.Message);
    }

    [Fact]
    public void DuplicateKeyIsRejectedWithFileAndLine()
    {
        string row = $"{CycleCodes.Collegial},*,*,MATH,5,bulletin-2025-26:1APIC";
        List<(string Name, string Text)> sources = ReplaceFile(
            ValidSources(),
            "coefficients.csv",
            Csv(CoefficientsHeader, row, row));

        ReferenceDataException error = Assert.Throws<ReferenceDataException>(
            () => ReferenceDataLoader.Parse(sources));

        Assert.Equal("coefficients.csv", error.SourceName);
        Assert.Equal(3, error.LineNumber);
        Assert.Contains("duplicate coefficient key", error.Message);
        Assert.Contains("MATH", error.Message);
    }

    [Fact]
    public void BadHeaderIsRejectedWithFileAndLine()
    {
        List<(string Name, string Text)> sources = ReplaceFile(
            ValidSources(),
            "levels.csv",
            Csv(
                "cycle,level_code,label_ar,sort_order,is_wildcard",
                $"{CycleCodes.Collegial},*,*,9999,true"));

        ReferenceDataException error = Assert.Throws<ReferenceDataException>(
            () => ReferenceDataLoader.Parse(sources));

        Assert.Equal("levels.csv", error.SourceName);
        Assert.Equal(1, error.LineNumber);
        Assert.Contains("levels.csv", error.Message);
        Assert.Contains("header", error.Message);
    }

    [Fact]
    public void WrongColumnCountIsRejectedWithFileAndLine()
    {
        List<(string Name, string Text)> sources = ReplaceFile(
            ValidSources(),
            "streams.csv",
            Csv(StreamsHeader, $"{CycleCodes.Collegial},*,*"));

        ReferenceDataException error = Assert.Throws<ReferenceDataException>(
            () => ReferenceDataLoader.Parse(sources));

        Assert.Equal("streams.csv", error.SourceName);
        Assert.Equal(2, error.LineNumber);
        Assert.Contains("columns", error.Message);
    }

    [Fact]
    public void UnknownCycleIsRejectedWithFileAndLine()
    {
        List<(string Name, string Text)> sources = ReplaceFile(
            ValidSources(),
            "levels.csv",
            Csv(LevelsHeader, "collegial,1APIC,الأولى إعدادي,1,false"));

        ReferenceDataException error = Assert.Throws<ReferenceDataException>(
            () => ReferenceDataLoader.Parse(sources));

        Assert.Equal("levels.csv", error.SourceName);
        Assert.Equal(2, error.LineNumber);
        Assert.Contains("unknown cycle_code", error.Message);
        Assert.Contains("collegial", error.Message);
    }

    [Fact]
    public void ArabicLabelsAndQuotedFieldsRoundTrip()
    {
        List<(string Name, string Text)> sources = ReplaceFile(
            ValidSources(),
            "levels.csv",
            Csv(LevelsHeader, "\"secondary_collegial\",\"*\",\"الأولى إعدادي\",\"1\",\"true\""));

        ReferenceDataSnapshot snapshot = ReferenceDataLoader.Parse(sources);

        LevelSeedRow row = Assert.Single(snapshot.Levels);
        Assert.Equal("الأولى إعدادي", row.LabelAr);
        Assert.True(row.IsWildcard);
        Assert.Equal(1, row.SortOrder);
    }

    /// <summary>
    /// A small but valid CSV set. Level and stream use the '*' sentinel rows, which
    /// exist in every lookup seed version, so these fixtures stay independent of
    /// the concrete seed catalog and isolate the parse/validation failure under test.
    /// </summary>
    private static List<(string Name, string Text)> ValidSources() =>
    [
        ("levels.csv", Csv(LevelsHeader, $"{CycleCodes.Collegial},*,*,9999,true")),
        ("streams.csv", Csv(StreamsHeader, $"{CycleCodes.Collegial},*,*,true")),
        ("coefficients.csv", Csv(
            CoefficientsHeader,
            $"{CycleCodes.Collegial},*,*,MATH,5,bulletin-2025-26:1APIC")),
        ("weights.csv", Csv(
            WeightsHeader,
            $"{CycleCodes.Collegial},*,MATH,10000,0,electron:collegial-rules.js")),
        ("exam-counts.csv", Csv(ExamCountsHeader)),
    ];

    private static string Csv(string header, params string[] rows) =>
        string.Join("\n", rows.Prepend(header)) + "\n";

    private static List<(string Name, string Text)> ReplaceFile(
        List<(string Name, string Text)> sources, string name, string text)
    {
        int index = sources.FindIndex(source => source.Name == name);
        sources[index] = (name, text);
        return sources;
    }
}
