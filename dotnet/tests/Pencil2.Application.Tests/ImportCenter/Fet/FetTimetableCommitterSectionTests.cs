using System.Globalization;
using System.Text.Json;
using Pencil2.Application.Data;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.ImportCenter.Fet;
using Pencil2.Application.Teachers;
using Pencil2.Application.Timetable;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Teachers;
using Xunit;

namespace Pencil2.Application.Tests.ImportCenter.Fet;

public sealed class FetTimetableCommitterSectionTests
{
    private const string Year = "2026/2027";
    private const string Cycle = CycleCodes.Qualifiant;
    private const string Institution = "10401E";

    private sealed class MemoryTeacherImportStore : ITeacherImportStore
    {
        public Task<IReadOnlyList<Teacher>> ListByYearAsync(
            string schoolYear, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Teacher>>([]);

        public Task<int> AddAsync(Teacher teacher, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task UpdateAsync(Teacher teacher, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task<IReadOnlyList<TeacherAlias>> ListAliasesAsync(
            string schoolYear, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<TeacherAlias>>([]);

        public Task UpsertAliasAsync(
            int teacherId, string schoolYear, string aliasName, string source, CancellationToken ct = default) =>
            throw new NotImplementedException();
    }

    private sealed class MemoryTimetableDataStore : ITimetableDataStore
    {
        public Dictionary<(string SchoolYear, string CycleCode), TimetableDataRow> Documents { get; } = new();

        public Task<TimetableDataRow?> GetAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(Documents.GetValueOrDefault((schoolYear, cycleCode)));

        public Task<IReadOnlyList<TimetableDataRow>> ListByYearAsync(
            string schoolYear, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<TimetableDataRow>>(
                Documents.Where(kvp => kvp.Key.SchoolYear == schoolYear).Select(kvp => kvp.Value).ToList());

        public Task UpsertAsync(
            string schoolYear, string cycleCode, string json,
            int? expectedRevision = null, string? expectedGenerationId = null, string? policyJson = null,
            CancellationToken ct = default)
        {
            int nextRev = Documents.TryGetValue((schoolYear, cycleCode), out TimetableDataRow? existing) ? existing.Revision + 1 : 1;
            string generationId = existing?.GenerationId ?? Guid.NewGuid().ToString();
            Documents[(schoolYear, cycleCode)] = new TimetableDataRow
            {
                SchoolYear = schoolYear,
                CycleCode = cycleCode,
                DataJson = json,
                Revision = nextRev,
                GenerationId = generationId,
                PolicyJson = policyJson ?? existing?.PolicyJson,
            };
            return Task.CompletedTask;
        }

        public Task UpsertAsync(
            string schoolYear, string cycleCode, string json, CancellationToken ct = default) =>
            UpsertAsync(schoolYear, cycleCode, json, null, null, null, ct);

        public Task DeleteAsync(string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            Documents.Remove((schoolYear, cycleCode));
            return Task.CompletedTask;
        }
    }

    private sealed class MemorySectionStore : ISectionStore
    {
        public IReadOnlyList<Section> Sections { get; set; } = [];
        public IReadOnlyList<SectionAlias> Aliases { get; set; } = [];

        public Task<IReadOnlyList<Section>> ListActiveByYearAndCycleAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Section>>(Sections
                .Where(s => s.SchoolYear == schoolYear
                    && s.CycleCode == cycleCode
                    && s.IsActive
                    && s.DeletedAt is null)
                .ToList());

        public Task<IReadOnlyList<SectionAlias>> ListAliasesByCycleAsync(
            string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<SectionAlias>>(Aliases
                .Where(a => a.CycleCode == cycleCode && a.DeletedAt is null)
                .ToList());
    }

    private sealed class MemorySectionMappingStore : IFetSectionMappingStore
    {
        public IReadOnlyList<FetSectionMapping> Rows { get; set; } = [];

        public Task<IReadOnlyList<FetSectionMapping>> ListByYearAndCycleAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<FetSectionMapping>>(Rows
                .Where(r => r.SchoolYear == schoolYear
                    && r.CycleCode == cycleCode
                    && r.DeletedAt is null)
                .ToList());

        public Task UpsertAsync(
            string schoolYear, string cycleCode, string sourceName, string sectionCode, CancellationToken ct = default) =>
            throw new NotImplementedException("Import must not create mappings; only the review save may persist them.");
    }

    private sealed class ImmediateUnitOfWork : IUnitOfWork
    {
        public Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default) =>
            work(ct);

        public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct = default) =>
            work(ct);
    }

    private sealed record FetRowSpec(int Number)
    {
        public string Teacher { get; init; } = "Z 012345";
        public string Day { get; init; } = "الاثنين";
        public string Period { get; init; } = "morning";
        public string Slot { get; init; } = "H1";
        public string Cycle { get; init; } = CycleCodes.Qualifiant;
        public string Subject { get; init; } = "الرياضيات";
        public string SubjectRaw { get; init; } = "0019";
        public string Students { get; init; } = "2/1";
        public string? StudentsAll { get; init; }
        public string Room { get; init; } = "";
        public string? Tag { get; init; }
        public string ActivityId { get; init; } = "201";
    }

    private static ImportRow Row(FetRowSpec spec)
    {
        var values = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["teacher_raw"] = spec.Teacher,
            ["day_ar"] = spec.Day,
            ["period"] = spec.Period,
            ["slot_key"] = spec.Slot,
            ["class_cycle"] = spec.Cycle,
            ["subject"] = spec.Subject,
            ["subject_raw"] = spec.SubjectRaw,
            ["students"] = spec.Students,
            ["class"] = spec.Students,
            ["room"] = spec.Room,
            ["activity_id"] = spec.ActivityId,
            ["tag"] = spec.Tag,
        };
        if (spec.StudentsAll is not null)
        {
            values["students_all"] = spec.StudentsAll;
        }

        return new ImportRow(spec.Number, values);
    }

    private static ImportContext Context(bool changesConfirmed = false) =>
        new(Year, Institution, Cycle, 7, ChangesConfirmed: changesConfirmed);

    private static ImportReviewReport Review(int rows) =>
        new(
            ImportKind.FetTimetable,
            "sample.fet",
            rows,
            rows,
            Array.Empty<RowReject>(),
            Array.Empty<string>(),
            CanCommit: rows > 0);

    private static Section SectionRow(string code, string rawName, bool isActive = true) =>
        new()
        {
            SectionCode = code,
            RawName = rawName,
            NormalizedName = rawName,
            CycleCode = Cycle,
            SchoolYear = Year,
            LevelCode = "L1",
            IsActive = isActive,
            NormalizerVersion = 1,
        };

    private static FetTimetableCommitter CreateCommitter(
        MemoryTimetableDataStore timetableStore,
        MemorySectionStore sectionStore,
        MemorySectionMappingStore mappingStore) =>
        new(
            timetableStore,
            new MemoryTeacherImportStore(),
            new ImmediateUnitOfWork(),
            subjectAliasStore: null,
            workspaceSession: null,
            clock: TimeProvider.System,
            sectionStore: sectionStore,
            sectionMappingStore: mappingStore);

    private static TimetableDocument Decode(MemoryTimetableDataStore store) =>
        TimetableDocumentCodec.Decode(store.Documents[(Year, Cycle)].DataJson);

    [Fact]
    public async Task ImportAppliesConfirmedMappingAndPreservesSourceIdentity()
    {
        var timetableStore = new MemoryTimetableDataStore();
        var sectionStore = new MemorySectionStore
        {
            Sections = [SectionRow("TCSF-1", "TCSF-1")],
        };
        var mappingStore = new MemorySectionMappingStore
        {
            Rows =
            [
                new FetSectionMapping
                {
                    SchoolYear = Year,
                    CycleCode = Cycle,
                    SourceName = "2/1",
                    SectionCode = "TCSF-1",
                },
            ],
        };
        FetTimetableCommitter committer = CreateCommitter(timetableStore, sectionStore, mappingStore);
        ImportRow[] rows =
        [
            Row(new FetRowSpec(1) { StudentsAll = "2/1:G1", Slot = "H1" }),
            Row(new FetRowSpec(2) { StudentsAll = "2/1:G2", Slot = "H2" }),
        ];

        await committer.CommitAsync(rows, Review(rows.Length), Context());

        TimetableDocument document = Decode(timetableStore);
        Assert.Equal("TCSF-1", document.SectionMetaBySource["2/1"].SectionCode);
        Assert.Equal("confirmed", document.SectionMetaBySource["2/1"].MatchStatus);
        Assert.Empty(document.UnresolvedSectionSources);
        Assert.All(document.Activities, activity =>
        {
            StudentGroupReference group = Assert.Single(activity.StudentGroups);
            Assert.Equal("TCSF-1", group.ClassName);
            Assert.Equal("2/1:G" + group.Subgroup![^1], group.OriginalLabel);
        });
        Assert.Contains(document.Activities, a => a.StudentGroups[0].Subgroup == "G1");
        Assert.Contains(document.Activities, a => a.StudentGroups[0].Subgroup == "G2");
        Assert.Equal("2/1:G1", document.Activities.Single(a => a.StudentGroups[0].Subgroup == "G1").StudentsLabel);
    }

    [Fact]
    public async Task ImportPreservesJointActivityGroupsAndOriginalLabels()
    {
        var timetableStore = new MemoryTimetableDataStore();
        var sectionStore = new MemorySectionStore
        {
            Sections = [SectionRow("TCSF-1", "TCSF-1")],
        };
        var mappingStore = new MemorySectionMappingStore
        {
            Rows =
            [
                new FetSectionMapping
                {
                    SchoolYear = Year,
                    CycleCode = Cycle,
                    SourceName = "2/1",
                    SectionCode = "TCSF-1",
                },
            ],
        };
        FetTimetableCommitter committer = CreateCommitter(timetableStore, sectionStore, mappingStore);
        ImportRow[] rows =
        [
            Row(new FetRowSpec(1) { StudentsAll = "2/1:G1 + 2/1:G2", Slot = "H1", ActivityId = "joint-9" }),
        ];

        await committer.CommitAsync(rows, Review(rows.Length), Context());

        TimetableDocument document = Decode(timetableStore);
        TimetableActivity activity = Assert.Single(document.Activities);
        Assert.Equal("joint-9", activity.SourceMetadata.SourceActivityId);
        Assert.Equal(2, activity.StudentGroups.Count);
        Assert.Equal(["TCSF-1", "TCSF-1"], activity.StudentGroups.Select(g => g.ClassName).ToArray());
        Assert.Equal("G1", activity.StudentGroups[0].Subgroup);
        Assert.Equal("G2", activity.StudentGroups[1].Subgroup);
        Assert.Equal(["2/1:G1", "2/1:G2"], activity.StudentGroups.Select(g => g.OriginalLabel).ToArray());
    }

    [Fact]
    public async Task ImportIgnoresYearLessAliasAsConfirmationAndKeepsSourceName()
    {
        var timetableStore = new MemoryTimetableDataStore();
        var sectionStore = new MemorySectionStore
        {
            Sections = [SectionRow("TCSF-1", "TCSF-1")],
            Aliases =
            [
                new SectionAlias
                {
                    CycleCode = Cycle,
                    RawAlias = "2/1",
                    NormalizedAlias = "21",
                    SectionCode = "TCSF-1",
                },
            ],
        };
        var mappingStore = new MemorySectionMappingStore();
        FetTimetableCommitter committer = CreateCommitter(timetableStore, sectionStore, mappingStore);
        ImportRow[] rows = [Row(new FetRowSpec(1) { StudentsAll = "2/1:G1" })];

        await committer.CommitAsync(rows, Review(rows.Length), Context());

        TimetableDocument document = Decode(timetableStore);
        Assert.Equal("alias-suggested", document.SectionMetaBySource["2/1"].MatchStatus);
        Assert.Null(document.SectionMetaBySource["2/1"].SectionCode);
        Assert.Equal("2/1", document.Activities[0].StudentGroups[0].ClassName);
        Assert.Equal("2/1:G1", document.Activities[0].StudentGroups[0].OriginalLabel);
        Assert.Contains("2/1", document.UnresolvedSectionSources);
    }

    [Fact]
    public async Task ImportDoesNotHonourConfirmedMappingWhoseTargetWasDeleted()
    {
        var timetableStore = new MemoryTimetableDataStore();
        var sectionStore = new MemorySectionStore
        {
            Sections = [SectionRow("TCSF-1", "TCSF-1")], // active; the confirmed target is not here anymore
        };
        var mappingStore = new MemorySectionMappingStore
        {
            Rows =
            [
                new FetSectionMapping
                {
                    SchoolYear = Year,
                    CycleCode = Cycle,
                    SourceName = "2/1",
                    SectionCode = "DELETED-9",
                },
            ],
        };
        FetTimetableCommitter committer = CreateCommitter(timetableStore, sectionStore, mappingStore);
        ImportRow[] rows = [Row(new FetRowSpec(1) { StudentsAll = "2/1:G1" })];

        await committer.CommitAsync(rows, Review(rows.Length), Context());

        TimetableDocument document = Decode(timetableStore);
        Assert.NotEqual("confirmed", document.SectionMetaBySource["2/1"].MatchStatus);
        Assert.Null(document.SectionMetaBySource["2/1"].SectionCode);
        Assert.Equal("2/1", document.Activities[0].StudentGroups[0].ClassName);
        Assert.Contains("2/1", document.UnresolvedSectionSources);
    }

    [Fact]
    public async Task ImportDoesNotReuseStaleManualMetadataFromExistingDocument()
    {
        var existing = new TimetableDataRow
        {
            SchoolYear = Year,
            CycleCode = Cycle,
            DataJson = TimetableDocumentCodec.Encode(new TimetableDocument
            {
                Version = TimetableDocument.CurrentVersion,
                SectionMetaBySource = new Dictionary<string, TimetableSectionMeta>(StringComparer.Ordinal)
                {
                    ["2/1"] = new()
                    {
                        SourceName = "2/1",
                        SectionCode = "OLD-1",
                        MatchStatus = "manual",
                        CandidateSectionCodes = ["OLD-1"],
                    },
                },
                UnresolvedSectionSources = [],
            }),
            Revision = 4,
            GenerationId = Guid.NewGuid().ToString(),
        };
        var timetableStore = new MemoryTimetableDataStore();
        timetableStore.Documents[(Year, Cycle)] = existing;
        var sectionStore = new MemorySectionStore
        {
            Sections = [SectionRow("TCSF-1", "TCSF-1")], // OLD-1 is gone from the captured year/cycle
        };
        var mappingStore = new MemorySectionMappingStore();
        FetTimetableCommitter committer = CreateCommitter(timetableStore, sectionStore, mappingStore);
        ImportRow[] rows = [Row(new FetRowSpec(1) { StudentsAll = "2/1:G1" })];

        await committer.CommitAsync(rows, Review(rows.Length), Context(changesConfirmed: true));

        TimetableDocument document = Decode(timetableStore);
        Assert.Equal("unmatched", document.SectionMetaBySource["2/1"].MatchStatus);
        Assert.Null(document.SectionMetaBySource["2/1"].SectionCode);
        Assert.Contains("2/1", document.UnresolvedSectionSources);
    }

    [Fact]
    public async Task ImportLeavesAmbiguousSourceUnresolvedForExplicitReview()
    {
        var timetableStore = new MemoryTimetableDataStore();
        var sectionStore = new MemorySectionStore
        {
            // Two sections normalise to the same key ("tcsf") — neither may win silently.
            Sections = [SectionRow("TCSF-1", "قسم 1"), SectionRow("TCSF-2", "قسم 2")],
        };
        var mappingStore = new MemorySectionMappingStore();
        FetTimetableCommitter committer = CreateCommitter(timetableStore, sectionStore, mappingStore);
        ImportRow[] rows = [Row(new FetRowSpec(1) { StudentsAll = "TCSF-9:G1" })];

        await committer.CommitAsync(rows, Review(rows.Length), Context());

        TimetableDocument document = Decode(timetableStore);
        Assert.Equal("ambiguous", document.SectionMetaBySource["TCSF-9"].MatchStatus);
        Assert.Null(document.SectionMetaBySource["TCSF-9"].SectionCode);
        Assert.Equal("TCSF-9", document.Activities[0].StudentGroups[0].ClassName);
        Assert.Contains("TCSF-9", document.UnresolvedSectionSources);
    }
}
