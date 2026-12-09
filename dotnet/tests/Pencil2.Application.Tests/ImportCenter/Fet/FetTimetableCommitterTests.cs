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

public sealed class FetTimetableCommitterTests
{
    private const string Year = "2025/2026";
    private const string Institution = "10401E";
    private const string FileName = "sample_data_and_timetable.fet";
    private static readonly DateTimeOffset ImportedAt =
        new(2026, 10, 26, 22, 0, 0, TimeSpan.Zero);

    private sealed class MemoryTeacherImportStore : ITeacherImportStore
    {
        public IReadOnlyList<Teacher> Teachers { get; set; } = Array.Empty<Teacher>();
        public IReadOnlyList<TeacherAlias> Aliases { get; set; } = Array.Empty<TeacherAlias>();
        public int DirectoryReads { get; private set; }

        public Task<IReadOnlyList<Teacher>> ListByYearAsync(
            string schoolYear, CancellationToken ct = default)
        {
            DirectoryReads++;
            return Task.FromResult(Teachers);
        }

        public Task<int> AddAsync(Teacher teacher, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task UpdateAsync(Teacher teacher, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task<IReadOnlyList<TeacherAlias>> ListAliasesAsync(
            string schoolYear, CancellationToken ct = default) =>
            Task.FromResult(Aliases);

        public Task UpsertAliasAsync(
            int teacherId,
            string schoolYear,
            string aliasName,
            string source,
            CancellationToken ct = default) =>
            throw new NotImplementedException();
    }

    private sealed class MemoryTimetableDataStore : ITimetableDataStore
    {
        public Dictionary<(string SchoolYear, string CycleCode), TimetableDataRow> Documents { get; } = new();
        public string? SavedSchoolYear { get; private set; }
        public string? SavedCycleCode { get; private set; }
        public string? SavedJson { get; private set; }

        public Task<TimetableDataRow?> GetAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(Documents.GetValueOrDefault((schoolYear, cycleCode)));

        public Task<IReadOnlyList<TimetableDataRow>> ListByYearAsync(
            string schoolYear, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<TimetableDataRow>>(
                Documents.Where(kvp => kvp.Key.SchoolYear == schoolYear).Select(kvp => kvp.Value).ToList());

        public Task UpsertAsync(
            string schoolYear,
            string cycleCode,
            string json,
            int? expectedRevision = null,
            string? expectedGenerationId = null,
            string? policyJson = null,
            CancellationToken ct = default)
        {
            SavedSchoolYear = schoolYear;
            SavedCycleCode = cycleCode;
            SavedJson = json;
            int nextRev = Documents.TryGetValue((schoolYear, cycleCode), out var existing) ? existing.Revision + 1 : 1;
            string genId = existing is not null ? existing.GenerationId : Guid.NewGuid().ToString();
            Documents[(schoolYear, cycleCode)] = new TimetableDataRow
            {
                SchoolYear = schoolYear,
                CycleCode = cycleCode,
                DataJson = json,
                Revision = nextRev,
                GenerationId = genId,
                PolicyJson = policyJson ?? existing?.PolicyJson,
            };
            return Task.CompletedTask;
        }

        public Task UpsertAsync(string schoolYear, string cycleCode, string json, CancellationToken ct = default) =>
            UpsertAsync(schoolYear, cycleCode, json, null, null, null, ct);

        public Task DeleteAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            Documents.Remove((schoolYear, cycleCode));
            return Task.CompletedTask;
        }
    }

    private sealed class ImmediateUnitOfWork : IUnitOfWork
    {
        public Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default) =>
            work(ct);

        public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct = default) =>
            work(ct);
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static ImportContext Context() =>
        new(Year, Institution, CycleCodes.Qualifiant, 7);

    private static ImportReviewReport Review(int rows) =>
        new(
            ImportKind.FetTimetable,
            FileName,
            rows,
            rows,
            Array.Empty<RowReject>(),
            Array.Empty<string>(),
            CanCommit: rows > 0);

    private sealed record FetRowSpec(int Number)
    {
        public string Teacher { get; init; } = "Z 012345";
        public string Day { get; init; } = "الاثنين";
        public string Period { get; init; } = "morning";
        public string Slot { get; init; } = "H1";
        public string Cycle { get; init; } = CycleCodes.Qualifiant;
        public string Subject { get; init; } = "الرياضيات";
        public string SubjectRaw { get; init; } = "0019";
        public string Students { get; init; } = "TC1";
        public string? StudentsAll { get; init; }
        public string Room { get; init; } = "";
        public string? Tag { get; init; }
    }

    private static ImportRow Row(int number) => Row(new FetRowSpec(number));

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
            ["activity_id"] = spec.Number.ToString(CultureInfo.InvariantCulture),
            ["tag"] = spec.Tag,
        };
        if (spec.StudentsAll is not null)
        {
            values["students_all"] = spec.StudentsAll;
        }

        return new ImportRow(spec.Number, values);
    }

    private static Dictionary<string, string?> Metadata() =>
        new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["format"] = "fet+activities",
            ["source_kind"] = "massar",
            ["fet_version"] = "5.27.3-morocco",
            ["companion_path"] = @"C:\imports\sample_activities.xml",
            ["companion_sha256"] = "COMPANION_HASH",
            ["school_code"] = Institution,
        };

    private static FetTimetableCommitter CreateCommitter(
        MemoryTimetableDataStore timetableStore,
        MemoryTeacherImportStore teacherStore) =>
        new(timetableStore, teacherStore, new ImmediateUnitOfWork(), new FixedTimeProvider(ImportedAt));

    [Fact]
    public async Task WritesV4JsonWithCycleScopedMorningAndAfternoonSlots()
    {
        var timetableStore = new MemoryTimetableDataStore();
        timetableStore.Documents[(Year, CycleCodes.Collegial)] = new TimetableDataRow
        {
            SchoolYear = Year,
            CycleCode = CycleCodes.Collegial,
            DataJson = "previous collegial timetable",
        };
        var teacherStore = new MemoryTeacherImportStore
        {
            Teachers =
            [
                new Teacher
                {
                    Id = 12,
                    SchoolYear = Year,
                    FullName = "مريم العلمي",
                    Cin = "Z12345",
                },
            ],
        };
        FetTimetableCommitter committer = CreateCommitter(timetableStore, teacherStore);
        ImportRow[] rows =
        [
            Row(1),
            Row(new FetRowSpec(2) { Period = "afternoon", Subject = "الفيزياء", SubjectRaw = "0023" }),
            Row(new FetRowSpec(3) { Teacher = "سعيد", Cycle = CycleCodes.Collegial }),
        ];

        ImportCommitResult commit = await committer.CommitAsync(
            rows,
            Review(rows.Length),
            Context(),
            Metadata(),
            "SOURCE_HASH");

        Assert.Equal(ImportSaveState.FullySaved, commit.SaveState);
        Assert.Equal(2, commit.CommittedRows);
        Assert.Equal(Year, timetableStore.SavedSchoolYear);
        Assert.Equal(CycleCodes.Qualifiant, timetableStore.SavedCycleCode);
        Assert.Equal(
            "previous collegial timetable",
            timetableStore.Documents[(Year, CycleCodes.Collegial)].DataJson);
        Assert.Equal(
            CycleCodes.Qualifiant,
            timetableStore.Documents[(Year, CycleCodes.Qualifiant)].CycleCode);
        using JsonDocument document = JsonDocument.Parse(timetableStore.SavedJson!);
        JsonElement root = document.RootElement;
        Assert.Equal(4, root.GetProperty("version").GetInt32());
        Assert.Equal(1, root.GetProperty("teachers").GetArrayLength());

        JsonElement teacher = root.GetProperty("teachers")[0];
        Assert.Equal("tafwij:Z 012345", teacher.GetProperty("key").GetString());
        Assert.Equal("مريم العلمي", teacher.GetProperty("displayName").GetString());
        Assert.Equal(12, teacher.GetProperty("teacherId").GetInt32());
        Assert.Equal("cin", teacher.GetProperty("matchStatus").GetString());

        JsonElement timetable = root.GetProperty("timetables").GetProperty("tafwij:Z 012345");
        JsonElement day = timetable.GetProperty("الاثنين");
        Assert.Equal("الرياضيات", day.GetProperty("morning").GetProperty("H1").GetProperty("subject").GetString());
        Assert.Equal("MATH", day.GetProperty("morning").GetProperty("H1").GetProperty("subjectCode").GetString());
        Assert.Equal("الفيزياء", day.GetProperty("afternoon").GetProperty("H1").GetProperty("subject").GetString());
        Assert.Equal("PHYSICS_CHEMISTRY", day.GetProperty("afternoon").GetProperty("H1").GetProperty("subjectCode").GetString());
        Assert.True(root.TryGetProperty("subjectMetaBySource", out JsonElement subjectMeta));
        Assert.Equal("MATH", subjectMeta.GetProperty("الرياضيات").GetProperty("subjectCode").GetString());
        Assert.Empty(root.GetProperty("unresolvedTeacherKeys").EnumerateArray());
        Assert.Empty(root.GetProperty("unresolvedSubjectSources").EnumerateArray());
        Assert.Equal("TC1", Assert.Single(root.GetProperty("classes").EnumerateArray()).GetString());

        JsonElement source = root.GetProperty("source");
        Assert.Equal("massar", source.GetProperty("sourceKind").GetString());
        Assert.Equal("sample_activities.xml", source.GetProperty("companionFileName").GetString());
        Assert.Equal("SOURCE_HASH", source.GetProperty("sha256").GetString());
        Assert.Equal(CycleCodes.Qualifiant, source.GetProperty("cycleCode").GetString());
    }

    [Fact]
    public async Task MultiSetActivityStoresEveryStudentSetAndItsBaseClasses()
    {
        var timetableStore = new MemoryTimetableDataStore();
        FetTimetableCommitter committer = CreateCommitter(
            timetableStore,
            new MemoryTeacherImportStore());
        ImportRow[] rows =
        [
            Row(new FetRowSpec(1)
            {
                Students = "TCSF-1:G1",
                StudentsAll = "TCSF-1:G1 + TCSF-2:G2",
            }),
        ];

        await committer.CommitAsync(rows, Review(rows.Length), Context(), Metadata(), "HASH");

        using JsonDocument document = JsonDocument.Parse(timetableStore.SavedJson!);
        JsonElement root = document.RootElement;
        JsonElement lesson = root.GetProperty("timetables")
            .GetProperty("tafwij:Z 012345")
            .GetProperty("الاثنين")
            .GetProperty("morning")
            .GetProperty("H1");
        Assert.Equal("TCSF-1:G1 + TCSF-2:G2", lesson.GetProperty("students").GetString());
        Assert.Equal(
            ["TCSF-1", "TCSF-2"],
            root.GetProperty("classes").EnumerateArray()
                .Select(element => element.GetString()!)
                .ToArray());
    }

    [Fact]
    public async Task ReimportProducesTheSameDocumentForTheSameTimeAndActor()
    {
        var timetableStore = new MemoryTimetableDataStore();
        var teacherStore = new MemoryTeacherImportStore();
        FetTimetableCommitter committer = CreateCommitter(timetableStore, teacherStore);
        ImportRow[] rows = [Row(new FetRowSpec(1) { Teacher = "MATH01" })];
        ImportReviewReport review = Review(rows.Length);

        await committer.CommitAsync(rows, review, Context(), Metadata(), "HASH");
        string first = timetableStore.SavedJson!;

        ImportCommitException refusal = await Assert.ThrowsAsync<ImportCommitException>(
            () => committer.CommitAsync(rows, review, Context(), Metadata(), "HASH"));
        Assert.Equal(FetTimetableErrorCodes.ReplacesExisting, refusal.Code);
        Assert.Equal(first, timetableStore.SavedJson);

        await committer.CommitAsync(
            rows,
            review,
            Context() with { ChangesConfirmed = true },
            Metadata(),
            "HASH");

        Assert.Equal(first, timetableStore.SavedJson);
        using JsonDocument document = JsonDocument.Parse(first);
        JsonElement teacher = document.RootElement.GetProperty("teachers")[0];
        Assert.Equal("placeholder", teacher.GetProperty("matchStatus").GetString());
        Assert.False(teacher.TryGetProperty("teacherId", out _));
        Assert.Equal(
            "tafwij:MATH01",
            Assert.Single(document.RootElement.GetProperty("unresolvedTeacherKeys").EnumerateArray()).GetString());
    }

    [Fact]
    public async Task CommitReusesTeacherResolutionFromFreshValidation()
    {
        var timetableStore = new MemoryTimetableDataStore();
        var teachers = new MemoryTeacherImportStore
        {
            Teachers = [new Teacher { Id = 12, SchoolYear = Year, FullName = "Canonical Teacher", Cin = "Z12345" }]
        };
        ImportRow[] rows = [Row(1)];
        var validator = new FetTimetableValidator(teachers, timetableStore);
        ImportReviewReport review = await validator.ValidateAsync(rows, FileName, Context());
        Assert.True(review.CanCommit);

        ImportCommitResult result = await CreateCommitter(timetableStore, teachers).CommitAsync(rows, review, Context());

        Assert.Equal(1, result.CommittedRows);
        Assert.Equal(1, teachers.DirectoryReads);
        TimetableDocument document = TimetableDocumentCodec.Decode(timetableStore.SavedJson!);
        Assert.Equal(12, Assert.Single(document.Teachers).TeacherId);
    }

    [Fact]
    public async Task ConsecutiveRowsWithSameSourcePreserveSpanAndProvenance()
    {
        var store = new MemoryTimetableDataStore();
        var teachers = new MemoryTeacherImportStore
        {
            Teachers = [new Teacher { Id = 12, SchoolYear = Year, FullName = "Canonical Teacher", Cin = "Z12345" }]
        };
        ImportRow[] rows = [Row(new FetRowSpec(42) { Tag = "lab" }),
            Row(new FetRowSpec(42) { Slot = "H2", Tag = "lab" })];
        await CreateCommitter(store, teachers).CommitAsync(rows, Review(rows.Length), Context());

        TimetableDocument document = TimetableDocumentCodec.Decode(store.SavedJson!);
        TimetableActivity activity = Assert.Single(document.Activities);
        Assert.NotEqual("42", activity.Id);
        Assert.Equal("42", activity.SourceMetadata.SourceActivityId);
        Assert.Equal("lab", activity.SourceMetadata.SourceTag);
        Assert.Equal(2, activity.Span.Duration);
        Assert.Equal(12, activity.Teacher!.TeacherId);
    }

    [Theory]
    [InlineData("TC1 + 1AC-1", CycleCodes.Qualifiant)]
    [InlineData("1AC-1 + TC1", CycleCodes.Collegial)]
    public async Task DefensiveCommitterSkipsCrossCycleConflictRowsWhateverTheSetOrder(
        string studentsAll,
        string firstSetCycle)
    {
        var timetableStore = new MemoryTimetableDataStore();
        FetTimetableCommitter committer = CreateCommitter(
            timetableStore,
            new MemoryTeacherImportStore());
        ImportRow[] rows =
        [
            Row(1),
            Row(new FetRowSpec(2)
            {
                Teacher = "أستاذ مشترك",
                Cycle = firstSetCycle,
                StudentsAll = studentsAll,
                Slot = "H2",
            }),
        ];

        ImportCommitResult commit = await committer.CommitAsync(
            rows, Review(rows.Length), Context(), Metadata(), "HASH");

        Assert.Equal(ImportSaveState.FullySaved, commit.SaveState);
        Assert.Equal(1, commit.CommittedRows);
        Assert.Equal(1, commit.SkippedRows);
        TimetableDocument document = TimetableDocumentCodec.Decode(timetableStore.SavedJson!);
        Assert.Single(document.Activities);
        Assert.Single(document.Teachers);
        Assert.Equal("tafwij:Z 012345", document.Teachers[0].Key);
    }

    [Fact]
    public async Task DefensiveCommitterSkipsPartiallyKnownJointRows()
    {
        var timetableStore = new MemoryTimetableDataStore();
        FetTimetableCommitter committer = CreateCommitter(
            timetableStore,
            new MemoryTeacherImportStore());
        ImportRow[] rows =
        [
            Row(1),
            Row(new FetRowSpec(2)
            {
                Teacher = "أستاذ جزئي",
                StudentsAll = "TC1 + XYZ-9",
                Slot = "H2",
            }),
        ];

        ImportCommitResult commit = await committer.CommitAsync(
            rows, Review(rows.Length), Context(), Metadata(), "HASH");

        Assert.Equal(1, commit.CommittedRows);
        Assert.Equal(1, commit.SkippedRows);
        TimetableDocument document = TimetableDocumentCodec.Decode(timetableStore.SavedJson!);
        Assert.Single(document.Activities);
        Assert.Single(document.Teachers);
    }

    [Fact]
    public async Task DefensiveCommitterSkipsUnknownRowsWhenTheSelectionIsMixedCycle()
    {
        var timetableStore = new MemoryTimetableDataStore();
        FetTimetableCommitter committer = CreateCommitter(
            timetableStore,
            new MemoryTeacherImportStore());
        ImportRow[] rows =
        [
            Row(1),
            Row(new FetRowSpec(2)
            {
                Teacher = "أستاذ إعدادي",
                Cycle = CycleCodes.Collegial,
                Slot = "H2",
            }),
            Row(new FetRowSpec(3)
            {
                Teacher = "أستاذ مجهول",
                Cycle = "",
                Students = "XYZ-9",
                StudentsAll = "XYZ-9",
                Slot = "H3",
            }),
        ];

        ImportCommitResult commit = await committer.CommitAsync(
            rows, Review(rows.Length), Context(), Metadata(), "HASH");

        Assert.Equal(1, commit.CommittedRows);
        Assert.Equal(2, commit.SkippedRows);
        TimetableDocument document = TimetableDocumentCodec.Decode(timetableStore.SavedJson!);
        Assert.Single(document.Activities);
    }

    [Fact]
    public async Task DisjointIntervalsWithTheSameSourceStaySeparateActivities()
    {
        var store = new MemoryTimetableDataStore();
        ImportRow[] rows =
        [
            Row(new FetRowSpec(42) { Slot = "H1", Tag = "lab" }),
            Row(new FetRowSpec(42) { Slot = "H2", Tag = "lab" }),
            Row(new FetRowSpec(42) { Period = "afternoon", Slot = "H5", Tag = "lab" }),
            Row(new FetRowSpec(42) { Period = "afternoon", Slot = "H6", Tag = "lab" }),
        ];

        await CreateCommitter(store, new MemoryTeacherImportStore())
            .CommitAsync(rows, Review(rows.Length), Context());

        TimetableDocument document = TimetableDocumentCodec.Decode(store.SavedJson!);
        Assert.Equal(
            [(DayPeriod.Morning, "H1", 2), (DayPeriod.Afternoon, "H1", 2)],
            document.Activities
                .Select(activity => (activity.Span.Period, activity.Span.StartSlot, activity.Span.Duration))
                .ToArray());
        Assert.Equal(
            2,
            document.Activities.Select(activity => activity.Id).Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public async Task InterleavedDisjointIntervalsMergeOnlyTheirOwnContiguousRows()
    {
        var store = new MemoryTimetableDataStore();
        ImportRow[] rows =
        [
            Row(new FetRowSpec(42) { Slot = "H1" }),
            Row(new FetRowSpec(43) { Slot = "H1" }),
            Row(new FetRowSpec(42) { Slot = "H2" }),
            Row(new FetRowSpec(43) { Slot = "H2" }),
            Row(new FetRowSpec(43) { Slot = "H4" }),
        ];

        await CreateCommitter(store, new MemoryTeacherImportStore())
            .CommitAsync(rows, Review(rows.Length), Context());

        TimetableDocument document = TimetableDocumentCodec.Decode(store.SavedJson!);
        Assert.Equal(
            [("42", "H1", 2), ("43", "H1", 2), ("43", "H4", 1)],
            document.Activities
                .Select(activity => (
                    activity.SourceMetadata.SourceActivityId!,
                    activity.Span.StartSlot,
                    activity.Span.Duration))
                .ToArray());
    }

    [Fact]
    public async Task RejectsDocumentsLargerThanTheLegacyFiveMegabyteLimit()
    {
        var timetableStore = new MemoryTimetableDataStore();
        FetTimetableCommitter committer = CreateCommitter(
            timetableStore,
            new MemoryTeacherImportStore());
        ImportRow[] rows =
        [
            Row(new FetRowSpec(1) { Subject = new string('x', 5 * 1024 * 1024) }),
        ];

        ImportCommitException exception = await Assert.ThrowsAsync<ImportCommitException>(
            () => committer.CommitAsync(rows, Review(rows.Length), Context(), Metadata(), "HASH"));

        Assert.Equal(FetTimetableErrorCodes.TimetableTooLarge, exception.Code);
        Assert.Null(timetableStore.SavedJson);
    }
}
