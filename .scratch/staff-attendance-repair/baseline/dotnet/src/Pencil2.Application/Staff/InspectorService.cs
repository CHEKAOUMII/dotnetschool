// Shared staff/students reconstruction (§5.3 / rebuild plan §6.2): inspectors CRUD.
// Ports js/pages/inspectors.js + main/repos/inspectors.js: stats come from the
// backend (not the filtered list), search is a lowercase contains over
// last+first / specialty / email (NOT trimmed or normalized — PQ), status and
// specialty filters apply afterwards, page size 20, and the specialty dropdown
// comes from the subject catalog with the legacy spreadsheet junk-name filter.
// Writes require Capability.InspectorsWrite (legacy: everyone but viewer on a page
// only principal/supervisor/external-guardian can open — rebuild plan §4.3).
using System.Globalization;
using Pencil2.Application.Auth;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Teachers;

namespace Pencil2.Application.Staff;

public sealed class InspectorService : IInspectorService
{
    private const int DefaultPageSize = 20;

    /// <summary>Spreadsheet junk names legacy <c>loadSubjects</c> filters out
    /// (inspectors.js L42), compared case-insensitively on the trimmed value.</summary>
    private static readonly HashSet<string> JunkSpecialties = new(StringComparer.OrdinalIgnoreCase)
    {
        "sheet", "sheet1", "feuil1", "notes", "notescc", "note", "ورقة1", "ورقة",
    };

    private static readonly CultureInfo ArabicCulture = CultureInfo.GetCultureInfo("ar");

    private readonly IInspectorRepository _repo;
    private readonly IActorProvider _actor;
    private readonly ISchoolYearProvider _schoolYears;
    private readonly TimeProvider _clock;

    public InspectorService(
        IInspectorRepository repo,
        IActorProvider actor,
        ISchoolYearProvider schoolYears,
        TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(repo);
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(schoolYears);
        _repo = repo;
        _actor = actor;
        _schoolYears = schoolYears;
        _clock = clock ?? TimeProvider.System;
    }

    // ── Queries ──

    /// <summary>Legacy <c>applyFilters</c> + <c>renderInspectors</c>: search, then
    /// status + specialty filters, then paging with global row numbers.</summary>
    [ReadOnlyOperation]
    public async Task<InspectorPage> QueryAsync(InspectorFilter filter, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        IReadOnlyList<Inspector> rows = await _repo.ListAsync(filter.SchoolYear, ct).ConfigureAwait(false);

        IEnumerable<Inspector> filtered = rows;
        string query = filter.SearchText?.ToLowerInvariant() ?? string.Empty;
        if (query.Length > 0)
        {
            filtered = filtered.Where(r => MatchesSearch(r, query));
        }

        if (!string.IsNullOrEmpty(filter.Status))
        {
            filtered = filtered.Where(r => string.Equals(r.Status, filter.Status, StringComparison.Ordinal));
        }

        if (!string.IsNullOrEmpty(filter.Specialty))
        {
            filtered = filtered.Where(r => string.Equals(r.Specialty, filter.Specialty, StringComparison.Ordinal));
        }

        List<Inspector> list = filtered.ToList();
        int pageSize = filter.PageSize > 0 ? filter.PageSize : DefaultPageSize;
        int totalPages = Pagination.TotalPages(list.Count, pageSize);
        int page = Pagination.ClampPage(filter.Page, totalPages);
        int start = (page - 1) * pageSize;

        List<InspectorRow> pageRows = new(Math.Min(pageSize, Math.Max(0, list.Count - start)));
        for (int i = start; i < Math.Min(start + pageSize, list.Count); i++)
        {
            pageRows.Add(new InspectorRow(list[i], i + 1));
        }

        return new InspectorPage(list.Count, pageRows);
    }

    /// <summary>Backend stats (legacy <c>inspectors.getStats</c>); the visit-month count
    /// is scoped by <c>last_visit_date</c> against today's local date.</summary>
    public async Task<InspectorStats> GetStatsAsync(CancellationToken ct = default)
    {
        string year = await RequireSchoolYearAsync(ct).ConfigureAwait(false);
        DateOnly today = DateOnly.FromDateTime(_clock.GetLocalNow().DateTime);
        return await _repo.GetStatsAsync(year, today, ct).ConfigureAwait(false);
    }

    /// <summary>Specialty dropdown from the subject catalog with the legacy junk filter
    /// (inspectors.js <c>loadSubjects</c>), trimmed/deduped/sorted Arabic-aware.</summary>
    public Task<IReadOnlyList<string>> GetSpecialtyOptionsAsync(CancellationToken ct = default) =>
        Task.FromResult(SanitizeSpecialties(SubjectCatalog.CodeToLabel.Values));

    /// <summary>Distinct specialties of live rows for the active school year (legacy populateSpecialtyFilter).</summary>
    public async Task<IReadOnlyList<string>> GetFilterSpecialtiesAsync(CancellationToken ct = default)
    {
        string year = await RequireSchoolYearAsync(ct).ConfigureAwait(false);
        return await _repo.GetSpecialtiesAsync(year, ct).ConfigureAwait(false);
    }

    /// <summary>Ports the legacy subject sanitation: trim, drop empties and the junk
    /// spreadsheet names (case-insensitive), dedupe, sort with <c>compareSubjects</c>'s
    /// Arabic tail (<c>localeCompare('ar')</c>). Exposed pure for tests.</summary>
    public static IReadOnlyList<string> SanitizeSpecialties(IEnumerable<string?> raw)
    {
        ArgumentNullException.ThrowIfNull(raw);
        List<string> cleaned = new();
        foreach (string? value in raw)
        {
            string trimmed = (value ?? string.Empty).Trim();
            if (trimmed.Length == 0 || JunkSpecialties.Contains(trimmed.ToLowerInvariant()))
            {
                continue;
            }

            if (!cleaned.Contains(trimmed, StringComparer.Ordinal))
            {
                cleaned.Add(trimmed);
            }
        }

        return cleaned.Order(StringComparer.Create(ArabicCulture, ignoreCase: false)).ToList();
    }

    // ── Writes (legacy inline form; every write requires InspectorsWrite) ──

    public async Task<InspectorSaveResult> AddAsync(Inspector inspector, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(inspector);
        AccessPolicy.Require(_actor.Current, Capability.InspectorsWrite);
        string? error = Validate(inspector);
        if (error is not null)
        {
            return new InspectorSaveResult(error, null);
        }

        DateTime now = _clock.GetUtcNow().UtcDateTime;
        Inspector saved = new()
        {
            SchoolYear = await ResolveSchoolYearAsync(inspector.SchoolYear, ct).ConfigureAwait(false),
            LastName = inspector.LastName.Trim(),
            FirstName = inspector.FirstName.Trim(),
            Specialty = inspector.Specialty.Trim(),
            Phone = BlankToNull(inspector.Phone),
            Email = BlankToNull(inspector.Email),
            Status = BlankToNull(inspector.Status) ?? "نشط",
            LastVisitDate = inspector.LastVisitDate,
            Notes = BlankToNull(inspector.Notes),
            CreatedAt = now,
            UpdatedAt = now,
        };
        await _repo.AddAsync(saved, ct).ConfigureAwait(false);
        return new InspectorSaveResult(null, saved);
    }

    /// <summary>Edit mode: only the whitelisted fields change (names, specialty, phone,
    /// email, status, last_visit_date, notes) — the school year and audit stamps do not.</summary>
    public async Task<InspectorSaveResult> UpdateAsync(Inspector inspector, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(inspector);
        AccessPolicy.Require(_actor.Current, Capability.InspectorsWrite);
        string? error = Validate(inspector);
        if (error is not null)
        {
            return new InspectorSaveResult(error, null);
        }

        Inspector? existing = await _repo.GetAsync(inspector.Id, ct).ConfigureAwait(false);
        if (existing is null)
        {
            return new InspectorSaveResult("المفتش غير موجود", null);
        }

        existing.LastName = inspector.LastName.Trim();
        existing.FirstName = inspector.FirstName.Trim();
        existing.Specialty = inspector.Specialty.Trim();
        existing.Phone = BlankToNull(inspector.Phone);
        existing.Email = BlankToNull(inspector.Email);
        existing.Status = BlankToNull(inspector.Status) ?? existing.Status;
        existing.LastVisitDate = inspector.LastVisitDate;
        existing.Notes = BlankToNull(inspector.Notes);
        existing.UpdatedAt = _clock.GetUtcNow().UtcDateTime;
        await _repo.UpdateAsync(existing, ct).ConfigureAwait(false);
        return new InspectorSaveResult(null, existing);
    }

    /// <summary>Soft delete (PF-1/Q5 replaces the legacy hard delete); viewers denied.</summary>
    public Task DeleteAsync(int id, CancellationToken ct = default)
    {
        AccessPolicy.Require(_actor.Current, Capability.InspectorsWrite);
        return _repo.DeleteAsync(id, ct);
    }

    // ── Helpers ──

    private static bool MatchesSearch(Inspector inspector, string query)
    {
        // Legacy: name = (last_name + ' ' + first_name).toLowerCase(); the query is
        // lower-cased but never trimmed or normalized (PQ parity note).
        string name = string.Concat(inspector.LastName, " ", inspector.FirstName).ToLowerInvariant();
        return name.Contains(query, StringComparison.Ordinal)
            || (inspector.Specialty ?? string.Empty).ToLowerInvariant().Contains(query, StringComparison.Ordinal)
            || (inspector.Email ?? string.Empty).ToLowerInvariant().Contains(query, StringComparison.Ordinal);
    }

    private static string? Validate(Inspector inspector)
    {
        if (string.IsNullOrWhiteSpace(inspector.LastName))
        {
            return "الاسم الأخير مطلوب";
        }

        if (string.IsNullOrWhiteSpace(inspector.FirstName))
        {
            return "الاسم الأول مطلوب";
        }

        if (string.IsNullOrWhiteSpace(inspector.Specialty))
        {
            return "التخصص مطلوب";
        }

        return null;
    }

    private async Task<string> RequireSchoolYearAsync(CancellationToken ct)
    {
        string? year = await _schoolYears.GetActiveAsync(ct).ConfigureAwait(false);
        return year ?? string.Empty;
    }

    private async Task<string> ResolveSchoolYearAsync(string fallback, CancellationToken ct)
    {
        string? year = await _schoolYears.GetActiveAsync(ct).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(year))
        {
            return year.Trim();
        }

        return fallback.Trim();
    }

    private static string? BlankToNull(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
