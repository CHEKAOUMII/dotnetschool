using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Common;

namespace Pencil2.App.Services.Pilot;

/// <summary>
/// Single-round-trip screen read and idempotent save gateway for the Daily Absences screen in Pilot mode.
/// </summary>
public interface IPilotDailyAbsencesGateway
{
    Task<DailyAbsencesScreenResponse> LoadDailyScreenAsync(
        string schoolYear,
        string section,
        DateOnly absenceDate,
        CancellationToken ct = default);

    Task<SaveDailyAbsencesResponse> SaveDailyAbsencesAsync(
        SaveDailyAbsencesRequest request,
        CancellationToken ct = default);
}

public sealed class PilotDailyAbsencesGateway(
    PilotSessionState sessionState,
    PilotIdempotentOperationRunner idempotency,
    PilotHolidayProvider holidayProvider) : IPilotDailyAbsencesGateway
{
    public const string DailySaveOperationKey = "absences.daily-save";

    private readonly PilotSessionState _sessionState = sessionState ?? throw new ArgumentNullException(nameof(sessionState));
    private readonly PilotIdempotentOperationRunner _idempotency = idempotency ?? throw new ArgumentNullException(nameof(idempotency));
    private readonly PilotHolidayProvider _holidayProvider = holidayProvider ?? throw new ArgumentNullException(nameof(holidayProvider));

    public async Task<DailyAbsencesScreenResponse> LoadDailyScreenAsync(
        string schoolYear,
        string section,
        DateOnly absenceDate,
        CancellationToken ct = default)
    {
        DailyAbsencesScreenResponse screen = await _sessionState.ExecuteAsync(
            (client, token) => client.GetDailyAbsencesScreenAsync(schoolYear, section, absenceDate, token),
            ct).ConfigureAwait(false);

        if (screen.IsHoliday)
        {
            _holidayProvider.MarkHoliday(absenceDate, screen.HolidayName);
        }

        return screen;
    }

    public Task<SaveDailyAbsencesResponse> SaveDailyAbsencesAsync(
        SaveDailyAbsencesRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        PilotSessionState.RequestScope scope = _sessionState.CaptureScope();
        return _idempotency.ExecuteAsync(
            DailySaveOperationKey,
            scope.CycleCode ?? string.Empty,
            request.SchoolYear,
            new { request, scope.Token },
            (operationId, token) => _sessionState.ExecuteAsync(
                scope,
                (client, innerCt) => client.SaveDailyAbsencesAsync(request, operationId, innerCt),
                token),
            ct);
    }
}

/// <summary>
/// Server-backed <see cref="IAbsenceRepository"/> supporting daily absence reads/saves
/// and analytics reads while failing closed on unsupported local SQLite operations.
/// </summary>
public sealed class PilotAbsenceRepository(
    PilotSessionState sessionState,
    IPilotDailyAbsencesGateway dailyGateway,
    PilotIdempotentOperationRunner? idempotency = null) : IAbsenceRepository
{
    private readonly PilotSessionState _sessionState = sessionState ?? throw new ArgumentNullException(nameof(sessionState));
    private readonly IPilotDailyAbsencesGateway _dailyGateway = dailyGateway ?? throw new ArgumentNullException(nameof(dailyGateway));
    private readonly PilotIdempotentOperationRunner _idempotency = idempotency ?? new PilotIdempotentOperationRunner();

    public async Task<AbsenceAnalyticsDto> GetAnalyticsAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        PilotSessionState.RequestScope scope = _sessionState.CaptureScope();
        if (scope.CycleCode != cycleCode)
        {
            throw new AuthorizationException(AuthorizationErrorCodes.CycleRequired, string.Empty);
        }

        AbsenceAnalyticsResponse response = await _sessionState.ExecuteAsync(scope,
            (client, token) => client.GetAbsenceAnalyticsAsync(schoolYear, token),
            ct).ConfigureAwait(false);

        AbsenceAnalyticsDetailsDto details = response.Details
            ?? throw new BusinessRuleException(
                "يتطلب عرض تفاصيل تحليل الغياب إصدارًا أحدث من الخادم.",
                "ABSENCE_ANALYTICS_DETAILS_UNAVAILABLE");
        AbsenceStatsDto stats = new(
            response.TotalHours,
            details.BySection.Select(row => new SectionAbsenceDto(
                row.Section, row.TotalHours, row.StudentsCount)).ToArray(),
            details.ByMonth.Select(row => new MonthAbsenceDto(row.Month, row.TotalHours)).ToArray(),
            details.TopAbsentees.Select(row => new TopAbsenteeDto(
                row.StudentId, row.StudentCode, row.FullName, row.Section, row.TotalHours)).ToArray());
        return new AbsenceAnalyticsDto(stats, response.StudentHourTotals)
        {
            TotalRecords = response.TotalRecords,
            TotalDays = response.TotalDays,
        };
    }

    public async Task<IReadOnlyList<AbsenceDay>> ListDaysAsync(
        string schoolYear, string cycleCode, string? section, DateOnly? targetDate, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(section) || !targetDate.HasValue)
        {
            throw UnsupportedPilotOperation();
        }

        DailyAbsencesScreenResponse screen = await _dailyGateway
            .LoadDailyScreenAsync(schoolYear, section.Trim(), targetDate.Value, ct)
            .ConfigureAwait(false);

        return screen.AbsenceDays
            .Select(row => MapAbsenceDay(row, screen.SchoolYear, screen.CycleCode, screen.AbsenceDate))
            .ToList();
    }

    public async Task<IReadOnlyList<ClassSessionStatus>> GetSessionStatusesAsync(
        string schoolYear, string cycleCode, string section, DateOnly sessionDate, CancellationToken ct = default)
    {
        DailyAbsencesScreenResponse screen = await _dailyGateway
            .LoadDailyScreenAsync(schoolYear, section, sessionDate, ct)
            .ConfigureAwait(false);

        return screen.SessionStatuses
            .Select(s => new ClassSessionStatus
            {
                Section = screen.Section,
                SessionDate = screen.AbsenceDate,
                Slot = s.SlotKey,
                Status = s.Status,
                SchoolYear = screen.SchoolYear,
                CycleCode = screen.CycleCode,
            })
            .ToList();
    }

    public async Task<int> SaveDailyAbsencesAsync(
        string schoolYear,
        string cycleCode,
        string section,
        DateOnly absenceDate,
        IReadOnlyList<AbsenceDay> dayRows,
        IReadOnlyList<string> deleteStudentCodes,
        CancellationToken ct = default)
    {
        SaveDailyAbsencesRequest request = new(
            schoolYear,
            section,
            absenceDate,
            dayRows.Select(MapRowDto).ToList(),
            deleteStudentCodes.ToList());
        SaveDailyAbsencesResponse response = await _dailyGateway
            .SaveDailyAbsencesAsync(request, ct)
            .ConfigureAwait(false);
        return response.SavedCount;
    }

    public Task SaveSessionStatusesAsync(
        string schoolYear, string cycleCode, string section, DateOnly sessionDate,
        IReadOnlyList<ClassSessionStatus> statuses, CancellationToken ct = default) =>
        throw UnsupportedPilotOperation();

    public async Task<IReadOnlyList<AbsenceDto>> ListByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        PilotSessionState.RequestScope scope = PilotAcademicScope.Capture(_sessionState, schoolYear, cycleCode);
        IReadOnlyList<AbsenceDto> rows = await _sessionState.ExecuteAsync(scope,
            (client, token) => client.GetAnnualAbsenceRegisterAsync(schoolYear, token), ct).ConfigureAwait(false);
        foreach (AbsenceDto row in rows)
        {
            PilotAcademicScope.RequireMatch(scope, row.SchoolYear, row.CycleCode);
        }

        return rows;
    }
    public Task<IReadOnlyList<AbsenceDto>> GetByStudentIdAsync(long studentId, string schoolYear, string cycleCode, CancellationToken ct = default) => throw UnsupportedPilotOperation();
    public Task<IReadOnlyList<AbsenceDto>> GetByStudentCodeAsync(string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) => throw UnsupportedPilotOperation();
    public Task<IReadOnlyList<AbsenceDto>> GetBySectionAsync(string section, string schoolYear, string cycleCode, CancellationToken ct = default) => throw UnsupportedPilotOperation();
    public async Task<int> UpsertAsync(Absence row, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(row);
        PilotSessionState.RequestScope scope = PilotAcademicScope.Capture(_sessionState, row.SchoolYear, row.CycleCode);
        AnnualAbsenceMutationResponse response = await _idempotency.ExecuteAsync(
            "absences.annual.save",
            scope.CycleCode!,
            row.SchoolYear,
            row,
            (operationId, token) => _sessionState.ExecuteAsync(
                scope,
                (client, innerCt) => client.SaveAnnualAbsenceAsync(row, operationId, innerCt),
                token),
            ct).ConfigureAwait(false);
        return response.AffectedCount;
    }

    public async Task<int> DeleteByIdAsync(long id, string cycleCode, CancellationToken ct = default)
    {
        string year = _sessionState.RequireClient().SelectedSchoolYear ?? _sessionState.DefaultSchoolYear ?? string.Empty;
        PilotSessionState.RequestScope scope = PilotAcademicScope.Capture(_sessionState, year, cycleCode);
        AnnualAbsenceMutationResponse response = await _idempotency.ExecuteAsync(
            "absences.annual.delete",
            scope.CycleCode!,
            year,
            new { id, year },
            (operationId, token) => _sessionState.ExecuteAsync(
                scope,
                (client, innerCt) => client.DeleteAnnualAbsenceAsync(id, year, operationId, innerCt),
                token),
            ct).ConfigureAwait(false);
        return response.AffectedCount;
    }

    public async Task<int> DeleteByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        PilotSessionState.RequestScope scope = PilotAcademicScope.Capture(_sessionState, schoolYear, cycleCode);
        AnnualAbsenceMutationResponse response = await _idempotency.ExecuteAsync(
            "absences.annual.delete-year",
            scope.CycleCode!,
            schoolYear,
            schoolYear,
            (operationId, token) => _sessionState.ExecuteAsync(
                scope,
                (client, innerCt) => client.DeleteAnnualAbsencesByYearAsync(schoolYear, operationId, innerCt),
                token),
            ct).ConfigureAwait(false);
        return response.AffectedCount;
    }
    public Task<AbsenceStatsDto> GetStatsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw UnsupportedPilotOperation();
    public Task<IReadOnlyList<StudentAbsenceSummaryDto>> GetSummaryByStudentAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw UnsupportedPilotOperation();
    public Task<IReadOnlyList<(string StudentCode, string Month, string AbsenceType)>> DistinctKeysByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw UnsupportedPilotOperation();

    internal static DailyAbsenceRowDto MapRowDto(AbsenceDay row) =>
        new(
            row.StudentCode,
            AbsenceTypeText.ToText(row.AbsenceType),
            row.Hours,
            row.IsFullDay,
            SlotKey: row.IsFullDay || string.IsNullOrWhiteSpace(row.Slots) ? null : row.Slots,
            Justification: row.Reason);

    internal static AbsenceDay MapAbsenceDay(
        DailyAbsenceRowDto dto,
        string schoolYear,
        string cycleCode,
        DateOnly absenceDate) =>
        new()
        {
            StudentCode = dto.StudentCode,
            AbsenceDate = absenceDate,
            IsFullDay = dto.IsFullDay,
            Slots = dto.IsFullDay || string.IsNullOrWhiteSpace(dto.SlotKey) ? string.Empty : dto.SlotKey,
            Hours = dto.Hours,
            AbsenceType = AbsenceTypeText.Parse(dto.AbsenceType),
            Reason = !string.IsNullOrWhiteSpace(dto.Justification) ? dto.Justification : dto.Note,
            Source = "manual",
            SchoolYear = schoolYear,
            CycleCode = cycleCode,
        };

    private static BusinessRuleException UnsupportedPilotOperation() =>
        new(
            "هذه العملية غير مدعومة في الوضع التجريبي للخادم المركزي، وتم منع الوصول إلى قاعدة البيانات المحلية.",
            "PILOT_WRITE_NOT_SUPPORTED");
}

/// <summary>
/// Resolves student ownership for absence flows from the server roster API instead of SQLite.
/// </summary>
public sealed class PilotAbsenceStudentResolver(PilotStudentRepository students) : IAbsenceStudentResolver
{
    private readonly PilotStudentRepository _students = students ?? throw new ArgumentNullException(nameof(students));

    public async Task<AbsenceStudentOwner?> ResolveAsync(
        string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        Domain.Students.Student? match = await _students
            .GetByCodeAsync(studentCode, schoolYear, cycleCode, ct)
            .ConfigureAwait(false);
        return match is null ? null : new AbsenceStudentOwner(match.Id, match.Code, match.CycleCode, ForeignCycle: false);
    }

    public async Task<IReadOnlyList<AbsenceStudentOwner?>> ResolveManyAsync(
        IReadOnlyList<(string StudentCode, string SchoolYear)> keys,
        string cycleCode,
        CancellationToken ct = default)
    {
        List<AbsenceStudentOwner?> results = new(keys.Count);
        Dictionary<string, Dictionary<string, Domain.Students.Student>> byYear = new(StringComparer.OrdinalIgnoreCase);

        foreach ((string code, string year) in keys)
        {
            if (!byYear.TryGetValue(year, out Dictionary<string, Domain.Students.Student>? map))
            {
                IReadOnlyList<Domain.Students.Student> roster = await _students
                    .ListByYearAsync(year, cycleCode, ct)
                    .ConfigureAwait(false);
                map = roster
                    .GroupBy(s => s.Code.Trim(), StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
                byYear[year] = map;
            }

            string normalized = (code ?? string.Empty).Trim();
            results.Add(map.TryGetValue(normalized, out Domain.Students.Student? match)
                ? new AbsenceStudentOwner(match.Id, match.Code, match.CycleCode, ForeignCycle: false)
                : null);
        }

        return results;
    }

    public async Task<AbsenceStudentOwner?> FindByIdAsync(
        long id, string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        IReadOnlyList<Domain.Students.Student> roster = await _students
            .ListByYearAsync(schoolYear, cycleCode, ct)
            .ConfigureAwait(false);
        Domain.Students.Student? match = roster.FirstOrDefault(s => s.Id == id);
        return match is null ? null : new AbsenceStudentOwner(match.Id, match.Code, match.CycleCode, ForeignCycle: false);
    }
}

/// <summary>
/// Server-backed confirmed historical absence correction adapter:
/// executes <c>POST /api/v1/corrections/prepare</c> followed by idempotent
/// <c>POST /api/v1/absences/historical-correct</c>.
/// </summary>
public sealed class PilotAbsenceCorrectionStore(
    PilotSessionState sessionState,
    PilotIdempotentOperationRunner idempotency)
    : IAbsenceCorrectionStore
{
    public const string HistoricalCorrectOperationKey = "absences.historical-correct";

    private readonly PilotSessionState _sessionState = sessionState ?? throw new ArgumentNullException(nameof(sessionState));
    private readonly PilotIdempotentOperationRunner _idempotency = idempotency ?? throw new ArgumentNullException(nameof(idempotency));
    public async Task<AbsenceCorrectionSnapshot?> ReadSnapshotAsync(
        long studentId, string schoolYear, string cycleCode, DateOnly absenceDate, CancellationToken ct = default)
    {
        HistoricalAbsenceSnapshotDto dto;
        try
        {
            dto = await _sessionState.ExecuteAsync(
                (client, token) => client.GetHistoricalAbsenceSnapshotAsync(studentId, schoolYear, absenceDate, token),
                ct).ConfigureAwait(false);
        }
        catch (Pencil2ApiException ex) when (ex.ErrorCode == "ABSENCE_CORRECTION_STUDENT_NOT_FOUND")
        {
            return null;
        }

        if (dto.StudentId != studentId || dto.SchoolYear != schoolYear || dto.CycleCode != cycleCode
            || dto.AbsenceDate != absenceDate)
        {
            return null;
        }

        AbsenceDayCorrectionState MapDay(HistoricalAbsenceDayStateDto row) => new(
            row.Id, row.StudentId, dto.StudentCode, row.AbsenceDate, row.IsFullDay, row.Slots,
            row.Hours, AbsenceTypeText.Parse(row.AbsenceType), row.Reason, row.Source,
            dto.SchoolYear, dto.CycleCode, DeletedAt: null, row.CreatedAt);

        AbsenceDayCorrectionState? day = dto.Day is { } currentDay ? MapDay(currentDay) : null;
        return new AbsenceCorrectionSnapshot(dto.StudentId, dto.StudentCode, dto.StudentName, dto.Section,
            dto.SchoolYear, dto.CycleCode, dto.AbsenceDate, day, day is null ? [] : [day],
            dto.MonthDayRows.Select(MapDay).ToArray(),
            dto.MonthlyRows.Select(row => new MonthlyAbsenceCorrectionState(
                row.Id, row.StudentId, dto.StudentCode, row.AbsenceDate, row.Month, AbsenceTypeText.Parse(row.AbsenceType),
                row.Hours, row.Days, Reason: null, dto.SchoolYear, dto.CycleCode, DeletedAt: null, row.CreatedAt)).ToArray(),
            dto.StateHash);
    }

    public async Task CorrectAsync(AbsenceCorrectionRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        AbsenceCorrection.Validate(request);

        CorrectionOperation operation = AbsenceCorrection.For(request);
        string reason = request.Reason.Trim();
        PilotSessionState.RequestScope scope = _sessionState.CaptureScope();
        if (scope.CycleCode != request.CycleCode || scope.SchoolYear != request.SchoolYear)
        {
            throw new BusinessRuleException("تغير سياق التصحيح؛ أعد تحميل البيانات.",
                AcademicWriteGuardErrorCodes.NonCurrentYear);
        }

        CorrectionPrepareRequest preparation = new(
            OperationName: operation.Name,
            SchoolYear: operation.SchoolYear,
            CycleCode: operation.CycleCode,
            CapabilityName: nameof(Capability.AbsencesWrite),
            EntityType: operation.Target.EntityType,
            EntityId: operation.Target.EntityId,
            RelatedSection: operation.Target.RelatedSection,
            InputDigest: operation.Target.InputDigest,
            SectionSpecified: operation.Target.SectionSpecified,
            Reason: reason);

        await _idempotency.ExecutePreparedAsync(
            HistoricalCorrectOperationKey, request.CycleCode, request.SchoolYear, new { request, scope.Token },
            token => _sessionState.ExecuteAsync(scope,
                (client, innerCt) => client.PrepareCorrectionAsync(preparation, innerCt), token),
            (prepared, operationId, token) => _sessionState.ExecuteAsync(scope,
                (client, innerCt) => client.CorrectHistoricalAbsenceAsync(
                    ToHttpRequest(request, prepared.Token, reason), operationId, innerCt), token),
            ct).ConfigureAwait(false);
    }

    private static HistoricalAbsenceCorrectRequest ToHttpRequest(
        AbsenceCorrectionRequest request, string token, string reason) => new(
            StudentId: request.StudentId,
            StudentCode: request.StudentCode.Trim(),
            SchoolYear: request.SchoolYear.Trim(),
            Section: request.Section.Trim(),
            AbsenceDate: request.AbsenceDate,
            ExpectedDayId: request.ExpectedDayId,
            ExpectedStateHash: request.ExpectedStateHash.Trim(),
            ExpectedImpact: request.ExpectedImpact
                .Select(i => new HistoricalAbsenceMonthlyImpactDto(
                    AbsenceTypeText.ToText(i.Type),
                    i.OldHours,
                    i.OldDays,
                    i.NewHours,
                    i.NewDays))
                .ToList(),
            ProposedDay: request.ProposedDay is { } prop
                ? new HistoricalAbsenceDayProposalDto(
                    prop.IsFullDay,
                    prop.Slots,
                    prop.Hours,
                    AbsenceTypeText.ToText(prop.AbsenceType),
                    prop.Reason)
                : null,
            ConfirmedCorrection: new ConfirmedCorrectionEnvelope(token, reason));
}

/// <summary>
/// Pass-through <see cref="IUnitOfWork"/> for Pilot mode so application services never lease a SQLite DbContext.
/// </summary>
public sealed class PilotPassThroughUnitOfWork : IUnitOfWork
{
    public Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        return work(ct);
    }

    public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        return work(ct);
    }
}
