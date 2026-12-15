using System.Globalization;
using System.Net.Http.Json;
using System.Text;
using Pencil2.Application.Grades;
using Pencil2.Domain.Grading;

namespace Pencil2.Contracts.Client;

public interface IGradeStoreHttpClient
{
    long LastObservedConfigVersion { get; }

    bool HasObservedConfigVersion { get; }

    Task<GradePage> ListAsync(
        GradeFilter filter,
        GradeStoreCallScope scope,
        CancellationToken ct = default);

    Task<IReadOnlyList<GradeRecord>> ListByStudentAsync(
        string studentCode,
        string schoolYear,
        GradeStoreCallScope scope,
        CancellationToken ct = default);

    Task<IReadOnlyList<GradeRecord>> ListByYearAsync(
        string schoolYear,
        GradeStoreCallScope scope,
        CancellationToken ct = default);

    Task<IReadOnlyList<GradeRecord>> ListZeroGradesAsync(
        GradeFilter filter,
        GradeStoreCallScope scope,
        CancellationToken ct = default);

    Task<IReadOnlyList<GradeRecord>> ListUnresolvedTeacherAsync(
        string schoolYear,
        GradeStoreCallScope scope,
        CancellationToken ct = default);

    Task<IReadOnlyList<GradeRecord>> ResolveTeacherAsync(
        ResolveGradeTeacherRequest request,
        string operationId,
        GradeStoreCallScope scope,
        CancellationToken ct = default);

    Task<GradeStoreMutationResponse> SaveAsync(
        GradeRecord record,
        string operationId,
        GradeStoreCallScope scope,
        CancellationToken ct = default);

    Task<GradeStoreSaveManyResponse> SaveManyWithResultsAsync(
        IReadOnlyList<GradeRecord> records,
        string operationId,
        GradeStoreCallScope scope,
        CancellationToken ct = default);

    Task<GradeStoreMutationResponse> DeleteAsync(
        int id,
        string schoolYear,
        string? reason,
        string operationId,
        GradeStoreCallScope scope,
        CancellationToken ct = default);

    Task<GradeRecord?> FindByIdAsync(
        int id,
        GradeStoreCallScope scope,
        CancellationToken ct = default);

    Task<IReadOnlyList<GradeRecord>> PreviewReassignmentAsync(
        ReassignGradeTeacherRequest request,
        GradeStoreCallScope scope,
        CancellationToken ct = default);

    Task<ReassignGradeTeacherResult> ReassignTeacherAsync(
        ReassignGradeTeacherRequest request,
        string operationId,
        GradeStoreCallScope scope,
        CancellationToken ct = default);

    Task<bool> IsTeacherEligibleForCycleAsync(
        int teacherId,
        string schoolYear,
        GradeStoreCallScope scope,
        CancellationToken ct = default);

    Task<GradeCorrectionSnapshot> GetCorrectionSnapshotAsync(
        int gradeId,
        string schoolYear,
        GradeStoreCallScope scope,
        CancellationToken ct = default);

    Task<GradeStoreMutationResponse> CorrectAsync(
        GradeCorrectionHttpRequest request,
        string operationId,
        GradeStoreCallScope scope,
        CancellationToken ct = default);

    Task<GradeTeacherCorrectionSnapshot> GetTeacherCorrectionSnapshotAsync(
        int gradeId,
        string schoolYear,
        GradeStoreCallScope scope,
        CancellationToken ct = default);

    Task<IReadOnlyList<EligibleTeacherOption>> ListEligibleTeachersAsync(
        string schoolYear,
        GradeStoreCallScope scope,
        CancellationToken ct = default);

    Task<GradeStoreMutationResponse> CorrectTeacherAsync(
        GradeTeacherCorrectionHttpRequest request,
        string operationId,
        GradeStoreCallScope scope,
        CancellationToken ct = default);

    Task<CorrectionPrepareResponse> PrepareCorrectionAsync(
        CorrectionPrepareRequest request,
        GradeStoreCallScope scope,
        CancellationToken ct = default);
}

/// <summary>HTTP client for the editable grade-sheet store facade.</summary>
public sealed class GradeStoreHttpClient : IGradeStoreHttpClient
{
    private readonly HttpClient _httpClient;
    private readonly ConfigVersionTracker _configVersions = new();

    public GradeStoreHttpClient(HttpClient httpClient)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        _httpClient = httpClient;
    }

    public long LastObservedConfigVersion => _configVersions.LastObservedConfigVersion;

    public bool HasObservedConfigVersion => _configVersions.HasObservedConfigVersion;

    public Task<GradePage> ListAsync(
        GradeFilter filter,
        GradeStoreCallScope scope,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(scope);
        return SendAsync<GradeFilter, GradePage>(
            HttpMethod.Post, "/api/v1/grades/store/list", filter, operationId: null, scope, ct);
    }

    public Task<IReadOnlyList<GradeRecord>> ListByStudentAsync(
        string studentCode,
        string schoolYear,
        GradeStoreCallScope scope,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(studentCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        ArgumentNullException.ThrowIfNull(scope);

        string path = "/api/v1/grades/store/by-student?studentCode="
            + Uri.EscapeDataString(studentCode.Trim())
            + "&schoolYear="
            + Uri.EscapeDataString(schoolYear.Trim());
        return SendAsync<IReadOnlyList<GradeRecord>>(HttpMethod.Get, path, scope, ct);
    }

    public Task<IReadOnlyList<GradeRecord>> ListByYearAsync(
        string schoolYear,
        GradeStoreCallScope scope,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        ArgumentNullException.ThrowIfNull(scope);

        string path = "/api/v1/grades/store/by-year?schoolYear="
            + Uri.EscapeDataString(schoolYear.Trim());
        return SendAsync<IReadOnlyList<GradeRecord>>(HttpMethod.Get, path, scope, ct);
    }

    public Task<IReadOnlyList<GradeRecord>> ListZeroGradesAsync(
        GradeFilter filter,
        GradeStoreCallScope scope,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(scope);
        return SendAsync<GradeFilter, IReadOnlyList<GradeRecord>>(
            HttpMethod.Post, "/api/v1/grades/store/zero-grades", filter, operationId: null, scope, ct);
    }

    public Task<IReadOnlyList<GradeRecord>> ListUnresolvedTeacherAsync(
        string schoolYear,
        GradeStoreCallScope scope,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        ArgumentNullException.ThrowIfNull(scope);

        string path = "/api/v1/grades/store/unresolved-teachers?schoolYear="
            + Uri.EscapeDataString(schoolYear.Trim());
        return SendAsync<IReadOnlyList<GradeRecord>>(HttpMethod.Get, path, scope, ct);
    }

    public Task<IReadOnlyList<GradeRecord>> ResolveTeacherAsync(
        ResolveGradeTeacherRequest request,
        string operationId,
        GradeStoreCallScope scope,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        ArgumentNullException.ThrowIfNull(scope);
        return SendAsync<ResolveGradeTeacherRequest, IReadOnlyList<GradeRecord>>(
            HttpMethod.Post, "/api/v1/grades/store/resolve-teacher", request, operationId, scope, ct);
    }

    public Task<GradeStoreMutationResponse> SaveAsync(
        GradeRecord record,
        string operationId,
        GradeStoreCallScope scope,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        ArgumentNullException.ThrowIfNull(scope);
        return SendAsync<GradeStoreSaveRequest, GradeStoreMutationResponse>(
            HttpMethod.Post,
            "/api/v1/grades/store/save",
            new GradeStoreSaveRequest(record),
            operationId,
            scope,
            ct);
    }

    public Task<GradeStoreSaveManyResponse> SaveManyWithResultsAsync(
        IReadOnlyList<GradeRecord> records,
        string operationId,
        GradeStoreCallScope scope,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(records);
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        ArgumentNullException.ThrowIfNull(scope);
        return SendAsync<GradeStoreSaveManyRequest, GradeStoreSaveManyResponse>(
            HttpMethod.Post,
            "/api/v1/grades/store/save-many",
            new GradeStoreSaveManyRequest(records),
            operationId,
            scope,
            ct);
    }

    public Task<GradeStoreMutationResponse> DeleteAsync(
        int id,
        string schoolYear,
        string? reason,
        string operationId,
        GradeStoreCallScope scope,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        ArgumentNullException.ThrowIfNull(scope);

        StringBuilder path = new("/api/v1/grades/store/");
        path.Append(id.ToString(CultureInfo.InvariantCulture));
        path.Append("?schoolYear=").Append(Uri.EscapeDataString(schoolYear.Trim()));
        if (!string.IsNullOrWhiteSpace(reason))
        {
            path.Append("&reason=").Append(Uri.EscapeDataString(reason.Trim()));
        }

        return SendAsync<GradeStoreMutationResponse>(HttpMethod.Delete, path.ToString(), operationId, scope, ct);
    }

    public Task<GradeRecord?> FindByIdAsync(
        int id,
        GradeStoreCallScope scope,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        string path = "/api/v1/grades/store/" + id.ToString(CultureInfo.InvariantCulture);
        return SendAsync<GradeRecord?>(HttpMethod.Get, path, scope, ct);
    }

    public Task<IReadOnlyList<GradeRecord>> PreviewReassignmentAsync(
        ReassignGradeTeacherRequest request,
        GradeStoreCallScope scope,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(scope);
        return SendAsync<ReassignGradeTeacherRequest, IReadOnlyList<GradeRecord>>(
            HttpMethod.Post,
            "/api/v1/grades/store/preview-reassignment",
            request,
            operationId: null,
            scope,
            ct);
    }

    public Task<ReassignGradeTeacherResult> ReassignTeacherAsync(
        ReassignGradeTeacherRequest request,
        string operationId,
        GradeStoreCallScope scope,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        ArgumentNullException.ThrowIfNull(scope);
        return SendAsync<ReassignGradeTeacherRequest, ReassignGradeTeacherResult>(
            HttpMethod.Post,
            "/api/v1/grades/store/reassign-teacher",
            request,
            operationId,
            scope,
            ct);
    }

    public Task<bool> IsTeacherEligibleForCycleAsync(
        int teacherId,
        string schoolYear,
        GradeStoreCallScope scope,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        ArgumentNullException.ThrowIfNull(scope);

        string path = "/api/v1/grades/store/teacher-eligible?teacherId="
            + teacherId.ToString(CultureInfo.InvariantCulture)
            + "&schoolYear="
            + Uri.EscapeDataString(schoolYear.Trim());
        return SendAsync<bool>(HttpMethod.Get, path, scope, ct);
    }

    public Task<GradeCorrectionSnapshot> GetCorrectionSnapshotAsync(
        int gradeId,
        string schoolYear,
        GradeStoreCallScope scope,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        ArgumentNullException.ThrowIfNull(scope);

        string path = "/api/v1/grades/store/correction-snapshot/"
            + gradeId.ToString(CultureInfo.InvariantCulture)
            + "?schoolYear="
            + Uri.EscapeDataString(schoolYear.Trim());
        return SendAsync<GradeCorrectionSnapshot>(HttpMethod.Get, path, scope, ct);
    }

    public Task<GradeStoreMutationResponse> CorrectAsync(
        GradeCorrectionHttpRequest request,
        string operationId,
        GradeStoreCallScope scope,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        ArgumentNullException.ThrowIfNull(scope);
        return SendAsync<GradeCorrectionHttpRequest, GradeStoreMutationResponse>(
            HttpMethod.Post,
            "/api/v1/grades/store/correct",
            request,
            operationId,
            scope,
            ct);
    }

    public Task<GradeTeacherCorrectionSnapshot> GetTeacherCorrectionSnapshotAsync(
        int gradeId,
        string schoolYear,
        GradeStoreCallScope scope,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        ArgumentNullException.ThrowIfNull(scope);

        string path = "/api/v1/grades/store/teacher-correction-snapshot/"
            + gradeId.ToString(CultureInfo.InvariantCulture)
            + "?schoolYear="
            + Uri.EscapeDataString(schoolYear.Trim());
        return SendAsync<GradeTeacherCorrectionSnapshot>(HttpMethod.Get, path, scope, ct);
    }

    public Task<IReadOnlyList<EligibleTeacherOption>> ListEligibleTeachersAsync(
        string schoolYear,
        GradeStoreCallScope scope,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        ArgumentNullException.ThrowIfNull(scope);

        string path = "/api/v1/grades/store/teacher-correction/eligible?schoolYear="
            + Uri.EscapeDataString(schoolYear.Trim());
        return SendAsync<IReadOnlyList<EligibleTeacherOption>>(HttpMethod.Get, path, scope, ct);
    }

    public Task<GradeStoreMutationResponse> CorrectTeacherAsync(
        GradeTeacherCorrectionHttpRequest request,
        string operationId,
        GradeStoreCallScope scope,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        ArgumentNullException.ThrowIfNull(scope);
        return SendAsync<GradeTeacherCorrectionHttpRequest, GradeStoreMutationResponse>(
            HttpMethod.Post,
            "/api/v1/grades/store/teacher-correct",
            request,
            operationId,
            scope,
            ct);
    }

    public Task<CorrectionPrepareResponse> PrepareCorrectionAsync(
        CorrectionPrepareRequest request,
        GradeStoreCallScope scope,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(scope);
        return SendAsync<CorrectionPrepareRequest, CorrectionPrepareResponse>(
            HttpMethod.Post,
            "/api/v1/corrections/prepare",
            request,
            operationId: null,
            scope,
            ct);
    }

    private Task<TResponse> SendAsync<TResponse>(
        HttpMethod method,
        string relativePath,
        GradeStoreCallScope scope,
        CancellationToken ct) =>
        SendAsync<TResponse>(method, relativePath, operationId: null, scope, ct);

    private Task<TResponse> SendAsync<TResponse>(
        HttpMethod method,
        string relativePath,
        string? operationId,
        GradeStoreCallScope scope,
        CancellationToken ct) =>
        SendCoreAsync<TResponse>(method, relativePath, payload: null, operationId, scope, ct);

    private Task<TResponse> SendAsync<TRequest, TResponse>(
        HttpMethod method,
        string relativePath,
        TRequest payload,
        string? operationId,
        GradeStoreCallScope scope,
        CancellationToken ct) =>
        SendCoreAsync<TResponse>(method, relativePath, payload, operationId, scope, ct);

    private async Task<TResponse> SendCoreAsync<TResponse>(
        HttpMethod method,
        string relativePath,
        object? payload,
        string? operationId,
        GradeStoreCallScope scope,
        CancellationToken ct)
    {
        using HttpRequestMessage request = CreateRequest(method, relativePath, scope, operationId);
        if (payload is not null)
        {
            request.Content = JsonContent.Create(payload, payload.GetType(), options: Pencil2ClientHttp.JsonOptions);
        }

        ConfigVersionRequestIdentity identity = ConfigVersionTracker.CaptureRequestIdentity(request);
        _configVersions.RegisterRequest(identity);
        using HttpResponseMessage response = await _httpClient.SendAsync(request, ct).ConfigureAwait(false);
        ObserveConfigVersion(response, identity);
        if (!response.IsSuccessStatusCode)
        {
            throw await Pencil2ClientHttp.CreateApiExceptionAsync(response, ct).ConfigureAwait(false);
        }

        return await Pencil2ClientHttp.ReadJsonAsync<TResponse>(response, ct).ConfigureAwait(false);
    }

    private static HttpRequestMessage CreateRequest(
        HttpMethod method,
        string relativePath,
        GradeStoreCallScope scope,
        string? operationId) =>
        Pencil2ClientHttp.CreateRequest(
            method,
            relativePath,
            scope.SessionToken,
            scope.CycleCode,
            scope.SchoolYear,
            scope.AppVersion,
            operationId,
            scope.SchoolCode);

    private void ObserveConfigVersion(HttpResponseMessage response, ConfigVersionRequestIdentity identity) =>
        _configVersions.Observe(response, identity, configVersionChanged: null);
}
