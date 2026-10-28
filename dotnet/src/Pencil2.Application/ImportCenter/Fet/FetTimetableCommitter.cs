using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

using Pencil2.Application.Data;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Teachers;

namespace Pencil2.Application.ImportCenter.Fet;

public sealed class FetTimetableCommitter : IKindImportCommitter
{
    private const int MaxJsonBytes = 5 * 1024 * 1024;
    private static readonly string[] DayOrder =
    [
        "الأحد",
        "الاثنين",
        "الثلاثاء",
        "الأربعاء",
        "الخميس",
        "الجمعة",
        "السبت",
    ];

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
    };

    private static readonly IReadOnlyDictionary<string, string?> EmptyMetadata =
        new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);

    private readonly ITimetableDataStore _timetableStore;
    private readonly ITeacherImportStore _teacherStore;
    private readonly IUnitOfWork _unitOfWork;
    private readonly TimeProvider _clock;

    public FetTimetableCommitter(
        ITimetableDataStore timetableStore,
        ITeacherImportStore teacherStore,
        IUnitOfWork unitOfWork,
        TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(timetableStore);
        ArgumentNullException.ThrowIfNull(teacherStore);
        ArgumentNullException.ThrowIfNull(unitOfWork);
        _timetableStore = timetableStore;
        _teacherStore = teacherStore;
        _unitOfWork = unitOfWork;
        _clock = clock ?? TimeProvider.System;
    }

    public ImportKind Kind => ImportKind.FetTimetable;

    public Task<ImportCommitResult> CommitAsync(
        IReadOnlyList<ImportRow> validRows,
        ImportReviewReport review,
        ImportContext context,
        CancellationToken ct = default) =>
        CommitAsync(validRows, review, context, EmptyMetadata, sourceSha256: null, ct);

    public Task<ImportCommitResult> CommitAsync(
        IReadOnlyList<ImportRow> validRows,
        ImportReviewReport review,
        ImportContext context,
        IReadOnlyDictionary<string, string?> metadata,
        string? sourceSha256,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(validRows);
        ArgumentNullException.ThrowIfNull(review);
        ArgumentNullException.ThrowIfNull(context);

        var parameters = new CommitParameters(
            review,
            context,
            metadata ?? EmptyMetadata,
            sourceSha256);
        return _unitOfWork.ExecuteAsync(token => CommitCoreAsync(validRows, parameters, token), ct);
    }

    private async Task<ImportCommitResult> CommitCoreAsync(
        IReadOnlyList<ImportRow> validRows,
        CommitParameters parameters,
        CancellationToken ct)
    {
        List<ImportRow> sessionRows = validRows
            .Where(row => FetTimetableRowRules.IsInSessionCycle(row, parameters.Context.CycleCode))
            .ToList();
        if (sessionRows.Count == 0)
        {
            return CreateEmptyResult(validRows.Count, parameters);
        }

        // Replacing an existing cycle document needs the explicit confirmation the
        // validator warns about. The pipeline enforces it too; keep the committer
        // safe when called directly.
        if (!parameters.Context.ChangesConfirmed
            && await _timetableStore
                .GetAsync(parameters.Context.SchoolYear, parameters.Context.CycleCode, ct)
                .ConfigureAwait(false) is not null)
        {
            throw new ImportCommitException(FetTimetableErrorCodes.ReplacesExisting);
        }

        string json = await CreateDocumentJsonAsync(sessionRows, parameters, ct).ConfigureAwait(false);
        await _timetableStore
            .UpsertAsync(parameters.Context.SchoolYear, parameters.Context.CycleCode, json, ct)
            .ConfigureAwait(false);
        return CreateSavedResult(sessionRows.Count, validRows.Count, parameters);
    }

    private async Task<string> CreateDocumentJsonAsync(
        IReadOnlyList<ImportRow> rows,
        CommitParameters parameters,
        CancellationToken ct)
    {
        (IReadOnlyList<Teacher> teachers, IReadOnlyList<TeacherAlias> aliases) =
            await LoadTeacherDirectoryAsync(parameters.Context.SchoolYear, ct).ConfigureAwait(false);
        Dictionary<string, FetTeacherMetadata> teacherMetadata = BuildTeacherMetadata(rows, teachers, aliases);
        return CreateDocumentJson(rows, teacherMetadata, parameters);
    }

    private async Task<(IReadOnlyList<Teacher>, IReadOnlyList<TeacherAlias>)> LoadTeacherDirectoryAsync(
        string schoolYear,
        CancellationToken ct)
    {
        IReadOnlyList<Teacher> teachers = await _teacherStore
            .ListByYearAsync(schoolYear, ct)
            .ConfigureAwait(false);
        IReadOnlyList<TeacherAlias> aliases = await _teacherStore
            .ListAliasesAsync(schoolYear, ct)
            .ConfigureAwait(false);
        return (teachers, aliases);
    }

    private static Dictionary<string, FetTeacherMetadata> BuildTeacherMetadata(
        IReadOnlyList<ImportRow> rows,
        IReadOnlyList<Teacher> teachers,
        IReadOnlyList<TeacherAlias> aliases)
    {
        string[] sourceNames = rows
            .Select(row => FetTimetableRowRules.ReadText(row, "teacher_raw"))
            .Where(name => name.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        return sourceNames.ToDictionary(
            name => $"tafwij:{name}",
            name => CreateTeacherMetadata(name, teachers, aliases),
            StringComparer.Ordinal);
    }

    private static FetTeacherMetadata CreateTeacherMetadata(
        string sourceName,
        IReadOnlyList<Teacher> teachers,
        IReadOnlyList<TeacherAlias> aliases)
    {
        FetTeacherResolution resolution = FetTeacherResolver.Resolve(sourceName, teachers, aliases);
        string key = $"tafwij:{sourceName}";
        string sourceDisplayName = sourceName.Replace('_', ' ');
        string displayName = resolution.IsMatched ? resolution.TeacherName ?? sourceDisplayName : sourceDisplayName;
        return new FetTeacherMetadata(
            key,
            key,
            displayName,
            sourceName,
            sourceDisplayName,
            resolution.TeacherId,
            resolution.IsMatched ? resolution.TeacherName : null,
            resolution.MatchStatus,
            resolution.CandidateTeacherIds);
    }

    private string CreateDocumentJson(
        IReadOnlyList<ImportRow> rows,
        IReadOnlyDictionary<string, FetTeacherMetadata> teacherMetadata,
        CommitParameters parameters)
    {
        FetTimetableDocument document = BuildDocument(rows, teacherMetadata, parameters);
        string json = JsonSerializer.Serialize(document, JsonOptions);
        EnsureWithinSizeLimit(json);
        return json;
    }

    private FetTimetableDocument BuildDocument(
        IReadOnlyList<ImportRow> rows,
        IReadOnlyDictionary<string, FetTeacherMetadata> teacherMetadata,
        CommitParameters parameters)
    {
        FetTeacherMetadata[] orderedTeacherMetadata = OrderTeacherMetadata(teacherMetadata.Values);
        return new FetTimetableDocument(
            2,
            orderedTeacherMetadata,
            new SortedDictionary<string, FetTeacherMetadata>(
                teacherMetadata.ToDictionary(
                    pair => pair.Key,
                    pair => pair.Value,
                    StringComparer.Ordinal),
                StringComparer.Ordinal),
            DistinctRowValues(rows, "subject"),
            DistinctClasses(rows),
            BuildTimetables(rows, teacherMetadata),
            UnresolvedTeacherKeys(orderedTeacherMetadata),
            CreateSource(parameters));
    }

    private static FetTeacherMetadata[] OrderTeacherMetadata(IEnumerable<FetTeacherMetadata> teachers) =>
        teachers
            .OrderBy(
                teacherMetadata => teacherMetadata.DisplayName,
                StringComparer.Create(CultureInfo.GetCultureInfo("ar"), false))
            .ThenBy(teacherMetadata => teacherMetadata.Key, StringComparer.Ordinal)
            .ToArray();

    private static string[] DistinctRowValues(IReadOnlyList<ImportRow> rows, string key) =>
        rows.Select(row => FetTimetableRowRules.ReadText(row, key))
            .Where(text => text.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();

    private static string[] DistinctClasses(IReadOnlyList<ImportRow> rows) =>
        rows.SelectMany(FetTimetableRowRules.ExtractClasses)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();

    private static string[] UnresolvedTeacherKeys(IReadOnlyList<FetTeacherMetadata> teachers) =>
        teachers
            .Where(teacherMetadata => teacherMetadata.TeacherId is null)
            .Select(teacherMetadata => teacherMetadata.Key)
            .Order(StringComparer.Ordinal)
            .ToArray();

    private static Dictionary<string, Dictionary<string, DaySchedule>> BuildTimetables(
        IReadOnlyList<ImportRow> rows,
        IReadOnlyDictionary<string, FetTeacherMetadata> teacherMetadata)
    {
        var timetablesByTeacher = new Dictionary<string, Dictionary<string, DaySchedule>>(StringComparer.Ordinal);
        foreach (string teacherKey in teacherMetadata.Keys.Order(StringComparer.Ordinal))
        {
            string sourceName = teacherMetadata[teacherKey].SourceName;
            timetablesByTeacher[teacherKey] = BuildTeacherTimetable(rows, sourceName);
        }

        return timetablesByTeacher;
    }

    private static Dictionary<string, DaySchedule> BuildTeacherTimetable(
        IReadOnlyList<ImportRow> rows,
        string sourceName)
    {
        List<ImportRow> teacherRows = rows
            .Where(row => string.Equals(
                FetTimetableRowRules.ReadText(row, "teacher_raw"),
                sourceName,
                StringComparison.Ordinal))
            .ToList();
        var days = new Dictionary<string, DaySchedule>(StringComparer.Ordinal);
        foreach (string dayName in DayOrder)
        {
            List<ImportRow> dayRows = teacherRows
                .Where(row => string.Equals(
                    FetTimetableRowRules.ReadText(row, "day_ar"),
                    dayName,
                    StringComparison.Ordinal))
                .ToList();
            if (dayRows.Count > 0)
            {
                days[dayName] = BuildDaySchedule(dayRows);
            }
        }

        return days;
    }

    private static DaySchedule BuildDaySchedule(IReadOnlyList<ImportRow> dayRows)
    {
        var morningSlots = new SortedDictionary<string, FetTimetableLesson>(StringComparer.Ordinal);
        var afternoonSlots = new SortedDictionary<string, FetTimetableLesson>(StringComparer.Ordinal);
        foreach (ImportRow row in dayRows)
        {
            AddLessonSlot(row, morningSlots, afternoonSlots);
        }

        return new DaySchedule(morningSlots, afternoonSlots);
    }

    private static void AddLessonSlot(
        ImportRow row,
        SortedDictionary<string, FetTimetableLesson> morningSlots,
        SortedDictionary<string, FetTimetableLesson> afternoonSlots)
    {
        string period = FetTimetableRowRules.ReadText(row, "period").ToLowerInvariant();
        string slot = FetTimetableRowRules.ReadText(row, "slot_key").ToUpperInvariant();
        if (!FetTimetableRowRules.IsSupportedPosition(period, slot))
        {
            return;
        }

        string students = FetTimetableRowRules.ReadText(row, "students_all");
        if (students.Length == 0)
        {
            students = FetTimetableRowRules.ReadText(row, "students");
        }

        var lesson = new FetTimetableLesson(
            FetTimetableRowRules.ReadText(row, "subject"),
            students,
            FetTimetableRowRules.ReadText(row, "room"));
        SortedDictionary<string, FetTimetableLesson> periodSlots =
            period == "morning" ? morningSlots : afternoonSlots;
        periodSlots.TryAdd(slot, lesson);
    }

    private static void EnsureWithinSizeLimit(string json)
    {
        if (Encoding.UTF8.GetByteCount(json) > MaxJsonBytes)
        {
            throw new ImportCommitException(FetTimetableErrorCodes.TimetableTooLarge);
        }
    }

    private ImportCommitResult CreateEmptyResult(int rowsSkipped, CommitParameters parameters) =>
        new(
            Kind,
            parameters.Review.FileName,
            CommittedRows: 0,
            SkippedRows: parameters.Review.Rejects.Count + rowsSkipped,
            Rejects: parameters.Review.Rejects,
            SaveState: ImportSaveState.NoneSaved);

    private ImportCommitResult CreateSavedResult(
        int committedRows,
        int acceptedRows,
        CommitParameters parameters) =>
        new(
            Kind,
            parameters.Review.FileName,
            CommittedRows: committedRows,
            SkippedRows: parameters.Review.Rejects.Count
                + (acceptedRows - committedRows),
            Rejects: parameters.Review.Rejects,
            SaveState: ImportSaveState.FullySaved);

    private FetTimetableSource CreateSource(CommitParameters parameters) =>
        new(
            MetadataText(parameters, "format", "fet"),
            MetadataText(parameters, "source_kind", "fet"),
            MetadataText(parameters, "fet_version"),
            parameters.Review.FileName,
            parameters.SourceSha256 ?? string.Empty,
            CompanionFileName(MetadataText(parameters, "companion_path")),
            MetadataText(parameters, "companion_sha256"),
            MetadataText(parameters, "school_code"),
            parameters.Context.CycleCode,
            _clock.GetUtcNow().UtcDateTime.ToString("O", CultureInfo.InvariantCulture),
            parameters.Context.ActorUserId);

    private static string CompanionFileName(string path) =>
        path.Length == 0 ? string.Empty : Path.GetFileName(path);

    private static string MetadataText(
        CommitParameters parameters,
        string key,
        string fallback = "") =>
        parameters.Metadata.TryGetValue(key, out string? text) ? text?.Trim() ?? fallback : fallback;

    private sealed record CommitParameters(
        ImportReviewReport Review,
        ImportContext Context,
        IReadOnlyDictionary<string, string?> Metadata,
        string? SourceSha256);

    private sealed record FetTimetableDocument(
        int Version,
        IReadOnlyList<FetTeacherMetadata> Teachers,
        IReadOnlyDictionary<string, FetTeacherMetadata> TeacherMetaByKey,
        IReadOnlyList<string> Subjects,
        IReadOnlyList<string> Classes,
        IReadOnlyDictionary<string, Dictionary<string, DaySchedule>> Timetables,
        IReadOnlyList<string> UnresolvedTeacherKeys,
        FetTimetableSource Source);

    private sealed record FetTeacherMetadata(
        string Key,
        string Name,
        string DisplayName,
        string SourceName,
        string SourceDisplayName,
        int? TeacherId,
        string? TeacherName,
        string MatchStatus,
        IReadOnlyList<int> CandidateTeacherIds);

    private sealed record DaySchedule(
        SortedDictionary<string, FetTimetableLesson> Morning,
        SortedDictionary<string, FetTimetableLesson> Afternoon);

    private sealed record FetTimetableLesson(string Subject, string Students, string Room);

    private sealed record FetTimetableSource(
        string Format,
        string SourceKind,
        string FetVersion,
        string FileName,
        string Sha256,
        string CompanionFileName,
        string CompanionSha256,
        string SchoolCode,
        string CycleCode,
        string ImportedAt,
        long ImportedBy);
}
