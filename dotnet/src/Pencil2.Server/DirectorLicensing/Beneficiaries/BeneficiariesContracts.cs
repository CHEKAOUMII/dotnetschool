namespace Pencil2.Server.DirectorLicensing;

/// <summary>
/// Stage 16 beneficiaries dashboard contracts (implementation plan P16,
/// verification case V20). Every row is one approved institution from the
/// shared <c>director.school_profiles</c> registry table; pending school
/// registration requests are not institutions and never appear as rows.
/// No DTO in this unit carries a director identity, a local office user id,
/// a contact value, a payment reference, an archive manifest reference or
/// any school-database content (V20 forbids director/office identity here).
/// </summary>
internal static class BeneficiariesActivity
{
    internal const string Registered = "registered";
    internal const string Benefited = "benefited";
    internal const string Active = "active";
    internal const string Trial = "trial";
    internal const string Archived = "archived";
    internal const string Expiring7 = "expiring7";

    internal static readonly string[] All =
        [Registered, Benefited, Active, Trial, Archived, Expiring7];
}

/// <summary>Derived per-institution activity labels. Archive state is independent.</summary>
internal static class BeneficiaryActivityStatus
{
    internal const string Active = "Active";
    internal const string Trial = "Trial";
    internal const string Registered = "Registered";

    internal static string Derive(bool active, bool trial) =>
        active ? Active : trial ? Trial : Registered;
}

/// <summary>Archive statuses that still wait for a claim or a purge (contracts section 7).</summary>
internal static class BeneficiariesArchiveStatuses
{
    internal static readonly string[] WaitingForClaimOrPurge =
    [
        "Archiving", "Sealed", "Reserved", "Restoring",
        "Hold", "PurgePending", "PurgeOverdue", "Purging",
    ];

    internal static readonly string[] All =
    [
        "Archiving", "Sealed", "Reserved", "Restoring", "Restored",
        "Hold", "PurgePending", "PurgeOverdue", "Purging",
        "OperationallyDeleted", "BackupExpiryVerified",
    ];
}

/// <summary>Invalid beneficiaries filter input. The endpoint answers 422 with the field name.</summary>
internal sealed class BeneficiariesFilterException(string field, string message) : Exception(message)
{
    internal string Field { get; } = field;
}

/// <summary>
/// One parsed, validated beneficiaries filter set. The same set drives the
/// counters, the geography/cycle distributions and the paged table (P16:
/// "use the same filters for the counters, the distribution and the table").
/// </summary>
/// <param name="Search">Free text matched against school name or official code.</param>
/// <param name="Academy">Exact academy (region) value, or <see cref="UnsetValue"/> for a missing value.</param>
/// <param name="Directorate">Exact directorate value, or <see cref="UnsetValue"/> for a missing value.</param>
/// <param name="Commune">Exact commune value, or <see cref="UnsetValue"/> for a missing value.</param>
/// <param name="Cycle">Exact element of the institution cycles array.</param>
/// <param name="Activity">One of <see cref="BeneficiariesActivity"/> values, or null for all.</param>
/// <param name="ArchiveStatus">Exact archive status from <see cref="BeneficiariesArchiveStatuses.All"/>.</param>
/// <param name="LicenseKind">Paid or Grant; scopes the currently-active predicate only.</param>
internal sealed record BeneficiariesFilter(
    string? Search,
    string? Academy,
    string? Directorate,
    string? Commune,
    string? Cycle,
    string? Activity,
    string? ArchiveStatus,
    string? LicenseKind,
    int Page,
    int PageSize)
{
    /// <summary>Filter sentinel selecting rows whose geography value is missing.</summary>
    internal const string UnsetValue = "__unset__";

    internal const int DefaultPageSize = 50;
    internal const int MaxPageSize = 100;

    internal static BeneficiariesFilter Parse(
        string? search,
        string? academy,
        string? directorate,
        string? commune,
        string? cycle,
        string? activity,
        string? archiveStatus,
        string? licenseKind,
        string? page,
        string? pageSize)
    {
        string? normalizedActivity = Normalize(activity);
        if (normalizedActivity is not null)
        {
            normalizedActivity = normalizedActivity.ToLowerInvariant();
            if (!BeneficiariesActivity.All.Contains(normalizedActivity, StringComparer.Ordinal))
            {
                throw new BeneficiariesFilterException(
                    "activity", "قيمة مرشح النشاط غير معروفة.");
            }

            if (normalizedActivity == BeneficiariesActivity.Registered)
            {
                normalizedActivity = null;
            }
        }

        string? normalizedArchive = Normalize(archiveStatus);
        if (normalizedArchive is not null
            && !BeneficiariesArchiveStatuses.All.Contains(normalizedArchive, StringComparer.Ordinal))
        {
            throw new BeneficiariesFilterException(
                "archiveStatus", "قيمة حالة الأرشيف غير معروفة.");
        }

        string? normalizedLicense = Normalize(licenseKind);
        if (normalizedLicense is not null
            && normalizedLicense is not ("Paid" or "Grant"))
        {
            throw new BeneficiariesFilterException(
                "licenseKind", "قيمة نوع الترخيص يجب أن تكون Paid أو Grant.");
        }

        return new BeneficiariesFilter(
            Bounded(search, "q", 200),
            BoundedAllowUnset(academy, "academy"),
            BoundedAllowUnset(directorate, "directorate"),
            BoundedAllowUnset(commune, "commune"),
            Bounded(cycle, "cycle", 100),
            normalizedActivity,
            normalizedArchive,
            normalizedLicense,
            ParsePage(page),
            ParsePageSize(pageSize));
    }

    private static string? Normalize(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? Bounded(string? value, string field, int maxLength)
    {
        string? normalized = Normalize(value);
        if (normalized is not null && normalized.Length > maxLength)
        {
            throw new BeneficiariesFilterException(
                field, "قيمة المرشح أطول من الحد المسموح.");
        }

        return normalized;
    }

    private static string? BoundedAllowUnset(string? value, string field) =>
        Bounded(value, field, 200);

    private static int ParsePage(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return 1;
        }

        if (!int.TryParse(raw.Trim(), out int page))
        {
            throw new BeneficiariesFilterException("page", "رقم الصفحة يجب أن يكون عدداً صحيحاً.");
        }

        return Math.Max(1, page);
    }

    private static int ParsePageSize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return DefaultPageSize;
        }

        if (!int.TryParse(raw.Trim(), out int pageSize))
        {
            throw new BeneficiariesFilterException("pageSize", "حجم الصفحة يجب أن يكون عدداً صحيحاً.");
        }

        return Math.Clamp(pageSize, 1, MaxPageSize);
    }
}

/// <summary>One beneficiaries table row. Commercial state and archive state are independent fields.</summary>
internal sealed record BeneficiaryRowResponse(
    Guid TenantId,
    string? SchoolCode,
    string? SchoolName,
    string? Academy,
    string? Directorate,
    string? Commune,
    IReadOnlyList<string> Cycles,
    DateTimeOffset CreatedAtUtc,
    bool Benefited,
    bool Active,
    bool Trial,
    bool Archived,
    bool ExpiringWithin7Days,
    string ActivityStatus,
    string? CurrentLicenseKind,
    DateTimeOffset? CurrentLicenseEndsAtUtc,
    DateTimeOffset? FirstBenefitAtUtc,
    DateTimeOffset? LastBenefitAtUtc,
    string? ArchiveStatus,
    long? ArchiveGeneration,
    DateTimeOffset? ArchiveCutoffUtc,
    DateTimeOffset? ArchivePurgeAtUtc,
    int? ArchiveDaysRemaining);

/// <summary>Paged beneficiaries list. <c>Total</c> counts distinct institutions after the same filters.</summary>
internal sealed record BeneficiariesListResponse(
    IReadOnlyList<BeneficiaryRowResponse> Items,
    long Total,
    int Page,
    int PageSize,
    DateTimeOffset GeneratedAtUtc);

/// <summary>One geography bucket. A null key is the "غير محدد" (unspecified) bucket.</summary>
internal sealed record BeneficiaryAcademyCountResponse(string? Academy, long Count);

/// <summary>Directorates grouped under their academy.</summary>
internal sealed record BeneficiaryDirectorateCountResponse(string? Academy, string? Directorate, long Count);

/// <summary>Communes grouped under academy and directorate.</summary>
internal sealed record BeneficiaryCommuneCountResponse(string? Academy, string? Directorate, string? Commune, long Count);

/// <summary>One cycle bucket. An institution with several cycles appears once per cycle here.</summary>
internal sealed record BeneficiaryCycleCountResponse(string? Cycle, long Count);

/// <summary>
/// Aggregates only: the five selectable counters plus geography and cycle
/// distributions, all computed under the same filters as the table. This is
/// the only beneficiaries payload shape fit for a read-only delegated
/// operator; individual rows and details stay owner-only (parent wiring).
/// </summary>
internal sealed record BeneficiariesSummaryResponse(
    long Registered,
    long Benefited,
    long Active,
    long Trial,
    long Archived,
    long ExpiringWithin7Days,
    IReadOnlyList<BeneficiaryAcademyCountResponse> Academies,
    IReadOnlyList<BeneficiaryDirectorateCountResponse> Directorates,
    IReadOnlyList<BeneficiaryCommuneCountResponse> Communes,
    IReadOnlyList<BeneficiaryCycleCountResponse> Cycles,
    DateTimeOffset GeneratedAtUtc);

/// <summary>
/// One entry of the institution card timeline: a licence grant, a trial, an
/// assignment change or an archive generation. Director and office identity
/// are deliberately absent.
/// </summary>
internal sealed record BeneficiaryTimelineEntryResponse(
    string Kind,
    string Status,
    DateTimeOffset? StartsAtUtc,
    DateTimeOffset? EndsAtUtc,
    DateTimeOffset? OccurredAtUtc,
    long? Generation);

/// <summary>
/// A school request linked to the institution card by tenant id. Only the
/// reference, kind, status, revision and date are exposed; no request
/// message and no school content travel with the card.
/// </summary>
internal sealed record BeneficiaryLinkedRequestResponse(
    Guid Id,
    string Kind,
    string Status,
    long Revision,
    DateTimeOffset CreatedAtUtc);

/// <summary>Full institution card for the owner-only details view.</summary>
internal sealed record BeneficiaryDetailResponse(
    BeneficiaryRowResponse Beneficiary,
    IReadOnlyList<BeneficiaryTimelineEntryResponse> Timeline,
    IReadOnlyList<BeneficiaryLinkedRequestResponse> LinkedRequests,
    DateTimeOffset GeneratedAtUtc);

/// <summary>422 body for an invalid filter field.</summary>
internal sealed record BeneficiariesErrorResponse(string Field, string Message);
