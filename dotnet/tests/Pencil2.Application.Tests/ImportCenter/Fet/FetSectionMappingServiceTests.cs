using System.Text.Json;
using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.ImportCenter.Fet;
using Pencil2.Application.Staff;
using Pencil2.Application.Timetable;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Teachers;
using Xunit;

namespace Pencil2.Application.Tests.ImportCenter.Fet;

public sealed class FetSectionMappingServiceTests
{
    private const string Year = "2026/2027";
    private const string Cycle = CycleCodes.Collegial;

    [Fact]
    public async Task GetAllAsyncReportsUnmatchedWithLessonsTeachersAndSubgroups()
    {
        FakeSectionStore sections = ActiveSections(Active("TCSF-1", "TCSF-1"));
        FakeTimetableStore timetable = TimetableWithUnmatchedSection();
        FetSectionMappingService service = CreateService(sections, timetable, new FakeSectionMappingStore(), new FakeAuditSink());

        FetSectionMappingReport report = await service.GetAllAsync();

        FetSectionItem item = Assert.Single(report.Items);
        Assert.Equal("2/1", item.SourceName);
        Assert.Equal("unmatched", item.MatchStatus);
        Assert.Null(item.SectionCode);
        Assert.Equal(2, item.LessonCount);
        Assert.Equal(["G1", "G2"], item.Subgroups);
        Assert.Equal(["TCSF-1"], report.CanonicalSections.Select(option => option.SectionCode));
    }

    [Fact]
    public async Task GetAllAsyncOnlyOffersActiveSectionsOfTheCapturedYearAndCycle()
    {
        FakeSectionStore sections = ActiveSections(
            Active("TCSF-1", "TCSF-1"),
            Active("OLD-1", "OLD-1", isActive: false),
            Active("PREV-1", "PREV-1", year: "2025/2026"),
            Active("QUAL-1", "QUAL-1", cycle: CycleCodes.Qualifiant));
        FakeTimetableStore timetable = TimetableWithUnmatchedSection();
        FetSectionMappingService service = CreateService(sections, timetable, new FakeSectionMappingStore(), new FakeAuditSink());

        FetSectionMappingReport report = await service.GetAllAsync();

        Assert.Equal(["TCSF-1"], report.CanonicalSections.Select(option => option.SectionCode));
    }

    [Fact]
    public async Task GetAllAsyncIsReadOnlyAndNeverWrites()
    {
        FakeSectionStore sections = ActiveSections(Active("TCSF-1", "TCSF-1"));
        FakeTimetableStore timetable = TimetableWithUnmatchedSection();
        FakeSectionMappingStore mappingStore = new();
        FakeAuditSink audit = new();
        FetSectionMappingService service = CreateService(sections, timetable, mappingStore, audit);

        string before = timetable.Json;
        await service.GetAllAsync();

        Assert.Equal(before, timetable.Json);
        Assert.Empty(mappingStore.Upserted);
        Assert.Equal(0, timetable.UpsertCalls);
        Assert.Equal(0, audit.SectionMappingEvents);
    }

    [Fact]
    public async Task GetAllAsyncHonoursValidConfirmedMapping()
    {
        FakeSectionStore sections = ActiveSections(Active("TCSF-1", "TCSF-1"));
        FakeTimetableStore timetable = TimetableWithUnmatchedSection();
        FakeSectionMappingStore mappingStore = new()
        {
            Rows = [MappingRow("2/1", "TCSF-1")],
        };
        FetSectionMappingService service = CreateService(sections, timetable, mappingStore, new FakeAuditSink());

        FetSectionMappingReport report = await service.GetAllAsync();

        FetSectionItem item = Assert.Single(report.Items);
        Assert.Equal("confirmed", item.MatchStatus);
        Assert.Equal("TCSF-1", item.SectionCode);
    }

    [Fact]
    public async Task GetAllAsyncReportsConfirmedMappingWithStaleTargetAsStale()
    {
        // Target section no longer exists/active for the captured year and cycle;
        // the review must surface it as needing a fresh decision, never as resolved.
        FakeSectionStore sections = ActiveSections(Active("OTHER-1", "OTHER-1"));
        FakeTimetableStore timetable = TimetableWithUnmatchedSection();
        FakeSectionMappingStore mappingStore = new()
        {
            Rows = [MappingRow("2/1", "DELETED-9")],
        };
        FetSectionMappingService service = CreateService(sections, timetable, mappingStore, new FakeAuditSink());

        FetSectionMappingReport report = await service.GetAllAsync();

        FetSectionItem item = Assert.Single(report.Items);
        Assert.Equal("stale", item.MatchStatus);
        Assert.Null(item.SectionCode);
        Assert.Equal("DELETED-9", item.StaleSectionCode);
    }

    [Fact]
    public async Task GetAllAsyncReportsStaleManualMetadataAsStale()
    {
        FakeSectionStore sections = ActiveSections(Active("TCSF-1", "TCSF-1"));
        FakeTimetableStore timetable = TimetableWithStaleManualMetadata();
        FetSectionMappingService service = CreateService(sections, timetable, new FakeSectionMappingStore(), new FakeAuditSink());

        FetSectionMappingReport report = await service.GetAllAsync();

        FetSectionItem item = Assert.Single(report.Items);
        Assert.Equal("stale", item.MatchStatus);
        Assert.Null(item.SectionCode);
        Assert.Equal("OLD-1", item.StaleSectionCode);
    }

    [Fact]
    public async Task SaveAsyncPersistsMappingAndRewritesDocumentPreservingSourceEvidence()
    {
        FakeSectionStore sections = ActiveSections(Active("TCSF-1", "TCSF-1"));
        FakeTimetableStore timetable = TimetableWithUnmatchedSection();
        FakeSectionMappingStore mappingStore = new();
        FakeAuditSink audit = new();
        FetSectionMappingService service = CreateService(sections, timetable, mappingStore, audit);

        await service.SaveAsync([("2/1", "TCSF-1")], Review(timetable));

        Assert.Equal([("2026/2027", Cycle, "2/1", "TCSF-1")], mappingStore.Upserted);
        Assert.Equal(1, audit.SectionMappingEvents);
        Assert.Equal(3, timetable.ExpectedRevisionSeen);

        Assert.True(TimetableDocumentCodec.TryDecode(timetable.Json, out TimetableDocument? document, out _));
        Assert.NotNull(document);
        Assert.Equal(["TCSF-1"], document!.Classes);
        Assert.Equal("manual", document.SectionMetaBySource["2/1"].MatchStatus);
        Assert.Equal("TCSF-1", document.SectionMetaBySource["2/1"].SectionCode);
        Assert.Empty(document.UnresolvedSectionSources);

        StudentGroupReference g1 = document.Activities.Single(a => a.SourceMetadata.SourceActivityId == "joint-1" && a.Span.StartSlot == "H1").StudentGroups.Single();
        Assert.Equal("TCSF-1", g1.ClassName);
        Assert.Equal("G1", g1.Subgroup);
        Assert.Equal("2/1:G1", g1.OriginalLabel);
        StudentGroupReference g2 = document.Activities.Single(a => a.SourceMetadata.SourceActivityId == "joint-1" && a.Span.StartSlot == "H2").StudentGroups.Single();
        Assert.Equal("TCSF-1", g2.ClassName);
        Assert.Equal("G2", g2.Subgroup);
        Assert.Equal("2/1:G2", g2.OriginalLabel);
        // Raw students labels are untouched: they remain the source evidence.
        Assert.Equal("2/1:G1", document.Activities.Single(a => a.Span.StartSlot == "H1").StudentsLabel);
        Assert.All(document.Activities, activity =>
            Assert.Equal("joint-1", activity.SourceMetadata.SourceActivityId));
    }

    [Fact]
    public async Task SaveAsyncPreservesJointActivitiesMultiplicityAndGroupOverlapSemantics()
    {
        FakeSectionStore sections = ActiveSections(Active("TCSF-1", "TCSF-1"));
        FakeTimetableStore timetable = TimetableWithMultipleGroups();
        FetSectionMappingService service = CreateService(sections, timetable, new FakeSectionMappingStore(), new FakeAuditSink());

        TimetableDocument before = TimetableDocumentCodec.Decode(timetable.Json);
        bool subgroupOverlapBefore = before.Activities[0].OverlapsStudentGroups(before.Activities[1]);
        bool wholeClassOverlapBefore = before.Activities[0].OverlapsStudentGroups(before.Activities[2]);
        int activityCountBefore = before.Activities.Count;

        await service.SaveAsync([("2/1", "TCSF-1")], Review(timetable));

        TimetableDocument after = TimetableDocumentCodec.Decode(timetable.Json);
        Assert.Equal(activityCountBefore, after.Activities.Count);
        Assert.False(subgroupOverlapBefore);
        Assert.True(wholeClassOverlapBefore);
        Assert.False(after.Activities[0].OverlapsStudentGroups(after.Activities[1]));
        Assert.True(after.Activities[0].OverlapsStudentGroups(after.Activities[2]));
        Assert.Equal(
            before.Activities.Select(a => (a.Span.Day, a.Span.Period, a.Span.StartSlot,
                a.Span.Duration, Slots: string.Join(",", a.Span.SlotKeys))).ToArray(),
            after.Activities.Select(a => (a.Span.Day, a.Span.Period, a.Span.StartSlot,
                a.Span.Duration, Slots: string.Join(",", a.Span.SlotKeys))).ToArray());
    }

    [Fact]
    public async Task SaveAsyncRefusesTargetThatIsNotAnActiveSectionOfCapturedYearAndCycle()
    {
        FakeSectionStore sections = ActiveSections(
            Active("TCSF-1", "TCSF-1", isActive: false),
            Active("THIS-YEAR", "THIS-YEAR"));
        FakeTimetableStore timetable = TimetableWithUnmatchedSection();
        FakeSectionMappingStore mappingStore = new();
        FakeAuditSink audit = new();
        FetSectionMappingService service = CreateService(sections, timetable, mappingStore, audit);
        string before = timetable.Json;

        await Assert.ThrowsAsync<ArgumentException>(
            () => service.SaveAsync([("2/1", "TCSF-1")], Review(timetable)));

        Assert.Equal(before, timetable.Json);
        Assert.Empty(mappingStore.Upserted);
        Assert.Equal(0, audit.SectionMappingEvents);
        Assert.Equal(0, timetable.UpsertCalls);
    }

    [Fact]
    public async Task SaveAsyncRefusesTargetThatOnlyExistsInAnotherYear()
    {
        FakeSectionStore sections = ActiveSections(Active("2025-SEC", "2025-SEC", year: "2025/2026"));
        FakeTimetableStore timetable = TimetableWithUnmatchedSection();
        FakeSectionMappingStore mappingStore = new();
        FakeAuditSink audit = new();
        FetSectionMappingService service = CreateService(sections, timetable, mappingStore, audit);
        string before = timetable.Json;

        await Assert.ThrowsAsync<ArgumentException>(
            () => service.SaveAsync([("2/1", "2025-SEC")], Review(timetable)));

        Assert.Equal(before, timetable.Json);
        Assert.Empty(mappingStore.Upserted);
        Assert.Equal(0, audit.SectionMappingEvents);
    }

    [Fact]
    public async Task SaveAsyncRefusesUnknownTargetCode()
    {
        FakeSectionStore sections = ActiveSections(Active("TCSF-1", "TCSF-1"));
        FakeTimetableStore timetable = TimetableWithUnmatchedSection();
        FakeSectionMappingStore mappingStore = new();
        FetSectionMappingService service = CreateService(sections, timetable, mappingStore, new FakeAuditSink());

        await Assert.ThrowsAsync<ArgumentException>(
            () => service.SaveAsync([("2/1", "NOPE-9")], Review(timetable)));

        Assert.Empty(mappingStore.Upserted);
        Assert.Equal(0, timetable.UpsertCalls);
    }

    [Fact]
    public async Task SaveAsyncRejectsEmptyAndDuplicateMappingsBeforeWriting()
    {
        FakeSectionStore sections = ActiveSections(Active("TCSF-1", "TCSF-1"));
        FakeTimetableStore timetable = TimetableWithUnmatchedSection();
        FakeSectionMappingStore mappingStore = new();
        FetSectionMappingService service = CreateService(sections, timetable, mappingStore, new FakeAuditSink());

        await Assert.ThrowsAsync<ArgumentException>(() => service.SaveAsync([], Review(timetable)));
        await Assert.ThrowsAsync<ArgumentException>(
            () => service.SaveAsync([("2/1", "TCSF-1"), ("2/1", "TCSF-1")], Review(timetable)));

        Assert.Empty(mappingStore.Upserted);
        Assert.Equal(0, timetable.UpsertCalls);
    }

    [Fact]
    public async Task SaveAsyncRefusesWhenDestinationChangedBetweenValidationAndCommit()
    {
        FakeSectionStore sections = ActiveSections(Active("TCSF-1", "TCSF-1"));
        FakeTimetableStore timetable = TimetableWithUnmatchedSection();
        FakeSectionMappingStore mappingStore = new();
        FakeAuditSink audit = new();
        FlippingSchoolYearProvider years = new();
        FetSectionMappingService service = CreateService(
            sections, timetable, mappingStore, audit, years: years);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.SaveAsync([("2/1", "TCSF-1")], Review(timetable)));

        Assert.Empty(mappingStore.Upserted);
        Assert.Equal(0, audit.SectionMappingEvents);
    }

    [Fact]
    public async Task SaveAsyncRefusesWhenGuardRefusesTheWrite()
    {
        FakeSectionStore sections = ActiveSections(Active("TCSF-1", "TCSF-1"));
        FakeTimetableStore timetable = TimetableWithUnmatchedSection();
        FakeSectionMappingStore mappingStore = new();
        FakeAuditSink audit = new();
        FetSectionMappingService service = CreateService(
            sections, timetable, mappingStore, audit, guard: new RefusingGuard());
        string before = timetable.Json;

        await Assert.ThrowsAsync<BusinessRuleException>(
            () => service.SaveAsync([("2/1", "TCSF-1")], Review(timetable)));

        Assert.Equal(before, timetable.Json);
        Assert.Empty(mappingStore.Upserted);
        Assert.Equal(0, audit.SectionMappingEvents);
    }

    [Fact]
    public async Task ChangedTimetableAfterReviewIsRejectedBeforeMappingWrites()
    {
        FakeSectionStore sections = ActiveSections(Active("TCSF-1", "TCSF-1"));
        FakeTimetableStore timetable = TimetableWithUnmatchedSection();
        FakeSectionMappingStore mappings = new();
        FakeAuditSink audit = new();
        FetSectionMappingService service = CreateService(sections, timetable, mappings, audit);
        FetSectionReview review = Assert.IsType<FetSectionReview>((await service.GetAllAsync()).Review);
        timetable.Revision++;

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.SaveAsync([("2/1", "TCSF-1")], review));

        Assert.Empty(mappings.Upserted);
        Assert.Equal(0, timetable.UpsertCalls);
        Assert.Equal(0, audit.SectionMappingEvents);
    }

    [Fact]
    public async Task SourceNotPresentInReviewedTimetableCannotBePersisted()
    {
        FakeSectionStore sections = ActiveSections(Active("TCSF-1", "TCSF-1"));
        FakeTimetableStore timetable = TimetableWithUnmatchedSection();
        FakeSectionMappingStore mappings = new();
        FetSectionMappingService service = CreateService(sections, timetable, mappings, new FakeAuditSink());

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.SaveAsync([("other", "TCSF-1")], Review(timetable)));

        Assert.Empty(mappings.Upserted);
        Assert.Equal(0, timetable.UpsertCalls);
    }

    [Fact]
    public async Task GetAllAsyncCollapsesSubgroupsIntoSingleExactMatchSectionItem()
    {
        FakeSectionStore sections = ActiveSections(Active("1APIC-1", "1APIC-1"));
        TimetableDocument document = new()
        {
            Version = TimetableDocument.CurrentVersion,
            SectionMetaBySource = new Dictionary<string, TimetableSectionMeta>(StringComparer.Ordinal)
            {
                ["1APIC-1"] = new() { SourceName = "1APIC-1", SectionCode = null, MatchStatus = "unmatched" },
            },
            Activities =
            [
                BuildActivity("a1", "H1", "1APIC-1", null, "1APIC-1", "act-1"),
                BuildActivity("a2", "H2", "1APIC-1 G1", null, "1APIC-1 G1", "act-2"),
                BuildActivity("a3", "H3", "1APIC-1", "G2", "1APIC-1:G2", "act-3"),
            ],
            UnresolvedSectionSources = ["1APIC-1"],
        };
        FakeTimetableStore timetable = new() { Json = TimetableDocumentCodec.Encode(document) };
        FetSectionMappingService service = CreateService(sections, timetable, new FakeSectionMappingStore(), new FakeAuditSink());

        FetSectionMappingReport report = await service.GetAllAsync();

        FetSectionItem item = Assert.Single(report.Items);
        Assert.Equal("1APIC-1", item.SourceName);
        Assert.Equal("1APIC-1", item.SectionCode);
        Assert.Equal("exact", item.MatchStatus);
        Assert.Equal(3, item.LessonCount);
        Assert.Equal(["G1", "G2"], item.Subgroups);
    }

    [Fact]
    public async Task SaveAsyncCleansUpStaleSubgroupEntriesFromSectionMetaBySource()
    {
        FakeSectionStore sections = ActiveSections(Active("1APIC-1", "1APIC-1"));
        TimetableDocument document = new()
        {
            Version = TimetableDocument.CurrentVersion,
            SectionMetaBySource = new Dictionary<string, TimetableSectionMeta>(StringComparer.Ordinal)
            {
                ["1APIC-1 G1"] = new() { SourceName = "1APIC-1 G1", SectionCode = null, MatchStatus = "unmatched" },
            },
            Activities =
            [
                BuildActivity("a1", "H1", "1APIC-1 G1", null, "1APIC-1 G1", "act-1"),
            ],
            UnresolvedSectionSources = ["1APIC-1 G1"],
        };
        FakeTimetableStore timetable = new() { Json = TimetableDocumentCodec.Encode(document) };
        FetSectionMappingService service = CreateService(sections, timetable, new FakeSectionMappingStore(), new FakeAuditSink());

        await service.SaveAsync([("1APIC-1", "1APIC-1")], Review(timetable));

        TimetableDocument after = TimetableDocumentCodec.Decode(timetable.Json);
        Assert.True(after.SectionMetaBySource.ContainsKey("1APIC-1"));
        Assert.False(after.SectionMetaBySource.ContainsKey("1APIC-1 G1"));
        StudentGroupReference group = Assert.Single(after.Activities[0].StudentGroups);
        Assert.Equal("1APIC-1", group.ClassName);
        Assert.Equal("G1", group.Subgroup);
    }

    private static FetSectionReview Review(FakeTimetableStore timetable) =>
        new(Year, Cycle, 7, timetable.Revision, timetable.GenerationId, null);

    private static FetSectionMappingService CreateService(
        FakeSectionStore sections,
        FakeTimetableStore timetable,
        FakeSectionMappingStore mappingStore,
        FakeAuditSink audit,
        ISchoolYearProvider? years = null,
        IAcademicWriteGuard? guard = null,
        FakeActorProvider? actor = null) =>
        new(
            sections,
            timetable,
            years ?? new FakeSchoolYearProvider(),
            actor ?? new FakeActorProvider(),
            new PassThroughUnitOfWork(),
            audit,
            mappingStore,
            guard ?? new AllowingGuard());

    private static FakeSectionStore ActiveSections(params Section[] sections) =>
        new() { Sections = sections };

    private static Section Active(
        string code,
        string rawName,
        bool isActive = true,
        string? year = null,
        string? cycle = null) =>
        new()
        {
            SectionCode = code,
            RawName = rawName,
            NormalizedName = rawName,
            CycleCode = cycle ?? Cycle,
            SchoolYear = year ?? Year,
            LevelCode = "L1",
            IsActive = isActive,
            NormalizerVersion = 1,
        };

    private static FetSectionMapping MappingRow(string source, string code) =>
        new() { SchoolYear = Year, CycleCode = Cycle, SourceName = source, SectionCode = code };

    private static FakeTimetableStore TimetableWithUnmatchedSection()
    {
        TimetableDocument document = new()
        {
            Version = TimetableDocument.CurrentVersion,
            SectionMetaBySource = new Dictionary<string, TimetableSectionMeta>(StringComparer.Ordinal)
            {
                ["2/1"] = new() { SourceName = "2/1", SectionCode = null, MatchStatus = "unmatched" },
            },
            Activities =
            [
                BuildActivity("a1", "H1", "2/1", "G1", "2/1:G1", "joint-1"),
                BuildActivity("a2", "H2", "2/1", "G2", "2/1:G2", "joint-1"),
            ],
            UnresolvedSectionSources = ["2/1"],
        };
        return new FakeTimetableStore { Json = TimetableDocumentCodec.Encode(document) };
    }

    private static FakeTimetableStore TimetableWithStaleManualMetadata()
    {
        TimetableDocument document = new()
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
            Activities =
            [
                BuildActivity("a1", "H1", "2/1", "G1", "2/1:G1", "joint-1"),
                BuildActivity("a2", "H2", "2/1", "G2", "2/1:G2", "joint-1"),
            ],
        };
        return new FakeTimetableStore { Json = TimetableDocumentCodec.Encode(document) };
    }

    private static FakeTimetableStore TimetableWithMultipleGroups()
    {
        TimetableDocument document = new()
        {
            Version = TimetableDocument.CurrentVersion,
            SectionMetaBySource = new Dictionary<string, TimetableSectionMeta>(StringComparer.Ordinal)
            {
                ["2/1"] = new() { SourceName = "2/1", SectionCode = null, MatchStatus = "unmatched" },
            },
            Activities =
            [
                BuildActivity("a1", "H1", "2/1", "G1", "2/1:G1", "joint-1"),
                BuildActivity("a2", "H1", "2/1", "G2", "2/1:G2", "joint-1"),
                BuildActivity("a3", "H1", "2/1", null, "2/1", "joint-1"),
            ],
            UnresolvedSectionSources = ["2/1"],
        };
        return new FakeTimetableStore { Json = TimetableDocumentCodec.Encode(document) };
    }

    private static TimetableActivity BuildActivity(
        string id,
        string slot,
        string cls,
        string? subgroup,
        string label,
        string sourceId) =>
        new(
            id,
            "tafwij:FET-A",
            new SubjectIdentity(null, "الرياضيات", "الرياضيات", "unmatched"),
            label,
            RoomIdentity.Unassigned,
            TimetableSpan.Create(TimetableDays.Monday, DayPeriod.Morning, slot, 1),
            teacher: null,
            studentGroups: [new StudentGroupReference(cls, subgroup, label)],
            sourceMetadata: new ActivitySourceMetadata(sourceId, null, "fet"));

    private sealed class FakeSectionStore : ISectionStore
    {
        public IReadOnlyList<Section> Sections { get; init; } = [];
        public IReadOnlyList<SectionAlias> Aliases { get; init; } = [];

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

    private sealed class FakeSectionMappingStore : IFetSectionMappingStore
    {
        public IReadOnlyList<FetSectionMapping> Rows { get; set; } = [];
        public List<(string Year, string Cycle, string Source, string Code)> Upserted { get; } = [];

        public Task<IReadOnlyList<FetSectionMapping>> ListByYearAndCycleAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<FetSectionMapping>>(Rows
                .Where(r => r.SchoolYear == schoolYear && r.CycleCode == cycleCode && r.DeletedAt is null)
                .ToList());

        public Task UpsertAsync(
            string schoolYear, string cycleCode, string sourceName, string sectionCode, CancellationToken ct = default)
        {
            Upserted.Add((schoolYear, cycleCode, sourceName, sectionCode));
            Rows = Rows.Where(r => !(r.SchoolYear == schoolYear && r.CycleCode == cycleCode && r.SourceName == sourceName))
                .Append(new FetSectionMapping
                {
                    SchoolYear = schoolYear,
                    CycleCode = cycleCode,
                    SourceName = sourceName,
                    SectionCode = sectionCode,
                })
                .ToList();
            return Task.CompletedTask;
        }
    }

    private sealed class FakeTimetableStore : ITimetableDataStore
    {
        public string Json { get; set; } = string.Empty;
        public int Revision { get; set; } = 3;
        public string GenerationId { get; } = Guid.NewGuid().ToString();
        public int UpsertCalls { get; private set; }
        public int ExpectedRevisionSeen { get; private set; }

        public Task<TimetableDataRow?> GetAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<TimetableDataRow?>(new TimetableDataRow
            {
                SchoolYear = schoolYear,
                CycleCode = cycleCode,
                DataJson = Json,
                Revision = Revision,
                GenerationId = GenerationId,
            });

        public Task<IReadOnlyList<TimetableDataRow>> ListByYearAsync(
            string schoolYear, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<TimetableDataRow>>(
                [new TimetableDataRow { SchoolYear = schoolYear, CycleCode = Cycle, DataJson = Json, Revision = Revision, GenerationId = GenerationId }]);

        public Task UpsertAsync(
            string schoolYear, string cycleCode, string json,
            int? expectedRevision = null, string? expectedGenerationId = null, string? policyJson = null,
            string? newGenerationId = null,
            CancellationToken ct = default)
        {
            UpsertCalls++;
            ExpectedRevisionSeen = expectedRevision ?? -1;
            Json = json;
            Revision++;
            return Task.CompletedTask;
        }

        public Task UpsertAsync(
            string schoolYear, string cycleCode, string json, CancellationToken ct = default) =>
            UpsertAsync(schoolYear, cycleCode, json, null, null, null, ct: ct);

        public Task DeleteAsync(string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            Json = string.Empty;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeSchoolYearProvider : ISchoolYearProvider
    {
        public Task<string?> GetActiveAsync(CancellationToken ct = default) =>
            Task.FromResult<string?>(Year);
    }

    private sealed class FlippingSchoolYearProvider : ISchoolYearProvider
    {
        private int _calls;

        public Task<string?> GetActiveAsync(CancellationToken ct = default)
        {
            _calls++;
            return Task.FromResult<string?>(_calls <= 1 ? Year : "2025/2026");
        }
    }

    private sealed class FakeActorProvider : IActorProvider
    {
        public ActorContext Current => new(
            7,
            Cycle,
            new HashSet<string>(StringComparer.Ordinal) { Roles.Directeur });
    }

    private sealed class AllowingGuard : IAcademicWriteGuard
    {
        public AcademicWriteDecision Evaluate(AcademicWriteIntent intent) => AcademicWriteDecision.Allowed;

        public string Require(AcademicWriteIntent intent) => Cycle;

        public Task EnsureWritableAsync(string schoolYear, Capability? capability = null, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed class RefusingGuard : IAcademicWriteGuard
    {
        public AcademicWriteDecision Evaluate(AcademicWriteIntent intent) =>
            AcademicWriteDecision.Refused(AcademicWriteGuardErrorCodes.YearClosed, "closed");

        public string Require(AcademicWriteIntent intent) =>
            throw new BusinessRuleException("closed", AcademicWriteGuardErrorCodes.YearClosed);

        public Task EnsureWritableAsync(string schoolYear, Capability? capability = null, CancellationToken ct = default) =>
            throw new BusinessRuleException("closed", AcademicWriteGuardErrorCodes.YearClosed);
    }

    private sealed class PassThroughUnitOfWork : IUnitOfWork
    {
        public async Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default) =>
            await work(ct);

        public async Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct = default) =>
            await work(ct);
    }

    private sealed class FakeAuditSink : IImportLifecycleAuditSink
    {
        public int SectionMappingEvents { get; private set; }

        public Task RecordFetTeacherMappingsSavedAsync(
            int mappingCount, string schoolYear, string cycleCode, long actorUserId, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task RecordFetTimetableClearedAsync(
            string schoolYear, string cycleCode, long actorUserId, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task RecordFetSectionMappingsSavedAsync(
            int mappingCount, string schoolYear, string cycleCode, long actorUserId, CancellationToken ct = default)
        {
            SectionMappingEvents++;
            return Task.CompletedTask;
        }
    }
}
