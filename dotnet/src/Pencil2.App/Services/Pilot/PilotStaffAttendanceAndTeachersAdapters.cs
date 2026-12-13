using Pencil2.Application.Staff;
using Pencil2.Application.Teachers;
using Pencil2.Contracts;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Staff;
using Pencil2.Domain.Teachers;

namespace Pencil2.App.Services.Pilot;

/// <summary>
/// Full server-backed <see cref="IStaffAttendanceService"/> routing queries, stats, timetable impact previews,
/// and idempotent saves/updates/deletes over HTTPS to PostgreSQL without ever touching SQLite.
/// </summary>
public sealed class PilotStaffAttendanceService(
    PilotSessionState sessionState,
    PilotIdempotentOperationRunner operations) : IStaffAttendanceService
{
    private readonly PilotSessionState _sessionState = sessionState ?? throw new ArgumentNullException(nameof(sessionState));
    private readonly PilotIdempotentOperationRunner _operations = operations ?? throw new ArgumentNullException(nameof(operations));

    public Task<StaffAttendanceSaveOutcome> SaveAsync(StaffAttendanceSaveRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        PilotSessionState.RequestScope scope = _sessionState.CaptureScope();
        return _operations.ExecuteAsync(
            "staff.attendance.save",
            scope.CycleCode ?? string.Empty,
            scope.SchoolYear ?? string.Empty,
            request,
            (operationId, token) => _sessionState.ExecuteAsync(
                scope, (client, innerCt) => client.SaveStaffAttendanceAsync(request, operationId, innerCt), token),
            ct);
    }

    public Task UpdateAsync(StaffAttendanceSaveRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        PilotSessionState.RequestScope scope = _sessionState.CaptureScope();
        return _operations.ExecuteAsync(
            "staff.attendance.update",
            scope.CycleCode ?? string.Empty,
            scope.SchoolYear ?? string.Empty,
            request,
            (operationId, token) => _sessionState.ExecuteAsync(
                scope, (client, innerCt) => client.UpdateStaffAttendanceAsync(request, operationId, innerCt), token),
            ct);
    }

    public Task DeleteAsync(int id, CancellationToken ct = default)
    {
        PilotSessionState.RequestScope scope = _sessionState.CaptureScope();
        return _operations.ExecuteAsync(
            "staff.attendance.delete",
            scope.CycleCode ?? string.Empty,
            scope.SchoolYear ?? string.Empty,
            new { id },
            (operationId, token) => _sessionState.ExecuteAsync(
                scope, (client, innerCt) => client.DeleteStaffAttendanceAsync(id, operationId, innerCt), token),
            ct);
    }

    public Task<StaffAttendancePage> QueryAsync(StaffAttendanceEntryFilter filter, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        return _sessionState.ExecuteAsync(
            _sessionState.CaptureScope(),
            (client, token) => client.QueryStaffAttendanceAsync(filter, token),
            ct);
    }

    public Task<StaffAttendanceMonthStats> GetStatsAsync(CancellationToken ct = default) =>
        _sessionState.ExecuteAsync(
            _sessionState.CaptureScope(),
            static (client, token) => client.GetStaffAttendanceStatsAsync(token),
            ct);

    public Task<IReadOnlyList<StaffTeacherOption>> GetTeacherOptionsAsync(string? subject, CancellationToken ct = default) =>
        _sessionState.ExecuteAsync(
            _sessionState.CaptureScope(),
            (client, token) => client.GetStaffAttendanceTeacherOptionsAsync(subject, token),
            ct);

    public Task<IReadOnlyList<string>> GetSubjectOptionsAsync(CancellationToken ct = default) =>
        _sessionState.ExecuteAsync(
            _sessionState.CaptureScope(),
            static (client, token) => client.GetStaffAttendanceSubjectOptionsAsync(token),
            ct);

    public Task<bool> HasTimetableDataAsync(CancellationToken ct = default) =>
        _sessionState.ExecuteAsync(
            _sessionState.CaptureScope(),
            static (client, token) => client.GetStaffAttendanceHasTimetableAsync(token),
            ct);

    public Task<IReadOnlyList<string>> GetAffectedSectionsAsync(
        int? teacherId, string teacherName, DateOnly day, AbsencePeriod period, CancellationToken ct = default) =>
        _sessionState.ExecuteAsync(
            _sessionState.CaptureScope(),
            (client, token) => client.GetStaffAttendanceAffectedSectionsAsync(
                new StaffAttendanceScheduleQueryRequest(teacherId, teacherName, day, period), token),
            ct);

    public Task<IReadOnlyList<string>> GetScheduleAsync(
        int? teacherId, string teacherName, DateOnly day, AbsencePeriod period, CancellationToken ct = default) =>
        _sessionState.ExecuteAsync(
            _sessionState.CaptureScope(),
            (client, token) => client.GetStaffAttendanceScheduleAsync(
                new StaffAttendanceScheduleQueryRequest(teacherId, teacherName, day, period), token),
            ct);

    public Task<IReadOnlyList<DateOnly>> GetSchedulableDatesAsync(
        int? teacherId, string teacherName, DateOnly from, DateOnly through, AbsencePeriod period, CancellationToken ct = default) =>
        _sessionState.ExecuteAsync(
            _sessionState.CaptureScope(),
            (client, token) => client.GetStaffAttendanceSchedulableDatesAsync(
                new StaffAttendanceRangeQueryRequest(teacherId, teacherName, from, through, period), token),
            ct);

    public Task<StaffAbsenceImpact> PreviewAbsenceImpactAsync(
        int? teacherId, string teacherName, DateOnly from, DateOnly through, AbsencePeriod period, CancellationToken ct = default) =>
        _sessionState.ExecuteAsync(
            _sessionState.CaptureScope(),
            (client, token) => client.PreviewStaffAbsenceImpactAsync(
                new StaffAttendanceRangeQueryRequest(teacherId, teacherName, from, through, period), token),
            ct);
}

/// <summary>
/// Full server-backed <see cref="ITeacherRepository"/> routing teacher CRUD over HTTPS to PostgreSQL.
/// </summary>
public sealed class PilotTeacherRepository(
    PilotSessionState sessionState,
    PilotIdempotentOperationRunner operations) : ITeacherRepository
{
    private readonly PilotSessionState _sessionState = sessionState ?? throw new ArgumentNullException(nameof(sessionState));
    private readonly PilotIdempotentOperationRunner _operations = operations ?? throw new ArgumentNullException(nameof(operations));

    public bool IsRemote => true;

    public IReadOnlyList<Teacher> List(string schoolYear, CancellationToken ct = default) =>
        RunSync(() =>
        {
            PilotSessionState.RequestScope scope = PilotAcademicScope.Capture(_sessionState, schoolYear);
            return _sessionState.ExecuteAsync(scope, (client, token) => client.ListTeachersRawAsync(schoolYear, token), ct);
        }, ct);

    public IReadOnlyList<Teacher> ListActiveForCycle(string schoolYear, string cycleCode, CancellationToken ct = default) =>
        RunSync(() =>
        {
            PilotSessionState.RequestScope scope = PilotAcademicScope.Capture(_sessionState, schoolYear, cycleCode);
            return _sessionState.ExecuteAsync(scope, (client, token) => client.ListActiveTeachersForCycleAsync(schoolYear, token), ct);
        }, ct);

    public Teacher? Find(int id, CancellationToken ct = default) =>
        RunSync(() =>
            _sessionState.ExecuteAsync(_sessionState.CaptureScope(), (client, token) => client.FindTeacherByIdAsync(id, token), ct), ct);

    public int Add(Teacher teacher, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(teacher);
        TeacherAddResponse response = RunSync(() =>
        {
            PilotSessionState.RequestScope scope = PilotAcademicScope.Capture(_sessionState, teacher.SchoolYear);
            return _operations.ExecuteAsync(
                "teachers.add",
                scope.CycleCode ?? string.Empty,
                teacher.SchoolYear,
                teacher,
                (operationId, token) => _sessionState.ExecuteAsync(
                    scope, (client, innerCt) => client.AddTeacherAsync(teacher, operationId, innerCt), token),
                ct);
        }, ct);
        teacher.Id = response.Id;
        return response.Id;
    }

    public void Update(Teacher teacher, CancellationToken ct = default) =>
        Update(teacher, expectedUpdatedAt: null, ct);

    public void Update(Teacher teacher, DateTime? expectedUpdatedAt, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(teacher);
        RunSync(async () =>
        {
            PilotSessionState.RequestScope scope = PilotAcademicScope.Capture(_sessionState, teacher.SchoolYear);
            TeacherUpdateRequest payload = new(teacher, expectedUpdatedAt);
            await _operations.ExecuteAsync(
                "teachers.update",
                scope.CycleCode ?? string.Empty,
                teacher.SchoolYear,
                payload,
                (operationId, token) => _sessionState.ExecuteAsync(
                    scope, (client, innerCt) => client.UpdateTeacherAsync(payload, operationId, innerCt), token),
                ct).ConfigureAwait(false);
            return true;
        }, ct);
    }

    public void SoftDelete(int id, CancellationToken ct = default)
    {
        RunSync(async () =>
        {
            PilotSessionState.RequestScope scope = _sessionState.CaptureScope();
            await _operations.ExecuteAsync(
                "teachers.delete",
                scope.CycleCode ?? string.Empty,
                scope.SchoolYear ?? string.Empty,
                new { id },
                (operationId, token) => _sessionState.ExecuteAsync(
                    scope, (client, innerCt) => client.SoftDeleteTeacherAsync(id, operationId, innerCt), token),
                ct).ConfigureAwait(false);
            return true;
        }, ct);
    }

    public int SoftDeleteByYear(string schoolYear, CancellationToken ct = default)
    {
        TeacherDeleteYearResponse response = RunSync(() =>
        {
            PilotSessionState.RequestScope scope = PilotAcademicScope.Capture(_sessionState, schoolYear);
            return _operations.ExecuteAsync(
                "teachers.delete-year",
                scope.CycleCode ?? string.Empty,
                schoolYear,
                schoolYear,
                (operationId, token) => _sessionState.ExecuteAsync(
                    scope, (client, innerCt) => client.SoftDeleteTeachersByYearAsync(schoolYear, operationId, innerCt), token),
                ct);
        }, ct);
        return response.DeletedCount;
    }

    private static T RunSync<T>(Func<Task<T>> work, CancellationToken ct) =>
        Task.Run(work, ct).GetAwaiter().GetResult();
}

public sealed class PilotTeacherRosterQuery(PilotSessionState sessionState) : ITeacherRosterQuery
{
    private readonly PilotSessionState _sessionState = sessionState ?? throw new ArgumentNullException(nameof(sessionState));

    public Task<IReadOnlyList<TeacherRosterSection>> ListSectionsAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        PilotSessionState.RequestScope scope = PilotAcademicScope.Capture(_sessionState, schoolYear, cycleCode);
        return _sessionState.ExecuteAsync(
            scope, (client, token) => client.ListTeacherRosterSectionsAsync(schoolYear, token), ct);
    }
}

public sealed class PilotTeacherProfileDetailsRepository(
    PilotSessionState sessionState,
    PilotIdempotentOperationRunner operations) : ITeacherProfileDetailsRepository
{
    private readonly PilotSessionState _sessionState = sessionState ?? throw new ArgumentNullException(nameof(sessionState));
    private readonly PilotIdempotentOperationRunner _operations = operations ?? throw new ArgumentNullException(nameof(operations));

    public Task<TeacherProfileDetailsSnapshot?> GetAsync(int teacherId, string schoolYear, CancellationToken ct = default)
    {
        PilotSessionState.RequestScope scope = PilotAcademicScope.Capture(_sessionState, schoolYear);
        return _sessionState.ExecuteAsync(
            scope, (client, token) => client.GetTeacherProfileDetailsAsync(teacherId, schoolYear, token), ct);
    }

    public Task<TeacherProfileDetailsSnapshot> SaveAsync(TeacherProfileSaveRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        PilotSessionState.RequestScope scope = PilotAcademicScope.Capture(_sessionState, request.SchoolYear);
        return _operations.ExecuteAsync(
            "teachers.profile.save",
            scope.CycleCode ?? string.Empty,
            request.SchoolYear,
            request,
            (operationId, token) => _sessionState.ExecuteAsync(
                scope, (client, innerCt) => client.SaveTeacherProfileDetailsAsync(request, operationId, innerCt), token),
            ct);
    }
}

public sealed class PilotAffiliationRepository(
    PilotSessionState sessionState,
    PilotIdempotentOperationRunner operations) : IAffiliationRepository
{
    private readonly PilotSessionState _sessionState = sessionState ?? throw new ArgumentNullException(nameof(sessionState));
    private readonly PilotIdempotentOperationRunner _operations = operations ?? throw new ArgumentNullException(nameof(operations));

    public Task<TeacherCycleAffiliation?> FindAsync(
        int teacherId, string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        PilotSessionState.RequestScope scope = PilotAcademicScope.Capture(_sessionState, schoolYear, cycleCode);
        return _sessionState.ExecuteAsync(
            scope, (client, token) => client.FindTeacherAffiliationAsync(teacherId, schoolYear, cycleCode, token), ct);
    }

    public Task<IReadOnlyList<TeacherCycleAffiliation>> ListForTeacherAsync(
        int teacherId, string schoolYear, CancellationToken ct = default)
    {
        PilotSessionState.RequestScope scope = PilotAcademicScope.Capture(_sessionState, schoolYear);
        return _sessionState.ExecuteAsync(
            scope, (client, token) => client.ListTeacherAffiliationsAsync(teacherId, schoolYear, token), ct);
    }

    public Task<Teacher?> FindTeacherAsync(int teacherId, CancellationToken ct = default) =>
        _sessionState.ExecuteAsync(
            _sessionState.CaptureScope(), (client, token) => client.FindTeacherByIdAsync(teacherId, token), ct);

    public async Task<bool> IsKnownCycleAsync(string cycleCode, CancellationToken ct = default)
    {
        AffiliationCycleStatusResponse status = await _sessionState.ExecuteAsync(
            _sessionState.CaptureScope(), (client, token) => client.GetAffiliationCycleStatusAsync(cycleCode, token), ct)
            .ConfigureAwait(false);
        return status.IsKnownCycle;
    }

    public async Task<bool> IsInstitutionCycleAsync(string cycleCode, CancellationToken ct = default)
    {
        AffiliationCycleStatusResponse status = await _sessionState.ExecuteAsync(
            _sessionState.CaptureScope(), (client, token) => client.GetAffiliationCycleStatusAsync(cycleCode, token), ct)
            .ConfigureAwait(false);
        return status.IsInstitutionCycle;
    }

    public Task UpsertAsync(TeacherCycleAffiliation affiliation, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(affiliation);
        PilotSessionState.RequestScope scope =
            PilotAcademicScope.Capture(_sessionState, affiliation.SchoolYear, affiliation.CycleCode);
        return _operations.ExecuteAsync(
            "teachers.affiliations.upsert",
            scope.CycleCode ?? string.Empty,
            affiliation.SchoolYear,
            affiliation,
            (operationId, token) => _sessionState.ExecuteAsync(
                scope, (client, innerCt) => client.UpsertTeacherAffiliationAsync(affiliation, operationId, innerCt), token),
            ct);
    }

    public Task DeleteManualAsync(int teacherId, string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        PilotSessionState.RequestScope scope =
            PilotAcademicScope.Capture(_sessionState, schoolYear, cycleCode);
        return _operations.ExecuteAsync(
            "teachers.affiliations.delete",
            scope.CycleCode ?? string.Empty,
            schoolYear,
            new { teacherId, schoolYear, cycleCode },
            (operationId, token) => _sessionState.ExecuteAsync(
                scope, (client, innerCt) => client.DeleteManualTeacherAffiliationAsync(teacherId, schoolYear, cycleCode, operationId, innerCt), token),
            ct);
    }

    public Task AuditAsync(
        string kind, int teacherId, string schoolYear, string source, IReadOnlyList<string> cycles, CancellationToken ct = default) =>
        _sessionState.ExecuteAsync(
            _sessionState.CaptureScope(),
            (client, token) => client.AuditTeacherAffiliationAsync(
                new AffiliationAuditRequest(kind, teacherId, schoolYear, source, cycles), token),
            ct);
}

public sealed class PilotAssignmentReviewRepository(
    PilotSessionState sessionState,
    PilotIdempotentOperationRunner operations) : IAssignmentReviewRepository
{
    private readonly PilotSessionState _sessionState = sessionState ?? throw new ArgumentNullException(nameof(sessionState));
    private readonly PilotIdempotentOperationRunner _operations = operations ?? throw new ArgumentNullException(nameof(operations));

    public Task<IReadOnlyList<AssignmentReviewRow>> ListForTeacherAsync(
        int teacherId, string schoolYear, CancellationToken ct = default)
    {
        PilotSessionState.RequestScope scope = PilotAcademicScope.Capture(_sessionState, schoolYear);
        return _sessionState.ExecuteAsync(
            scope, (client, token) => client.ListTeacherAssignmentsAsync(teacherId, schoolYear, token), ct);
    }

    public Task<IReadOnlyList<AssignmentReviewRow>> ListReviewQueueAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        PilotSessionState.RequestScope scope = PilotAcademicScope.Capture(_sessionState, schoolYear, cycleCode);
        return _sessionState.ExecuteAsync(
            scope, (client, token) => client.ListAssignmentReviewQueueAsync(schoolYear, token), ct);
    }

    public Task<AssignmentReviewRow?> FindAsync(int id, CancellationToken ct = default) =>
        _sessionState.ExecuteAsync(
            _sessionState.CaptureScope(), (client, token) => client.FindAssignmentReviewAsync(id, token), ct);

    public Task UpdateDecisionAsync(
        int id, string cycleCode, string confidence, string decisionSource,
        int? decidedByUserId, string decidedAt, bool isActive, CancellationToken ct = default)
    {
        PilotSessionState.RequestScope scope = _sessionState.CaptureScope();
        AssignmentUpdateDecisionRequest request = new(id, confidence, cycleCode);
        return _operations.ExecuteAsync(
            "teachers.assignments.decision",
            scope.CycleCode ?? string.Empty,
            scope.SchoolYear ?? string.Empty,
            request,
            (operationId, token) => _sessionState.ExecuteAsync(
                scope, (client, innerCt) => client.UpdateAssignmentDecisionAsync(request, operationId, innerCt), token),
            ct);
    }

    public Task<IReadOnlySet<int>> FindSuggestionTeachersInScopeAsync(
        IReadOnlyCollection<int> teacherIds, string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(teacherIds);
        // The desktop posts the batch. The server use case loads affiliations and rejects
        // out-of-scope teachers before it writes.
        throw new NotSupportedException("Teaching-assignment scope is checked by the server.");
    }

    public async Task<int> AddSuggestionsAsync(
        IReadOnlyList<TeacherTeachingAssignment> suggestions, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(suggestions);
        PilotSessionState.RequestScope scope = _sessionState.CaptureScope();
        AssignmentAddSuggestionsResponse response = await _operations.ExecuteAsync(
            "teachers.assignments.suggestions",
            scope.CycleCode ?? string.Empty,
            scope.SchoolYear ?? string.Empty,
            suggestions,
            (operationId, token) => _sessionState.ExecuteAsync(
                scope, (client, innerCt) => client.AddAssignmentSuggestionsAsync(suggestions, operationId, innerCt), token),
            ct).ConfigureAwait(false);
        return response.AddedCount;
    }
}
