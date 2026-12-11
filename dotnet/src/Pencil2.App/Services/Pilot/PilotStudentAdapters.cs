using System.Globalization;
using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.Application.Auth;
using Pencil2.Application.Students;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Common;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;

namespace Pencil2.App.Services.Pilot;

/// <summary>
/// Server-backed student repository routing roster reads, student register CRUD,
/// movements, status updates, and administrative files over HTTPS without touching SQLite.
/// </summary>
public sealed class PilotStudentRepository : IStudentRepository
{
    private const int ServerMaxPageSize = 200;

    private readonly PilotSessionState _sessionState;
    private readonly IPilotStudentManagementGateway? _gateway;
    private IPilotStudentManagementGateway? _lazyGateway;

    public PilotStudentRepository(PilotSessionState sessionState)
        : this(sessionState, gateway: null)
    {
    }

    [ActivatorUtilitiesConstructor]
    public PilotStudentRepository(
        PilotSessionState sessionState,
        IPilotStudentManagementGateway? gateway = null)
    {
        _sessionState = sessionState ?? throw new ArgumentNullException(nameof(sessionState));
        _gateway = gateway;
    }

    public async Task<(IReadOnlyList<Student> Rows, int Total)> ListPagedAsync(
        string schoolYear, string cycleCode, int pageSize, int offset, CancellationToken ct = default)
    {
        EnsureCycleMatches(cycleCode);
        int clampedSize = Math.Clamp(pageSize, 1, ServerMaxPageSize);
        int page = (Math.Max(0, offset) / clampedSize) + 1;

        StudentListResponse response = await _sessionState.ExecuteAsync(
            (client, token) => client.ListStudentsAsync(
                new StudentListRequest(schoolYear, Page: page, PageSize: clampedSize),
                token),
            ct).ConfigureAwait(false);

        return (response.Items.Select(MapEntity).ToList(), response.TotalCount);
    }

    public async Task<IReadOnlyList<Student>> ListByYearAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        EnsureCycleMatches(cycleCode);
        IReadOnlyList<StudentListItemDto> items = await FetchAllAsync(schoolYear, section: null, ct)
            .ConfigureAwait(false);
        return items.Select(MapEntity).ToList();
    }

    public async Task<IReadOnlyList<Student>> GetActiveCodesAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        EnsureCycleMatches(cycleCode);
        IReadOnlyList<StudentListItemDto> items = await FetchAllAsync(
            schoolYear,
            section: null,
            ct,
            statusFilter: StudentStatusCodes.ToCode(StudentStatus.Active)).ConfigureAwait(false);
        return items.Select(MapEntity).ToList();
    }

    public async Task<Student?> GetByCodeAsync(
        string code, string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        EnsureCycleMatches(cycleCode);
        string trimmed = (code ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            return null;
        }

        if (CanAttemptRegisterDetail())
        {
            try
            {
                StudentRegisterDetailResponse detail = await GetGateway()
                    .GetRegisterDetailAsync(schoolYear, studentId: null, code: trimmed, ct)
                    .ConfigureAwait(false);
                if (!detail.Found || detail.Student is null)
                {
                    return null;
                }

                return MapDtoToEntity(detail.Student);
            }
            catch (Exception failure) when (IsRegisterFallbackTrigger(failure))
            {
                // Callers without students-register permission (e.g. absence-daily teachers)
                // fall back to the roster search endpoint guarded by students-list.
            }
        }

        StudentSearchResponse response = await _sessionState.ExecuteAsync(
            (client, token) => client.SearchStudentsAsync(
                new StudentSearchRequest(schoolYear, Query: trimmed),
                token),
            ct).ConfigureAwait(false);

        StudentListItemDto? match = response.Items.FirstOrDefault(item =>
            string.Equals(item.Code.Trim(), trimmed, StringComparison.OrdinalIgnoreCase));
        if (match is not null)
        {
            return MapEntity(match);
        }

        IReadOnlyList<StudentListItemDto> all = await FetchAllAsync(schoolYear, section: null, ct)
            .ConfigureAwait(false);
        StudentListItemDto? fallback = all.FirstOrDefault(item =>
            string.Equals(item.Code.Trim(), trimmed, StringComparison.OrdinalIgnoreCase));
        return fallback is null ? null : MapEntity(fallback);
    }

    public async Task<Student?> GetByIdAsync(long id, string cycleCode, CancellationToken ct = default)
    {
        EnsureCycleMatches(cycleCode);
        if (id <= 0)
        {
            return null;
        }

        string? year = _sessionState.RequireClient().SelectedSchoolYear ?? _sessionState.DefaultSchoolYear;
        if (string.IsNullOrWhiteSpace(year))
        {
            return null;
        }

        if (CanAttemptRegisterDetail())
        {
            try
            {
                StudentRegisterDetailResponse detail = await GetGateway()
                    .GetRegisterDetailAsync(year, studentId: id, code: null, ct)
                    .ConfigureAwait(false);
                if (!detail.Found || detail.Student is null)
                {
                    return null;
                }

                return MapDtoToEntity(detail.Student);
            }
            catch (Exception failure) when (IsRegisterFallbackTrigger(failure))
            {
                // Fall back to roster paging when register detail is unavailable for the caller's role.
            }
        }

        IReadOnlyList<StudentListItemDto> all = await FetchAllAsync(year, section: null, ct)
            .ConfigureAwait(false);
        StudentListItemDto? match = all.FirstOrDefault(item => item.Id == id);
        return match is null ? null : MapEntity(match);
    }

    public async Task<IReadOnlyList<StudentRecordYear>> ListRecordYearsByIdsAsync(
        IReadOnlyCollection<long> studentIds, string cycleCode, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(studentIds);
        EnsureCycleMatches(cycleCode);

        string? year = _sessionState.RequireClient().SelectedSchoolYear ?? _sessionState.DefaultSchoolYear;
        long[] ids = studentIds.Where(id => id > 0 && id <= int.MaxValue).Distinct().ToArray();
        if (ids.Length == 0 || string.IsNullOrWhiteSpace(year))
        {
            return [];
        }

        StudentCodeIndexResponse index = await GetGateway()
            .GetCodeIndexAsync(year, studentCode: null, ct)
            .ConfigureAwait(false);
        HashSet<long> knownIds = index.Entries.Select(e => e.Id).ToHashSet();
        return ids
            .Where(knownIds.Contains)
            .Select(id => new StudentRecordYear(id, year))
            .ToList();
    }

    public async Task<IReadOnlyList<Student>> SearchAsync(
        string schoolYear, string cycleCode, string name, string className, string code, CancellationToken ct = default)
    {
        EnsureCycleMatches(cycleCode);
        string section = (className ?? string.Empty).Trim();
        string query = !string.IsNullOrWhiteSpace(code) ? code.Trim() : (name ?? string.Empty).Trim();

        if (query.Length > 0)
        {
            StudentSearchResponse response = await _sessionState.ExecuteAsync(
                (client, token) => client.SearchStudentsAsync(
                    new StudentSearchRequest(
                        schoolYear,
                        Query: query,
                        Section: section.Length == 0 ? null : section),
                    token),
                ct).ConfigureAwait(false);
            return response.Items.Select(MapEntity).ToList();
        }

        IReadOnlyList<StudentListItemDto> items = await FetchAllAsync(
            schoolYear,
            section.Length == 0 ? null : section,
            ct).ConfigureAwait(false);
        return items.Select(MapEntity).ToList();
    }

    public async Task<IReadOnlyList<(string Section, string? Level)>> ListSectionLevelsAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        EnsureCycleMatches(cycleCode);
        IReadOnlyList<StudentListItemDto> items = await FetchAllAsync(schoolYear, section: null, ct)
            .ConfigureAwait(false);

        return items
            .Where(item => !string.IsNullOrWhiteSpace(item.Section))
            .GroupBy(item => item.Section!.Trim(), StringComparer.Ordinal)
            .Select(group => (
                Section: group.Key,
                Level: group.Select(x => string.IsNullOrWhiteSpace(x.Level) ? null : x.Level.Trim())
                    .FirstOrDefault(l => l is not null)))
            .OrderBy(pair => pair.Section, StringComparer.Ordinal)
            .ToList();
    }

    public Task<IReadOnlyList<string>> ListSchoolYearsAsync(CancellationToken ct = default)
    {
        CalendarYearsOverviewResponse? overview = _sessionState.CalendarOverview;
        if (overview is null)
        {
            return Task.FromResult<IReadOnlyList<string>>([]);
        }

        IReadOnlyList<string> years = overview.Years
            .Select(y => y.SchoolYear)
            .Where(y => !string.IsNullOrWhiteSpace(y))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        return Task.FromResult(years);
    }

    public async Task<int> CountTotalAsync(string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        EnsureCycleMatches(cycleCode);
        StudentListResponse response = await _sessionState.ExecuteAsync(
            (client, token) => client.ListStudentsAsync(
                new StudentListRequest(schoolYear, Page: 1, PageSize: 1),
                token),
            ct).ConfigureAwait(false);
        return response.TotalCount;
    }

    public Task<IReadOnlyList<(string? Gender, int Count)>> CountByGenderAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<(string? Gender, int Count)>>([]);

    public async Task<IReadOnlyList<(string? Section, int Count)>> CountBySectionAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        EnsureCycleMatches(cycleCode);
        IReadOnlyList<StudentListItemDto> items = await FetchAllAsync(schoolYear, section: null, ct)
            .ConfigureAwait(false);
        return items
            .GroupBy(s => string.IsNullOrWhiteSpace(s.Section) ? null : s.Section.Trim(), StringComparer.Ordinal)
            .Select(g => (g.Key, g.Count()))
            .ToList();
    }

    public Task<StudentsByStatusResult> GetByStatusAsync(
        string schoolYear, string cycleCode, string status, string section, string searchTerm, CancellationToken ct = default)
    {
        EnsureCycleMatches(cycleCode);
        return GetGateway().QueryStatusAsync(schoolYear, status, section, searchTerm, ct);
    }

    public async Task<IReadOnlyList<CodeIndexEntry>> ListCodeIndexAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        EnsureCycleMatches(cycleCode);
        StudentCodeIndexResponse response = await GetGateway()
            .GetCodeIndexAsync(schoolYear, studentCode: null, ct)
            .ConfigureAwait(false);
        return response.Entries;
    }

    public Task<IReadOnlyDictionary<string, string>> ListCodeCyclesAsync(string schoolYear, CancellationToken ct = default) =>
        throw new NotSupportedException("Code-cycle lookups require the specific student codes.");

    public async Task<IReadOnlySet<string>> FindCodesInOtherCyclesAsync(
        string schoolYear, string cycleCode, IReadOnlyCollection<string> studentCodes, CancellationToken ct = default)
    {
        EnsureCycleMatches(cycleCode);
        ArgumentNullException.ThrowIfNull(studentCodes);
        var foreignCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string[] batch in studentCodes.Distinct(StringComparer.OrdinalIgnoreCase).Chunk(StudentCodeCycleLookupRequest.MaxCodes))
        {
            StudentCodeCycleLookupResponse response = await GetGateway().GetCodeCycleLookupAsync(schoolYear, batch, ct)
                .ConfigureAwait(false);
            foreignCodes.UnionWith(response.CodesInOtherCycles);
        }

        return foreignCodes;
    }

    public async Task<bool> ExistsInAnyCycleAsync(string studentCode, string schoolYear, CancellationToken ct = default)
    {
        StudentCodeIndexResponse response = await GetGateway()
            .GetCodeIndexAsync(schoolYear, studentCode, ct)
            .ConfigureAwait(false);
        return response.StudentExistsInAnyCycle;
    }

    public async Task<IReadOnlyList<StudentMovementRow>> ListMovementsAsync(string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        EnsureCycleMatches(cycleCode);
        StudentMovementsResponse response = await GetGateway().GetMovementsAsync(schoolYear, ct).ConfigureAwait(false);
        return response.Rows;
    }

    public async Task<MovementStats> GetMovementStatsAsync(string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        EnsureCycleMatches(cycleCode);
        StudentMovementsResponse response = await GetGateway().GetMovementsAsync(schoolYear, ct).ConfigureAwait(false);
        return response.Stats;
    }

    public async Task<IReadOnlyList<StudentFileRow>> ListFilesByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        EnsureCycleMatches(cycleCode);
        StudentFilesResponse response = await GetGateway().GetFilesAsync(schoolYear, ct).ConfigureAwait(false);
        return response.Rows;
    }

    public async Task<long> InsertAsync(Student student, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(student);
        EnsureCycleMatches(student.CycleCode);

        Dictionary<string, string?> fields = new(StringComparer.Ordinal)
        {
            ["code"] = student.Code,
            ["full_name"] = student.FullName,
            ["family_name"] = student.FamilyName,
            ["birth_date"] = student.BirthDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["birth_place"] = student.BirthPlace,
            ["gender"] = student.Gender,
            ["section"] = student.Section,
            ["level"] = student.Level,
            ["school_name"] = student.SchoolName,
            ["status"] = StudentStatusCodes.ToCode(student.Status),
            ["registration_type"] = student.RegistrationType,
        };

        StudentRegisterSaveResponse response = await GetGateway()
            .SaveStudentAsync(student.SchoolYear, studentId: null, fields, expectedUpdatedAt: null, confirmedCorrection: null, ct)
            .ConfigureAwait(false);
        return response.StudentId;
    }

    public Task<BulkUpsertResult> UpsertBulkAsync(IReadOnlyList<StudentBulkUpsert> items, string cycleCode, CancellationToken ct = default) => throw UnsupportedPilotWrite();

    public Task<int> UpdateFieldsAsync(long id, string cycleCode, IReadOnlyDictionary<string, object?> fields, CancellationToken ct = default) =>
        UpdateFieldsAsync(id, cycleCode, fields, expectedUpdatedAt: null, ct);

    public async Task<int> UpdateFieldsAsync(
        long id, string cycleCode, IReadOnlyDictionary<string, object?> fields, DateTime? expectedUpdatedAt, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(fields);
        EnsureCycleMatches(cycleCode);

        string year = ResolveYear(fields);
        Dictionary<string, string?> payloadFields = ToStringFields(fields);

        ConfirmedCorrection? activeCorrection = ConfirmedCorrection.Current;
        if (activeCorrection is not null
            && string.Equals(activeCorrection.Operation.Name, StudentCommandService.CorrectStudentOperation, StringComparison.Ordinal)
            && !payloadFields.ContainsKey("school_year"))
        {
            Dictionary<string, object?> candidateWithYear = new(fields, StringComparer.Ordinal)
            {
                ["school_year"] = year,
            };
            CorrectionOperation opWithYear = StudentCommandService.CorrectionFor(
                new StudentCorrectionRequest(id, year, candidateWithYear, expectedUpdatedAt, activeCorrection.Reason),
                cycleCode);
            if (opWithYear == activeCorrection.Operation)
            {
                payloadFields["school_year"] = year;
            }
        }

        StudentRegisterSaveResponse response = await GetGateway()
            .SaveStudentAsync(year, id, payloadFields, expectedUpdatedAt, activeCorrection, ct)
            .ConfigureAwait(false);
        return response.Updated;
    }

    public async Task<int> SoftDeleteByIdAsync(long id, string cycleCode, CancellationToken ct = default)
    {
        EnsureCycleMatches(cycleCode);
        if (_gateway is null)
        {
            throw UnsupportedPilotWrite();
        }

        string year = RequireSessionYear();
        StudentRegisterDeleteResponse response = await _gateway
            .DeleteStudentAsync(year, id, ct)
            .ConfigureAwait(false);
        return response.Deleted;
    }

    public Task<int> SoftDeleteByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw UnsupportedPilotWrite();

    public Task<int> UpdateStatusBulkAsync(IReadOnlyList<(long StudentId, string Status)> items, string cycleCode, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        EnsureCycleMatches(cycleCode);
        string year = RequireSessionYear();
        return GetGateway().BulkUpdateStatusAsync(year, items, ct);
    }

    public async Task InsertMovementAsync(StudentMovement movement, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(movement);
        EnsureCycleMatches(movement.CycleCode);

        Student? student = await GetByIdAsync(movement.StudentId, movement.CycleCode, ct).ConfigureAwait(false);
        if (student is null)
        {
            throw new StudentValidationException($"لا يوجد تلميذ بالمعرف {movement.StudentId}.");
        }

        await GetGateway().RecordMovementAsync(
            new AddMovementRequest(
                student.Code,
                MovementTypeCodes.ToCode(movement.MovementType),
                movement.FromSection,
                movement.ToSection,
                movement.MovementDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                movement.Notes,
                movement.SchoolYear),
            ct).ConfigureAwait(false);
    }

    public async Task<int> UpdateSectionAsync(long id, string cycleCode, string section, CancellationToken ct = default)
    {
        EnsureCycleMatches(cycleCode);
        string year = RequireSessionYear();
        Dictionary<string, string?> fields = new(StringComparer.Ordinal) { ["section"] = section };
        StudentRegisterSaveResponse response = await GetGateway()
            .SaveStudentAsync(year, id, fields, expectedUpdatedAt: null, confirmedCorrection: null, ct)
            .ConfigureAwait(false);
        return response.Updated;
    }

    public async Task<int> UpdateStatusAsync(long id, string cycleCode, StudentStatus status, CancellationToken ct = default)
    {
        EnsureCycleMatches(cycleCode);
        string year = RequireSessionYear();
        Dictionary<string, string?> fields = new(StringComparer.Ordinal) { ["status"] = StudentStatusCodes.ToCode(status) };
        StudentRegisterSaveResponse response = await GetGateway()
            .SaveStudentAsync(year, id, fields, expectedUpdatedAt: null, confirmedCorrection: null, ct)
            .ConfigureAwait(false);
        return response.Updated;
    }

    public Task SetDocumentStatusAsync(string studentCode, string schoolYear, string cycleCode, string docKey, bool isPresent, CancellationToken ct = default)
    {
        EnsureCycleMatches(cycleCode);
        return GetGateway().ToggleFileAsync(schoolYear, studentCode, docKey, isPresent, ct);
    }

    public Task<FilesBulkResult> UpsertFilesBulkAsync(IReadOnlyList<FileUpsertItem> items, string cycleCode, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        EnsureCycleMatches(cycleCode);
        string year = items.Count > 0 ? items[0].SchoolYear : RequireSessionYear();
        return GetGateway().BulkUpsertFilesAsync(year, items, ct);
    }

    internal async Task<IReadOnlyList<StudentListItemDto>> FetchAllAsync(
        string schoolYear,
        string? section,
        CancellationToken ct,
        string? statusFilter = null,
        PilotSessionState.RequestScope? scope = null)
    {
        scope ??= _sessionState.CaptureScope();
        List<StudentListItemDto> collected = [];
        int page = 1;
        while (true)
        {
            StudentListResponse response = await _sessionState.ExecuteAsync(scope,
                (client, token) => client.ListStudentsAsync(
                    new StudentListRequest(
                        schoolYear,
                        Section: section,
                        StatusFilter: statusFilter,
                        Page: page,
                        PageSize: ServerMaxPageSize),
                    token),
                ct).ConfigureAwait(false);

            collected.AddRange(response.Items);
            if (collected.Count >= response.TotalCount || response.Items.Count < ServerMaxPageSize)
            {
                break;
            }

            page++;
        }

        return collected;
    }

    internal static StudentDto MapDto(StudentListItemDto item) =>
        new(
            Id: item.Id,
            Code: item.Code,
            FullName: item.FullName,
            FamilyName: null,
            BirthDate: item.BirthDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            BirthPlace: string.Empty,
            Gender: item.Gender,
            Section: item.Section,
            Level: item.Level ?? string.Empty,
            SchoolName: string.Empty,
            SchoolYear: item.SchoolYear,
            Status: item.Status,
            RegistrationType: "new",
            CycleCode: item.CycleCode,
            UpdatedAt: item.UpdatedAt);

    internal static Student MapEntity(StudentListItemDto item)
    {
        StudentStatus status;
        try
        {
            status = StudentStatusCodes.Parse(item.Status);
        }
        catch (StudentValidationException)
        {
            status = StudentStatus.Inactive;
        }

        return new Student
        {
            Id = checked((int)item.Id),
            Code = item.Code,
            FullName = item.FullName,
            NormalizedFullName = LookupNormalizer.Normalize(item.FullName),
            Gender = item.Gender,
            BirthDate = item.BirthDate,
            Section = item.Section,
            Level = item.Level ?? string.Empty,
            SchoolYear = item.SchoolYear,
            CycleCode = item.CycleCode,
            Status = status,
            UpdatedAt = item.UpdatedAt ?? default,
        };
    }

    internal static Student MapDtoToEntity(StudentDto dto)
    {
        StudentStatus status;
        try
        {
            status = StudentStatusCodes.Parse(dto.Status);
        }
        catch (StudentValidationException)
        {
            status = StudentStatus.Inactive;
        }

        DateOnly? birthDate = null;
        if (!string.IsNullOrWhiteSpace(dto.BirthDate)
            && DateOnly.TryParseExact(dto.BirthDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly parsedBirthDate))
        {
            birthDate = parsedBirthDate;
        }

        return new Student
        {
            Id = checked((int)dto.Id),
            Code = dto.Code,
            FullName = dto.FullName,
            FamilyName = dto.FamilyName,
            NormalizedFullName = LookupNormalizer.Normalize(dto.FullName),
            BirthDate = birthDate,
            BirthPlace = dto.BirthPlace,
            Gender = dto.Gender,
            Section = dto.Section,
            Level = dto.Level,
            SchoolName = dto.SchoolName,
            SchoolYear = dto.SchoolYear,
            Status = status,
            RegistrationType = dto.RegistrationType,
            CycleCode = dto.CycleCode,
            UpdatedAt = dto.UpdatedAt ?? default,
        };
    }

    private IPilotStudentManagementGateway GetGateway()
    {
        if (_gateway is not null)
        {
            return _gateway;
        }

        return _lazyGateway ??= new PilotStudentManagementGateway(_sessionState, new PilotIdempotentOperationRunner());
    }

    private bool CanAttemptRegisterDetail()
    {
        SettingsBootstrapResponse? bootstrap = _sessionState.Bootstrap;
        if (bootstrap is null)
        {
            return true;
        }

        string registerPage = PageAccess.NormalizePageKey("students-register");
        return bootstrap.AllowedPages.Any(page =>
            string.Equals(PageAccess.NormalizePageKey(page), registerPage, StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsRegisterFallbackTrigger(Exception failure) =>
        failure is AuthorizationException
        || (failure is Pencil2ApiException apiError
            && (apiError.StatusCode == HttpStatusCode.Forbidden || apiError.StatusCode == HttpStatusCode.NotFound));

    private string RequireSessionYear()
    {
        string? year = _sessionState.RequireClient().SelectedSchoolYear ?? _sessionState.DefaultSchoolYear;
        if (string.IsNullOrWhiteSpace(year))
        {
            throw new BusinessRuleException(AcademicWriteGuard.DefaultYearRequiredReason, "SCHOOL_YEAR_REQUIRED");
        }

        return year.Trim();
    }

    private string ResolveYear(IReadOnlyDictionary<string, object?> fields)
    {
        if (fields.TryGetValue("school_year", out object? rawYear) && rawYear is string yearText && !string.IsNullOrWhiteSpace(yearText))
        {
            return yearText.Trim();
        }

        return RequireSessionYear();
    }

    private static Dictionary<string, string?> ToStringFields(IReadOnlyDictionary<string, object?> fields)
    {
        Dictionary<string, string?> converted = new(fields.Count, StringComparer.Ordinal);
        foreach (KeyValuePair<string, object?> kv in fields)
        {
            converted[kv.Key] = kv.Value switch
            {
                null => null,
                string text => text,
                DateOnly date => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                _ => Convert.ToString(kv.Value, CultureInfo.InvariantCulture),
            };
        }

        return converted;
    }

    private void EnsureCycleMatches(string cycleCode)
    {
        string? activeCycle = _sessionState.RequireClient().ActiveCycleCode;
        if (!string.IsNullOrWhiteSpace(activeCycle)
            && !string.IsNullOrWhiteSpace(cycleCode)
            && !string.Equals(activeCycle, cycleCode, StringComparison.OrdinalIgnoreCase))
        {
            throw new AuthorizationException(AuthorizationErrorCodes.CycleRequired, string.Empty);
        }
    }

    private static BusinessRuleException UnsupportedPilotWrite() =>
        new(
            "هذه العملية غير مدعومة في الوضع التجريبي للخادم المركزي، وتم منع الكتابة المحلية لحماية اتساق البيانات.",
            "PILOT_WRITE_NOT_SUPPORTED");
}

/// <summary>
/// Server-backed <see cref="IStudentListPageStore"/> serving <see cref="StudentsListViewModel"/>
/// from <c>POST /api/v1/roster/students/list</c>.
/// </summary>
public sealed class PilotStudentListPageStore(
    PilotSessionState sessionState,
    PilotStudentRepository repository) : IStudentListPageStore
{
    private readonly PilotSessionState _sessionState = sessionState ?? throw new ArgumentNullException(nameof(sessionState));
    private readonly PilotStudentRepository _repository = repository ?? throw new ArgumentNullException(nameof(repository));

    public async Task<StudentListScopeReadResult> ReadAsync(
        StudentListScopeRead request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        PilotSessionState.RequestScope scope = _sessionState.CaptureScope();
        if (scope.CycleCode != request.CycleCode)
        {
            throw new AuthorizationException(AuthorizationErrorCodes.CycleRequired, string.Empty);
        }

        if (request.DatabasePage)
        {
            int page = Math.Max(1, request.Page);
            int pageSize = Math.Clamp(request.PageSize, 1, 200);
            string? section = string.IsNullOrWhiteSpace(request.ClassName) ? null : request.ClassName.Trim();

            StudentListResponse pageResponse = await _sessionState.ExecuteAsync(scope,
                (client, token) => client.ListStudentsAsync(
                    new StudentListRequest(request.SchoolYear, Section: section, Page: page, PageSize: pageSize),
                    token),
                ct).ConfigureAwait(false);

            StudentListChoiceData choices = pageResponse.SectionLevels is { } pairs && pageResponse.FirstLevelBySection is { } firstLevels
                ? new StudentListChoiceData(pairs.Select(pair => new StudentSectionLevel(pair.Section, pair.Level)).ToArray(), firstLevels)
                : BuildChoiceData(section is null && page == 1 && pageResponse.TotalCount <= pageResponse.Items.Count
                    ? pageResponse.Items
                    : await _repository.FetchAllAsync(request.SchoolYear, section: null, ct, scope: scope).ConfigureAwait(false));

            return new StudentListScopeReadResult(
                pageResponse.Items.Select(PilotStudentRepository.MapDto).ToList(),
                pageResponse.TotalCount,
                pageResponse.Page,
                pageResponse.PageSize,
                choices);
        }

        IReadOnlyList<StudentListItemDto> allItems = await _repository
            .FetchAllAsync(request.SchoolYear, section: null, ct, scope: scope)
            .ConfigureAwait(false);
        return new StudentListScopeReadResult(
            allItems.Select(PilotStudentRepository.MapDto).ToList(),
            allItems.Count,
            1,
            Math.Max(1, request.PageSize),
            BuildChoiceData(allItems));
    }

    private static StudentListChoiceData BuildChoiceData(IReadOnlyList<StudentListItemDto> items)
    {
        HashSet<StudentSectionLevel> pairs = [];
        Dictionary<string, string> firstLevelBySection = new(StringComparer.Ordinal);

        foreach (StudentListItemDto item in items)
        {
            string section = (item.Section ?? string.Empty).Trim();
            string level = (item.Level ?? string.Empty).Trim();
            if (section.Length == 0 && level.Length == 0)
            {
                continue;
            }

            pairs.Add(new StudentSectionLevel(section, level));
            if (section.Length > 0 && level.Length > 0 && !firstLevelBySection.ContainsKey(section))
            {
                firstLevelBySection[section] = level;
            }
        }

        return new StudentListChoiceData(
            pairs.OrderBy(p => p.Section, StringComparer.Ordinal).ThenBy(p => p.Level, StringComparer.Ordinal).ToList(),
            firstLevelBySection);
    }
}

/// <summary>
/// Pilot replacement for <see cref="ISectionLevelProvider"/> so <see cref="StudentListQueryService"/>
/// relies on server-provided levels and never opens local SQLite.
/// </summary>
public sealed class PilotSectionLevelProvider : ISectionLevelProvider
{
    public Task<IReadOnlyDictionary<string, string>> GetLevelsAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyDictionary<string, string>>(
            new Dictionary<string, string>(StringComparer.Ordinal));
}

/// <summary>
/// Server-backed <see cref="IStudentAgeRiskQueryService"/> querying PostgreSQL via <c>GET /api/v1/roster/students/age-risk</c>.
/// Falls back to an empty snapshot only if connected to an older server without the endpoint.
/// </summary>
public sealed class PilotStudentAgeRiskQueryService(PilotSessionState sessionState) : IStudentAgeRiskQueryService
{
    private readonly PilotSessionState _sessionState = sessionState ?? throw new ArgumentNullException(nameof(sessionState));

    public Task<AgeRiskCohortSnapshot> BuildAsync(string schoolYear, CancellationToken ct = default)
    {
        PilotSessionState.RequestScope scope = PilotAcademicScope.Capture(_sessionState, schoolYear);
        return BuildCoreAsync(scope, schoolYear, ct);
    }

    public Task<AgeRiskCohortSnapshot> BuildAsync(string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        PilotSessionState.RequestScope scope = PilotAcademicScope.Capture(_sessionState, schoolYear, cycleCode);
        return BuildCoreAsync(scope, schoolYear, ct);
    }

    public async Task<AgeRiskVisibleAnnotation> AnnotateAsync(
        string schoolYear, IReadOnlyList<StudentDto> students, CancellationToken ct = default)
    {
        if (students.Count == 0)
        {
            return AgeRiskVisibleAnnotation.Empty;
        }

        AgeRiskCohortSnapshot snapshot = await BuildAsync(schoolYear, ct).ConfigureAwait(false);
        return new AgeRiskVisibleAnnotation(snapshot.Policy, snapshot.CycleCode, snapshot.ByStudentCode);
    }

    private async Task<AgeRiskCohortSnapshot> BuildCoreAsync(
        PilotSessionState.RequestScope scope, string schoolYear, CancellationToken ct)
    {
        try
        {
            return await _sessionState.ExecuteAsync(
                scope,
                (client, token) => client.GetAgeRiskCohortAsync(schoolYear, token),
                ct).ConfigureAwait(false);
        }
        catch (NotSupportedException)
        {
            return EmptySnapshot(schoolYear, scope.CycleCode ?? string.Empty);
        }
        catch (Pencil2ApiException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return EmptySnapshot(schoolYear, scope.CycleCode ?? string.Empty);
        }
    }

    private static AgeRiskCohortSnapshot EmptySnapshot(string schoolYear, string cycleCode) =>
        new(
            schoolYear,
            cycleCode,
            LevelAgePolicy.Default,
            [],
            new Dictionary<string, StudentAgeEvaluation>(StringComparer.Ordinal),
            [],
            [],
            new Dictionary<string, IReadOnlyList<AgeRiskBucket>>(StringComparer.OrdinalIgnoreCase),
            []);
}

/// <summary>
/// Server-backed <see cref="IRosterArchiveStore"/> routing student and teacher archive queries and mutations
/// over HTTPS to PostgreSQL without ever touching local SQLite.
/// </summary>
public sealed class PilotRosterArchiveStore(
    PilotSessionState sessionState,
    PilotIdempotentOperationRunner operations) : IRosterArchiveStore
{
    private readonly PilotSessionState _sessionState = sessionState ?? throw new ArgumentNullException(nameof(sessionState));
    private readonly PilotIdempotentOperationRunner _operations = operations ?? throw new ArgumentNullException(nameof(operations));

    public Task<RosterArchivePage> ListStudentsAsync(
        string schoolYear, string cycleCode, RosterListScope scope, CancellationToken ct)
    {
        PilotSessionState.RequestScope requestScope = PilotAcademicScope.Capture(_sessionState, schoolYear, cycleCode);
        return _sessionState.ExecuteAsync(
            requestScope,
            (client, token) => client.ListArchivedStudentsAsync(schoolYear, scope, token),
            ct);
    }

    public Task<RosterArchivePage> ListTeachersAsync(
        string schoolYear, string cycleCode, RosterListScope scope, CancellationToken ct)
    {
        PilotSessionState.RequestScope requestScope = PilotAcademicScope.Capture(_sessionState, schoolYear, cycleCode);
        return _sessionState.ExecuteAsync(
            requestScope,
            (client, token) => client.ListArchivedTeachersAsync(schoolYear, scope, token),
            ct);
    }

    public Task<RosterArchiveCandidate?> FindStudentByCodeAsync(
        string code, string schoolYear, string cycleCode, CancellationToken ct)
    {
        PilotSessionState.RequestScope requestScope = PilotAcademicScope.Capture(_sessionState, schoolYear, cycleCode);
        return _sessionState.ExecuteAsync(
            requestScope,
            (client, token) => client.FindArchivedStudentByCodeAsync(code, schoolYear, token),
            ct);
    }

    public Task<RosterArchiveResult> ArchiveStudentAsync(
        RosterArchiveRequest request, DateTime archivedAt, long? actorUserId, CancellationToken ct)
    {
        PilotSessionState.RequestScope requestScope = PilotAcademicScope.Capture(_sessionState, request.SchoolYear, request.CycleCode);
        return _operations.ExecuteAsync(
            "roster.archive.student",
            requestScope.CycleCode!,
            request.SchoolYear,
            request,
            (operationId, token) => _sessionState.ExecuteAsync(
                requestScope,
                (client, innerCt) => client.ArchiveStudentAsync(request, operationId, innerCt),
                token),
            ct);
    }

    public Task<RosterArchiveResult> ArchiveTeacherAsync(
        RosterArchiveRequest request, DateTime archivedAt, long? actorUserId, CancellationToken ct)
    {
        PilotSessionState.RequestScope requestScope = PilotAcademicScope.Capture(_sessionState, request.SchoolYear, request.CycleCode);
        return _operations.ExecuteAsync(
            "roster.archive.teacher",
            requestScope.CycleCode!,
            request.SchoolYear,
            request,
            (operationId, token) => _sessionState.ExecuteAsync(
                requestScope,
                (client, innerCt) => client.ArchiveTeacherAsync(request, operationId, innerCt),
                token),
            ct);
    }
}

/// <summary>
/// Pilot replacement for <see cref="IStudentAgeRiskQueryService"/> when server student DTOs
/// do not include birth dates; never reads local SQLite age policies.
/// </summary>
public sealed class PilotNoOpAgeRiskQueryService : IStudentAgeRiskQueryService
{
    public Task<AgeRiskCohortSnapshot> BuildAsync(string schoolYear, CancellationToken ct = default) =>
        Task.FromResult(EmptySnapshot(schoolYear, string.Empty));

    public Task<AgeRiskCohortSnapshot> BuildAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
        Task.FromResult(EmptySnapshot(schoolYear, cycleCode));

    public Task<AgeRiskVisibleAnnotation> AnnotateAsync(
        string schoolYear, IReadOnlyList<StudentDto> students, CancellationToken ct = default) =>
        Task.FromResult(AgeRiskVisibleAnnotation.Empty);

    private static AgeRiskCohortSnapshot EmptySnapshot(string schoolYear, string cycleCode) =>
        new(
            schoolYear,
            cycleCode,
            LevelAgePolicy.Default,
            [],
            new Dictionary<string, StudentAgeEvaluation>(StringComparer.Ordinal),
            [],
            [],
            new Dictionary<string, IReadOnlyList<AgeRiskBucket>>(StringComparer.OrdinalIgnoreCase),
            []);
}
