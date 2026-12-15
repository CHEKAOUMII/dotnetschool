using Npgsql;
using NpgsqlTypes;

namespace Pencil2.Server.DirectorLicensing;

/// <summary>
/// Stage 16 read-only query layer over the shared platform registry
/// (<c>director.*</c> tables in the central registry database). It never
/// opens a school database: every statement reads only
/// <c>school_profiles</c>, <c>school_requests</c>, <c>assignments</c>,
/// <c>licenses</c>, <c>license_ledger</c>, <c>trials</c> and <c>archives</c>
/// on the reports connection, through bound parameters only.
///
/// Counting rules (spec, beneficiaries page; acceptance V20):
/// registered = one row per <c>school_profiles</c> tenant, archived
/// institutions included, pending requests excluded; benefited = a trial
/// that actually started or a Paid/Grant ledger entry for a director with
/// an assignment to the institution; active = a currently valid assignment
/// held by a director whose Paid/Grant licence is valid now; trial = a
/// running <c>TrialActive</c> trial now; archived = a latest archive still
/// waiting for claim or purge; expiring within 7 days = such an archive
/// whose purge instant lies in (now, now + 7 days]. An institution may
/// appear in several counters at once (a successor's trial over an archived
/// institution) and is counted once per counter. After an archive is
/// operationally deleted the institution stays registered and benefited but
/// leaves the archived counter, and its card remains.
/// </summary>
internal sealed class BeneficiariesQueryService
{
    private const string WaitingArchiveStatuses =
        "'Archiving','Sealed','Reserved','Restoring','Hold','PurgePending','PurgeOverdue','Purging'";

    private const string BenefitedCondition = """
        (exists (select 1 from director.trials bt
                  where bt.tenant_id = sp.tenant_id and bt.starts_at is not null)
         or exists (select 1 from director.license_ledger bl
                     join director.assignments ba on ba.director_id = bl.director_id
                    where ba.tenant_id = sp.tenant_id and bl.kind in ('Paid','Grant')))
        """;

    private const string ActiveCondition = """
        exists (select 1 from director.assignments aa
                 join director.licenses al on al.director_id = aa.director_id
                where aa.tenant_id = sp.tenant_id
                  and aa.status in ('Active','Ending')
                  and (aa.starts_at is null or aa.starts_at <= @now)
                  and (aa.ends_at is null or aa.ends_at > @now)
                  and al.kind in ('Paid','Grant')
                  and (@licenseKind is null or al.kind = @licenseKind)
                  and al.starts_at <= @now and al.ends_at > @now)
        """;

    private const string TrialCondition = """
        exists (select 1 from director.trials tt
                 where tt.tenant_id = sp.tenant_id and tt.status = 'TrialActive'
                   and tt.starts_at is not null and tt.starts_at <= @now
                   and (tt.ends_at is null or tt.ends_at > @now))
        """;

    private const string ArchivedCondition =
        "exists (select 1 from director.archives fa where fa.tenant_id = sp.tenant_id "
        + "and fa.status in (" + WaitingArchiveStatuses + "))";

    private const string Expiring7Condition =
        "exists (select 1 from director.archives fe where fe.tenant_id = sp.tenant_id "
        + "and fe.status in (" + WaitingArchiveStatuses + ") "
        + "and fe.purge_at > @now and fe.purge_at <= @now + interval '7 days')";

    private static readonly string RowSelect = $"""
        select sp.tenant_id, sp.school_code, sp.school_name, sp.academy, sp.directorate, sp.commune,
               coalesce(sp.cycles, array[]::text[]) as cycles, sp.created_at,
               {BenefitedCondition} as benefited,
               {ActiveCondition} as active,
               {TrialCondition} as trial,
               {ArchivedCondition} as archived,
               {Expiring7Condition} as expiring7,
               la.archive_status, la.generation, la.cutoff, la.purge_at,
               lc.kind as license_kind, lc.ends_at as license_ends_at,
               fb.first_at, lb.last_at
          from director.school_profiles sp
          left join lateral (
               select ar.status as archive_status, ar.generation, ar.cutoff, ar.purge_at
                 from director.archives ar
                where ar.tenant_id = sp.tenant_id
                order by ar.generation desc
                limit 1) la on true
          left join lateral (
               select al2.kind, al2.ends_at
                 from director.assignments aa2
                 join director.licenses al2 on al2.director_id = aa2.director_id
                where aa2.tenant_id = sp.tenant_id
                  and aa2.status in ('Active','Ending')
                  and (aa2.starts_at is null or aa2.starts_at <= @now)
                  and (aa2.ends_at is null or aa2.ends_at > @now)
                  and al2.kind in ('Paid','Grant')
                  and (@licenseKind is null or al2.kind = @licenseKind)
                  and al2.starts_at <= @now and al2.ends_at > @now
                order by al2.ends_at desc
                limit 1) lc on true
          left join lateral (
               select min(u.at) as first_at from (
                    select bt2.starts_at as at from director.trials bt2
                     where bt2.tenant_id = sp.tenant_id and bt2.starts_at is not null
                    union all
                    select bl2.starts_at from director.license_ledger bl2
                      join director.assignments ba2 on ba2.director_id = bl2.director_id
                     where ba2.tenant_id = sp.tenant_id and bl2.kind in ('Paid','Grant')) u) fb on true
          left join lateral (
               select max(u.at) as last_at from (
                    select bt3.starts_at as at from director.trials bt3
                     where bt3.tenant_id = sp.tenant_id and bt3.starts_at is not null
                    union all
                    select bl3.starts_at from director.license_ledger bl3
                      join director.assignments ba3 on ba3.director_id = bl3.director_id
                     where ba3.tenant_id = sp.tenant_id and bl3.kind in ('Paid','Grant')) u) lb on true
        """;

    private readonly NpgsqlDataSource _reports;
    private readonly TimeProvider _clock;

    internal BeneficiariesQueryService(NpgsqlDataSource reports, TimeProvider? clock = null)
    {
        _reports = reports;
        _clock = clock ?? TimeProvider.System;
    }

    internal async Task<BeneficiariesListResponse> ListAsync(BeneficiariesFilter filter, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(filter);
        DateTimeOffset now = _clock.GetUtcNow();
        await using NpgsqlConnection connection = await _reports.OpenConnectionAsync(ct).ConfigureAwait(false);

        (string countSql, IReadOnlyList<NpgsqlParameter> countParameters) = BuildCountQuery(filter, now);
        long total = 0;
        await using (NpgsqlCommand countCommand = CreateCommand(connection, countSql, countParameters))
        await using (NpgsqlDataReader countReader = await countCommand.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            if (await countReader.ReadAsync(ct).ConfigureAwait(false))
            {
                total = countReader.GetInt64(0);
            }
        }

        (string listSql, IReadOnlyList<NpgsqlParameter> listParameters) = BuildListQuery(filter, now);
        var items = new List<BeneficiaryRowResponse>();
        await using (NpgsqlCommand listCommand = CreateCommand(connection, listSql, listParameters))
        await using (NpgsqlDataReader reader = await listCommand.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                items.Add(ReadRow(reader, now));
            }
        }

        return new BeneficiariesListResponse(items, total, filter.Page, filter.PageSize, now);
    }

    internal async Task<BeneficiariesSummaryResponse> SummaryAsync(BeneficiariesFilter filter, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(filter);
        DateTimeOffset now = _clock.GetUtcNow();
        await using NpgsqlConnection connection = await _reports.OpenConnectionAsync(ct).ConfigureAwait(false);

        (string countsSql, IReadOnlyList<NpgsqlParameter> countsParameters) = BuildCountsQuery(filter, now);
        long registered = 0, benefited = 0, active = 0, trial = 0, archived = 0, expiring = 0;
        await using (NpgsqlCommand command = CreateCommand(connection, countsSql, countsParameters))
        await using (NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            if (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                registered = reader.GetInt64(0);
                benefited = reader.GetInt64(1);
                active = reader.GetInt64(2);
                trial = reader.GetInt64(3);
                archived = reader.GetInt64(4);
                expiring = reader.GetInt64(5);
            }
        }

        IReadOnlyList<BeneficiaryAcademyCountResponse> academies =
            await ReadAcademiesAsync(connection, filter, now, ct).ConfigureAwait(false);
        IReadOnlyList<BeneficiaryDirectorateCountResponse> directorates =
            await ReadDirectoratesAsync(connection, filter, now, ct).ConfigureAwait(false);
        IReadOnlyList<BeneficiaryCommuneCountResponse> communes =
            await ReadCommunesAsync(connection, filter, now, ct).ConfigureAwait(false);
        IReadOnlyList<BeneficiaryCycleCountResponse> cycles =
            await ReadCyclesAsync(connection, filter, now, ct).ConfigureAwait(false);

        return new BeneficiariesSummaryResponse(
            registered, benefited, active, trial, archived, expiring,
            academies, directorates, communes, cycles, now);
    }

    internal async Task<BeneficiaryDetailResponse?> GetAsync(Guid tenantId, CancellationToken ct)
    {
        DateTimeOffset now = _clock.GetUtcNow();
        await using NpgsqlConnection connection = await _reports.OpenConnectionAsync(ct).ConfigureAwait(false);

        (string rowSql, IReadOnlyList<NpgsqlParameter> rowParameters) = BuildDetailRowQuery(tenantId, now);
        BeneficiaryRowResponse? row = null;
        await using (NpgsqlCommand command = CreateCommand(connection, rowSql, rowParameters))
        await using (NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            if (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                row = ReadRow(reader, now);
            }
        }

        if (row is null)
        {
            return null;
        }

        var timeline = new List<BeneficiaryTimelineEntryResponse>();
        timeline.AddRange(await ReadLicenseTimelineAsync(connection, tenantId, ct).ConfigureAwait(false));
        timeline.AddRange(await ReadTrialTimelineAsync(connection, tenantId, ct).ConfigureAwait(false));
        timeline.AddRange(await ReadAssignmentTimelineAsync(connection, tenantId, ct).ConfigureAwait(false));
        timeline.AddRange(await ReadArchiveTimelineAsync(connection, tenantId, ct).ConfigureAwait(false));
        timeline.Sort(static (left, right) =>
        {
            int byDate = TimelineSortKey(left).CompareTo(TimelineSortKey(right));
            return byDate != 0 ? byDate : string.Compare(left.Kind, right.Kind, StringComparison.Ordinal);
        });

        IReadOnlyList<BeneficiaryLinkedRequestResponse> requests =
            await ReadLinkedRequestsAsync(connection, tenantId, ct).ConfigureAwait(false);

        return new BeneficiaryDetailResponse(row, timeline, requests, now);
    }

    private static DateTimeOffset TimelineSortKey(BeneficiaryTimelineEntryResponse entry) =>
        entry.StartsAtUtc ?? entry.OccurredAtUtc ?? entry.EndsAtUtc ?? DateTimeOffset.MinValue;

    /// <summary>
    /// Whole days until the archive purge instant, rounded up so a purge
    /// later today still counts as one remaining day; a reached or passed
    /// purge instant is zero. Null when the institution has no archive.
    /// </summary>
    internal static int? ArchiveDaysRemaining(DateTimeOffset? purgeAtUtc, DateTimeOffset nowUtc)
    {
        if (purgeAtUtc is null)
        {
            return null;
        }

        if (purgeAtUtc.Value <= nowUtc)
        {
            return 0;
        }

        return (int)Math.Ceiling((purgeAtUtc.Value - nowUtc).TotalDays);
    }

    internal static string EscapeLikePattern(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return "%" + value
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal) + "%";
    }

    internal static (string Sql, IReadOnlyList<NpgsqlParameter> Parameters) BuildListQuery(
        BeneficiariesFilter filter, DateTimeOffset nowUtc)
    {
        string where = BuildWhere(filter, nowUtc, out List<NpgsqlParameter> parameters);
        parameters.Add(new NpgsqlParameter("limit", NpgsqlDbType.Integer) { Value = filter.PageSize });
        parameters.Add(new NpgsqlParameter("offset", NpgsqlDbType.Integer)
        {
            Value = (filter.Page - 1) * filter.PageSize,
        });
        string sql = RowSelect + where
            + "\n order by sp.school_name asc nulls last, sp.school_code asc nulls last, sp.tenant_id asc"
            + "\n limit @limit offset @offset";
        return (sql, parameters);
    }

    internal static (string Sql, IReadOnlyList<NpgsqlParameter> Parameters) BuildCountQuery(
        BeneficiariesFilter filter, DateTimeOffset nowUtc)
    {
        string where = BuildWhere(filter, nowUtc, out List<NpgsqlParameter> parameters);
        string sql = "select count(*) from director.school_profiles sp" + where;
        return (sql, parameters);
    }

    internal static (string Sql, IReadOnlyList<NpgsqlParameter> Parameters) BuildCountsQuery(
        BeneficiariesFilter filter, DateTimeOffset nowUtc)
    {
        string where = BuildWhere(filter, nowUtc, out List<NpgsqlParameter> parameters);
        string sql = "select count(*),"
            + " count(*) filter (where " + BenefitedCondition + "),"
            + " count(*) filter (where " + ActiveCondition + "),"
            + " count(*) filter (where " + TrialCondition + "),"
            + " count(*) filter (where " + ArchivedCondition + "),"
            + " count(*) filter (where " + Expiring7Condition + ")"
            + " from director.school_profiles sp" + where;
        return (sql, parameters);
    }

    internal static (string Sql, IReadOnlyList<NpgsqlParameter> Parameters) BuildDetailRowQuery(
        Guid tenantId, DateTimeOffset nowUtc)
    {
        var parameters = new List<NpgsqlParameter>
        {
            new("now", NpgsqlDbType.TimestampTz) { Value = nowUtc },
            new("licenseKind", NpgsqlDbType.Text) { Value = DBNull.Value },
            new("tenantId", NpgsqlDbType.Uuid) { Value = tenantId },
        };
        return (RowSelect + "\n where sp.tenant_id = @tenantId", parameters);
    }

    internal static string BuildWhere(
        BeneficiariesFilter filter, DateTimeOffset nowUtc, out List<NpgsqlParameter> parameters)
    {
        parameters = new List<NpgsqlParameter>
        {
            // @now/@licenseKind are consumed by the shared condition fragments.
            new("now", NpgsqlDbType.TimestampTz) { Value = nowUtc },
            new("licenseKind", NpgsqlDbType.Text)
            {
                Value = (object?)filter.LicenseKind ?? DBNull.Value,
            },
        };

        var clauses = new List<string>();
        if (filter.Search is not null)
        {
            clauses.Add("(sp.school_name ilike @search escape '\\' or sp.school_code ilike @search escape '\\')");
            parameters.Add(new NpgsqlParameter("search", NpgsqlDbType.Text)
            {
                Value = EscapeLikePattern(filter.Search),
            });
        }

        AddGeographyClause(clauses, parameters, "sp.academy", filter.Academy, "academy");
        AddGeographyClause(clauses, parameters, "sp.directorate", filter.Directorate, "directorate");
        AddGeographyClause(clauses, parameters, "sp.commune", filter.Commune, "commune");

        if (filter.Cycle is not null)
        {
            clauses.Add("@cycle = any(sp.cycles)");
            parameters.Add(new NpgsqlParameter("cycle", NpgsqlDbType.Text) { Value = filter.Cycle });
        }

        if (filter.ArchiveStatus is not null)
        {
            clauses.Add("exists (select 1 from director.archives fa2"
                + " where fa2.tenant_id = sp.tenant_id and fa2.status = @archiveStatus)");
            parameters.Add(new NpgsqlParameter("archiveStatus", NpgsqlDbType.Text)
            {
                Value = filter.ArchiveStatus,
            });
        }

        string? activityCondition = filter.Activity switch
        {
            BeneficiariesActivity.Benefited => BenefitedCondition,
            BeneficiariesActivity.Active => ActiveCondition,
            BeneficiariesActivity.Trial => TrialCondition,
            BeneficiariesActivity.Archived => ArchivedCondition,
            BeneficiariesActivity.Expiring7 => Expiring7Condition,
            _ => null,
        };
        if (activityCondition is not null)
        {
            clauses.Add(activityCondition);
        }

        return clauses.Count == 0 ? string.Empty : "\n where " + string.Join(" and ", clauses);
    }

    private static void AddGeographyClause(
        List<string> clauses, List<NpgsqlParameter> parameters, string column, string? value, string name)
    {
        if (value is null)
        {
            return;
        }

        if (value == BeneficiariesFilter.UnsetValue)
        {
            clauses.Add(column + " is null");
            return;
        }

        clauses.Add(column + " = @" + name);
        parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Text) { Value = value });
    }

    private static BeneficiaryRowResponse ReadRow(NpgsqlDataReader reader, DateTimeOffset nowUtc)
    {
        int ordinal = -1;
        Guid tenantId = reader.GetGuid(++ordinal);
        string? schoolCode = reader.IsDBNull(++ordinal) ? null : reader.GetString(ordinal);
        string? schoolName = reader.IsDBNull(++ordinal) ? null : reader.GetString(ordinal);
        string? academy = reader.IsDBNull(++ordinal) ? null : reader.GetString(ordinal);
        string? directorate = reader.IsDBNull(++ordinal) ? null : reader.GetString(ordinal);
        string? commune = reader.IsDBNull(++ordinal) ? null : reader.GetString(ordinal);
        IReadOnlyList<string> cycles = reader.IsDBNull(++ordinal)
            ? []
            : reader.GetFieldValue<string[]>(ordinal);
        DateTimeOffset createdAt = reader.GetFieldValue<DateTimeOffset>(++ordinal);
        bool benefited = reader.GetBoolean(++ordinal);
        bool active = reader.GetBoolean(++ordinal);
        bool trial = reader.GetBoolean(++ordinal);
        bool archived = reader.GetBoolean(++ordinal);
        bool expiring = reader.GetBoolean(++ordinal);
        string? archiveStatus = reader.IsDBNull(++ordinal) ? null : reader.GetString(ordinal);
        long? generation = reader.IsDBNull(++ordinal) ? null : reader.GetInt64(ordinal);
        DateTimeOffset? cutoff = ReadOptionalTimestamp(reader, ++ordinal);
        DateTimeOffset? purgeAt = ReadOptionalTimestamp(reader, ++ordinal);
        string? licenseKind = reader.IsDBNull(++ordinal) ? null : reader.GetString(ordinal);
        DateTimeOffset? licenseEnds = ReadOptionalTimestamp(reader, ++ordinal);
        DateTimeOffset? firstBenefit = ReadOptionalTimestamp(reader, ++ordinal);
        DateTimeOffset? lastBenefit = ReadOptionalTimestamp(reader, ++ordinal);

        return new BeneficiaryRowResponse(
            tenantId, schoolCode, schoolName, academy, directorate, commune, cycles, createdAt,
            benefited, active, trial, archived, expiring,
            BeneficiaryActivityStatus.Derive(active, trial),
            licenseKind, licenseEnds, firstBenefit, lastBenefit,
            archiveStatus, generation, cutoff, purgeAt,
            ArchiveDaysRemaining(purgeAt, nowUtc));
    }

    private static DateTimeOffset? ReadOptionalTimestamp(NpgsqlDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetFieldValue<DateTimeOffset>(ordinal);

    private static async Task<IReadOnlyList<BeneficiaryAcademyCountResponse>> ReadAcademiesAsync(
        NpgsqlConnection connection, BeneficiariesFilter filter, DateTimeOffset nowUtc, CancellationToken ct)
    {
        string where = BuildWhere(filter, nowUtc, out List<NpgsqlParameter> parameters);
        string sql = "select sp.academy, count(distinct sp.tenant_id) from director.school_profiles sp" + where
            + "\n group by sp.academy order by count(distinct sp.tenant_id) desc, sp.academy asc nulls last limit 1000";
        var result = new List<BeneficiaryAcademyCountResponse>();
        await using NpgsqlCommand command = CreateCommand(connection, sql, parameters);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            result.Add(new BeneficiaryAcademyCountResponse(
                reader.IsDBNull(0) ? null : reader.GetString(0), reader.GetInt64(1)));
        }

        return result;
    }

    private static async Task<IReadOnlyList<BeneficiaryDirectorateCountResponse>> ReadDirectoratesAsync(
        NpgsqlConnection connection, BeneficiariesFilter filter, DateTimeOffset nowUtc, CancellationToken ct)
    {
        string where = BuildWhere(filter, nowUtc, out List<NpgsqlParameter> parameters);
        string sql = "select sp.academy, sp.directorate, count(distinct sp.tenant_id)"
            + " from director.school_profiles sp" + where
            + "\n group by sp.academy, sp.directorate"
            + "\n order by count(distinct sp.tenant_id) desc, sp.academy asc nulls last, sp.directorate asc nulls last limit 1000";
        var result = new List<BeneficiaryDirectorateCountResponse>();
        await using NpgsqlCommand command = CreateCommand(connection, sql, parameters);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            result.Add(new BeneficiaryDirectorateCountResponse(
                reader.IsDBNull(0) ? null : reader.GetString(0),
                reader.IsDBNull(1) ? null : reader.GetString(1),
                reader.GetInt64(2)));
        }

        return result;
    }

    private static async Task<IReadOnlyList<BeneficiaryCommuneCountResponse>> ReadCommunesAsync(
        NpgsqlConnection connection, BeneficiariesFilter filter, DateTimeOffset nowUtc, CancellationToken ct)
    {
        string where = BuildWhere(filter, nowUtc, out List<NpgsqlParameter> parameters);
        string sql = "select sp.academy, sp.directorate, sp.commune, count(distinct sp.tenant_id)"
            + " from director.school_profiles sp" + where
            + "\n group by sp.academy, sp.directorate, sp.commune"
            + "\n order by count(distinct sp.tenant_id) desc, sp.academy asc nulls last,"
            + " sp.directorate asc nulls last, sp.commune asc nulls last limit 1000";
        var result = new List<BeneficiaryCommuneCountResponse>();
        await using NpgsqlCommand command = CreateCommand(connection, sql, parameters);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            result.Add(new BeneficiaryCommuneCountResponse(
                reader.IsDBNull(0) ? null : reader.GetString(0),
                reader.IsDBNull(1) ? null : reader.GetString(1),
                reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.GetInt64(3)));
        }

        return result;
    }

    internal static (string Sql, IReadOnlyList<NpgsqlParameter> Parameters) BuildCyclesQuery(
        BeneficiariesFilter filter, DateTimeOffset nowUtc)
    {
        string where = BuildWhere(filter, nowUtc, out List<NpgsqlParameter> parameters);
        string missingCyclesWhere = where.Length == 0
            ? "\n where (sp.cycles is null or cardinality(sp.cycles) = 0)"
            : where + " and (sp.cycles is null or cardinality(sp.cycles) = 0)";
        string sql = "select u.cycle, count(distinct u.tenant_id) from ("
            + " select sp.tenant_id, unnest(coalesce(sp.cycles, array[]::text[])) as cycle"
            + " from director.school_profiles sp" + where + ") u"
            + " group by u.cycle"
            + " union all"
            + " select null::text, count(*) from director.school_profiles sp" + missingCyclesWhere
            + " having count(*) > 0"
            + "\n order by 2 desc, 1 asc nulls last limit 1000";
        return (sql, parameters);
    }

    private static async Task<IReadOnlyList<BeneficiaryCycleCountResponse>> ReadCyclesAsync(
        NpgsqlConnection connection, BeneficiariesFilter filter, DateTimeOffset nowUtc, CancellationToken ct)
    {
        (string sql, IReadOnlyList<NpgsqlParameter> parameters) = BuildCyclesQuery(filter, nowUtc);
        var result = new List<BeneficiaryCycleCountResponse>();
        await using NpgsqlCommand command = CreateCommand(connection, sql, parameters);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            result.Add(new BeneficiaryCycleCountResponse(
                reader.IsDBNull(0) ? null : reader.GetString(0), reader.GetInt64(1)));
        }

        return result;
    }

    private static async Task<IReadOnlyList<BeneficiaryTimelineEntryResponse>> ReadLicenseTimelineAsync(
        NpgsqlConnection connection, Guid tenantId, CancellationToken ct)
    {
        const string sql = """
            select distinct ll.kind, ll.starts_at, ll.ends_at, ll.created_at
              from director.license_ledger ll
              join director.assignments a on a.director_id = ll.director_id
             where a.tenant_id = @tenantId
             order by ll.starts_at, ll.kind
            """;
        var result = new List<BeneficiaryTimelineEntryResponse>();
        await using NpgsqlCommand command = CreateCommand(
            connection, sql, [new NpgsqlParameter("tenantId", NpgsqlDbType.Uuid) { Value = tenantId }]);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            result.Add(new BeneficiaryTimelineEntryResponse(
                "License",
                reader.GetString(0),
                ReadOptionalTimestamp(reader, 1),
                ReadOptionalTimestamp(reader, 2),
                ReadOptionalTimestamp(reader, 3),
                null));
        }

        return result;
    }

    private static async Task<IReadOnlyList<BeneficiaryTimelineEntryResponse>> ReadTrialTimelineAsync(
        NpgsqlConnection connection, Guid tenantId, CancellationToken ct)
    {
        const string sql = """
            select t.status, t.starts_at, t.ends_at from director.trials t
             where t.tenant_id = @tenantId
             order by t.starts_at nulls last
            """;
        var result = new List<BeneficiaryTimelineEntryResponse>();
        await using NpgsqlCommand command = CreateCommand(
            connection, sql, [new NpgsqlParameter("tenantId", NpgsqlDbType.Uuid) { Value = tenantId }]);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            result.Add(new BeneficiaryTimelineEntryResponse(
                "Trial",
                reader.GetString(0),
                ReadOptionalTimestamp(reader, 1),
                ReadOptionalTimestamp(reader, 2),
                null,
                null));
        }

        return result;
    }

    private static async Task<IReadOnlyList<BeneficiaryTimelineEntryResponse>> ReadAssignmentTimelineAsync(
        NpgsqlConnection connection, Guid tenantId, CancellationToken ct)
    {
        const string sql = """
            select a.status, a.starts_at, a.ends_at from director.assignments a
             where a.tenant_id = @tenantId
             order by a.starts_at nulls last, a.ends_at nulls last, a.status
            """;
        var result = new List<BeneficiaryTimelineEntryResponse>();
        await using NpgsqlCommand command = CreateCommand(
            connection, sql, [new NpgsqlParameter("tenantId", NpgsqlDbType.Uuid) { Value = tenantId }]);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            result.Add(new BeneficiaryTimelineEntryResponse(
                "Assignment",
                reader.GetString(0),
                ReadOptionalTimestamp(reader, 1),
                ReadOptionalTimestamp(reader, 2),
                null,
                null));
        }

        return result;
    }

    private static async Task<IReadOnlyList<BeneficiaryTimelineEntryResponse>> ReadArchiveTimelineAsync(
        NpgsqlConnection connection, Guid tenantId, CancellationToken ct)
    {
        const string sql = """
            select ar.status, ar.generation, ar.cutoff, ar.purge_at from director.archives ar
             where ar.tenant_id = @tenantId
             order by ar.generation
            """;
        var result = new List<BeneficiaryTimelineEntryResponse>();
        await using NpgsqlCommand command = CreateCommand(
            connection, sql, [new NpgsqlParameter("tenantId", NpgsqlDbType.Uuid) { Value = tenantId }]);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            result.Add(new BeneficiaryTimelineEntryResponse(
                "Archive",
                reader.GetString(0),
                ReadOptionalTimestamp(reader, 2),
                ReadOptionalTimestamp(reader, 3),
                null,
                reader.GetInt64(1)));
        }

        return result;
    }

    private static async Task<IReadOnlyList<BeneficiaryLinkedRequestResponse>> ReadLinkedRequestsAsync(
        NpgsqlConnection connection, Guid tenantId, CancellationToken ct)
    {
        const string sql = """
            select sr.id, sr.kind, sr.status, sr.revision, sr.created_at
              from director.school_requests sr
             where sr.tenant_id = @tenantId
             order by sr.created_at desc, sr.id
            """;
        var result = new List<BeneficiaryLinkedRequestResponse>();
        await using NpgsqlCommand command = CreateCommand(
            connection, sql, [new NpgsqlParameter("tenantId", NpgsqlDbType.Uuid) { Value = tenantId }]);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            result.Add(new BeneficiaryLinkedRequestResponse(
                reader.GetGuid(0), reader.GetString(1), reader.GetString(2),
                reader.GetInt64(3), reader.GetFieldValue<DateTimeOffset>(4)));
        }

        return result;
    }

    private static NpgsqlCommand CreateCommand(
        NpgsqlConnection connection, string sql, IReadOnlyList<NpgsqlParameter> parameters)
    {
        NpgsqlCommand command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (NpgsqlParameter parameter in parameters)
        {
            // Parameters are built per query above and never reused across commands.
            command.Parameters.Add(parameter);
        }

        return command;
    }
}
