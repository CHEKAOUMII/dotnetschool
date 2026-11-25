using Pencil2.Application.ImportCenter;
using Pencil2.Application.Teachers;
using Pencil2.Application.Timetable;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Teachers;

namespace Pencil2.Application.ImportCenter.Fet;

public static class FetTimetableErrorCodes
{
    public const string DayUnknown = "FET_DAY_UNKNOWN";
    public const string HourOutOfRange = "FET_HOUR_OUT_OF_RANGE";
    public const string SlotConflict = "FET_SLOT_CONFLICT";
    public const string ActivityNoTeacher = "FET_ACTIVITY_NO_TEACHER";
    public const string TeacherUnmatched = "FET_TEACHER_UNMATCHED";
    public const string TeacherAmbiguous = "FET_TEACHER_AMBIGUOUS";
    public const string TeacherPlaceholder = "FET_TEACHER_PLACEHOLDER";
    public const string SubjectCodeUnknown = "FET_SUBJECT_CODE_UNKNOWN";
    public const string SubjectUnmatched = "FET_SUBJECT_UNMATCHED";
    public const string SectionUnmatched = "FET_SECTION_UNMATCHED";
    public const string SectionAmbiguous = "FET_SECTION_AMBIGUOUS";
    public const string ClassCycleUnknown = "FET_CLASS_CYCLE_UNKNOWN";
    public const string OtherCycleSkipped = "FET_OTHER_CYCLE_SKIPPED";
    public const string ReplacesExisting = "FET_REPLACES_EXISTING";
    public const string TimetableTooLarge = "FET_TIMETABLE_TOO_LARGE";
    public const string ClassOverlap = "FET_CLASS_OVERLAP";
    public const string RoomOverlap = "FET_ROOM_OVERLAP";
}

public sealed class FetTimetableValidator : IKindImportValidator
{
    private static readonly IReadOnlyDictionary<string, string?> EmptyMetadata =
        new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);

    private readonly ITeacherImportStore _teacherStore;
    private readonly ITimetableDataStore _timetableStore;
    private readonly ISubjectAliasStore? _subjectAliasStore;

    public FetTimetableValidator(
        ITeacherImportStore teacherStore,
        ITimetableDataStore timetableStore,
        ISubjectAliasStore? subjectAliasStore = null)
    {
        ArgumentNullException.ThrowIfNull(teacherStore);
        ArgumentNullException.ThrowIfNull(timetableStore);
        _teacherStore = teacherStore;
        _timetableStore = timetableStore;
        _subjectAliasStore = subjectAliasStore;
    }

    public ImportKind Kind => ImportKind.FetTimetable;

    public Task<ImportReviewReport> ValidateAsync(
        IReadOnlyList<ImportRow> rows,
        string fileName,
        ImportContext context,
        CancellationToken ct = default) =>
        ValidateAsync(rows, fileName, context, EmptyMetadata, ct);

    public async Task<ImportReviewReport> ValidateAsync(
        IReadOnlyList<ImportRow> rows,
        string fileName,
        ImportContext context,
        IReadOnlyDictionary<string, string?> metadata,
        CancellationToken ct = default)
    {
        (IReadOnlyList<Teacher> teachers, IReadOnlyList<TeacherAlias> aliases) =
            await LoadTeacherDirectoryAsync(context.SchoolYear, ct).ConfigureAwait(false);
        IReadOnlyList<SubjectAlias> subjectAliases = _subjectAliasStore is not null
            ? await _subjectAliasStore.ListByCycleAsync(context.CycleCode, ct).ConfigureAwait(false)
            : [];
        var session = new ValidationSession(context, teachers, aliases, subjectAliases);
        ValidationState state = ValidateRows(rows, session);

        AddOtherCycleWarning(state);
        await AddReplacementWarningAsync(state, context, ct).ConfigureAwait(false);
        return CreateReview(rows, fileName, state);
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

    private static ValidationState ValidateRows(
        IReadOnlyList<ImportRow> rows,
        ValidationSession session)
    {
        var state = new ValidationState();
        foreach (ImportRow row in rows)
        {
            ValidateRow(row, session, state);
        }

        return state;
    }

    private static void ValidateRow(
        ImportRow row,
        ValidationSession session,
        ValidationState state)
    {
        if (SkipOtherCycle(row, session.Context, state))
        {
            return;
        }

        RecordSummaryInputs(row, session, state);
        ValidateSessionCycleRow(row, session, state);
    }

    private static void RecordSummaryInputs(
        ImportRow row,
        ValidationSession session,
        ValidationState state)
    {
        string teacherRaw = FetTimetableRowRules.ReadText(row, "teacher_raw");
        if (teacherRaw.Length > 0)
        {
            FetTeacherResolution resolution = ResolveTeacherName(teacherRaw, session);
            if (!state.SummaryTeachers.TryGetValue(resolution.IdentityKey, out FetTeacherResolution? current)
                || (current.MatchStatus != "cin" && resolution.MatchStatus == "cin"))
            {
                state.SummaryTeachers[resolution.IdentityKey] = resolution;
            }
        }

        string subject = FetTimetableRowRules.ReadText(row, "subject");
        if (subject.Length == 0)
        {
            subject = FetTimetableRowRules.ReadText(row, "subject_raw");
        }

        if (subject.Length > 0)
        {
            state.Subjects.Add(subject);
        }

        foreach (string className in FetTimetableRowRules.ExtractClasses(row))
        {
            state.Classes.Add(className);
        }
    }

    private static void ValidateSessionCycleRow(
        ImportRow row,
        ValidationSession session,
        ValidationState state)
    {
        WarnUnknownCycle(row, state);
        if (RejectInvalidPosition(row, state))
        {
            return;
        }

        ValidateTeacherSlot(row, session, state);
    }

    private static void ValidateTeacherSlot(
        ImportRow row,
        ValidationSession session,
        ValidationState state)
    {
        FetTeacherResolution? resolution = ResolveTeacher(row, session, state);
        if (resolution is null)
        {
            return;
        }

        AddTeacherWarningOnce(resolution, row.RowNumber, state);
        if (RejectConflict(row, resolution, state))
        {
            return;
        }

        AddUnknownSubjectWarning(row, state);
        AddUnmatchedSubjectWarning(row, session, state);
        CheckClassAndRoomDiagnostics(row, state);
        state.ValidRows++;
    }

    private static bool SkipOtherCycle(
        ImportRow row,
        ImportContext context,
        ValidationState state)
    {
        if (FetTimetableRowRules.IsInSessionCycle(row, context.CycleCode))
        {
            return false;
        }

        string cycle = FetTimetableRowRules.ReadText(row, "class_cycle");
        if (CycleCodes.IsKnown(cycle)
            && !string.Equals(cycle, context.CycleCode, StringComparison.OrdinalIgnoreCase)
            && state.SeenSkippedOtherCycles.Add(cycle))
        {
            state.SkippedOtherCycleCodes.Add(cycle);
        }

        state.SkippedOtherCycle++;
        return true;
    }

    private static void WarnUnknownCycle(ImportRow row, ValidationState state)
    {
        if (CycleCodes.IsKnown(FetTimetableRowRules.ReadText(row, "class_cycle")))
        {
            return;
        }

        string className = FetTimetableRowRules.ReadText(row, "class");
        if (!state.WarnedUnknownCycleClasses.Add(className))
        {
            return;
        }

        state.Warnings.Add(new RowReject(
            row.RowNumber,
            FetTimetableErrorCodes.ClassCycleUnknown,
            $"تعذر تحديد سلك القسم «{className}»؛ ستُحفظ الحصة في السلك النشط."));
    }

    private static bool RejectInvalidPosition(ImportRow row, ValidationState state)
    {
        if (RejectUnknownDay(row, state))
        {
            return true;
        }

        return RejectUnsupportedPosition(row, state);
    }

    private static bool RejectUnknownDay(ImportRow row, ValidationState state)
    {
        string day = FetTimetableRowRules.ReadText(row, "day_ar");
        if (FetTimetableRowRules.IsKnownDay(day))
        {
            return false;
        }

        state.Rejects.Add(new RowReject(
            row.RowNumber,
            FetTimetableErrorCodes.DayUnknown,
            $"اليوم «{day}» غير معروف."));
        return true;
    }

    private static bool RejectUnsupportedPosition(ImportRow row, ValidationState state)
    {
        string period = FetTimetableRowRules.ReadText(row, "period");
        string slot = FetTimetableRowRules.ReadText(row, "slot_key");
        if (FetTimetableRowRules.IsSupportedPosition(period, slot))
        {
            return false;
        }

        state.Rejects.Add(new RowReject(
            row.RowNumber,
            FetTimetableErrorCodes.HourOutOfRange,
            $"الفترة أو الحصة «{period}/{slot}» خارج الجدول المدعوم."));
        return true;
    }

    private static FetTeacherResolution? ResolveTeacher(
        ImportRow row,
        ValidationSession session,
        ValidationState state)
    {
        string teacherRaw = FetTimetableRowRules.ReadText(row, "teacher_raw");
        if (teacherRaw.Length == 0)
        {
            state.Rejects.Add(new RowReject(
                row.RowNumber,
                FetTimetableErrorCodes.ActivityNoTeacher,
                "النشاط لا يحتوي على أستاذ."));
            return null;
        }

        return ResolveTeacherName(teacherRaw, session);
    }

    private static FetTeacherResolution ResolveTeacherName(string teacherRaw, ValidationSession session)
    {
        if (!session.ResolutionsByRaw.TryGetValue(teacherRaw, out FetTeacherResolution? resolution))
        {
            resolution = FetTeacherResolver.Resolve(teacherRaw, session.Teachers, session.Aliases);
            session.ResolutionsByRaw[teacherRaw] = resolution;
        }

        return resolution;
    }

    private static void AddTeacherWarningOnce(
        FetTeacherResolution resolution,
        int rowNumber,
        ValidationState state)
    {
        if (resolution.IsMatched || !state.WarnedTeacherNames.Add(resolution.SourceName))
        {
            return;
        }

        state.Warnings.Add(CreateTeacherWarning(resolution, rowNumber));
    }

    private static RowReject CreateTeacherWarning(FetTeacherResolution resolution, int rowNumber) =>
        resolution.MatchStatus switch
        {
            "ambiguous" => new RowReject(
                rowNumber,
                FetTimetableErrorCodes.TeacherAmbiguous,
                $"اسم الأستاذ «{resolution.SourceName}» يطابق أكثر من أستاذ؛ لن تتم المطابقة تلقائياً."),
            "placeholder" => new RowReject(
                rowNumber,
                FetTimetableErrorCodes.TeacherPlaceholder,
                $"«{resolution.SourceName}» منصب شاغر، ولن تتم مطابقته بأستاذ."),
            _ => new RowReject(
                rowNumber,
                FetTimetableErrorCodes.TeacherUnmatched,
                $"تعذر مطابقة الأستاذ «{resolution.SourceName}»؛ ستُحفظ حصصه دون ربط بأستاذ."),
        };

    private static bool RejectConflict(
        ImportRow row,
        FetTeacherResolution resolution,
        ValidationState state)
    {
        string conflictKey = SlotConflictKey(row, resolution);
        if (state.ClaimedSlots.Add(conflictKey))
        {
            return false;
        }

        state.Rejects.Add(new RowReject(
            row.RowNumber,
            FetTimetableErrorCodes.SlotConflict,
            $"للأستاذ «{FetTimetableRowRules.ReadText(row, "teacher_raw")}» أكثر من حصة "
                + $"في {FetTimetableRowRules.ReadText(row, "day_ar")} "
                + $"{FetTimetableRowRules.ReadText(row, "period")} "
                + $"{FetTimetableRowRules.ReadText(row, "slot_key")}؛ تم الاحتفاظ بالأولى."));
        return true;
    }

    private static string SlotConflictKey(ImportRow row, FetTeacherResolution resolution) =>
        string.Join(
            '\u001F',
            resolution.IdentityKey,
            FetTimetableRowRules.ReadText(row, "day_ar"),
            FetTimetableRowRules.ReadText(row, "period").ToLowerInvariant(),
            FetTimetableRowRules.ReadText(row, "slot_key").ToUpperInvariant());

    private static void CheckClassAndRoomDiagnostics(ImportRow row, ValidationState state)
    {
        string day = FetTimetableRowRules.ReadText(row, "day_ar");
        string period = FetTimetableRowRules.ReadText(row, "period").ToLowerInvariant();
        string slot = FetTimetableRowRules.ReadText(row, "slot_key").ToUpperInvariant();
        string positionKey = $"{day}\u001F{period}\u001F{slot}";
        string activityId = FetTimetableRowRules.ReadText(row, "activity_id");

        // 1. Class / group overlap checks
        string students = FetTimetableRowRules.ReadText(row, "students_all");
        if (students.Length == 0)
        {
            students = FetTimetableRowRules.ReadText(row, "students");
        }

        IReadOnlyList<StudentGroupReference> groups = StudentGroupReference.ParseAll(students);
        if (!state.ClaimedGroupsByPosition.TryGetValue(positionKey, out var claimedGroups))
        {
            claimedGroups = [];
            state.ClaimedGroupsByPosition[positionKey] = claimedGroups;
        }

        bool classWarned = false;
        foreach (StudentGroupReference group in groups)
        {
            if (group.ClassName.Length == 0)
            {
                continue;
            }

            foreach (var claimed in claimedGroups)
            {
                bool sameJointActivity = !string.IsNullOrWhiteSpace(activityId)
                    && string.Equals(activityId, claimed.ActivityId, StringComparison.Ordinal);
                if (!sameJointActivity && group.Overlaps(claimed.Group))
                {
                    if (!classWarned)
                    {
                        state.Warnings.Add(new RowReject(
                            row.RowNumber,
                            FetTimetableErrorCodes.ClassOverlap,
                            $"تضارب في جدول القسم «{group.FormattedLabel}» في {day} {period} {slot}."));
                        classWarned = true;
                    }
                    break;
                }
            }

            claimedGroups.Add((group, activityId, row.RowNumber));
        }

        // 2. Room overlap checks
        string room = FetTimetableRowRules.ReadText(row, "room");
        RoomIdentity roomIdentity = RoomIdentity.Create(room);
        if (!roomIdentity.IsEmpty)
        {
            if (!state.ClaimedRoomsByPosition.TryGetValue(positionKey, out var claimedRooms))
            {
                claimedRooms = [];
                state.ClaimedRoomsByPosition[positionKey] = claimedRooms;
            }

            foreach (var claimed in claimedRooms)
            {
                bool sameJointActivity = !string.IsNullOrWhiteSpace(activityId)
                    && string.Equals(activityId, claimed.ActivityId, StringComparison.Ordinal);
                if (!sameJointActivity && roomIdentity.Matches(claimed.Room))
                {
                    state.Warnings.Add(new RowReject(
                        row.RowNumber,
                        FetTimetableErrorCodes.RoomOverlap,
                        $"تضارب في القاعة «{room}» في {day} {period} {slot}."));
                    break;
                }
            }

            claimedRooms.Add((roomIdentity, activityId, row.RowNumber));
        }
    }

    private static void AddUnknownSubjectWarning(ImportRow row, ValidationState state)
    {
        string subjectCode = FetTimetableRowRules.ReadText(row, "subject_raw");
        if (subjectCode.Length != 4 || subjectCode.Any(character => !char.IsAsciiDigit(character))
            || !string.Equals(
                subjectCode,
                FetTimetableRowRules.ReadText(row, "subject"),
                StringComparison.Ordinal)
            || !state.UnknownSubjectCodes.Add(subjectCode))
        {
            return;
        }

        state.Warnings.Add(new RowReject(
            row.RowNumber,
            FetTimetableErrorCodes.SubjectCodeUnknown,
            $"رمز المادة «{subjectCode}» غير معروف؛ سيبقى كما هو."));
    }

    private static void AddUnmatchedSubjectWarning(
        ImportRow row,
        ValidationSession session,
        ValidationState state)
    {
        string subject = FetTimetableRowRules.ReadText(row, "subject");
        string subjectRaw = FetTimetableRowRules.ReadText(row, "subject_raw");
        if (subject.Length == 0)
        {
            subject = subjectRaw;
        }

        if (subject.Length == 0)
        {
            return;
        }

        if (!session.SubjectResolutionsByRaw.TryGetValue(subject, out FetSubjectResolution? res))
        {
            res = FetSubjectResolver.Resolve(subject, subjectRaw, session.SubjectAliases);
            session.SubjectResolutionsByRaw[subject] = res;
        }

        if (!res.IsMatched && state.WarnedSubjectNames.Add(subject))
        {
            state.Warnings.Add(new RowReject(
                row.RowNumber,
                FetTimetableErrorCodes.SubjectUnmatched,
                $"تعذر مطابقة المادة «{subject}»؛ يرجى مطابقتها في الخطوة 1."));
        }
    }

    private static void AddOtherCycleWarning(ValidationState state)
    {
        if (state.SkippedOtherCycle > 0)
        {
            state.Warnings.Add(new RowReject(
                0,
                FetTimetableErrorCodes.OtherCycleSkipped,
                $"تم تجاهل {state.SkippedOtherCycle} حصة تخص سلكاً آخر؛ بدّل السلك ثم أعد استيراد الملف."));
        }
    }

    private async Task AddReplacementWarningAsync(
        ValidationState state,
        ImportContext context,
        CancellationToken ct)
    {
        TimetableDataRow? existingTimetable = await _timetableStore
            .GetAsync(context.SchoolYear, context.CycleCode, ct)
            .ConfigureAwait(false);
        if (existingTimetable is null)
        {
            return;
        }

        state.Warnings.Add(new RowReject(
            0,
            FetTimetableErrorCodes.ReplacesExisting,
            "يوجد جدول محفوظ لهذا العام والسلك؛ سيُستبدل عند التأكيد."));
    }

    private ImportReviewReport CreateReview(
        IReadOnlyList<ImportRow> rows,
        string fileName,
        ValidationState state) =>
        new(
            Kind,
            fileName,
            rows.Count,
            state.ValidRows,
            state.Rejects,
            state.UnknownSubjectCodes.Order(StringComparer.Ordinal).ToArray(),
            CanCommit: state.ValidRows > 0)
        {
            Warnings = state.Warnings,
            FetSummary = CreateSummary(state),
        };

    private static FetTimetableSummary CreateSummary(ValidationState state)
    {
        int matchedByCin = 0;
        int matchedByName = 0;
        int ambiguous = 0;
        int unmatched = 0;
        int placeholders = 0;

        foreach (FetTeacherResolution teacher in state.SummaryTeachers.Values)
        {
            if (teacher.MatchStatus == "cin")
            {
                matchedByCin++;
            }
            else if (teacher.IsMatched)
            {
                matchedByName++;
            }
            else if (teacher.MatchStatus == "ambiguous")
            {
                ambiguous++;
            }
            else if (teacher.MatchStatus == "unmatched")
            {
                unmatched++;
            }
            else if (teacher.MatchStatus == "placeholder")
            {
                placeholders++;
            }
        }

        return new FetTimetableSummary
        {
            TotalTeachers = state.SummaryTeachers.Count,
            MatchedByCin = matchedByCin,
            MatchedByName = matchedByName,
            Ambiguous = ambiguous,
            Unmatched = unmatched,
            Placeholders = placeholders,
            KeptSlots = state.ValidRows,
            SkippedOtherCycleSlots = state.SkippedOtherCycle,
            SkippedOtherCycleCodes = state.SkippedOtherCycleCodes.ToArray(),
            Subjects = state.Subjects.Order(StringComparer.Ordinal).ToArray(),
            Classes = state.Classes.Order(StringComparer.Ordinal).ToArray(),
        };
    }

    private sealed class ValidationSession(
        ImportContext context,
        IReadOnlyList<Teacher> teachers,
        IReadOnlyList<TeacherAlias> aliases,
        IReadOnlyList<SubjectAlias> subjectAliases)
    {
        public ImportContext Context { get; } = context;
        public IReadOnlyList<Teacher> Teachers { get; } = teachers;
        public IReadOnlyList<TeacherAlias> Aliases { get; } = aliases;
        public IReadOnlyList<SubjectAlias> SubjectAliases { get; } = subjectAliases;
        public Dictionary<string, FetTeacherResolution> ResolutionsByRaw { get; } =
            new(StringComparer.Ordinal);
        public Dictionary<string, FetSubjectResolution> SubjectResolutionsByRaw { get; } =
            new(StringComparer.Ordinal);
    }

    private sealed class ValidationState
    {
        public List<RowReject> Rejects { get; } = [];
        public List<RowReject> Warnings { get; } = [];
        public HashSet<string> WarnedTeacherNames { get; } = new(StringComparer.Ordinal);
        public HashSet<string> WarnedSubjectNames { get; } = new(StringComparer.Ordinal);
        public HashSet<string> WarnedUnknownCycleClasses { get; } = new(StringComparer.Ordinal);
        public HashSet<string> UnknownSubjectCodes { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, FetTeacherResolution> SummaryTeachers { get; } =
            new(StringComparer.Ordinal);
        public HashSet<string> Subjects { get; } = new(StringComparer.Ordinal);
        public HashSet<string> Classes { get; } = new(StringComparer.Ordinal);
        public HashSet<string> ClaimedSlots { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, List<(StudentGroupReference Group, string ActivityId, int RowNumber)>> ClaimedGroupsByPosition { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, List<(RoomIdentity Room, string ActivityId, int RowNumber)>> ClaimedRoomsByPosition { get; } = new(StringComparer.Ordinal);
        public List<string> SkippedOtherCycleCodes { get; } = [];
        public HashSet<string> SeenSkippedOtherCycles { get; } = new(StringComparer.OrdinalIgnoreCase);
        public int SkippedOtherCycle { get; set; }
        public int ValidRows { get; set; }
    }
}
