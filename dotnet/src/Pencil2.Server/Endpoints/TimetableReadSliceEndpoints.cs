using System.Data;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Primitives;
using Pencil2.Application.Auth;
using Pencil2.Application.Timetable;
using Pencil2.Contracts;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Security;

namespace Pencil2.Server.Endpoints;

/// <summary>
/// Bounded Phase 3 read-only timetable screen endpoint returning scoped activities
/// for a selected section, teacher, or room in a single screen-level request.
/// Parent wires this via <c>app.MapTimetableReadSliceEndpoints()</c> in <c>Program.cs</c>.
/// </summary>
public static class TimetableReadSliceEndpoints
{
    public const string TimetablePageKey = "timetable";
    public const string TimetableTeachersPageKey = "timetable-teachers";
    public const string TimetableStudentsPageKey = "timetable-students";
    public const string TimetableRoomsPageKey = "timetable-rooms";

    private static readonly StringComparer SectionCodeComparer = StringComparer.Create(
        CultureInfo.InvariantCulture,
        CompareOptions.IgnoreCase | CompareOptions.NumericOrdering);

    /// <summary>Maps <c>GET /api/v1/timetable/screen</c>.</summary>
    public static RouteGroupBuilder MapTimetableReadSliceEndpoints(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        RouteGroupBuilder group = app.MapGroup("/api/v1/timetable");
        group.MapGet("/screen", GetTimetableScreenAsync);
        return group;
    }

    private static async Task<IResult> GetTimetableScreenAsync(
        HttpContext httpContext,
        string? schoolYear,
        string? viewKind,
        string? key,
        bool? autoSelect,
        ServerRequestContextAccessor requestContextAccessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        CancellationToken ct)
    {
        if (!TryResolveScope(httpContext, requestContextAccessor, schoolYear, out string cycleCode, out string resolvedYear, out string role, out IResult? scopeError))
        {
            return scopeError!;
        }

        if (!TryNormalizeViewKind(viewKind, out string normalizedViewKind))
        {
            return BadRequest(httpContext, "INVALID_VIEW_KIND", "The viewKind query parameter must be 'section', 'teacher', or 'room'.");
        }

        await ServerPageAccessGuard.RequirePageAccessAsync(
            dbFactory, role, TimetablePageKey, ct).ConfigureAwait(false);

        string subPageKey = normalizedViewKind switch
        {
            TimetableReadScopeKinds.Teacher => TimetableTeachersPageKey,
            TimetableReadScopeKinds.Room => TimetableRoomsPageKey,
            _ => TimetableStudentsPageKey,
        };
        await ServerPageAccessGuard.RequirePageAccessAsync(
            dbFactory, role, subPageKey, ct).ConfigureAwait(false);

        TimetableDataRow? row;
        await using (Pencil2DbContext db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false))
        {
            IsolationLevel isolation = db.Database.IsNpgsql() ? IsolationLevel.RepeatableRead : IsolationLevel.Unspecified;
            await using IDbContextTransaction tx = isolation == IsolationLevel.Unspecified
                ? await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false)
                : await db.Database.BeginTransactionAsync(isolation, ct).ConfigureAwait(false);

            row = await db.TimetableData
                .AsNoTracking()
                .FirstOrDefaultAsync(r => r.SchoolYear == resolvedYear && r.CycleCode == cycleCode, ct)
                .ConfigureAwait(false);

            await tx.CommitAsync(ct).ConfigureAwait(false);
        }

        string? requestedKey = string.IsNullOrWhiteSpace(key) ? null : key.Trim();

        if (row is null
            || string.IsNullOrWhiteSpace(row.DataJson)
            || !TimetableDocumentCodec.TryDecode(row.DataJson, out TimetableDocument? doc, out _)
            || doc is null)
        {
            return Results.Ok(new TimetableReadScreenResponse(
                CycleCode: cycleCode,
                SchoolYear: resolvedYear,
                ViewKind: normalizedViewKind,
                RequestedKey: requestedKey,
                ResolvedKey: null,
                HasTimetable: false,
                Revision: row?.Revision ?? 0,
                GenerationId: row?.GenerationId,
                TotalTeacherCount: 0,
                TotalSubjectCount: 0,
                TotalClassCount: 0,
                AvailableSubjects: [],
                AvailableSections: [],
                AvailableTeachers: [],
                Activities: []));
        }

        TimetableReadScreenResponse response = BuildScreenResponse(
            doc,
            cycleCode,
            resolvedYear,
            normalizedViewKind,
            requestedKey,
            autoSelect == true,
            row.Revision,
            row.GenerationId);

        return Results.Ok(response);
    }

    private static TimetableReadScreenResponse BuildScreenResponse(
        TimetableDocument doc,
        string cycleCode,
        string schoolYear,
        string viewKind,
        string? requestedKey,
        bool autoSelect,
        int revision,
        string? generationId)
    {
        List<TimetableSectionOptionDto> availableSections = BuildSectionOptions(doc);
        List<TimetableTeacherOptionDto> availableTeachers = BuildTeacherOptions(doc);
        IReadOnlyList<TimetableRoomOptionDto> availableRooms = viewKind == TimetableReadScopeKinds.Room
            ? BuildRoomOptions(doc)
            : [];
        string[] availableSubjects = doc.Subjects.Count > 0
            ? doc.Subjects
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(s => s.Trim())
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal)
                .ToArray()
            : doc.Activities
                .Select(a => a.Subject.SubjectName)
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal)
                .ToArray();

        int totalTeacherCount = doc.TeacherMetaByKey.Count > 0
            ? doc.TeacherMetaByKey.Count
            : doc.Activities.Select(a => a.TeacherKey).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        int totalSubjectCount = doc.Subjects.Count > 0
            ? doc.Subjects.Count
            : doc.Activities.Select(a => a.Subject.SubjectCode).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        int totalClassCount = doc.Classes.Count > 0
            ? doc.Classes.Count
            : doc.Activities.SelectMany(a => a.Classes).Distinct(StringComparer.OrdinalIgnoreCase).Count();

        string? resolvedKey = ResolveSelectedKey(
            viewKind,
            requestedKey,
            autoSelect,
            availableTeachers,
            availableRooms);

        IReadOnlyList<ScopedTimetableActivityDto> activities = string.IsNullOrWhiteSpace(resolvedKey)
            ? []
            : ProjectScopedActivities(doc, viewKind, resolvedKey);

        bool hasTimetable = doc.Activities.Count > 0 || doc.Timetables.Count > 0;

        return new TimetableReadScreenResponse(
            CycleCode: cycleCode,
            SchoolYear: schoolYear,
            ViewKind: viewKind,
            RequestedKey: requestedKey,
            ResolvedKey: resolvedKey,
            HasTimetable: hasTimetable,
            Revision: revision,
            GenerationId: generationId,
            TotalTeacherCount: totalTeacherCount,
            TotalSubjectCount: totalSubjectCount,
            TotalClassCount: totalClassCount,
            AvailableSubjects: availableSubjects,
            AvailableSections: availableSections,
            AvailableTeachers: availableTeachers,
            Activities: activities)
        {
            AvailableRooms = availableRooms,
        };
    }

    private static string? ResolveSelectedKey(
        string viewKind,
        string? requestedKey,
        bool autoSelect,
        List<TimetableTeacherOptionDto> availableTeachers,
        IReadOnlyList<TimetableRoomOptionDto> availableRooms)
    {
        if (string.Equals(viewKind, TimetableReadScopeKinds.Room, StringComparison.Ordinal))
        {
            if (requestedKey is null)
            {
                return autoSelect && availableRooms.Count > 0
                    ? availableRooms[0].Key
                    : null;
            }

            string normalizedRequestedKey = RoomIdentity.NormalizeRoomKey(requestedKey);
            TimetableRoomOptionDto? matchedRoom = availableRooms.FirstOrDefault(r =>
                string.Equals(r.Key, normalizedRequestedKey, StringComparison.Ordinal));
            return matchedRoom?.Key;
        }

        if (requestedKey is null
            && autoSelect
            && string.Equals(viewKind, TimetableReadScopeKinds.Teacher, StringComparison.Ordinal)
            && availableTeachers.Count > 0)
        {
            return availableTeachers[0].Key;
        }

        return requestedKey;
    }

    private static List<TimetableRoomOptionDto> BuildRoomOptions(TimetableDocument doc) =>
        doc.Activities
            .Select(activity => activity.Room)
            .Where(room => !room.IsEmpty)
            .GroupBy(room => room.NormalizedKey, StringComparer.Ordinal)
            .Select(rooms => new TimetableRoomOptionDto(
                rooms.Key,
                rooms.Select(room => room.OriginalLabel.Trim()).Order(StringComparer.Ordinal).First()))
            .OrderBy(room => room.Label, SectionCodeComparer)
            .ThenBy(room => room.Label, StringComparer.Ordinal)
            .ThenBy(room => room.Key, StringComparer.Ordinal)
            .ToList();

    private static List<TimetableSectionOptionDto> BuildSectionOptions(TimetableDocument doc) =>
        doc.Classes
            .Select(label => StudentGroupReference.Parse(label).ClassName)
            .Select(section => doc.ResolveSectionCode(section) ?? section)
            .Concat(doc.Activities.SelectMany(activity => activity.Classes))
            .Where(section => !string.IsNullOrWhiteSpace(section))
            .Select(section => section.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(SectionCodeComparer)
            .Select(section => new TimetableSectionOptionDto(section, ExtractLevel(section)))
            .ToList();

    private static List<TimetableTeacherOptionDto> BuildTeacherOptions(TimetableDocument doc)
    {
        Dictionary<string, TeacherIdentity> teachersByKey = new(StringComparer.OrdinalIgnoreCase);

        foreach (TimetableTeacherMeta meta in doc.Teachers)
        {
            teachersByKey[meta.Key] = doc.ResolveTeacher(meta.Key);
        }

        foreach (KeyValuePair<string, TimetableTeacherMeta> kvp in doc.TeacherMetaByKey)
        {
            teachersByKey[kvp.Key] = doc.ResolveTeacher(kvp.Key);
        }

        foreach (TimetableActivity act in doc.Activities)
        {
            if (!teachersByKey.ContainsKey(act.TeacherKey))
            {
                teachersByKey[act.TeacherKey] = act.Teacher ?? doc.ResolveTeacher(act.TeacherKey);
            }
        }

        ILookup<string, TimetableActivity> activitiesByTeacher =
            doc.Activities.ToLookup(activity => activity.TeacherKey, StringComparer.OrdinalIgnoreCase);

        return teachersByKey.Values
            .OrderBy(t => t.GetSafeDisplayName(), StringComparer.Ordinal)
            .Select(t =>
            {
                TimetableActivity[] teacherActs = activitiesByTeacher[t.TeacherKey].ToArray();
                string assignedSections = string.Join(
                    " + ",
                    teacherActs
                        .SelectMany(lesson => lesson.Classes)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .Order(StringComparer.OrdinalIgnoreCase));
                string[] subjectNames = teacherActs
                    .Select(a => a.Subject.SubjectName)
                    .Where(s => !string.IsNullOrWhiteSpace(s))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Order(StringComparer.Ordinal)
                    .ToArray();
                string[] subjectCodes = teacherActs
                    .Select(a => a.Subject.SubjectCode)
                    .Where(s => !string.IsNullOrWhiteSpace(s))
                    .Select(s => s!)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Order(StringComparer.Ordinal)
                    .ToArray();

                return new TimetableTeacherOptionDto(
                    Key: t.TeacherKey,
                    SafeDisplayName: t.GetSafeDisplayName(),
                    DisplayName: t.DisplayName,
                    TeacherId: t.TeacherId,
                    AssignedSections: assignedSections,
                    SubjectNames: subjectNames,
                    SubjectCodes: subjectCodes);
            })
            .ToList();
    }

    private static List<ScopedTimetableActivityDto> ProjectScopedActivities(
        TimetableDocument doc,
        string viewKind,
        string key)
    {
        string trimmedKey = key.Trim();
        bool isTeacherView = string.Equals(viewKind, TimetableReadScopeKinds.Teacher, StringComparison.Ordinal);
        bool isRoomView = string.Equals(viewKind, TimetableReadScopeKinds.Room, StringComparison.Ordinal);
        string? resolvedSectionCode = !isTeacherView && !isRoomView ? doc.ResolveSectionCode(trimmedKey) : null;

        IEnumerable<TimetableActivity> matched = viewKind switch
        {
            TimetableReadScopeKinds.Teacher => doc.Activities.Where(a => MatchesTeacher(doc, a, trimmedKey)),
            TimetableReadScopeKinds.Room => doc.Activities.Where(a =>
                string.Equals(a.Room.NormalizedKey, key, StringComparison.Ordinal)),
            _ => doc.Activities.Where(a => MatchesSection(a, trimmedKey, resolvedSectionCode)),
        };

        HashSet<int> matchedTeacherIds = [];
        List<ScopedTimetableActivityDto> projected = [];

        foreach (TimetableActivity activity in matched)
        {
            TeacherIdentity resolvedTeacher = activity.Teacher ?? doc.ResolveTeacher(activity.TeacherKey);
            if (isTeacherView && resolvedTeacher.TeacherId is > 0 and var teacherId)
            {
                matchedTeacherIds.Add(teacherId);
            }

            int dayIndex = TimetableDays.DayIndex(activity.Span.Day);
            if (dayIndex < 0 || dayIndex > 5)
            {
                continue;
            }

            IReadOnlyList<StudentGroupReference> matchedGroups = isTeacherView || isRoomView
                ? activity.StudentGroups
                : activity.StudentGroups
                    .Where(g => MatchesStudentGroup(g, trimmedKey, resolvedSectionCode))
                    .ToList();

            IReadOnlyList<string>? jointSections = activity.StudentGroups.Count > 1
                ? activity.StudentGroups.Select(g => g.FormattedLabel).ToArray()
                : null;

            projected.Add(new ScopedTimetableActivityDto(
                ActivityId: activity.Id,
                TeacherKey: activity.TeacherKey,
                TeacherId: resolvedTeacher.TeacherId,
                TeacherDisplayName: resolvedTeacher.GetSafeDisplayName(),
                SubjectCode: activity.Subject.SubjectCode,
                SubjectName: activity.Subject.SubjectName,
                StudentsLabel: activity.StudentsLabel,
                StudentGroups: activity.StudentGroups.Select(ToGroupDto).ToArray(),
                MatchedStudentGroups: matchedGroups.Select(ToGroupDto).ToArray(),
                JointSections: jointSections,
                RoomLabel: activity.Room.IsEmpty ? null : activity.Room.OriginalLabel,
                Day: activity.Span.Day,
                DayIndex: dayIndex,
                Period: activity.Span.Period == DayPeriod.Morning ? nameof(DayPeriod.Morning) : nameof(DayPeriod.Afternoon),
                StartSlot: activity.Span.StartSlot,
                StartPeriodIndex: activity.Span.StartPeriodIndex,
                Duration: activity.Span.Duration,
                SourceActivityId: activity.SourceMetadata.HasSourceActivityId
                    ? activity.SourceMetadata.SourceActivityId
                    : null));
        }

        if (isTeacherView && matchedTeacherIds.Count > 1)
        {
            return [];
        }

        return projected;
    }

    private static bool MatchesTeacher(TimetableDocument doc, TimetableActivity activity, string trimmedKey)
    {
        TeacherIdentity? teacher = activity.Teacher ?? doc.ResolveTeacher(activity.TeacherKey);
        return string.Equals(activity.TeacherKey, trimmedKey, StringComparison.OrdinalIgnoreCase)
            || (teacher is not null && (
                string.Equals(teacher.TeacherKey, trimmedKey, StringComparison.OrdinalIgnoreCase)
                || string.Equals(teacher.DisplayName, trimmedKey, StringComparison.OrdinalIgnoreCase)
                || string.Equals(teacher.TeacherName, trimmedKey, StringComparison.OrdinalIgnoreCase)
                || string.Equals(teacher.SourceName, trimmedKey, StringComparison.OrdinalIgnoreCase)
                || string.Equals(teacher.SourceDisplayName, trimmedKey, StringComparison.OrdinalIgnoreCase)
                || (teacher.TeacherId.HasValue
                    && string.Equals(teacher.TeacherId.Value.ToString(CultureInfo.InvariantCulture), trimmedKey, StringComparison.Ordinal))));
    }

    private static bool MatchesSection(TimetableActivity activity, string trimmedKey, string? resolvedSectionCode) =>
        activity.Classes.Any(c =>
            string.Equals(c, trimmedKey, StringComparison.OrdinalIgnoreCase)
            || (!string.IsNullOrWhiteSpace(resolvedSectionCode) && string.Equals(c, resolvedSectionCode, StringComparison.OrdinalIgnoreCase)))
        || activity.StudentGroups.Any(g => MatchesStudentGroup(g, trimmedKey, resolvedSectionCode))
        || string.Equals(activity.StudentsLabel, trimmedKey, StringComparison.OrdinalIgnoreCase);

    private static bool MatchesStudentGroup(StudentGroupReference group, string trimmedKey, string? resolvedSectionCode) =>
        string.Equals(group.ClassName, trimmedKey, StringComparison.OrdinalIgnoreCase)
        || string.Equals(group.FormattedLabel, trimmedKey, StringComparison.OrdinalIgnoreCase)
        || string.Equals(group.OriginalLabel, trimmedKey, StringComparison.OrdinalIgnoreCase)
        || (!string.IsNullOrWhiteSpace(resolvedSectionCode)
            && string.Equals(group.ClassName, resolvedSectionCode, StringComparison.OrdinalIgnoreCase));

    private static ScopedStudentGroupDto ToGroupDto(StudentGroupReference group) =>
        new(group.ClassName, group.Subgroup, group.FormattedLabel, group.OriginalLabel);

    private static string ExtractLevel(string className)
    {
        if (string.IsNullOrWhiteSpace(className))
        {
            return string.Empty;
        }

        int dash = className.IndexOfAny(['-', ' ', '_', '/']);
        return dash > 0 ? className[..dash].Trim() : className.Trim();
    }

    private static bool TryNormalizeViewKind(string? rawViewKind, out string normalizedViewKind)
    {
        if (string.IsNullOrWhiteSpace(rawViewKind))
        {
            normalizedViewKind = string.Empty;
            return false;
        }

        string trimmed = rawViewKind.Trim();
        if (string.Equals(trimmed, TimetableReadScopeKinds.Section, StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmed, "class", StringComparison.OrdinalIgnoreCase))
        {
            normalizedViewKind = TimetableReadScopeKinds.Section;
            return true;
        }

        if (string.Equals(trimmed, TimetableReadScopeKinds.Teacher, StringComparison.OrdinalIgnoreCase))
        {
            normalizedViewKind = TimetableReadScopeKinds.Teacher;
            return true;
        }

        if (string.Equals(trimmed, TimetableReadScopeKinds.Room, StringComparison.OrdinalIgnoreCase))
        {
            normalizedViewKind = TimetableReadScopeKinds.Room;
            return true;
        }

        normalizedViewKind = string.Empty;
        return false;
    }

    private static bool TryResolveScope(
        HttpContext httpContext,
        ServerRequestContextAccessor accessor,
        string? requestedSchoolYear,
        out string cycleCode,
        out string schoolYear,
        out string role,
        out IResult? error)
    {
        ServerRequestContext? context = accessor.Current;
        if (context is null)
        {
            throw new AuthorizationException(AuthorizationErrorCodes.AuthRequired, "Authentication is required.");
        }

        if (!HasNonWhitespaceHeader(httpContext.Request.Headers, Pencil2HttpHeaders.CycleCode)
            || string.IsNullOrWhiteSpace(context.ActiveCycleCode))
        {
            throw new AuthorizationException(
                AuthorizationErrorCodes.CycleRequired,
                "An explicit active education cycle is required.");
        }

        if (string.IsNullOrWhiteSpace(context.SelectedSchoolYear))
        {
            cycleCode = string.Empty;
            schoolYear = string.Empty;
            role = string.Empty;
            error = BadRequest(httpContext, "SCHOOL_YEAR_REQUIRED", "The session school year (X-School-Year) is required.");
            return false;
        }

        string sessionYear = context.SelectedSchoolYear.Trim();
        string resolvedYear = string.IsNullOrWhiteSpace(requestedSchoolYear)
            ? sessionYear
            : requestedSchoolYear.Trim();
        if (!string.Equals(resolvedYear, sessionYear, StringComparison.Ordinal))
        {
            cycleCode = string.Empty;
            schoolYear = string.Empty;
            role = string.Empty;
            error = BadRequest(
                httpContext,
                "SESSION_SCHOOL_YEAR_MISMATCH",
                "The requested school year must match the session school year.");
            return false;
        }

        cycleCode = context.ActiveCycleCode.Trim();
        schoolYear = resolvedYear;
        role = context.Session.Role;
        error = null;
        return true;
    }

    private static bool HasNonWhitespaceHeader(IHeaderDictionary headers, string headerName)
    {
        if (!headers.TryGetValue(headerName, out StringValues values))
        {
            return false;
        }

        for (int i = 0; i < values.Count; i++)
        {
            if (!string.IsNullOrWhiteSpace(values[i]))
            {
                return true;
            }
        }

        return false;
    }

    private static IResult BadRequest(HttpContext httpContext, string code, string message) =>
        Results.BadRequest(new ApiErrorResponse(code, message, "Validation", httpContext.TraceIdentifier));
}
